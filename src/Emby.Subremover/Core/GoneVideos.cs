using System;
using System.Collections.Generic;
using System.Linq;

namespace Emby.Subremover.Core
{
    /// <summary>
    /// Records of videos that left the library: their "already done" mark, their note that OCR waits for Find
    /// subtitles, and their place on the Errors tab, and their mark that Find subtitles should look for a better subtitle. Dropped after a whole run, so the lists don't grow for ever.
    /// Pure, so it can be tested without Emby.
    /// </summary>
    public static class GoneVideos
    {
        private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

        /// <param name="current">Every video of the ticked libraries Emby lists now.</param>
        /// <param name="libraryFolders">The ticked libraries' folders, each ending in a separator.</param>
        /// <param name="fileExists">Whether a file is there; only asked about records Emby no longer lists.</param>
        /// <param name="folderExists">Whether a library folder can be reached: with the share away nothing is dropped.</param>
        /// <returns>The videos whose records were dropped.</returns>
        public static List<string> Forget(SubremoverState state, IReadOnlyCollection<string> current, IReadOnlyCollection<string> libraryFolders,
            Func<string, bool> fileExists, Func<string, bool> folderExists)
        {
            var gone = new List<string>();
            if (current.Count == 0) return gone;        // a run that found no videos at all can't tell what left
            var now = new HashSet<string>(current, Paths);
            var reachable = new Dictionary<string, bool>(Paths);
            var recorded = state.Processed.Keys.Concat(state.OcrWaiting.Keys).Concat(state.Failures.Keys).Concat(state.BetterWanted.Keys).Distinct(Paths).Where(k => !now.Contains(k)).ToList();
            foreach (var path in recorded)
            {
                // A library that isn't ticked now keeps its records, for when it is ticked again.
                var folder = libraryFolders.FirstOrDefault(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase));
                if (folder == null) continue;
                if (!reachable.TryGetValue(folder, out var up)) reachable[folder] = up = Safe(folderExists, folder, false);
                // Still there (left out by the path filter, or Emby hasn't listed it yet), or nothing can be told.
                if (!up || Safe(fileExists, path, true)) continue;
                state.Processed.Remove(path);
                state.OcrWaiting.Remove(path);
                state.Failures.Remove(path);
                state.BetterWanted.Remove(path);
                gone.Add(path);
            }
            return gone;
        }

        private static bool Safe(Func<string, bool> ask, string path, bool whenUnknown)
        {
            try { return ask(path); }
            catch (Exception) { return whenUnknown; }
        }
    }
}
