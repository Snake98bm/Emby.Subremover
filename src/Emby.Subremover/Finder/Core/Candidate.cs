using System;
using System.Collections.Generic;
using System.Linq;

namespace Emby.Subremover.Finder.Core
{
    /// <summary>How a subtitle was matched to the video, best first.</summary>
    public enum MatchKind
    {
        /// <summary>Made for this exact file.</summary>
        Hash,
        /// <summary>Found by the video's IMDB or TMDB id (and season and episode).</summary>
        Ids,
        /// <summary>Found by title only.</summary>
        Name
    }

    /// <summary>One subtitle a source offers for a video.</summary>
    public sealed class Candidate
    {
        /// <summary><see cref="Accounts.Own"/> or <see cref="Accounts.Emby"/>: whose allowance a download uses.</summary>
        public string Account { get; set; }

        /// <summary>"OpenSubtitles", or the name of Emby's downloader.</summary>
        public string Provider { get; set; }

        /// <summary>What the source wants back to download it.</summary>
        public string DownloadId { get; set; }

        /// <summary>The provider's own number for the subtitle, kept in the download record.</summary>
        public string SubtitleId { get; set; }

        /// <summary>
        /// The same file at OpenSubtitles whichever account offers it ("os-file:8814104"), or null. The own account numbers a
        /// subtitle by its subtitle id and Emby's downloader by its file id, so only this tells that two offers are one file.
        /// </summary>
        public string FileKey => SubtitleFileKey.Of(Account, Provider, SubtitleId, DownloadId);

        /// <summary>The release it was made for: "Movie.2020.1080p.BluRay.x264-GROUP".</summary>
        public string ReleaseName { get; set; }

        /// <summary>The uploader's notes ("Runtime: 02:31:20, resynced for the extended cut"), or null.</summary>
        public string Notes { get; set; }

        public string Language { get; set; }
        public MatchKind Match { get; set; }
        public bool HearingImpaired { get; set; }
        public bool Forced { get; set; }
        public bool MachineTranslated { get; set; }
        public int Downloads { get; set; }

        /// <summary>0 to 10; 0 when nobody rated it.</summary>
        public double Rating { get; set; }
        public bool Trusted { get; set; }

        /// <summary>"srt", or empty when the source doesn't say.</summary>
        public string Format { get; set; }

        /// <summary>Found by the wider second search (title only, any year): the year check allows two years either way.</summary>
        public bool WiderSearch { get; set; }

        /// <summary>
        /// Whether a download of it comes off the source's daily count. False for Emby's downloaders other than
        /// OpenSubtitles: Emby's count is OpenSubtitles' 20 a day.
        /// </summary>
        public bool CountsTowardsLimit { get; set; } = true;

        /// <summary>Set by <see cref="CandidateRanker"/>.</summary>
        public int Score { get; set; }

        /// <summary>Set by <see cref="CandidateRanker"/>: what the score is made of, for the log.</summary>
        public string Why { get; set; }

        public string Describe() =>
            $"{Provider} {Language} subtitle \"{(string.IsNullOrWhiteSpace(ReleaseName) ? "(no name)" : ReleaseName)}\"" +
            (HearingImpaired ? " (SDH)" : "") + $" [{MatchWord(Match)} match, score {Score}]";

        public static string MatchWord(MatchKind kind) => kind == MatchKind.Hash ? "hash" : kind == MatchKind.Ids ? "ID" : "name";
    }

    /// <summary>The sources a run can use, each with its own daily allowance.</summary>
    public static class Accounts
    {
        /// <summary>SubFinder's own OpenSubtitles account.</summary>
        public const string Own = "own";

        /// <summary>Emby's subtitle search, with the logins Emby has.</summary>
        public const string Emby = "emby";

        /// <summary>SubDL, with its own API key.</summary>
        public const string SubDl = "subdl";

        /// <summary>SubSource, with its own API key.</summary>
        public const string SubSource = "subsource";

        /// <summary>The order the Accounts tab starts with on a new install (Brad, Dec 18 2026): the sources with the most downloads a day first. A saved order stays.</summary>
        public static readonly string[] DefaultOrder = { SubSource, SubDl, Own, Emby };

        public static string Label(string account)
        {
            switch ((account ?? "").ToLowerInvariant())
            {
                case Own: return "SubFinder's own account";
                case SubDl: return "SubDL";
                case SubSource: return "SubSource";
                default: return "Emby's account";
            }
        }

        /// <summary>
        /// The saved order ("subdl,own,emby,subsource") made whole: unknown names dropped, each source once, and any
        /// source missing from it added at the end in the default order.
        /// </summary>
        public static List<string> Order(string saved)
        {
            var order = new List<string>();
            foreach (var part in (saved ?? "").Split(','))
            {
                var name = part.Trim().ToLowerInvariant();
                if (DefaultOrder.Contains(name) && !order.Contains(name)) order.Add(name);
            }
            foreach (var name in DefaultOrder)
                if (!order.Contains(name)) order.Add(name);
            return order;
        }
    }

    /// <summary>One file at OpenSubtitles, by its file id, whichever account offers it.</summary>
    public static class SubtitleFileKey
    {
        /// <param name="downloadId">The own account's download number, which is OpenSubtitles' file id.</param>
        public static string Of(string account, string provider, string subtitleId, string downloadId)
        {
            if (account == Accounts.Own)
                return IsNumber(downloadId) ? "os-file:" + downloadId : null;
            // SubDL and SubSource number their own subtitles; the same file from Emby's downloader isn't recognised.
            if (account == Accounts.SubDl) return string.IsNullOrEmpty(downloadId) ? null : "subdl:" + downloadId;
            if (account == Accounts.SubSource) return string.IsNullOrEmpty(subtitleId) ? null : "subsource:" + subtitleId;
            // Emby's OpenSubtitles downloader: "<hash>_en_srt_en_<file id>_False_<sdh>".
            if (provider == null || provider.Replace(" ", "").IndexOf("opensubtitles", StringComparison.OrdinalIgnoreCase) < 0) return null;
            var parts = (subtitleId ?? "").Split('_');
            for (var i = 3; i < parts.Length; i++)
                if (IsNumber(parts[i])) return "os-file:" + parts[i];
            return null;
        }

        private static bool IsNumber(string s) => !string.IsNullOrEmpty(s) && s.Length <= 12 && s.All(char.IsDigit);
    }
}
