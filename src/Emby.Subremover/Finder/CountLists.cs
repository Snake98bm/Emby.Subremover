using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Emby.Subremover.Core;
using Emby.Subremover.Finder.Core;

namespace Emby.Subremover.Finder
{
    public class CountListDto
    {
        /// <summary>How many there are, and what's missing from the list.</summary>
        public string Note { get; set; }
        public string DetailTitle { get; set; }
        public string WhenTitle { get; set; }
        public List<CountListRowDto> Items { get; set; }
    }

    public class CountListRowDto
    {
        public string File { get; set; }
        public string Folder { get; set; }
        public string Detail { get; set; }
        public string When { get; set; }
    }

    /// <summary>The lists behind the numbers above the tabs: what a click on one of the boxes shows.</summary>
    internal static class CountLists
    {
        public const string Needed = "needed";
        public const string Found = "found";
        public const string NotFound = "notfound";
        public const string Timing = "timing";
        public const string Removed = "removed";
        public const string Ocr = "ocr";
        public const string Ads = "ads";
        public const string Errors = "errors";

        /// <summary>The most rows shown; the search looks through all of them.</summary>
        public const int Most = 1000;

        /// <summary>One line of a list, before it's searched. Count: what it adds to the number in the box.</summary>
        internal sealed class Entry
        {
            public string Path;
            public string Detail;
            public DateTime? Utc;
            public long Count = 1;
        }

        internal static CountListDto Build(FinderModule finder, string kind, string find)
        {
            var tools = Emby.Subremover.Plugin.Instance;
            switch (kind)
            {
                case Needed:
                    var needed = finder.StillNeeded.Videos();
                    if (needed == null) return new CountListDto { Note = "Not counted yet. The list is here once the run that is going has ended." };
                    return List(needed.Select(p => new Entry { Path = p }), find, "", "", null, "video", "videos");
                case Found:
                    return List(finder.Successes().Select(FromDownload), find, "Subtitle", "Found", null, "subtitle", "subtitles");
                case NotFound:
                    return List(finder.FailedVideoList().Select(kv => new Entry
                    {
                        Path = kv.Key, Utc = kv.Value.LastUtc,
                        Detail = Failures.Shorten(kv.Value.LastReason(), 300)
                    }), find, "Why", "Last tried", null, "video", "videos");
                case Errors:
                    return List((tools?.FailedVideoList() ?? new List<KeyValuePair<string, Emby.Subremover.Core.FailedVideo>>()).Select(kv => new Entry
                    {
                        Path = kv.Key, Utc = kv.Value.LastUtc,
                        Detail = Failures.Shorten(kv.Value.LastReason(), 300)
                    }), find, "What went wrong", "Last tried", null, "video", "videos");
                case Timing:
                    // Subtitles that Find subtitles moved to fit before it saved them count too.
                    var moved = finder.Successes().Where(e => e.Result == DownloadResults.Shifted).ToList();
                    return List(Done(WorkDone.TimingFixed).Concat(moved.Select(FromDownload)).OrderByDescending(e => e.Utc), find,
                        "What was done", "When", WorkDone.Load()[WorkDone.TimingFixed] + moved.Count, "subtitle", "subtitles");
                case Removed:
                    return List(Done(WorkDone.TracksRemoved), find, "Removed", "When", WorkDone.Load()[WorkDone.TracksRemoved], "subtitle", "subtitles");
                case Ocr:
                    return List(Done(WorkDone.OcrFiles), find, "What was done", "When", WorkDone.Load()[WorkDone.OcrFiles], "subtitle", "subtitles");
                case Ads:
                    return List(Done(WorkDone.AdLines), find, "Removed", "When", WorkDone.Load()[WorkDone.AdLines], "ad line", "ad lines");
                default:
                    return new CountListDto { Note = "There's no such list." };
            }
        }

        private static IEnumerable<Entry> Done(string name) =>
            WorkItems.Load(name).Select(i => new Entry { Path = i.Path, Detail = i.Detail, Utc = i.Utc, Count = i.Count });

        private static Entry FromDownload(DownloadEntry e) => new Entry
        {
            Path = e.SavedPath ?? e.VideoPath, Utc = e.Utc,
            Detail = Core.Languages.NameOf(e.Language) + " from " + Accounts.Label(e.Account) +
                     (string.IsNullOrWhiteSpace(e.ReleaseName) ? "" : ": " + e.ReleaseName) +
                     (e.Result == DownloadResults.Shifted && !string.IsNullOrWhiteSpace(e.Reason) ? "; " + Failures.Shorten(e.Reason, 200) : "")
        };

        /// <param name="number">The number in the box, when it can be more than the list has; null otherwise.</param>
        internal static CountListDto List(IEnumerable<Entry> entries, string find, string detailTitle, string whenTitle, long? number, string one, string many)
        {
            var all = entries.ToList();
            var text = (find ?? "").Trim();
            var hits = text.Length == 0 ? all
                : all.Where(e => Has(e.Path, text) || Has(e.Detail, text)).ToList();
            var listed = all.Sum(e => e.Count);
            var parts = new List<string>();
            if (text.Length > 0) parts.Add($"{N(hits.Count)} of {N(all.Count)} rows have \"{text}\".");
            else if (all.Count == 0 && !(number > 0)) parts.Add("Nothing yet.");
            else parts.Add($"{N(listed)} {(listed == 1 ? one : many)}" + (all.Count != listed ? $" in {N(all.Count)} {(all.Count == 1 ? "file" : "files")}" : "") + ".");
            if (number > listed)
                parts.Add($"{N(number.Value - listed)} more were only counted: earlier versions didn't note which files they were in.");
            if (hits.Count > Most) parts.Add($"The first {N(Most)} are shown; use the search for the others.");
            return new CountListDto
            {
                Note = string.Join(" ", parts),
                DetailTitle = detailTitle,
                WhenTitle = whenTitle,
                Items = hits.Take(Most).Select(e => new CountListRowDto
                {
                    File = Path.GetFileName(e.Path ?? ""),
                    Folder = Path.GetDirectoryName(e.Path ?? ""),
                    Detail = e.Detail,
                    When = e.Utc.HasValue ? FinderModule.When(e.Utc.Value) : ""
                }).ToList()
            };
        }

        private static bool Has(string text, string find) => text != null && text.IndexOf(find, StringComparison.OrdinalIgnoreCase) >= 0;

        private static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
    }
}
