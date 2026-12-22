using System;
using System.Collections.Generic;
using System.Linq;

namespace Emby.Subremover.Core
{
    /// <summary>
    /// Which backup holds a video's true original. A video has one such backup at most; it is kept through later
    /// rewrites and through a change of the backup setting. A backup that belongs to an earlier file of the same name
    /// (the video was replaced by a new copy) is marked <see cref="BackupEntry.Superseded"/> and never taken for the
    /// new file's original.
    /// </summary>
    public static class BackupLedger
    {
        /// <summary>
        /// For backups made before the rewritten file's size and date were recorded: the rewritten file was written
        /// just before its backup was noted, so its date is within this of the backup's.
        /// </summary>
        public static readonly TimeSpan OldBackupWindow = TimeSpan.FromMinutes(15);

        private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>This file's backups that count: not ones of an earlier file of the same name.</summary>
        public static List<BackupEntry> For(SubremoverState state, string path) =>
            state.Backups.Where(b => !b.Superseded && SamePath(b.OriginalPath, path)).OrderBy(b => b.CreatedUtc).ToList();

        /// <summary>Whether the file as it is now is the one SubRemover wrote when (or after) it made this backup.</summary>
        public static bool IsOurOutput(BackupEntry backup, FileStamp current)
        {
            if (backup == null || current == null) return false;
            if (backup.Result != null) return backup.Result.Matches(current);
            var written = new DateTime(current.LastWriteTicksUtc, DateTimeKind.Utc);
            return (written - backup.CreatedUtc).Duration() <= OldBackupWindow;
        }

        /// <summary>
        /// The backup to keep when the video is rewritten again: its oldest backup that is still there, when the file is
        /// the one SubRemover wrote. Null when it has none or the file was replaced since: a new backup is made then.
        /// </summary>
        /// <param name="replaced">true when the file has backups but isn't the file SubRemover wrote: they are an earlier file's.</param>
        /// <param name="sameFilm">
        /// Asked when the size and date say "another file": whether the backup and the present file are still the same film
        /// (length, picture codec and frame size alike), as after another program (AudioRemover, a tag editor, a copy that
        /// resets dates) changed it in place. Then the first backup stays the original. Null keeps the size-and-date rule.
        /// </param>
        public static BackupEntry OriginalOf(SubremoverState state, string path, FileStamp current, Func<string, bool> exists, out bool replaced,
            Func<string, bool> sameFilm = null)
        {
            var mine = For(state, path);
            replaced = false;
            if (mine.Count == 0) return null;
            if (!mine.Any(b => IsOurOutput(b, current)))
            {
                var first = mine.FirstOrDefault(b => exists(b.BackupPath));
                if (first != null && sameFilm != null && sameFilm(first.BackupPath)) return first;
                replaced = true;
                return null;
            }
            return mine.FirstOrDefault(b => exists(b.BackupPath));
        }

        /// <summary>
        /// Whether two probes are of the same film: lengths within a few seconds, and the first picture track's codec and
        /// frame size alike. False when either can't be told.
        /// </summary>
        public static bool SameFilm(ProbeResult a, ProbeResult b)
        {
            if (a == null || b == null) return false;
            if (!a.DurationSeconds.HasValue || !b.DurationSeconds.HasValue) return false;
            if (Math.Abs(a.DurationSeconds.Value - b.DurationSeconds.Value) > RemuxVerifier.DurationToleranceSeconds) return false;
            var va = a.streams.FirstOrDefault(s => s.codec_type == "video");
            var vb = b.streams.FirstOrDefault(s => s.codec_type == "video");
            if (va == null || vb == null) return false;
            return string.Equals(va.codec_name, vb.codec_name, StringComparison.OrdinalIgnoreCase) && va.width == vb.width && va.height == vb.height && va.width > 0;
        }

        public const string SupersededNote = "Backup of an earlier file with this name; the file was replaced by a new copy since. Restoring it overwrites the new copy.";

        /// <summary>Notes what a rewrite did to the backups. Call under the state's lock.</summary>
        /// <param name="kept">The backup <see cref="OriginalOf"/> chose, or null.</param>
        /// <param name="replaced">As <see cref="OriginalOf"/> said.</param>
        /// <param name="now">The rewritten file's size and date.</param>
        public static void Record(SubremoverState state, string path, ReplaceResult result, BackupEntry kept, bool replaced, FileStamp now, List<string> notes)
        {
            if (result.OlderBackupTo != null) NoteSetAside(state, path, result);
            if (!result.Success) return;

            if (replaced)
                foreach (var old in For(state, path)) Supersede(old);

            if (result.NewBackup != null)
            {
                result.NewBackup.Changes = notes;
                result.NewBackup.Result = now;
                state.Backups.Add(result.NewBackup);
            }
            else if (kept != null)
            {
                // The backup from an earlier run is still the original: it now undoes this run's changes too.
                kept.Result = now;
                kept.LastUsedUtc = DateTime.UtcNow;
                if (kept.Changes != null) kept.Changes = kept.Changes.Concat(notes ?? new List<string>()).Distinct().ToList();
            }
        }

        /// <summary>A backup file was renamed out of the way: its line follows it, or it gets one, so it stays on the restore list.</summary>
        public static void NoteSetAside(SubremoverState state, string path, ReplaceResult result)
        {
            var entry = state.Backups.FirstOrDefault(b => SamePath(b.BackupPath, result.OlderBackupFrom));
            if (entry == null)
            {
                entry = new BackupEntry { OriginalPath = path, CreatedUtc = DateTime.UtcNow, Changes = new List<string>() };
                state.Backups.Add(entry);
            }
            entry.BackupPath = result.OlderBackupTo;
            Supersede(entry);
        }

        private static void Supersede(BackupEntry entry)
        {
            entry.Superseded = true;
            entry.Changes = new[] { SupersededNote }.Concat(entry.Changes ?? new List<string>()).Distinct().ToList();
        }
    }
}
