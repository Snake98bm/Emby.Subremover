using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Emby.Subremover.Core
{
    public enum BackupMode
    {
        NextToOriginal,
        BackupFolder,
        None
    }

    public static class BackupPaths
    {
        // Emby ignores unknown extensions, so the backup won't show up as a second copy of the movie.
        public const string SideBySideSuffix = ".subremover.bak";

        public static string For(string originalPath, BackupMode mode, string backupFolder)
        {
            switch (mode)
            {
                case BackupMode.NextToOriginal:
                    return originalPath + SideBySideSuffix;
                case BackupMode.BackupFolder:
                    return Path.Combine(backupFolder, PluginFolder, RelativeFromRoot(originalPath));
                default:
                    return null;
            }
        }

        /// <summary>
        /// SubTools' own folder inside the backup folder, so that another plugin (AudioRemover) can share the backup folder
        /// without its backups landing on SubTools' ones.
        /// </summary>
        public const string PluginFolder = "SubTools";

        /// <summary>Where versions before 1.6 put a backup in the backup folder (straight under it); still read.</summary>
        public static string Legacy(string originalPath, BackupMode mode, string backupFolder) =>
            mode == BackupMode.BackupFolder ? Path.Combine(backupFolder, RelativeFromRoot(originalPath)) : null;

        /// <summary>
        /// A problem when the backup folder is a library folder, lies inside one, or holds one: backups would then be
        /// found as videos and rewritten, or a library's videos would sit among the backups.
        /// </summary>
        public static string OverlapProblem(string backupFolder, IEnumerable<string> libraryFolders)
        {
            if (string.IsNullOrWhiteSpace(backupFolder)) return null;
            var backup = Normal(backupFolder);
            foreach (var library in libraryFolders ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(library)) continue;
                var lib = Normal(library);
                if (backup.StartsWith(lib, StringComparison.OrdinalIgnoreCase) || lib.StartsWith(backup, StringComparison.OrdinalIgnoreCase))
                    return "the backup folder '" + backupFolder + "' overlaps the library folder '" + library +
                           "'; choose a backup folder outside every library";
            }
            return null;
        }

        /// <summary>Whether <paramref name="path"/> lies inside <paramref name="folder"/>.</summary>
        public static bool IsInside(string path, string folder) =>
            !string.IsNullOrWhiteSpace(folder) && !string.IsNullOrEmpty(path) &&
            Normal(path).StartsWith(Normal(folder), StringComparison.OrdinalIgnoreCase);

        /// <summary>Forward slashes, ending in one, so "D:\Movies" and "D:/Movies/" compare alike and "Movies2" isn't in "Movies".</summary>
        private static string Normal(string path)
        {
            var p = path.Trim().Replace('\\', '/');
            return p.EndsWith("/") ? p : p + "/";
        }

        // "D:\Movies\A\a.mkv" -> "D\Movies\A\a.mkv", "/mnt/media/a.mkv" -> "mnt/media/a.mkv", "\\nas\share\a.mkv" -> "nas\share\a.mkv"
        internal static string RelativeFromRoot(string path)
        {
            var trimmed = path.TrimStart('\\', '/');
            if (trimmed.Length >= 2 && trimmed[1] == ':')
            {
                trimmed = trimmed[0] + trimmed.Substring(2);
            }
            return trimmed.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        }
    }
}
