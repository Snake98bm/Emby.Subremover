using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Model.Serialization;

namespace Emby.Subremover.Core
{
    public class FileStamp
    {
        public long Size { get; set; }
        public long LastWriteTicksUtc { get; set; }

        public static FileStamp Of(string path)
        {
            var info = new FileInfo(path);
            return new FileStamp { Size = info.Length, LastWriteTicksUtc = info.LastWriteTimeUtc.Ticks };
        }

        /// <summary>The file's size and date, or null when it can't be read.</summary>
        public static FileStamp OrNull(string path)
        {
            try
            {
                return File.Exists(path) ? Of(path) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public bool Matches(FileStamp other) =>
            other != null && other.Size == Size && other.LastWriteTicksUtc == LastWriteTicksUtc;
    }

    public class BackupEntry
    {
        public string OriginalPath { get; set; }
        public string BackupPath { get; set; }
        public DateTime CreatedUtc { get; set; }

        /// <summary>
        /// When a later rewrite last relied on this backup (it was kept as the original). The age rule counts from the
        /// later of this and <see cref="CreatedUtc"/>, so the newest change stays undoable for the full period.
        /// </summary>
        public DateTime? LastUsedUtc { get; set; }

        public DateTime AgeFromUtc() => LastUsedUtc.HasValue && LastUsedUtc.Value > CreatedUtc ? LastUsedUtc.Value : CreatedUtc;

        /// <summary>
        /// What SubRemover changed (one or two lines, see BackupNotes), shown in the restore list. Null for backups made
        /// before 0.7.7.
        /// </summary>
        public List<string> Changes { get; set; }

        /// <summary>
        /// Size and date of the file SubRemover put in the original's place (the latest rewrite). Tells a later run that
        /// the file is still that one, and not a new copy someone put there. Null for backups made before 1.0.8.
        /// </summary>
        public FileStamp Result { get; set; }

        /// <summary>
        /// Size and date of the files its rewrites started from, newest last. AudioRemover looks here to tell a video changed
        /// by SubTools from a new copy. Null for backups made before 1.6.
        /// </summary>
        public List<FileStamp> StartedFrom { get; set; }

        /// <summary>
        /// The backup of an earlier file with this name: the file was replaced by a new copy since. Kept and listed, but
        /// never taken for the new file's original, and only restored when it is ticked on its own.
        /// </summary>
        public bool Superseded { get; set; }
    }

    /// <summary>A file whose original is waiting under another name to be put back (see <see cref="Leftovers.PutBackMissing"/>).</summary>
    public class MissingOriginal
    {
        public string Path { get; set; }
        public string From { get; set; }
    }

    public class RunSummary
    {
        public DateTime FinishedUtc { get; set; }
        public bool DryRun { get; set; }
        public int Changed { get; set; }
        public int WouldChange { get; set; }
        public int NothingToDo { get; set; }
        public int AlreadyDone { get; set; }
        public int Failed { get; set; }

        /// <summary>Videos left alone because they failed too many runs in a row (Errors tab).</summary>
        public int Skipped { get; set; }

        /// <summary>Videos left unchanged because the disk didn't have room to rewrite them.</summary>
        public int NoSpace { get; set; }

        /// <summary>Videos that need a change to the video file, left for a later run by "Max videos to change per run".</summary>
        public int OverLimit { get; set; }
        public string LogFile { get; set; }

        /// <summary>Set when the run stopped before checking any videos, e.g. no libraries selected.</summary>
        public string Problem { get; set; }

        /// <summary>The run did start, but a media share went away: <see cref="Problem"/> says which.</summary>
        public bool StoppedEarly { get; set; }

        /// <summary>What the run's first step, Find subtitles, did; null when it didn't run.</summary>
        public string Find { get; set; }
    }

    public class SubremoverState
    {
        public RunSummary LastRun { get; set; }

        public Dictionary<string, FileStamp> Processed { get; set; } = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        public List<BackupEntry> Backups { get; set; } = new List<BackupEntry>();
        public string SettingsSignature { get; set; }

        /// <summary>Videos put back by the restore task. They are left alone until "Re-check every video" is used.</summary>
        public List<string> Restored { get; set; } = new List<string>();

        /// <summary>Up to when MediaHealth's list of renames (<see cref="RenameList"/>) was followed, in UTC ticks. 0: never yet.</summary>
        public long RenamesSeen { get; set; }

        /// <summary>The video being changed right now, so leftovers can be cleaned up if Emby stops mid-way.</summary>
        public string InProgress { get; set; }

        /// <summary>The new backup being made for <see cref="InProgress"/> while its new file is swapped in.</summary>
        public string InProgressBackup { get; set; }

        /// <summary>Files a failed swap left without their original (the share went away in between), and where it is.</summary>
        public List<MissingOriginal> MissingOriginals { get; set; } = new List<MissingOriginal>();

        /// <summary>Subtitle files checked for ads, as they were then, so later runs only read new or changed ones.</summary>
        public Dictionary<string, FileStamp> AdChecked { get; set; } = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The ad list and switches <see cref="AdChecked"/> was made with; a change checks every file again.</summary>
        public string AdRulesSignature { get; set; }

        /// <summary>Subtitle files whose timing was checked, as they were then, so later runs only measure new or changed ones.</summary>
        public Dictionary<string, FileStamp> TimingChecked { get; set; } = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The timing settings <see cref="TimingChecked"/> was made with; a change checks every file again.</summary>
        public string TimingSignature { get; set; }

        /// <summary>Videos that failed in recent runs, for "Stop trying a video after" and the Errors tab.</summary>
        public Dictionary<string, FailedVideo> Failures { get; set; } = new Dictionary<string, FailedVideo>(StringComparer.OrdinalIgnoreCase);

        private HashSet<string> _madeFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Subtitle files SubRemover wrote (extracted or OCR), so they're never taken for files Emby downloaded. Saved as a
        /// list: Emby's JSON reader doesn't decode the text in a saved set, so each save doubled every backslash (0.7.0 to
        /// 0.7.9-alpha.4). Paths spoiled that way are mended as they're read.
        /// </summary>
        public List<string> MadeFiles
        {
            get => _madeFiles.ToList();
            set => _madeFiles = new HashSet<string>((value ?? new List<string>()).Select(SavedPaths.Mend), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>The same files, for look-ups and changes. A method, so no JSON reader or writer ever sees it.</summary>
        public HashSet<string> MadeFileSet() => _madeFiles;

        /// <summary>Which OCR made each OCR file a run wrote. Files from before 0.7.7 have none, so they count as older.</summary>
        public Dictionary<string, OcrRecord> OcrFiles { get; set; } = new Dictionary<string, OcrRecord>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// "OCR is the last resort": videos whose picture subtitles wait for Find subtitles, with the languages that
        /// wait. Such a video counts as done; each run looks at these again (only their folder, not the video) and plans
        /// the video again once Find subtitles has found nothing.
        /// </summary>
        public Dictionary<string, OcrWaitingVideo> OcrWaiting { get; set; } = new Dictionary<string, OcrWaitingVideo>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Videos whose subtitles in some language are all off in a way a move can't fix (the timing check), for Find
        /// subtitles to look for a better one. See <see cref="BetterSubtitles"/>.
        /// </summary>
        public Dictionary<string, BetterWantedVideo> BetterWanted { get; set; } = new Dictionary<string, BetterWantedVideo>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Videos whose file needs a change, as they were then, that "Max videos to change per run" left for a later run.
        /// Once a run has reached its limit it passes these over without reading them again.
        /// </summary>
        public Dictionary<string, FileStamp> WaitingForChange { get; set; } = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);

        public bool OcrFileIsCurrent(string path, OcrModels chosen) =>
            OcrFiles.TryGetValue(path, out var record) && OcrVersion.IsCurrent(record, chosen);

        public bool IsRestored(string path) => Restored.Contains(path, StringComparer.OrdinalIgnoreCase);

        public void MarkRestored(string path)
        {
            if (!IsRestored(path)) Restored.Add(path);
        }

        /// <summary>A settings change means every video needs checking again, except ones the user restored on purpose.</summary>
        /// <returns>true when videos had been checked before and now will be again.</returns>
        public bool ApplySettingsSignature(string signature)
        {
            if (SettingsSignature == signature) return false;
            var hadProcessed = Processed.Count > 0;
            Processed.Clear();
            // Every video is planned again, which finds the waiting ones anew.
            OcrWaiting.Clear();
            WaitingForChange.Clear();
            SettingsSignature = signature;
            return hadProcessed;
        }

        public void ForgetEverything()
        {
            Processed.Clear();
            Restored.Clear();
            Failures.Clear();
            OcrWaiting.Clear();
            WaitingForChange.Clear();
        }

        /// <summary>
        /// For a test-mode run: the lists a real run with these settings would use, so the test shows what that run
        /// would do. This state isn't changed.
        /// </summary>
        public SubremoverState PreviewFor(string signature, bool recheckEverything)
        {
            var copy = new SubremoverState
            {
                SettingsSignature = SettingsSignature,
                RenamesSeen = RenamesSeen,
                Processed = new Dictionary<string, FileStamp>(Processed, StringComparer.OrdinalIgnoreCase),
                Restored = new List<string>(Restored),
                // Copies: a test run may point them at moved videos, and that mustn't reach the real list.
                Backups = Backups.Select(b => new BackupEntry { OriginalPath = b.OriginalPath, BackupPath = b.BackupPath, CreatedUtc = b.CreatedUtc, LastUsedUtc = b.LastUsedUtc, Changes = b.Changes, Result = b.Result, StartedFrom = b.StartedFrom, Superseded = b.Superseded }).ToList(),
                MadeFiles = MadeFiles,
                OcrFiles = new Dictionary<string, OcrRecord>(OcrFiles, StringComparer.OrdinalIgnoreCase),
                OcrWaiting = new Dictionary<string, OcrWaitingVideo>(OcrWaiting, StringComparer.OrdinalIgnoreCase),
                WaitingForChange = new Dictionary<string, FileStamp>(WaitingForChange, StringComparer.OrdinalIgnoreCase),
                // Test mode skips what a real run would skip; it never adds to the list.
                Failures = new Dictionary<string, FailedVideo>(Failures, StringComparer.OrdinalIgnoreCase)
            };
            if (recheckEverything) copy.ForgetEverything();
            copy.ApplySettingsSignature(signature);
            return copy;
        }
    }

    // Kept out of the plugin options so the settings page never has to load thousands of processed paths.
    public class StateStore
    {
        private readonly string _path;
        private readonly IJsonSerializer _json;

        // Static: the remove and restore tasks and the settings page each have their own StateStore for the same file.
        private static readonly object Lock = new object();

        public const string PreviousSuffix = ".previous";

        /// <summary>Set when a load fell back to the second copy; the next run logs it as a warning and clears it.</summary>
        public static string LastFallback { get; set; }

        public StateStore(string folder, IJsonSerializer json)
        {
            _path = Path.Combine(folder, "Emby.Subremover.state.json");
            _json = json;
        }

        public SubremoverState Load()
        {
            lock (Lock)
            {
                var previous = _path + PreviousSuffix;
                if (!File.Exists(_path) && !File.Exists(previous)) return new SubremoverState();
                SubremoverState state = null;
                try
                {
                    if (File.Exists(_path) && new FileInfo(_path).Length > 0)
                    {
                        SavedPaths.ShrinkIfSpoiled(_path, f =>
                        {
                            var test = _json.DeserializeFromFile<SubremoverState>(f);
                            return test?.Processed != null && test.Backups != null;
                        });
                        state = _json.DeserializeFromFile<SubremoverState>(_path);
                    }
                }
                catch (Exception ex)
                {
                    if (!File.Exists(previous)) throw;
                    LastFallback = $"the record file {_path} couldn't be read ({ex.Message}); using the copy from the save before";
                }
                if (state == null && File.Exists(previous))
                {
                    // Main file missing, empty or unreadable (a power cut while it was written): the save before it.
                    LastFallback = LastFallback ?? $"the record file {_path} was missing or empty; using the copy from the save before";
                    state = _json.DeserializeFromFile<SubremoverState>(previous);
                }
                state = state ?? new SubremoverState();
                state.Processed = new Dictionary<string, FileStamp>(state.Processed ?? new Dictionary<string, FileStamp>(), StringComparer.OrdinalIgnoreCase);
                state.Backups = state.Backups ?? new List<BackupEntry>();
                state.Restored = state.Restored ?? new List<string>();
                state.MissingOriginals = (state.MissingOriginals ?? new List<MissingOriginal>())
                    .Where(m => !string.IsNullOrEmpty(m?.Path) && !string.IsNullOrEmpty(m.From)).ToList();
                state.OcrFiles = new Dictionary<string, OcrRecord>(state.OcrFiles ?? new Dictionary<string, OcrRecord>(), StringComparer.OrdinalIgnoreCase);
                state.OcrWaiting = new Dictionary<string, OcrWaitingVideo>(state.OcrWaiting ?? new Dictionary<string, OcrWaitingVideo>(), StringComparer.OrdinalIgnoreCase);
                foreach (var w in state.OcrWaiting.Values) w.Languages = w.Languages ?? new List<string>();
                state.BetterWanted = new Dictionary<string, BetterWantedVideo>(state.BetterWanted ?? new Dictionary<string, BetterWantedVideo>(), StringComparer.OrdinalIgnoreCase);
                foreach (var key in state.BetterWanted.Where(b => b.Value == null).Select(b => b.Key).ToList()) state.BetterWanted.Remove(key);
                foreach (var b in state.BetterWanted.Values)
                {
                    b.Languages = b.Languages ?? new List<string>();
                    b.OffFiles = b.OffFiles ?? new List<string>();
                    b.Why = b.Why ?? new List<string>();
                }
                state.WaitingForChange = new Dictionary<string, FileStamp>(state.WaitingForChange ?? new Dictionary<string, FileStamp>(), StringComparer.OrdinalIgnoreCase);
                foreach (var key in state.WaitingForChange.Where(w => w.Value == null).Select(w => w.Key).ToList()) state.WaitingForChange.Remove(key);
                state.AdChecked = new Dictionary<string, FileStamp>(state.AdChecked ?? new Dictionary<string, FileStamp>(), StringComparer.OrdinalIgnoreCase);
                state.TimingChecked = new Dictionary<string, FileStamp>(state.TimingChecked ?? new Dictionary<string, FileStamp>(), StringComparer.OrdinalIgnoreCase);
                state.Failures = new Dictionary<string, FailedVideo>(state.Failures ?? new Dictionary<string, FailedVideo>(), StringComparer.OrdinalIgnoreCase);
                foreach (var f in state.Failures.Values) f.Attempts = f.Attempts ?? new List<FailedAttempt>();
                return state;
            }
        }

        public void Save(SubremoverState state)
        {
            lock (Lock)
            {
                var temp = _path + ".tmp";
                _json.SerializeToFile(state, temp);
                // Through to the disk before the swap, so a power cut can't leave an empty record behind the new name.
                try { using (var f = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite)) f.Flush(true); } catch (Exception) { }
                // One step, so a crash never leaves the record (and the list of backups) half-written or missing; the
                // record before it is kept as a second copy to fall back on.
                if (File.Exists(_path) && new FileInfo(_path).Length > 0) File.Replace(temp, _path, _path + PreviousSuffix);
                else
                {
                    if (File.Exists(_path)) File.Delete(_path);
                    File.Move(temp, _path);
                }
            }
        }
    }
}
