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
    /// SubDL (subdl.com), over its public API (api.subdl.com/api/v1, documented at subdl.com/api-doc). Searching needs
    /// the account's API key and counts towards its requests a day (2,000 on a free key). The zip is fetched from
    /// dl.subdl.com without the key, as the API page says free keys do: those downloads have their own daily limit per
    /// internet address, so SubFinder counts its own (the daily cap on the Accounts tab).
    /// </summary>
    public sealed class SubDlSource : ISubtitleSource
    {
        public const string ProviderName = "SubDL";
        public const string ApiBase = "https://api.subdl.com/api/v1";
        public const string DownloadHost = "dl.subdl.com";

        private readonly string _apiKey;
        private readonly WebApi _web;
        private readonly bool _allowRar;

        public SubDlSource(string apiKey, string userAgent, ILogger log, HttpMessageHandler handler = null,
            Func<TimeSpan, CancellationToken, Task> wait = null, Func<DateTime> now = null, bool allowRar = true)
        {
            _apiKey = (apiKey ?? string.Empty).Trim();
            _allowRar = allowRar;
            // SubDL doesn't publish a per-minute limit; a second between requests is polite and fast enough.
            _web = new WebApi(ProviderName, userAgent, log, TimeSpan.FromSeconds(1), handler, wait, now);
        }

        public string Account => Accounts.SubDl;

        public bool SavesItself => false;

        public static bool IsSetUp(string apiKey) => !string.IsNullOrWhiteSpace(apiKey);

        public Task<List<Candidate>> Search(VideoRef video, string language, CancellationToken ct) => Search(video, language, false, ct);

        public Task<List<Candidate>> SearchByTitle(VideoRef video, string language, CancellationToken ct)
        {
            if (video.IsEpisode || string.IsNullOrWhiteSpace(video.Name)) return Task.FromResult(new List<Candidate>());
            return Search(video, language, true, ct);
        }

        private async Task<List<Candidate>> Search(VideoRef video, string language, bool wider, CancellationToken ct)
        {
            var code = ApiLanguage(language);
            if (code == null) return new List<Candidate>();

            var query = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("api_key", _apiKey),
                new KeyValuePair<string, string>("languages", code),
                new KeyValuePair<string, string>("type", video.IsEpisode ? "tv" : "movie"),
                new KeyValuePair<string, string>("subs_per_page", "30"),
                new KeyValuePair<string, string>("releases", "1"),
                new KeyValuePair<string, string>("comment", "1")
            };
            var byIds = !wider && AddIds(query, video);
            if (!byIds)
            {
                var title = video.IsEpisode ? video.SeriesName : video.Name;
                if (string.IsNullOrWhiteSpace(title)) return new List<Candidate>();
                query.Add(new KeyValuePair<string, string>("film_name", title));
                if (!wider && !video.IsEpisode && video.Year.HasValue) query.Add(new KeyValuePair<string, string>("year", video.Year.Value.ToString(CultureInfo.InvariantCulture)));
            }
            if (video.IsEpisode)
            {
                if (!video.Season.HasValue || !video.Episode.HasValue) return new List<Candidate>();
                query.Add(new KeyValuePair<string, string>("season_number", video.Season.Value.ToString(CultureInfo.InvariantCulture)));
                query.Add(new KeyValuePair<string, string>("episode_number", video.Episode.Value.ToString(CultureInfo.InvariantCulture)));
            }

            var reply = await _web.Get(ApiBase + "/subtitles?" + Encode(query), null, ct).ConfigureAwait(false);
            if (reply.Status == HttpStatusCode.Unauthorized || reply.Status == HttpStatusCode.Forbidden)
                throw new SourceUnavailableException($"SubDL turned the API key down ({reply.Describe()})");
            if ((int)reply.Status == 429)
                throw new SourceUnavailableException($"SubDL says the key has asked too often ({reply.Describe()}); its searches a day may be used up");
            if (!reply.Ok) throw new IOException($"the SubDL search failed ({reply.Describe()})");

            var json = reply.Json;
            if (!json["status"].Flag)
            {
                var error = json["error"].Text ?? json["message"].Text ?? "";
                // "Can't find movie or tv" is an empty answer, not a failure.
                if (LooksLikeKeyProblem(error)) throw new SourceUnavailableException($"SubDL turned the API key down ({error})");
                if (error.IndexOf("find", StringComparison.OrdinalIgnoreCase) >= 0 || error.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0 || error.Length == 0)
                    return new List<Candidate>();
                throw new IOException("the SubDL search failed: " + error);
            }

            // The wider search finds every film with the word in its name: only the one SubDL lists under the same title.
            if (wider)
            {
                var first = json["results"].Items.FirstOrDefault();
                if (first == null || !OpenSubtitlesSource.SameFilm(first["name"].Text, first["year"].Whole, video)) return new List<Candidate>();
            }

            var wanted = Languages.Normalize(language);
            var found = new List<Candidate>();
            foreach (var s in json["subtitles"].Items)
            {
                // SubDL's addresses now end in "?api_key=<key>": only the path is kept (and logged); the key is added again to download.
                var url = PathOnly(s["url"].Text);
                if (!IsDownloadPath(url)) continue;
                if (video.IsEpisode && !ForEpisode(s, video.Season.Value, video.Episode.Value)) continue;
                var releases = s["releases"].Items.Select(r => r.Text).Where(r => !string.IsNullOrWhiteSpace(r)).ToList();
                var release = s["release_name"].Text;
                if (string.IsNullOrWhiteSpace(release)) release = releases.FirstOrDefault() ?? s["name"].Text;
                var comment = s["comment"].Text;
                found.Add(new Candidate
                {
                    Account = Accounts.SubDl,
                    Provider = ProviderName,
                    DownloadId = url,
                    SubtitleId = url,
                    ReleaseName = release,
                    // Other releases the uploader says it fits go in the notes, so the runtime and cut checks see them.
                    Notes = string.Join(" | ", new[] { comment }.Concat(releases.Where(r => r != release).Take(5)).Where(t => !string.IsNullOrWhiteSpace(t))),
                    Language = wanted,
                    Match = byIds ? MatchKind.Ids : MatchKind.Name,
                    HearingImpaired = s["hi"].Flag,
                    Forced = false,
                    MachineTranslated = LooksMachineTranslated(comment),
                    Format = "srt",
                    WiderSearch = wider
                });
            }
            return found;
        }

        public async Task<Downloaded> Download(VideoRef video, Candidate candidate, CancellationToken ct)
        {
            if (!IsDownloadPath(candidate.DownloadId)) throw new InvalidOperationException("Not a SubDL download address: " + candidate.DownloadId);
            // With the key, as SubDL's own addresses have it now: the download counts towards the key's daily downloads.
            var address = "https://" + DownloadHost + candidate.DownloadId + (_apiKey.Length > 0 ? "?api_key=" + Uri.EscapeDataString(_apiKey) : "");
            var reply = await _web.Get(address, null, ct).ConfigureAwait(false);
            if ((int)reply.Status == 429 || reply.Status == HttpStatusCode.Forbidden)
                throw new QuotaUsedUpException($"SubDL refused the download ({reply.Describe()}); the day's downloads may be used up");
            if (!reply.Ok) throw new IOException($"the SubDL download failed ({reply.Describe()})");
            var bytes = ZipSubtitles.Pick(reply.Bytes, video.Season, video.Episode, video.IsEpisode, _allowRar);
            return new Downloaded { Bytes = bytes };
        }

        /// <summary>For the Test key button: one small search that uses one of the day's requests and no download.</summary>
        public async Task<string> Test(CancellationToken ct)
        {
            var query = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("api_key", _apiKey),
                new KeyValuePair<string, string>("imdb_id", "tt0137523"),
                new KeyValuePair<string, string>("type", "movie"),
                new KeyValuePair<string, string>("languages", "EN"),
                new KeyValuePair<string, string>("subs_per_page", "1")
            };
            var reply = await _web.Get(ApiBase + "/subtitles?" + Encode(query), null, ct, tooFastTries: 1).ConfigureAwait(false);
            if (reply.Status == HttpStatusCode.Unauthorized || reply.Status == HttpStatusCode.Forbidden || LooksLikeKeyProblem(reply.Message))
                throw new SourceUnavailableException($"SubDL turned the API key down ({reply.Describe()})");
            if (!reply.Ok || !reply.Json["status"].Flag) throw new IOException($"the test search failed ({reply.Describe()})");
            return "The key works: a test search found subtitles.";
        }

        // ---------------------------------------------------------------- the details

        /// <summary>The address without what follows "?" (SubDL adds "?api_key=..." since Dec 2026), so the key is never stored or logged.</summary>
        internal static string PathOnly(string url)
        {
            if (string.IsNullOrEmpty(url)) return url;
            var q = url.IndexOf('?');
            return q >= 0 ? url.Substring(0, q) : url;
        }

        /// <summary>A path on dl.subdl.com, as the API gives it ("/subtitle/3197651-3213944.zip"): nothing else is fetched.</summary>
        internal static bool IsDownloadPath(string url) =>
            !string.IsNullOrEmpty(url) && url.Length < 300 && url.StartsWith("/subtitle/", StringComparison.Ordinal)
            && url.All(c => char.IsLetterOrDigit(c) || c == '/' || c == '-' || c == '_' || c == '.') && !url.Contains("..");

        /// <summary>Whether a subtitle SubDL lists for the season is for this episode: the same one, or a pack that has it.</summary>
        internal static bool ForEpisode(Json s, int season, int episode)
        {
            var sSeason = s["season"].Whole;
            if (sSeason.HasValue && sSeason.Value > 0 && sSeason.Value != season) return false;
            var from = s["episode_from"].Whole;
            var end = s["episode_end"].Whole;
            if (from.HasValue && end.HasValue && from.Value > 0 && end.Value >= from.Value) return episode >= from.Value && episode <= end.Value;
            if (s["full_season"].Flag) return true;
            var e = s["episode"].Whole;
            if (e.HasValue && e.Value > 0) return e.Value == episode;
            // Not said: the release name decides (CandidateRanker leaves out one named for another episode).
            return true;
        }

        private static bool AddIds(List<KeyValuePair<string, string>> query, VideoRef video)
        {
            var imdb = video.IsEpisode ? video.SeriesImdbId : video.ImdbId;
            var tmdb = video.IsEpisode ? video.SeriesTmdbId : video.TmdbId;
            if (IsImdb(imdb)) { query.Add(new KeyValuePair<string, string>("imdb_id", imdb.Trim())); return true; }
            if (IsNumber(tmdb)) { query.Add(new KeyValuePair<string, string>("tmdb_id", tmdb.Trim())); return true; }
            return false;
        }

        internal static bool IsImdb(string id) => !string.IsNullOrWhiteSpace(id) && id.Trim().StartsWith("tt", StringComparison.OrdinalIgnoreCase) && id.Trim().Length > 2 && id.Trim().Substring(2).All(char.IsDigit);

        private static bool IsNumber(string text) => !string.IsNullOrWhiteSpace(text) && text.Trim().All(char.IsDigit);

        /// <summary>"eng" → "EN": SubDL's language codes are the two-letter ones, in capitals.</summary>
        internal static string ApiLanguage(string language)
        {
            var code = Languages.Normalize(language);
            var two = Languages.All.FirstOrDefault(l => l.Code == code)?.Aliases.FirstOrDefault(a => a.Length == 2);
            return two?.ToUpperInvariant();
        }

        private static string Encode(IEnumerable<KeyValuePair<string, string>> query) =>
            string.Join("&", query.Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value)));

        private static bool LooksLikeKeyProblem(string text) =>
            !string.IsNullOrEmpty(text) && (text.IndexOf("api key", StringComparison.OrdinalIgnoreCase) >= 0
                                            || text.IndexOf("api_key", StringComparison.OrdinalIgnoreCase) >= 0
                                            || text.IndexOf("unauthor", StringComparison.OrdinalIgnoreCase) >= 0);

        internal static bool LooksMachineTranslated(string text) =>
            !string.IsNullOrEmpty(text) && (text.IndexOf("machine translat", StringComparison.OrdinalIgnoreCase) >= 0
                                            || text.IndexOf("google translat", StringComparison.OrdinalIgnoreCase) >= 0
                                            || text.IndexOf("ai translat", StringComparison.OrdinalIgnoreCase) >= 0
                                            || text.IndexOf("auto translat", StringComparison.OrdinalIgnoreCase) >= 0);
    }
}
