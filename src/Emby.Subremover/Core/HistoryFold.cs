using System;
using System.Collections.Generic;

namespace Emby.Subremover.Core
{
    /// <summary>Folds bulk lines of a history log (SubTools' Errors tab, Find subtitles' Not found tab).</summary>
    public static class HistoryFold
    {
        /// <summary>The fewest lines of one kind, written in the same second with the same words, that become one line.</summary>
        public const int FoldFrom = 6;

        /// <summary>
        /// The history lines for one action on many videos at once (a clear, a retry): one line per video for a few, one line
        /// for <see cref="FoldFrom"/> or more ("FORGOTTEN 2992 videos (all at once): ..."), so a big clear can't make the log
        /// trim away everything older.
        /// </summary>
        /// <param name="kind">The line's kind with its padding, like "FORGOTTEN " or "RETRY    ".</param>
        public static IEnumerable<string> LinesFor(string kind, IReadOnlyCollection<string> paths, string said)
        {
            if (paths.Count >= FoldFrom) return new[] { $"{kind}{paths.Count} videos (all at once): {said}" };
            var lines = new List<string>(paths.Count);
            foreach (var p in paths) lines.Add($"{kind}{p}: {said}");
            return lines;
        }

        private static readonly System.Text.RegularExpressions.Regex LineParts =
            new System.Text.RegularExpressions.Regex(@"^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})\s+([A-Z]+)\s+(.*)$");

        /// <summary>
        /// Many videos done at once (a clear of the whole list, the clear after an update) as one line: "3519 videos: the next
        /// run tries it again", so they don't push everything else out of view.
        /// </summary>
        public static IEnumerable<string> Fold(IEnumerable<string> newestFirst)
        {
            var group = new List<string>();
            string key = null, head = null, said = null;
            foreach (var line in newestFirst)
            {
                var m = LineParts.Match(line);
                string k = null, h = null, w = null;
                if (m.Success)
                {
                    var rest = m.Groups[3].Value;
                    var cut = rest.IndexOf(": ", StringComparison.Ordinal);
                    // Only lines about one video (a path before ": ") fold.
                    if (cut > 0 && rest.Substring(0, cut).IndexOfAny(new[] { '\\', '/' }) >= 0)
                    {
                        w = rest.Substring(cut + 2);
                        h = m.Groups[1].Value + "  " + m.Groups[2].Value.PadRight(8);
                        k = h + "|" + w;
                    }
                }
                if (k != null && k == key) { group.Add(line); continue; }
                foreach (var l in Flush()) yield return l;
                if (k == null) { yield return line; key = null; continue; }
                key = k; head = h; said = w;
                group.Add(line);
            }
            foreach (var l in Flush()) yield return l;

            IEnumerable<string> Flush()
            {
                if (group.Count == 0) return Array.Empty<string>();
                var done = group.Count >= FoldFrom ? new[] { $"{head} {group.Count} videos (all at once): {said}" } : group.ToArray();
                group = new List<string>();
                return done;
            }
        }
    }
}
