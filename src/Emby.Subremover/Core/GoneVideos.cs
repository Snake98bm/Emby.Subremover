using System;
using System.Collections.Generic;
using System.IO;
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
            if (current.Count == 0) return new List<string>();        // a run that found no videos at all can't tell what left
            var now = new HashSet<string>(current, Paths);
            var recorded = state.Processed.Keys.Concat(state.OcrWaiting.Keys).Concat(state.Failures.Keys).Concat(state.BetterWanted.Keys).Concat(state.WaitingForChange.Keys).Distinct(Paths);
            var gone = Find(recorded, now.Contains, libraryFolders, fileExists, folderExists);
            foreach (var path in gone)
            {
                state.Processed.Remove(path);
                state.OcrWaiting.Remove(path);
                state.Failures.Remove(path);
                state.BetterWanted.Remove(path);
                state.WaitingForChange.Remove(path);
            }
            return gone;
        }

        /// <summary>
        /// Of these videos, the ones that left: Emby no longer lists them and their file is gone, while their library's
        /// folder can be reached. A share that drops out also makes files look gone, so both are looked at a second time
        /// at the end: one that went away meanwhile drops nothing.
        /// </summary>
        /// <param name="listed">Whether Emby lists the video now.</param>
        public static List<string> Find(IEnumerable<string> videos, Func<string, bool> listed, IReadOnlyCollection<string> libraryFolders,
            Func<string, bool> fileExists, Func<string, bool> folderExists)
        {
            var reachable = new Dictionary<string, bool>(Paths);
            var candidates = new List<(string Path, string Folder)>();
            foreach (var path in videos.Where(v => !Safe(listed, v, true)))
            {
                // A library that isn't ticked now keeps its records, for when it is ticked again.
                var folder = libraryFolders.FirstOrDefault(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase));
                if (folder == null) continue;
                if (!reachable.TryGetValue(folder, out var up)) reachable[folder] = up = Safe(folderExists, folder, false);
                // Still there (left out by the path filter, or Emby hasn't listed it yet), or nothing can be told.
                if (!up || Safe(fileExists, path, true)) continue;
                candidates.Add((path, folder));
            }
            var stillUp = candidates.Select(c => c.Folder).Distinct(Paths).Where(f => Safe(folderExists, f, false)).ToList();
            return candidates.Where(c => stillUp.Contains(c.Folder, Paths) && !Safe(fileExists, c.Path, true)).Select(c => c.Path).ToList();
        }

        /// <summary>Whether a library folder can be reached. One that is there but empty counts as away:
        /// that is what a share that isn't mounted looks like on Linux. A \\server\share path is either reached or not.</summary>
        public static bool FolderIsUp(string folder) =>
            Directory.Exists(folder) && (folder.StartsWith(@"\\", StringComparison.Ordinal) || Directory.EnumerateFileSystemEntries(folder).Any());

        /// <summary>A video a run was working on was moved or deleted meanwhile (not: its share went away).</summary>
        public static bool LeftMeanwhile(string path, IReadOnlyCollection<string> libraryFolders, Func<string, bool> fileExists = null, Func<string, bool> folderExists = null) =>
            Find(new[] { path }, _ => false, libraryFolders, fileExists ?? File.Exists, folderExists ?? FolderIsUp).Count > 0;

        private static bool Safe(Func<string, bool> ask, string path, bool whenUnknown)
        {
            try { return ask(path); }
            catch (Exception) { return whenUnknown; }
        }
    }
}
