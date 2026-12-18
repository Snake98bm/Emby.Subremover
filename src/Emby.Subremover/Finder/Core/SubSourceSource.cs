using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Logging;

namespace Emby.Subremover.Finder.Core
{
    /// <summary>
    /// SubSource (subsource.net), over its public API (api.subsource.net/api/v1, documented at subsource.net/api-docs),
    /// with the account's API key in the X-API-Key header. A free key may ask 60 times a minute and 7,200 times a day;
    /// searches and downloads both count. A video takes two requests to search (the title, then its subtitles) and one
    /// per download.
    /// </summary>
    public sealed class SubSourceSource : ISubtitleSource
    {
        public const string ProviderName = "SubSource";
        public const string ApiBase = "https://api.subsource.net/api/v1";

        /// <summary>Pages of subtitles read for one title and language (20 a page).</summary>
        public const int MaxPages = 3;

        private readonly string _apiKey;
        private readonly WebApi _web;
        private readonly bool _allowRar;

        // A title's SubSource number, looked up once per run: every episode of a season asks for the same one.
        private readonly Dictionary<string, long?> _titles = new Dictionary<string, long?>(StringComparer.OrdinalIgnoreCase);

        public SubSourceSource(string apiKey, string userAgent, ILogger log, HttpMessageHandler handler = null,
            Func<TimeSpan, CancellationToken, Task> wait = null, Func<DateTime> now = null, RequestPacer pacer = null, bool allowRar = true)
        {
            _apiKey = (apiKey ?? string.Empty).Trim();
            _allowRar = allowRar;
            // 60 a minute: a little over a second apart keeps under it whatever else the run does.
            _web = new WebApi(ProviderName, userAgent, log, TimeSpan.FromMilliseconds(1100), handler, wait, now);
            _web.Pacer = pacer;
        }

        public string Account => Accounts.SubSource;

        public bool SavesItself => false;

        public static bool IsSetUp(string apiKey) => !string.IsNullOrWhiteSpace(apiKey);

        private Dictionary<string, string> KeyHeader => new Dictionary<string, string> { ["X-API-Key"] = _apiKey, ["Accept"] = "application/json" };

        public Task<List<Candidate>> Search(VideoRef video, string language, CancellationToken ct) => Search(video, language, false, ct);

        public Task<List<Candidate>> SearchByTitle(VideoRef video, string language, CancellationToken ct)
        {
            if (video.IsEpisode || string.IsNullOrWhiteSpace(video.Name)) return Task.FromResult(new List<Candidate>());
            return Search(video, language, true, ct);
        }

        private async Task<List<Candidate>> Search(VideoRef video, string language, bool wider, CancellationToken ct)
        {
            if (video.IsEpisode && (!video.Season.HasValue || !video.Episode.HasValue)) return new List<Candidate>();
            var name = ApiLanguage(language);
            if (name == null) return new List<Candidate>();

            var (titleId, byIds) = await FindTitle(video, wider, ct).ConfigureAwait(false);
            if (titleId == null) return new List<Candidate>();

            var wanted = Languages.Normalize(language);
            var found = new List<Candidate>();
            for (var page = 1; page <= MaxPages; page++)
            {
                var url = $"{ApiBase}/subtitles?movieId={titleId.Value.ToString(CultureInfo.InvariantCulture)}&language={Uri.EscapeDataString(name)}" +
                          (page > 1 ? "&page=" + page.ToString(CultureInfo.InvariantCulture) : "");
                var reply = await Ask(url, ct).ConfigureAwait(false);
                if (reply.Status == HttpStatusCode.NotFound) break;
                if (!reply.Ok) throw new IOException($"the SubSource subtitle list failed ({reply.Describe()})");
                foreach (var s in reply.Json["data"].Items)
                {
                    var c = ToCandidate(s, video, wanted, byIds, wider);
                    if (c != null) found.Add(c);
                }
                var pages = reply.Json["pagination"]["pages"].Whole ?? reply.Json["pages"].Whole ?? 1;
                if (page >= pages) break;
            }
            return found;
        }

        /// <summary>
        /// The video's title at SubSource: by IMDb id when it has one (for an episode, the show's, with the season), else by
        /// name and year. Null when SubSource doesn't list it.
        /// </summary>
        private async Task<(long? Id, bool ByIds)> FindTitle(VideoRef video, bool wider, CancellationToken ct)
        {
            var imdb = video.IsEpisode ? video.SeriesImdbId : video.ImdbId;
            var byIds = !wider && SubDlSource.IsImdb(imdb);
            var title = video.IsEpisode ? video.SeriesName : video.Name;
            if (!byIds && string.IsNullOrWhiteSpace(title)) return (null, false);

            var query = new List<string>();
            if (byIds) query.Add("searchType=imdb&imdb=" + Uri.EscapeDataString(imdb.Trim()));
            else
            {
                query.Add("searchType=text&q=" + Uri.EscapeDataString(title.Trim()));
                if (!wider && !video.IsEpisode && video.Year.HasValue) query.Add("year=" + video.Year.Value.ToString(CultureInfo.InvariantCulture));
            }
            query.Add("type=" + (video.IsEpisode ? "series" : "movie"));
            if (video.IsEpisode) query.Add("season=" + video.Season.Value.ToString(CultureInfo.InvariantCulture));
            var url = ApiBase + "/movies/search?" + string.Join("&", query);
            if (_titles.TryGetValue(url, out var known)) return (known, byIds);

            var reply = await Ask(url, ct).ConfigureAwait(false);
            long? id = null;
            if (reply.Ok)
            {
                var results = reply.Json["data"].Items.ToList();
                Json match = null;
                if (video.IsEpisode)
                    match = results.FirstOrDefault(r => r["season"].Whole == video.Season.Value)
                            ?? (results.Count == 1 && !results[0]["season"].Whole.HasValue ? results[0] : null);
                else if (byIds) match = results.FirstOrDefault();
                else
                    // By name: only the film listed under the same title (two years either way).
                    match = results.FirstOrDefault(r => OpenSubtitlesSource.SameFilm(r["title"].Text, r["releaseYear"].Whole, video));
                id = match?["movieId"].Whole;
            }
            else if (reply.Status != HttpStatusCode.NotFound)
                throw new IOException($"the SubSource title search failed ({reply.Describe()})");
            _titles[url] = id;
            return (id, byIds);
        }

        private Candidate ToCandidate(Json s, VideoRef video, string language, bool byIds, bool wider)
        {
            var id = s["subtitleId"].Whole;
            if (!id.HasValue) return null;
            var releases = s["releaseInfo"].Items.Select(r => r.Text).Where(r => !string.IsNullOrWhiteSpace(r)).ToList();
            var files = s["files"].Whole ?? 1;
            string release;
            if (video.IsEpisode)
            {
                // The release named for this episode; a pack (several files, or names with no episode) may have it too.
                release = releases.FirstOrDefault(r => ZipSubtitles.NamesEpisode(r, video.Season.Value, video.Episode.Value));
                if (release == null)
                {
                    if (releases.Any(ZipSubtitles.NamesAnyEpisode) && files <= 1) return null;     // another episode's
                    release = releases.FirstOrDefault(r => !ZipSubtitles.NamesAnyEpisode(r)) ?? releases.FirstOrDefault();
                }
            }
            else release = releases.FirstOrDefault();

            var good = s["rating"]["good"].Whole ?? 0;
            var bad = s["rating"]["bad"].Whole ?? 0;
            var production = s["productionType"].Text ?? "";
            var comment = s["commentary"].Text;
            return new Candidate
            {
                Account = Accounts.SubSource,
                Provider = ProviderName,
                DownloadId = id.Value.ToString(CultureInfo.InvariantCulture),
                SubtitleId = id.Value.ToString(CultureInfo.InvariantCulture),
                ReleaseName = release,
                Notes = string.Join(" | ", new[] { comment }.Concat(releases.Where(r => r != release).Take(5)).Where(t => !string.IsNullOrWhiteSpace(t))),
                Language = language,
                Match = byIds ? MatchKind.Ids : MatchKind.Name,
                HearingImpaired = s["hearingImpaired"].Flag,
                Forced = s["foreignParts"].Flag,
                MachineTranslated = production.IndexOf("machine", StringComparison.OrdinalIgnoreCase) >= 0
                                    || production.IndexOf("auto", StringComparison.OrdinalIgnoreCase) >= 0
                                    || SubDlSource.LooksMachineTranslated(comment),
                Downloads = (int)Math.Min(int.MaxValue, s["downloads"].Whole ?? 0),
                Rating = good + bad > 0 ? Math.Round(10.0 * good / (good + bad), 1) : 0,
                Format = "srt",
                WiderSearch = wider
            };
        }

        public async Task<Downloaded> Download(VideoRef video, Candidate candidate, CancellationToken ct)
        {
            if (!long.TryParse(candidate.DownloadId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                throw new InvalidOperationException("Not a SubSource subtitle number: " + candidate.DownloadId);
            var reply = await _web.Get($"{ApiBase}/subtitles/{id.ToString(CultureInfo.InvariantCulture)}/download", KeyHeader, ct).ConfigureAwait(false);
            if ((int)reply.Status == 429)
                throw new QuotaUsedUpException($"SubSource refused the download: the key has asked too often ({reply.Describe()})");
            if (reply.Status == HttpStatusCode.Unauthorized || reply.Status == HttpStatusCode.Forbidden)
                throw new SourceUnavailableException($"SubSource turned the API key down ({reply.Describe()})");
            if (!reply.Ok) throw new IOException($"the SubSource download failed ({reply.Describe()})");
            var bytes = ZipSubtitles.Pick(reply.Bytes, video.Season, video.Episode, video.IsEpisode, _allowRar);
            return new Downloaded { Bytes = bytes, Quota = DayQuota(reply) };
        }

        /// <summary>Requests a day kept back: below this many left, no more downloads today (searches need them too).</summary>
        public const int KeepRequests = 200;

        /// <summary>
        /// SubSource only limits requests (X-RateLimit-Remaining-Day, 7,200 a day on a free key), not downloads. With fewer
        /// than <see cref="KeepRequests"/> left, no download is left for the day; otherwise it says nothing (null).
        /// </summary>
        internal static QuotaInfo DayQuota(WebReply reply)
        {
            if (reply?.Headers == null || !reply.Headers.TryGetValue("X-RateLimit-Remaining-Day", out var text)) return null;
            if (!int.TryParse((text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var left)) return null;
            int? allowed = null;
            if (reply.Headers.TryGetValue("X-RateLimit-Limit-Day", out var all) && int.TryParse((all ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var a)) allowed = a;
            return left < KeepRequests ? new QuotaInfo { Remaining = 0, Allowed = allowed } : null;
        }

        /// <summary>For the Test key button: one title search, and what SubSource's limit headers say is left.</summary>
        public async Task<string> Test(CancellationToken ct)
        {
            var reply = await _web.Get(ApiBase + "/movies/search?searchType=imdb&imdb=tt0137523&type=movie", KeyHeader, ct, tooFastTries: 1).ConfigureAwait(false);
            if (reply.Status == HttpStatusCode.Unauthorized || reply.Status == HttpStatusCode.Forbidden)
                throw new SourceUnavailableException($"SubSource turned the API key down ({reply.Describe()})");
            if ((int)reply.Status == 429) throw new IOException("SubSource says the key has asked too often; try again later");
            if (!reply.Ok) throw new IOException($"the test search failed ({reply.Describe()})");
            var limits = WebApi.LimitHeaders(reply);
            return "The key works: a test search found its title." + (limits.Count > 0 ? " Limits: " + string.Join(", ", limits) + "." : "");
        }

        private async Task<WebReply> Ask(string url, CancellationToken ct)
        {
            var reply = await _web.Get(url, KeyHeader, ct).ConfigureAwait(false);
            if (reply.Status == HttpStatusCode.Unauthorized || reply.Status == HttpStatusCode.Forbidden)
                throw new SourceUnavailableException($"SubSource turned the API key down ({reply.Describe()})");
            if ((int)reply.Status == 429)
                throw new SourceUnavailableException($"SubSource says the key has asked too often ({reply.Describe()}); its requests for the hour or day may be used up");
            return reply;
        }

        /// <summary>"eng" → "english": SubSource names languages in words.</summary>
        internal static string ApiLanguage(string language)
        {
            var code = Languages.Normalize(language);
            var known = Languages.All.FirstOrDefault(l => l.Code == code);
            return known?.Name.ToLowerInvariant().Replace(' ', '_');
        }
    }
}
