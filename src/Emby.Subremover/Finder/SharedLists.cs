using System;
using System.Collections.Generic;
using System.Linq;

namespace Emby.Subremover.Finder
{
    /// <summary>
    /// One list for every step of a run: Find subtitles looks in SubTools' own libraries (Run tab), narrowed by its
    /// path filter, and keeps its logs as long as SubTools keeps its own. Until 1.3.0-beta.3 it had a list of its own.
    /// Its Test mode is a setting on the Run tab too, next to the run's own and independent of it.
    /// </summary>
    internal static class SharedLists
    {
        /// <summary>
        /// The first start with one list: a server that only ever used SubFinder has its libraries (and path filter)
        /// in SubFinder's settings and none in SubTools', so they are carried over. Where both had a list, SubTools'
        /// stays. Changes <paramref name="tools"/>; the caller saves it.
        /// </summary>
        /// <returns>Null when this was done before; else what to tell the log (empty: nothing worth telling).</returns>
        internal static string MergeOnce(PluginOptions tools, FinderPluginOptions finder)
        {
            if (tools.FinderListsMerged) return null;
            tools.FinderListsMerged = true;
            // Find subtitles' own Test mode is a setting on the Run tab now, as it was left.
            tools.FindTestMode = finder.TestMode;

            var theirs = Split(finder.Libraries);
            var ours = Split(tools.Libraries);
            if (theirs.Count == 0) return string.Empty;
            if (ours.Count == 0)
            {
                tools.Libraries = string.Join(",", theirs);
                if (string.IsNullOrWhiteSpace(tools.OnlyPathContains)) tools.OnlyPathContains = finder.OnlyPathContains ?? string.Empty;
                return "the libraries Find subtitles looked in are now the ones ticked on the Run tab (\"Libraries to process\"); every step of a run uses that one list";
            }
            var samePaths = string.Equals((finder.OnlyPathContains ?? string.Empty).Trim(), (tools.OnlyPathContains ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);
            if (ours.SetEquals(theirs) && samePaths) return string.Empty;
            return "Find subtitles had its own libraries or path filter, different from the Run tab's. From now on it looks in the libraries ticked on the " +
                   "Run tab (\"Libraries to process\"), narrowed by \"Only process paths containing\" there, like every other step. Check that list.";
        }

        /// <summary>Puts SubTools' values where Find subtitles reads its own.</summary>
        internal static FinderPluginOptions Apply(FinderPluginOptions finder, PluginOptions tools)
        {
            if (tools == null) return finder;
            finder.Libraries = tools.Libraries ?? string.Empty;
            finder.OnlyPathContains = tools.OnlyPathContains ?? string.Empty;
            finder.KeepLogDays = tools.KeepLogDays;
            finder.TestMode = tools.FindTestMode;
            return finder;
        }

        private static HashSet<string> Split(string ids) =>
            new HashSet<string>((ids ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0),
                StringComparer.OrdinalIgnoreCase);
    }
}
