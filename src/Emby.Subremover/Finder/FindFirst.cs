using System;
using System.Collections.Generic;
using System.Linq;
using Emby.Subremover.Core;
using Emby.Subremover.Finder.Core;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Logging;

namespace Emby.Subremover.Finder
{
    /// <summary>
    /// "OCR is the last resort": what Find subtitles looks for and has given up on, read once at the start of a run that
    /// removes and OCRs. Null when Find subtitles isn't doing real work here: then no OCR waits for it.
    /// </summary>
    internal static class FindFirst
    {
        /// <summary>Find subtitles counts as in use for this long after its last real run.</summary>
        internal static readonly TimeSpan InUseFor = TimeSpan.FromDays(7);

        /// <param name="stepOn">"Find subtitles for videos that have none" is ticked for SubTools' runs.</param>
        internal static FindFirstInfo Build(FinderModule module, ILibraryManager libraryManager, bool stepOn, ILogger log, DateTime? nowUtc = null)
        {
            if (module == null || module.Blocked() != null) return null;
            var options = module.Options;
            FinderStateFile state;
            try
            {
                state = module.StateStore.Load();
            }
            catch (Exception ex)
            {
                // Not "nothing found": every waiting video would get OCR at once. They wait until the list can be read.
                log?.Warn("SubRemover: Find subtitles' list can't be read ({0}); OCR keeps waiting for it", ex.Message);
                state = null;
            }
            var now = nowUtc ?? DateTime.UtcNow;
            var locations = Locations(libraryManager, options.Libraries);
            if (!InUse(options, state?.LastRun, stepOn, locations.Count, now)) return null;

            return new FindFirstInfo
            {
                Wanted = new HashSet<string>(options.WantedLanguageList(), StringComparer.OrdinalIgnoreCase),
                UntaggedCounts = options.UntaggedCounts,
                PictureCounts = options.PictureSubtitlesCount,
                InScope = path => !string.IsNullOrEmpty(path)
                                  && locations.Any(l => path.StartsWith(l, StringComparison.OrdinalIgnoreCase))
                                  && Finder.Core.PathFilter.Matches(path, options.OnlyPathContains),
                GaveUp = path => state != null && GaveUp(state, path, options.MaxFailedRuns, options.RetryNothingDays, now),
                Trying = path => state != null && Trying(state, path),
                FullPassStartedUtc = state?.LastFullPassStartedUtc
            };
        }

        /// <summary>
        /// Whether Find subtitles does real work here: set up (libraries, languages, an account), not in test mode, and
        /// either part of SubTools' runs, starting by itself each day, or run by hand in the past week.
        /// </summary>
        internal static bool InUse(FinderPluginOptions options, Finder.Core.RunSummary lastRun, bool stepOn, int libraryFolders, DateTime nowUtc)
        {
            if (options.TestMode || libraryFolders == 0 || !options.WantedLanguageList().Any()) return false;
            if (!options.UseEmbyAccount && !options.OwnAccountReady) return false;
            if (stepOn || options.AutoStart) return true;
            return lastRun != null && !lastRun.TestMode && lastRun.Problem == null && nowUtc - lastRun.FinishedUtc < InUseFor;
        }

        /// <summary>
        /// Find subtitles has had its turn with this video and leaves it alone for now: nothing was on offer, or its
        /// downloads failed the checks run after run. With "never stop" (0) two failed runs are enough for OCR to step in.
        /// </summary>
        internal static bool GaveUp(FinderStateFile state, string path, int maxFailedRuns, int retryNothingDays, DateTime nowUtc) =>
            Failures.ShouldSkip(state, path, Finder.Core.FileStamp.OrNull(path), maxFailedRuns > 0 ? maxFailedRuns : 2, retryNothingDays, nowUtc);

        /// <summary>
        /// A download for this video failed the checks and Find subtitles tries another one in its next run. Not a
        /// note that cost no download: that one never counts up to giving up.
        /// </summary>
        internal static bool Trying(FinderStateFile state, string path)
        {
            if (!state.Failures.TryGetValue(path, out var record) || record.Kind == FailureKinds.Nothing || record.Count < 1) return false;
            var now = Finder.Core.FileStamp.OrNull(path);
            return record.Stamp == null || now == null || record.Stamp.Matches(now);
        }

        // The folders of the ticked libraries, each ending in a separator.
        private static List<string> Locations(ILibraryManager libraryManager, string libraries)
        {
            var selected = new HashSet<string>((libraries ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()));
            if (selected.Count == 0) return new List<string>();
            return libraryManager.GetVirtualFolders().Where(f => selected.Contains(f.ItemId))
                .SelectMany(f => f.Locations ?? Array.Empty<string>())
                .Select(l => l.EndsWith("/") || l.EndsWith("\\") ? l : l + (l.Contains("/") ? "/" : "\\"))
                .ToList();
        }
    }
}
