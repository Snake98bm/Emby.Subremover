using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Subremover.Finder.Core;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Logging;

namespace Emby.Subremover.Finder
{
    /// <summary>
    /// Emby's own subtitle search: the downloaders installed in Emby (Open Subtitles and any others), with the logins
    /// Emby has. Emby saves a download itself and doesn't say how much of the day's allowance is left.
    /// </summary>
    public sealed class EmbySubtitleSource : ISubtitleSource
    {
        /// <summary>SubRemover's OCR offer in Emby's subtitle search: not a download.</summary>
        public const string OcrProviderName = "SubRemover OCR";

        // What providers say when the day's allowance is gone; Emby passes their words on.
        private static readonly string[] LimitWords = { "limit", "quota", "allowed", "too many", "406", "407", "429" };

        private readonly ISubtitleManager _subtitles;
        private readonly ILogger _log;
        private bool? _hasProvider;
        private readonly string[] _skipProviders;

        /// <param name="skipProviders">
        /// Words of downloader names to leave out (case and spaces aside): "subdl" while SubTools' own SubDL source is on,
        /// so the same subtitle isn't offered twice.
        /// </param>
        public EmbySubtitleSource(ISubtitleManager subtitles, ILogger log, IEnumerable<string> skipProviders = null)
        {
            _subtitles = subtitles;
            _log = log;
            _skipProviders = (skipProviders ?? Enumerable.Empty<string>()).Where(w => !string.IsNullOrWhiteSpace(w)).Select(Squash).ToArray();
        }

        private static string Squash(string name) => new string((name ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

        /// <summary>Whether a downloader of this name is left out.</summary>
        internal bool Skips(string providerName)
        {
            var squashed = Squash(providerName);
            return squashed.Length > 0 && _skipProviders.Any(w => squashed.Contains(w));
        }

        /// <summary>Only Emby's OpenSubtitles downloads come off Emby's daily count (OpenSubtitles' 20 a day).</summary>
        internal static bool IsOpenSubtitles(string providerName) =>
            string.IsNullOrEmpty(providerName) || Squash(providerName).Contains("opensubtitles");

        public string Account => Accounts.Emby;

        public bool SavesItself => true;

        // Emby's downloaders search by Emby's own item; there is no title-only search to ask for.
        public Task<List<Candidate>> SearchByTitle(VideoRef video, string language, CancellationToken ct) => Task.FromResult(new List<Candidate>());

        /// <summary>The searches and downloads a minute / an hour set for Emby's downloaders on the Accounts tab, or null.</summary>
        public RequestPacer Pacer { get; set; }

        public async Task<List<Candidate>> Search(VideoRef video, string language, CancellationToken ct)
        {
            if (Pacer != null) await Pacer.Take(ct).ConfigureAwait(false);
            var item = video.Item as BaseItem ?? throw new SourceUnavailableException("Emby's subtitle search needs Emby's own item for the video");
            if (_hasProvider == null) _hasProvider = HasProvider(item);
            if (_hasProvider == false) throw new SourceUnavailableException("no subtitle downloader is set up in Emby (Settings > Plugins)");

            // Not "perfect matches only": everything on offer, with the hash matches marked.
            var found = await _subtitles.SearchSubtitles(item, language, false, false, null, ct).ConfigureAwait(false)
                        ?? Array.Empty<MediaBrowser.Model.Providers.RemoteSubtitleInfo>();
            return found.Where(r => r.ProviderName != OcrProviderName && !string.IsNullOrEmpty(r.Id) && !Skips(r.ProviderName)).Select(r => new Candidate
            {
                Account = Accounts.Emby,
                Provider = r.ProviderName ?? "Emby",
                DownloadId = r.Id,
                SubtitleId = r.Id,
                ReleaseName = r.Name,
                Notes = r.Comment,
                Language = Languages.Normalize(language),
                Match = r.IsHashMatch == true ? MatchKind.Hash : video.HasIds ? MatchKind.Ids : MatchKind.Name,
                HearingImpaired = r.IsHearingImpaired == true,
                Forced = r.IsForced == true,
                MachineTranslated = LooksMachineTranslated(r.Comment) || LooksMachineTranslated(r.Name),
                Downloads = r.DownloadCount ?? 0,
                Rating = r.CommunityRating ?? 0,
                Format = r.Format,
                CountsTowardsLimit = IsOpenSubtitles(r.ProviderName)
            }).ToList();
        }

        public async Task<Downloaded> Download(VideoRef video, Candidate candidate, CancellationToken ct)
        {
            var item = video.Item as BaseItem ?? throw new SourceUnavailableException("Emby's subtitle search needs Emby's own item for the video");
            if (Pacer != null) await Pacer.Take(ct).ConfigureAwait(false);
            var before = SubtitleFiles(video.Path);
            string saved;
            try
            {
                saved = await _subtitles.DownloadSubtitles(item, candidate.DownloadId, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (LooksLikeLimit(ex))
            {
                throw new QuotaUsedUpException(ex.Message);
            }

            // Emby doesn't always say where it put the file: then it's the one that's new next to the video.
            if (string.IsNullOrEmpty(saved) || !File.Exists(saved))
            {
                var added = SubtitleFiles(video.Path).Where(f => !before.Contains(f)).ToList();
                if (added.Count == 1) saved = added[0];
                else if (string.IsNullOrEmpty(saved)) throw new IOException("Emby's subtitle search saved nothing (its own log says why)");
            }
            return new Downloaded { SavedPath = saved };
        }

        internal static bool LooksLikeLimit(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                var message = e.Message ?? string.Empty;
                if (LimitWords.Any(w => message.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)) return true;
            }
            return false;
        }

        private static bool LooksMachineTranslated(string text) =>
            !string.IsNullOrEmpty(text) && (text.IndexOf("machine translat", StringComparison.OrdinalIgnoreCase) >= 0
                                            || text.IndexOf("ai translat", StringComparison.OrdinalIgnoreCase) >= 0
                                            || text.IndexOf("google translat", StringComparison.OrdinalIgnoreCase) >= 0);

        private static HashSet<string> SubtitleFiles(string videoPath)
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var dir = Path.GetDirectoryName(videoPath);
                var stem = Path.GetFileNameWithoutExtension(videoPath);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return found;
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    var ext = Path.GetExtension(f);
                    if (Path.GetFileName(f).StartsWith(stem, StringComparison.OrdinalIgnoreCase)
                        && (ext.Equals(".srt", StringComparison.OrdinalIgnoreCase) || ext.Equals(".ass", StringComparison.OrdinalIgnoreCase)
                            || ext.Equals(".ssa", StringComparison.OrdinalIgnoreCase) || ext.Equals(".vtt", StringComparison.OrdinalIgnoreCase)
                            || ext.Equals(".sub", StringComparison.OrdinalIgnoreCase)))
                        found.Add(f);
                }
            }
            catch (Exception)
            {
            }
            return found;
        }

        private bool HasProvider(BaseItem item)
        {
            try
            {
                var providers = _subtitles.GetSupportedProviders(item);
                return providers == null || providers.Any(p => p.Name != OcrProviderName);
            }
            catch (Exception)
            {
                return true;
            }
        }
    }
}
