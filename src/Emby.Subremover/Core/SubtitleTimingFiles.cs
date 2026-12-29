using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Logging;

namespace Emby.Subremover.Core
{
    public enum TimingAction
    {
        /// <summary>In sync, or nothing to do.</summary>
        Keep,
        /// <summary>Move every cue by the measured offset.</summary>
        Shift,
        /// <summary>Out of sync while another regular file in the same language is in sync.</summary>
        Delete,
        /// <summary>Off, but moving can't fix it, or the match isn't clear: logged only.</summary>
        LeaveAlone
    }

    /// <summary>
    /// "Delete subtitle files that are way off": English subtitle files of videos with English audio that moving can't fix,
    /// deleted even when they're the only one. Each value's [Description] is its label on the settings page.
    /// </summary>
    public enum WayOffSubtitles
    {
        [Description("Off: never delete the only file of a language")]
        Off,
        [Description("Careful: drifts or jumps more than 5 s anywhere in the file")]
        MoreThan5Seconds,
        [Description("Recommended: drifts or jumps more than 2 s anywhere in the file")]
        MoreThan2Seconds,
        [Description("Most: as Recommended, plus files that don't match the speech at all")]
        MoreThan2SecondsOrNoMatch
    }

    /// <summary>One subtitle file of a video, measured against its speech.</summary>
    public sealed class MeasuredSubtitle
    {
        public string Path { get; set; }
        public string Name => System.IO.Path.GetFileName(Path);

        /// <summary>SubRemover extracted it from the video's own text track: an exact copy, in sync without measuring.</summary>
        public bool IsCopy { get; set; }

        /// <summary>"eng", or "" when the file name has no language.</summary>
        public string Language { get; set; } = string.Empty;

        /// <summary>
        /// What makes it a copy of another file: its language with region or writing ("por-br", "chi-hant"), or the part of
        /// its name that isn't a known language ("?xyz"). Null when nothing in the name says a language: never a copy.
        /// </summary>
        public string CopyKey { get; set; }

        /// <summary>The different words in its text, to tell whether two files hold the same lines; null: not looked at.</summary>
        internal HashSet<string> Words { get; set; }

        /// <summary>Why it isn't a regular subtitle ("SDH", "commentary", "forced"...), or null for a regular one.</summary>
        public string Special { get; set; }

        public int Cues { get; set; }
        public TimingResult Result { get; set; }
        public TimingAction Action { get; set; }

        /// <summary>For a deleted file: the in-sync file it's a duplicate of (null when it's deleted as another version's).</summary>
        public string KeptInstead { get; set; }

        /// <summary>The kept file was in sync (false: it was only the better copy).</summary>
        public bool KeptInSync { get; set; }

        /// <summary>Deleted by "Delete subtitle files that are way off", not for a better copy.</summary>
        public bool WayOff { get; set; }
    }

    /// <summary>
    /// "Fix subtitle file timing": measures the .srt files next to a video against the speech in its audio, and moves a
    /// file that is off by the same amount all the way through (never stretches it). When a video has several regular
    /// files in the same language (not SDH, forced, commentary or audio description) and one is in sync, the ones that
    /// are off are deleted instead: that's the copy the player should never pick. With "delete files made for another
    /// version", a file whose timing drifts or jumps (another cut, such as an extended or director's cut, or another frame
    /// rate) is deleted too, even when it's the only one. Each change is backed up first and shows on the restore list.
    /// </summary>
    public sealed class SubtitleTimingFiles
    {
        public const string ShiftNote = "Subtitle file: moved every cue {0} to match the speech";
        public const string DeleteNote = "Subtitle file: deleted, out of sync ({0}) while {1} is in sync";
        public const string BetterCopyNote = "Subtitle file: deleted, {0} (made for another version of the video) while {1} is a better copy";
        public const string WayOffNote = "Subtitle file: deleted, {0}; moving it can't fix that";

        /// <summary>"No clear match" files are only deleted as way off below this match score (6 is the bar for a match).</summary>
        public const double NoMatchBelow = 3.0;

        /// <summary>Raise when the measuring changes enough that files checked before should be measured again.</summary>
        public const int Version = 2;   // 2: start/middle/end all within 0.5 s counts as in sync, not drifting

        // File-name words for subtitles that aren't the plain dialogue: never deleted as a duplicate of a regular file.
        private static readonly Dictionary<string, string> SpecialWords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sdh"] = "SDH", ["hi"] = "SDH", ["cc"] = "SDH", ["hoh"] = "SDH", ["deaf"] = "SDH",
            ["forced"] = "forced", ["foreign"] = "forced", ["signs"] = "forced", ["songs"] = "forced",
            ["commentary"] = "commentary", ["comment"] = "commentary", ["commentaries"] = "commentary", ["comm"] = "commentary",
            ["director"] = "commentary", ["directors"] = "commentary",
            ["ad"] = "audio description", ["desc"] = "audio description", ["described"] = "audio description",
            ["description"] = "audio description", ["descriptive"] = "audio description", ["dvs"] = "audio description",
            ["vi"] = "audio description", ["visual"] = "audio description", ["visually"] = "audio description",
            ["impaired"] = "SDH", ["narrative"] = "audio description", ["lyrics"] = "lyrics", ["karaoke"] = "lyrics"
        };

        private readonly FfmpegRunner _runner;
        private readonly bool _countOnly;
        private readonly bool _deleteOffDuplicates;
        private readonly bool _deleteOtherVersions;
        private readonly WayOffSubtitles _wayOff;
        private readonly BackupMode _backupMode;
        private readonly string _backupFolder;
        private readonly ILogger _log;

        public SubtitleTimingFiles(FfmpegRunner runner, bool countOnly, bool deleteOffDuplicates, bool deleteOtherVersions,
            BackupMode backupMode, string backupFolder, ILogger log, WayOffSubtitles wayOff = WayOffSubtitles.Off)
        {
            _wayOff = wayOff;
            _runner = runner;
            _countOnly = countOnly;
            _deleteOffDuplicates = deleteOffDuplicates;
            _deleteOtherVersions = deleteOtherVersions;
            _backupMode = backupMode;
            _backupFolder = backupFolder;
            _log = log;
        }

        public int VideosChecked;
        public int FilesChecked;
        public int Shifted;
        public int Deleted;
        public int WayOffDeleted;
        public int LeftAlone;
        public int Failed;

        /// <summary>"Skip copies of the built-in subtitles": files SubRemover extracted from the video's own text track are an
        /// exact copy of it, so they're in sync by definition and never measured (no audio is read for them).</summary>
        public bool SkipExtracted { get; set; }

        /// <summary>For the way-off setting: audio with no language tag (or "und") counts as English.</summary>
        public bool UntaggedAudioIsEnglish { get; set; }

        /// <summary>Extracted files left out this run because of <see cref="SkipExtracted"/>.</summary>
        public int SkippedCopies;

        /// <summary>
        /// "Check built-in subtitles too": the record of each video's own text subtitle tracks, measured against the speech
        /// like the files are. A track that is off by one amount gets a corrected .srt next to the video (the video is
        /// never changed). Null: built-in tracks aren't checked. When set, extracted copies are measured too: a copy of an
        /// off track is just as off.
        /// </summary>
        public BuiltInTimingStore BuiltIn { get; set; }

        /// <summary>
        /// The languages to keep: a built-in track in another language isn't measured and gets no corrected copy, as
        /// nobody here reads it. Null: every track is measured.
        /// </summary>
        public PlannerSettings KeepOnly { get; set; }

        /// <summary>"Start over": measure every video's built-in tracks again, even ones recorded before.</summary>
        public bool RemeasureBuiltIn { get; set; }

        /// <summary>Called with the video's path after a corrected .srt was written next to it, so Emby can pick it up.</summary>
        public Action<string> NewFileWritten { get; set; }

        /// <summary>
        /// "Have Find subtitles look for a better one": mark each video and language whose subtitles are all off in a way a
        /// move can't fix (<see cref="BetterSubtitles"/>). A scan run only says which it would mark.
        /// </summary>
        public bool MarkForFinder { get; set; }

        /// <summary>Videos marked (or, in a scan run, that would be) for Find subtitles to look for a better subtitle.</summary>
        public int MarkedForFinder;

        /// <summary>Videos whose built-in tracks were looked at, and what their tracks came out as.</summary>
        public int BuiltInVideos;
        public int BuiltInChecked;
        public int BuiltInGood;
        public int BuiltInFixed;
        public int BuiltInCovered;
        public int BuiltInOff;
        public int BuiltInPicture;

        /// <summary>Tracks not measured because their language isn't kept (<see cref="KeepOnly"/>).</summary>
        public int BuiltInNotKept;

        private bool IsKept(BuiltInTrack t) => BuiltInTracks.IsKept(t.Language, t.Special, KeepOnly);

        // Left out before because its language wasn't kept, and it is now: the list of languages changed.
        private bool NowKept(string videoPath) =>
            BuiltIn.Get(videoPath)?.Tracks.Any(t => t.Status == BuiltInStatus.NotKept && BuiltInTracks.IsKept(t.Language, t.Special, KeepOnly)) == true;

        private bool IsSkippedCopy(string path, SubremoverState state)
        {
            if (!SkipExtracted || BuiltIn != null) return false;
            bool made;
            lock (state) made = state.MadeFileSet().Contains(path);
            if (made) Interlocked.Increment(ref SkippedCopies);
            return made;
        }

        // With built-in tracks checked, extracted copies are measured too: files skipped before as copies are measured once.
        private string BaseSignature => $"v{Version};min={SubtitleSync.DefaultMinShiftMs};delete={_deleteOffDuplicates};versions={_deleteOtherVersions}" +
                                        (BuiltIn != null ? ";builtin=1" : "");

        // Any change here measures every file again: files left alone before may now be deleted.
        private string Signature => BaseSignature + (_wayOff == WayOffSubtitles.Off ? ""
            : $";wayoff={_wayOff};wayoffv={WayOffVersion}" + (UntaggedAudioIsEnglish ? ";untagged=eng" : ""));

        /// <summary>2: one part (start, middle or end) off by more than the limit is enough.</summary>
        private const int WayOffVersion = 2;

        /// <summary>The settings a saved <see cref="TimingPlan"/> must have been made with for Fix to use it. Not the way-off
        /// setting: Fix decides that again from the saved measurements.</summary>
        public string PlanSignature => BaseSignature + $";skipCopies={SkipExtracted}";

        /// <summary>
        /// Scan run: each measured video is recorded here. Fix: a video whose files haven't changed since is done from here,
        /// without reading its audio again; a changed one is measured again. Null: neither.
        /// </summary>
        public TimingPlan Plan { get; set; }

        /// <summary>Videos Fix did from the saved scan, and their files.</summary>
        public int FromPlan;
        public int FilesFromPlan;

        /// <summary>Videos in the saved scan that Fix measured again because the video or a file changed since.</summary>
        public int Rescanned;

        /// <summary>Call first: when the settings changed, every file is checked again.</summary>
        public void Begin(SubremoverState state)
        {
            if (_countOnly) return;
            lock (state)
            {
                if (state.TimingSignature == Signature) return;
                state.TimingChecked.Clear();
                state.TimingSignature = Signature;
            }
        }

        /// <summary>Whether the file is new, or changed since it was last checked.</summary>
        public bool NeedsCheck(string path, SubremoverState state)
        {
            if (_countOnly) return true;
            FileStamp stamp;
            lock (state)
            {
                if (state.TimingSignature != Signature || !state.TimingChecked.TryGetValue(path, out stamp)) return true;
            }
            return !stamp.Matches(MovedVideos.StampOrNull(path));
        }

        /// <summary>
        /// The video's .srt files (not OCR files, not ones put back from a backup on purpose). With
        /// <paramref name="onlyNewOrChanged"/>, a video whose files were all checked before is skipped without reading its
        /// audio.
        /// </summary>
        public async Task Check(string videoPath, SubremoverState state, bool onlyNewOrChanged, CancellationToken ct)
        {
            List<string> paths;
            try
            {
                paths = SubtitleAdFiles.FilesFor(videoPath)
                    .Where(p => !state.IsRestored(p) && !SubtitleAdFiles.IsOcrFile(p, videoPath, state))
                    .ToList();
            }
            catch (Exception ex)
            {
                _log.Debug($"SubRemover: couldn't list the subtitle files of {videoPath}: {ex.Message}");
                return;
            }
            // Built-in tracks: measured when the video is new or changed since its tracks were recorded.
            var videoStamp = BuiltIn != null ? MovedVideos.StampOrNull(videoPath) : null;
            var checkBuiltIn = videoStamp != null && (RemeasureBuiltIn || BuiltIn.NeedsCheck(videoPath, videoStamp, !_countOnly) || NowKept(videoPath));
            if (paths.Count == 0 && !checkBuiltIn)
            {
                if (_countOnly) Plan?.Remove(videoPath);
                return;
            }
            if (onlyNewOrChanged && !checkBuiltIn && !paths.Any(p => NeedsCheck(p, state))) return;

            List<BuiltInTrack> tracks = null;
            var textTracks = new List<BuiltInTrack>();
            if (checkBuiltIn)
            {
                tracks = await ProbeBuiltIn(videoPath, ct).ConfigureAwait(false);
                if (tracks == null)
                {
                    Interlocked.Increment(ref Failed);
                    checkBuiltIn = false;
                    if (paths.Count == 0) return;
                }
                else
                {
                    textTracks = tracks.Where(t => t.IsText && IsKept(t)).ToList();
                    // No text tracks in a kept language: nothing to measure, only recorded (a picture track can't be read without OCR).
                    if (textTracks.Count == 0)
                    {
                        var line = RecordBuiltIn(videoPath, videoStamp, tracks, new Dictionary<int, BuiltInMeasure>(), new List<MeasuredSubtitle>(), null, state);
                        if (tracks.Count > 0) _log.Debug($"SubRemover: built-in subtitles of {videoPath}:" + string.Concat(line.Select(l => "\n    " + l)));
                        checkBuiltIn = false;
                        if (paths.Count == 0) return;
                        if (onlyNewOrChanged && !paths.Any(p => NeedsCheck(p, state))) return;
                    }
                }
            }

            // Fix: what the last Scan run found, when neither the video nor its files changed since. Not when built-in
            // tracks are to be measured: that needs the audio anyway.
            PlannedVideo planned = null;
            if (!_countOnly && Plan != null && textTracks.Count == 0)
            {
                planned = Plan.Usable(videoPath, paths, MovedVideos.StampOrNull);
                // Scanned before the plan kept the audio language: the way-off setting needs it.
                if (planned != null && _wayOff != WayOffSubtitles.Off && planned.AudioLanguage == null) planned = null;
                if (planned == null && Plan.Get(videoPath) != null) Interlocked.Increment(ref Rescanned);
            }

            var subs = new List<(MeasuredSubtitle Sub, SrtAdCleaner.SrtFile File)>();
            // Each file as it was read, for the saved scan: a file changed after this is measured again by Fix.
            var stamps = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths)
            {
                try
                {
                    stamps[path] = MovedVideos.StampOrNull(path);
                    var file = SrtAdCleaner.Read(path);
                    var sub = Describe(path, videoPath, file.Text);
                    sub.Cues = SrtTimes.Read(file.Text).Count;
                    sub.IsCopy = IsSkippedCopy(path, state);
                    subs.Add((sub, file));
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref Failed);
                    _log.Error($"SubRemover: couldn't read {path}: {ex.Message}");
                }
            }
            // Nothing worth reading the audio for: too short to measure, or copies of the video's own track.
            if (textTracks.Count == 0 && !subs.Any(s => s.Sub.Cues >= SubtitleSync.MinCues && !s.Sub.IsCopy))
            {
                foreach (var s in subs) Note(s.Sub.Path, state);
                if (_countOnly) Plan?.Remove(videoPath);
                if (subs.Any(s => s.Sub.IsCopy))
                    _log.Debug($"SubRemover: subtitle timing of {videoPath}: only copies of its built-in subtitles ({string.Join(", ", subs.Where(s => s.Sub.IsCopy).Select(s => s.Sub.Name))}), in sync; not measured");
                return;
            }

            SpeechTrack speech = null;
            string audioLanguage = null;
            string extractDir = null;
            List<KeyValuePair<int, string>> extracted = null;
            var readTime = TimeSpan.Zero;
            if (planned != null)
            {
                audioLanguage = planned.AudioLanguage;
                Interlocked.Increment(ref FromPlan);
                // Usable() only hands back a plan whose paths are distinct; the indexer never throws on a repeat anyway.
                var byPath = new Dictionary<string, PlannedFile>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in planned.Files.Where(f => f?.Path != null)) byPath[f.Path] = f;
                foreach (var (sub, _) in subs)
                {
                    var saved = byPath[sub.Path];
                    sub.Result = saved.Result();
                    sub.IsCopy = saved.IsCopy;
                    if (!sub.IsCopy) Interlocked.Increment(ref FilesFromPlan);
                }
            }
            else
            {
                Interlocked.Increment(ref VideosChecked);
                // The built-in text tracks are written out in the same read of the video as the audio: one pass over a
                // file that may be tens of GB on a share, not two.
                if (textTracks.Count > 0)
                {
                    extractDir = Path.Combine(Path.GetTempPath(), "subremover-builtin-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        Directory.CreateDirectory(extractDir);
                        extracted = textTracks.Select(t => new KeyValuePair<int, string>(t.Index,
                            Path.Combine(extractDir, "track" + t.Index.ToString(CultureInfo.InvariantCulture) + ".srt"))).ToList();
                    }
                    catch (Exception ex)
                    {
                        _log.Debug($"SubRemover: couldn't make a temporary folder for the built-in subtitles of {videoPath}: {ex.Message}");
                        extracted = null;
                    }
                }
                var reading = System.Diagnostics.Stopwatch.StartNew();
                (speech, audioLanguage) = await ReadSpeech(videoPath, ct, extracted).ConfigureAwait(false);
                if (speech == null && extracted != null && !LastReadStalled(videoPath))
                {
                    // Writing the subtitles out may be what failed: the audio alone, and the tracks on their own later.
                    _log.Debug($"SubRemover: reading {videoPath} with its built-in subtitles failed; reading the audio alone");
                    extracted = null;
                    (speech, audioLanguage) = await ReadSpeech(videoPath, ct).ConfigureAwait(false);
                }
                readTime = reading.Elapsed;
                if (speech == null)
                {
                    Interlocked.Increment(ref Failed);
                    if (_countOnly) Plan?.Remove(videoPath);
                    DeleteFolder(extractDir);
                    return;
                }

                foreach (var (sub, file) in subs)
                {
                    // A copy of the built-in track counts as in sync, so an off copy in its language can still be deleted.
                    if (sub.IsCopy) { sub.Result = new TimingResult { Verdict = TimingVerdict.InSync, Confidence = 99 }; continue; }
                    Interlocked.Increment(ref FilesChecked);
                    sub.Result = SubtitleSync.Measure(speech, SrtTimes.Read(file.Text));
                }
            }
            Dictionary<int, BuiltInMeasure> builtIn;
            try
            {
                builtIn = textTracks.Count > 0 && speech != null
                    ? await MeasureBuiltIn(videoPath, textTracks, speech, ct, extracted).ConfigureAwait(false)
                    : new Dictionary<int, BuiltInMeasure>();
            }
            finally
            {
                DeleteFolder(extractDir);
            }
            Decide(subs.Select(s => s.Sub).ToList(), _deleteOffDuplicates, _deleteOtherVersions, _wayOff, audioLanguage, UntaggedAudioIsEnglish);

            // "Movie.mkv" and "Movie.mp4" in one folder share their .srt files, and may be different cuts: what's right
            // for one can be wrong for the other, so nothing is moved or deleted; the log says what one of them found.
            var sharedWith = SameNameVideos(videoPath);
            var lines = new List<string>();
            if (sharedWith.Count > 0)
            {
                foreach (var (sub, _) in subs.Where(s => s.Sub.Action == TimingAction.Shift || s.Sub.Action == TimingAction.Delete))
                    sub.Action = TimingAction.LeaveAlone;
                lines.Add($"(its .srt files are shared with {string.Join(", ", sharedWith.Select(Path.GetFileName))}, so they're only measured, never moved or deleted)");
            }
            foreach (var (sub, file) in subs)
            {
                var kind = sub.Special != null ? $" ({sub.Special})" : "";
                switch (sub.Action)
                {
                    case TimingAction.Shift:
                        lines.Add($"{sub.Name}{kind}: {sub.Result.Describe()}" + (_countOnly ? Would(ref Shifted, " - not moved: scan run") : Shift(sub, file, state)));
                        break;
                    case TimingAction.Delete:
                        // Way-off deletions are counted once done (Delete), or here for a scan run.
                        if (sub.WayOff && _countOnly) Interlocked.Increment(ref WayOffDeleted);
                        var why = sub.WayOff ? "way off, and moving it can't fix that"
                            : sub.KeptInstead + (sub.KeptInSync ? " is in sync" : " is a better copy");
                        lines.Add($"{sub.Name}{kind}: {sub.Result.Describe()}; deleted: {why}" +
                                  (_countOnly ? Would(ref Deleted, " - not deleted: scan run") : Delete(sub, state)));
                        break;
                    case TimingAction.LeaveAlone:
                        Interlocked.Increment(ref LeftAlone);
                        lines.Add($"{sub.Name}{kind}: {sub.Result.Describe()}");
                        Note(sub.Path, state);
                        break;
                    default:
                        lines.Add($"{sub.Name}{kind}: " + (sub.IsCopy ? "copy of the built-in subtitle, in sync (not measured)"
                            : sub.Result == null || sub.Cues < SubtitleSync.MinCues ? $"only {sub.Cues} cues, not measured" : sub.Result.Describe()));
                        Note(sub.Path, state);
                        break;
                }
            }
            if (checkBuiltIn)
                lines.AddRange(RecordBuiltIn(videoPath, videoStamp, tracks, builtIn, subs.Select(s => s.Sub).ToList(), sharedWith, state));
            if (_countOnly && Plan != null && subs.Count == 0) Plan.Remove(videoPath);
            else if (_countOnly && Plan != null)
                Plan.Put(new PlannedVideo
                {
                    VideoPath = videoPath,
                    VideoStamp = MovedVideos.StampOrNull(videoPath),
                    ScannedUtc = DateTime.UtcNow,
                    AudioMinutes = Math.Round(speech.Seconds / 60, 1),
                    AudioLanguage = audioLanguage ?? "",
                    Files = subs.Select(s => PlannedFile.From(s.Sub, stamps.TryGetValue(s.Sub.Path, out var st) ? st : null)).ToList()
                });
            // Done (or measured again): the saved scan of this video no longer says what's there.
            if (!_countOnly) Plan?.Remove(videoPath);

            // A language with nothing in sync: Find subtitles looks for a better one (not where the .srt files are shared:
            // they may be right for the other video).
            if (MarkForFinder && sharedWith.Count == 0)
            {
                var builtInNow = BuiltIn?.Get(videoPath)?.Tracks;
                var marked = _countOnly
                    ? BetterSubtitles.OffLanguages(subs.Select(s => s.Sub), builtInNow).Keys.OrderBy(l => l).ToList()
                    : BetterSubtitles.Note(state, videoPath, subs.Select(s => s.Sub), builtInNow, DateTime.UtcNow);
                if (marked.Count > 0)
                {
                    Interlocked.Increment(ref MarkedForFinder);
                    lines.Add($"no {string.Join(", ", marked)} subtitle is in sync: {(_countOnly ? "would be marked" : "marked")} for Find subtitles to look for a better one");
                }
            }

            var anything = subs.Any(s => s.Sub.Action != TimingAction.Keep) ||
                           (checkBuiltIn && BuiltIn.Get(videoPath)?.Tracks.Any(t => t.Status != BuiltInStatus.Good && t.Status != BuiltInStatus.Picture && t.Status != BuiltInStatus.TooFew) == true);
            var source = speech != null ? $"{speech.Seconds / 60:0} min of audio, read in {Took(readTime)}"
                : $"from the scan run of {planned.ScannedUtc.ToLocalTime():d MMM HH:mm}, not measured again";
            var text = $"SubRemover: subtitle timing of {videoPath} ({source}):" + string.Concat(lines.Select(l => "\n    " + l));
            // A slow read is worth seeing too: it says where a long run's time went.
            if (anything || readTime >= SlowRead) _log.Info(text);
            else _log.Debug(text);
        }

        /// <summary>
        /// What to do with each file of one video, from their measurements. A file is never deleted for its own timing
        /// alone: only when another regular file in the same language is better, so every language keeps its best file.
        /// </summary>
        /// <param name="deleteOffDuplicates">When a language has a file in sync, delete its files that aren't.</param>
        /// <param name="deleteOtherVersions">When no file of a language is in sync, keep the best one and delete the ones
        /// that drift or don't match the speech (made for another cut or frame rate).</param>
        /// <param name="wayOff">Also delete English files that are way off when the audio is English, even the only one.</param>
        /// <param name="audioLanguage">The language tag of the audio track that was measured ("eng"), or null/"" when unknown.</param>
        /// <param name="untaggedAudioIsEnglish">Audio with no language tag (null, "" or "und") counts as English.</param>
        public static void Decide(IList<MeasuredSubtitle> subs, bool deleteOffDuplicates, bool deleteOtherVersions = false,
            WayOffSubtitles wayOff = WayOffSubtitles.Off, string audioLanguage = null, bool untaggedAudioIsEnglish = false)
        {
            DecideCopies(subs, deleteOffDuplicates, deleteOtherVersions);
            if (wayOff == WayOffSubtitles.Off || !AudioIsEnglish(audioLanguage, untaggedAudioIsEnglish)) return;
            foreach (var sub in subs.Where(s => s.Action == TimingAction.LeaveAlone && IsWayOff(s, wayOff)))
            {
                sub.Action = TimingAction.Delete;
                sub.WayOff = true;
            }
        }

        /// <summary>Whether the measured audio is English: tagged so, or untagged when that's asked to count.</summary>
        internal static bool AudioIsEnglish(string audioLanguage, bool untaggedAudioIsEnglish)
        {
            var lang = Languages.Normalize(audioLanguage);
            return lang == "eng" || (untaggedAudioIsEnglish && lang == "und");
        }

        /// <summary>
        /// An English file (regular or SDH, never forced, commentary or audio description) that moving can't fix: its start,
        /// middle or end is off by more than the limit (a jump near the end counts too); or, with the most setting, it
        /// doesn't match the speech.
        /// </summary>
        internal static bool IsWayOff(MeasuredSubtitle s, WayOffSubtitles wayOff)
        {
            var r = s.Result;
            if (r == null || s.IsCopy || s.Cues < SubtitleSync.MinCues) return false;
            if (s.Language != "eng" || (s.Special != null && s.Special != "SDH")) return false;
            if (r.Verdict == TimingVerdict.Drifts)
            {
                var limit = wayOff == WayOffSubtitles.MoreThan5Seconds ? 5000 : 2000;
                return (r.PartOffsetsMs ?? new long[0]).Any(o => Math.Abs(o) > limit);
            }
            // Confidence 0 means it couldn't be worked out at all (too little audio): never a reason to delete.
            return r.Verdict == TimingVerdict.Unsure && wayOff == WayOffSubtitles.MoreThan2SecondsOrNoMatch
                && r.Confidence > 0 && r.Confidence < NoMatchBelow;
        }

        private static void DecideCopies(IList<MeasuredSubtitle> subs, bool deleteOffDuplicates, bool deleteOtherVersions)
        {
            foreach (var sub in subs)
            {
                var r = sub.Result;
                if (r == null || sub.Cues < SubtitleSync.MinCues) sub.Action = TimingAction.Keep;
                else if (r.Verdict == TimingVerdict.Shift) sub.Action = TimingAction.Shift;
                else if (r.Verdict == TimingVerdict.InSync) sub.Action = TimingAction.Keep;
                // Drifts or no clear match: moving can't fix it, so it's only logged, unless a better copy is there (below).
                else sub.Action = TimingAction.LeaveAlone;
            }
            if (!deleteOffDuplicates && !deleteOtherVersions) return;

            // Regular files only: SDH, forced, commentary and audio description aren't copies of each other.
            foreach (var group in subs.Where(s => s.Special == null && s.Result != null && s.Cues >= SubtitleSync.MinCues)
                         .Select(s => new { Sub = s, Key = s.CopyKey ?? (s.Words == null && s.Language.Length > 0 ? s.Language : null) })
                         .Where(s => s.Key != null).GroupBy(s => s.Key, s => s.Sub, StringComparer.OrdinalIgnoreCase))
            {
                var ranked = group.OrderByDescending(Rank).ThenBy(Spread).ThenByDescending(s => s.Result.Confidence).ToList();
                if (ranked.Count < 2) continue;   // the only file of its language always stays
                var best = ranked[0];
                var bestRank = Rank(best);

                foreach (var other in ranked.Skip(1))
                {
                    var verdict = other.Result.Verdict;
                    bool delete;
                    if (best.Result.Verdict == TimingVerdict.InSync)
                        // A file in sync: every copy that isn't goes (if asked); another file in sync stays.
                        delete = deleteOffDuplicates && verdict != TimingVerdict.InSync;
                    else
                        // None in sync: keep the best (moved if it's off by a fixed amount) and the other movable ones;
                        // the ones that drift or don't match the speech go, if asked.
                        // A file that couldn't be measured at all (confidence 0, e.g. silent audio) is never a reason to
                        // delete, and an unmeasurable best copy says nothing about the others.
                        delete = deleteOtherVersions && best.Result.Confidence > 0
                                 && (verdict == TimingVerdict.Drifts || (verdict == TimingVerdict.Unsure && other.Result.Confidence > 0))
                                 && Rank(other) <= bestRank;
                    // Not the same lines: another language or another film's under a wrong name. Moved or left alone instead.
                    if (!delete || !SameText(best, other)) continue;
                    other.Action = TimingAction.Delete;
                    other.KeptInstead = best.Name;
                    other.KeptInSync = best.Result.Verdict == TimingVerdict.InSync;
                }
            }
        }

        /// <summary>Better first: in sync, then off by one amount (it can be moved), then drifting, then no clear match.</summary>
        internal static int Rank(MeasuredSubtitle s)
        {
            switch (s.Result?.Verdict)
            {
                case TimingVerdict.InSync: return 4;
                case TimingVerdict.Shift: return 3;
                case TimingVerdict.Drifts: return 2;
                default: return 1;
            }
        }

        // Among drifting files, the one whose start, middle and end are closest together is the better copy.
        private static long Spread(MeasuredSubtitle s) =>
            s.Result?.PartOffsetsMs != null && s.Result.PartOffsetsMs.Length > 1 ? s.Result.PartOffsetsMs.Max() - s.Result.PartOffsetsMs.Min() : 0;

        private static readonly HashSet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mkv", ".mp4", ".m4v", ".avi", ".ts", ".m2ts", ".mov", ".wmv", ".mpg", ".mpeg", ".webm", ".flv", ".iso", ".vob", ".divx", ".ogm",
            ".mts", ".rmvb", ".rm", ".wtv", ".3gp", ".3g2", ".asf", ".mk3d", ".ogv", ".m2v", ".dvr-ms", ".mxf", ".f4v", ".strm"
        };

        /// <summary>Whether the file name has a video extension (any case).</summary>
        public static bool IsVideoFile(string path) => VideoExtensions.Contains(Path.GetExtension(path));

        /// <summary>Other video files in the folder with the same name ("Movie.mp4" next to "Movie.mkv"): they share the .srt files.</summary>
        public static List<string> SameNameVideos(string videoPath)
        {
            try
            {
                var dir = Path.GetDirectoryName(videoPath);
                var stem = Path.GetFileNameWithoutExtension(videoPath);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return new List<string>();
                // Every file, filtered here: a search pattern is case-sensitive on Linux.
                return Directory.EnumerateFiles(dir)
                    .Where(f => !string.Equals(f, videoPath, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(Path.GetFileNameWithoutExtension(f), stem, StringComparison.OrdinalIgnoreCase)
                                && VideoExtensions.Contains(Path.GetExtension(f)))
                    .ToList();
            }
            catch (Exception)
            {
                return new List<string>();
            }
        }

        /// <summary>The language and kind of a file, from its name ("Movie.en.sdh.srt") and, for SDH, its text.</summary>
        public static MeasuredSubtitle Describe(string path, string videoPath, string text)
        {
            var sub = new MeasuredSubtitle { Path = path };
            var stem = Path.GetFileNameWithoutExtension(path);
            var name = Path.GetFileNameWithoutExtension(videoPath);
            var tokens = stem.Length > name.Length
                ? stem.Substring(name.Length).Split(new[] { '.', ' ', '_', '-', '[', ']', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
                : new string[0];
            foreach (var token in tokens)
            {
                if (sub.Special == null && SpecialWords.TryGetValue(token, out var special)) sub.Special = special;
                else if (sub.Language.Length == 0 && !SpecialWords.ContainsKey(token)) sub.Language = LanguageOf(token);
            }
            if (sub.Special == null && SdhDetector.Looks(text, out _)) sub.Special = "SDH";
            sub.CopyKey = CopyKeyOf(sub.Language, tokens);
            sub.Words = WordsOf(text);
            return sub;
        }

        // Words after the language in a file name that make it another version of the language, not a copy.
        private static readonly Dictionary<string, string> Variants = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["br"] = "br", ["brazilian"] = "br", ["pt"] = "", ["hant"] = "hant", ["cht"] = "hant", ["tc"] = "hant", ["tw"] = "hant", ["traditional"] = "hant",
            ["hk"] = "hant", ["hans"] = "hans", ["chs"] = "hans", ["sc"] = "hans", ["cn"] = "hans", ["simplified"] = "hans",
            ["419"] = "419", ["mx"] = "419", ["la"] = "419", ["latam"] = "419", ["latin"] = "latin", ["latn"] = "latin", ["cyrl"] = "cyrl", ["cyrillic"] = "cyrl"
        };

        private static readonly HashSet<string> UnreadChinese = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "chs", "cht", "sc", "tc", "cn" };

        private static string CopyKeyOf(string language, IEnumerable<string> tokens)
        {
            var words = tokens.Where(t => !SpecialWords.ContainsKey(t) && !t.All(char.IsDigit) || t == "419").ToList();
            if (language.Length == 0)
            {
                var chinese = words.FirstOrDefault(UnreadChinese.Contains);
                if (chinese != null) return "chi-" + Variants[chinese];
                // "Movie.srt": could be in any language.
                return words.Count == 0 ? null : "?" + string.Join(".", words).ToLowerInvariant();
            }
            if (language == "eng") return language;
            var variant = words.Select(w => Variants.TryGetValue(w, out var v) ? v : "").FirstOrDefault(v => v.Length > 0);
            return variant == null ? language : language + "-" + variant;
        }

        private static readonly Regex WordOrSign = new Regex(@"[\u3040-\u30FF\u4E00-\u9FFF]|[\p{L}\p{M}]+", RegexOptions.CultureInvariant);

        private static HashSet<string> WordsOf(string text)
        {
            var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cue in SrtText.Cues(text))
                foreach (Match m in WordOrSign.Matches(cue))
                    if (words.Count < 20000) words.Add(m.Value);
            return words;
        }

        /// <summary>
        /// Whether two files hold (largely) the same lines, by the words of the smaller one found in the other. Two takes on
        /// the same film share most of them; files in two languages, or of two films, hardly any but names.
        /// </summary>
        internal static bool SameText(MeasuredSubtitle a, MeasuredSubtitle b)
        {
            if (a.Words == null || b.Words == null) return true;
            var (few, many) = a.Words.Count <= b.Words.Count ? (a.Words, b.Words) : (b.Words, a.Words);
            return few.Count > 0 && few.Count(many.Contains) >= few.Count * 0.35;
        }

        /// <summary>"SDH", "forced", "commentary"... from a track title's words ("English (SDH)"), as for file names; null for none.</summary>
        public static string SpecialOfTitle(string title)
        {
            foreach (var token in (title ?? string.Empty).Split(new[] { '.', ' ', '_', '-', '[', ']', '(', ')', ',', '/', '"', '\'', ':', ';' }, StringSplitOptions.RemoveEmptyEntries))
                if (SpecialWords.TryGetValue(token, out var special)) return special;
            return null;
        }

        /// <summary>One built-in track as extracted and measured: its text, cue count and measurement, or why it couldn't be.</summary>
        internal sealed class BuiltInMeasure
        {
            public string Text;
            public int Cues;
            public TimingResult Result;
            public string Problem;
        }

        private async Task<List<BuiltInTrack>> ProbeBuiltIn(string videoPath, CancellationToken ct)
        {
            var probe = await _runner.RunFfprobe(FfmpegArgs.ProbeSubtitles(videoPath), ct).ConfigureAwait(false);
            if (!probe.Success)
            {
                _log.Error($"SubRemover: ffprobe couldn't list the subtitle tracks of {videoPath} (exit {probe.ExitCode}): {probe.StdErr}");
                return null;
            }
            return BuiltInTracks.Parse(probe.StdOut);
        }

        /// <summary>
        /// The video's text subtitle tracks, written out to a temporary folder in one read of the video (the video isn't
        /// changed) and measured against its speech.
        /// </summary>
        /// <param name="extracted">The tracks already written out with the audio (see <see cref="ReadSpeech"/>); null: written out here.</param>
        private async Task<Dictionary<int, BuiltInMeasure>> MeasureBuiltIn(string videoPath, List<BuiltInTrack> textTracks, SpeechTrack speech, CancellationToken ct,
            List<KeyValuePair<int, string>> extracted = null)
        {
            var found = new Dictionary<int, BuiltInMeasure>();
            var dir = extracted == null ? Path.Combine(Path.GetTempPath(), "subremover-builtin-" + Guid.NewGuid().ToString("N")) : null;
            try
            {
                var outputs = extracted;
                var run = new ProcessResult();
                if (outputs == null)
                {
                    Directory.CreateDirectory(dir);
                    outputs = textTracks.Select(t => new KeyValuePair<int, string>(t.Index, Path.Combine(dir, "track" + t.Index.ToString(CultureInfo.InvariantCulture) + ".srt"))).ToList();
                    run = await _runner.RunFfmpeg(FfmpegArgs.ExtractToSrt(videoPath, outputs), ct).ConfigureAwait(false);
                }
                foreach (var o in outputs)
                {
                    if (!File.Exists(o.Value))
                    {
                        found[o.Key] = new BuiltInMeasure { Problem = run.Success ? "ffmpeg wrote nothing for it" : $"ffmpeg couldn't write it out (exit {run.ExitCode}): {FailedVideos.Shorten(run.StdErr)}" };
                        continue;
                    }
                    var text = SrtAdCleaner.Read(o.Value).Text;
                    var cues = SrtTimes.Read(text);
                    found[o.Key] = new BuiltInMeasure
                    {
                        Text = text,
                        Cues = cues.Count,
                        Result = cues.Count >= SubtitleSync.MinCues ? SubtitleSync.Measure(speech, cues) : null
                    };
                }
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                foreach (var t in textTracks.Where(t => !found.ContainsKey(t.Index)))
                    found[t.Index] = new BuiltInMeasure { Problem = "couldn't write it out: " + ex.Message };
            }
            finally
            {
                DeleteFolder(dir);
            }
            return found;
        }

        /// <summary>
        /// Records what each built-in track came out as and, for a track off by one amount that no file next to the video
        /// in its language makes up for, writes a corrected .srt (scan run: only says it would). Returns the log lines.
        /// </summary>
        private List<string> RecordBuiltIn(string videoPath, FileStamp videoStamp, List<BuiltInTrack> tracks, Dictionary<int, BuiltInMeasure> measured,
            IList<MeasuredSubtitle> files, List<string> sharedWith, SubremoverState state)
        {
            var earlier = BuiltIn.Get(videoPath);
            var record = new BuiltInVideoRecord { VideoPath = videoPath, VideoStamp = videoStamp, CheckedUtc = DateTime.UtcNow, Version = BuiltInTimingStore.Version };
            var lines = new List<string>();
            Interlocked.Increment(ref BuiltInVideos);
            foreach (var t in tracks)
            {
                var rec = new BuiltInTrackRecord { Index = t.Index, Codec = t.Codec, Language = t.Language, Title = t.Title, Special = t.Special, Default = t.Default };
                string said;
                if (!t.IsText)
                {
                    rec.Status = BuiltInStatus.Picture;
                    Interlocked.Increment(ref BuiltInPicture);
                    said = "picture subtitle, its timing can't be read";
                }
                else if (!IsKept(t))
                {
                    rec.Status = BuiltInStatus.NotKept;
                    Interlocked.Increment(ref BuiltInNotKept);
                    // A corrected copy written before (1.6.4 and older wrote one in every language) stays known.
                    rec.File = earlier?.Tracks.FirstOrDefault(x => x.Index == t.Index && x.Language == t.Language
                        && (x.Status == BuiltInStatus.Fixed || x.Status == BuiltInStatus.NotKept))?.File;
                    said = "not measured, its language isn't one you keep";
                }
                else if (!measured.TryGetValue(t.Index, out var m) || m.Problem != null)
                {
                    rec.Status = BuiltInStatus.Failed;
                    rec.Note = m?.Problem ?? "not measured";
                    Interlocked.Increment(ref Failed);
                    said = rec.Note;
                }
                else
                {
                    Interlocked.Increment(ref BuiltInChecked);
                    rec.Cues = m.Cues;
                    rec.Measured = m.Result?.Describe();
                    if (m.Result == null)
                    {
                        rec.Status = BuiltInStatus.TooFew;
                        said = $"only {m.Cues} cues, not measured";
                    }
                    else
                    {
                        switch (m.Result.Verdict)
                        {
                            case TimingVerdict.InSync:
                                rec.Status = BuiltInStatus.Good;
                                Interlocked.Increment(ref BuiltInGood);
                                break;
                            case TimingVerdict.Shift:
                                rec.OffMs = -m.Result.OffsetMs;
                                var ownEarlier = earlier?.Tracks.FirstOrDefault(x => x.Index == t.Index && x.Status == BuiltInStatus.Fixed)?.File;
                                FixBuiltIn(videoPath, t, m, rec, files, sharedWith, ownEarlier, state);
                                break;
                            case TimingVerdict.Drifts:
                                rec.Status = BuiltInStatus.Drifts;
                                Interlocked.Increment(ref BuiltInOff);
                                break;
                            default:
                                rec.Status = BuiltInStatus.NoMatch;
                                Interlocked.Increment(ref BuiltInOff);
                                break;
                        }
                        said = rec.Measured + (rec.Note != null ? "; " + rec.Note : "");
                    }
                }
                record.Tracks.Add(rec);
                lines.Add($"built-in {t.Describe()}: {said}");
            }
            // Counted per video as it is now: a changed video starts again.
            if (record.Tracks.Any(x => x.Status == BuiltInStatus.Failed))
                record.FailedRuns = (earlier != null && earlier.VideoStamp != null && earlier.VideoStamp.Matches(videoStamp) ? earlier.FailedRuns : 0) + 1;
            BuiltIn.Put(record);
            return lines;
        }

        private void FixBuiltIn(string videoPath, BuiltInTrack t, BuiltInMeasure m, BuiltInTrackRecord rec, IList<MeasuredSubtitle> files,
            List<string> sharedWith, string ownEarlier, SubremoverState state)
        {
            string Lang(string l) => string.IsNullOrEmpty(l) ? "und" : l;
            // A file next to the video in the same language and kind that is in sync, or is being moved to be.
            var cover = files.FirstOrDefault(f => f.Result != null && f.Cues >= SubtitleSync.MinCues
                && string.Equals(Lang(f.Language), Lang(t.Language), StringComparison.OrdinalIgnoreCase) && f.Special == t.Special
                && (f.Action == TimingAction.Shift || (f.Action == TimingAction.Keep && f.Result.Verdict == TimingVerdict.InSync)));
            if (cover != null)
            {
                var ours = ownEarlier != null && string.Equals(cover.Path, ownEarlier, StringComparison.OrdinalIgnoreCase);
                rec.Status = ours ? BuiltInStatus.Fixed : BuiltInStatus.Covered;
                rec.File = cover.Path;
                rec.Note = ours ? $"its corrected copy {cover.Name} is there" : $"not written: {cover.Name} in the same language " + (cover.Action != TimingAction.Shift ? "is in sync" : _countOnly ? "would be moved to match" : "is moved to match");
                if (ours) Interlocked.Increment(ref BuiltInFixed);
                else Interlocked.Increment(ref BuiltInCovered);
                return;
            }
            if (t.Special != null && t.Special != "SDH" && t.Special != "forced")
            {
                rec.Status = BuiltInStatus.LeftAlone;
                rec.Note = $"a {t.Special} track: not corrected";
                Interlocked.Increment(ref BuiltInOff);
                return;
            }
            if (sharedWith.Count > 0)
            {
                rec.Status = BuiltInStatus.LeftAlone;
                rec.Note = $"not corrected: its .srt names are shared with {string.Join(", ", sharedWith.Select(Path.GetFileName))}";
                Interlocked.Increment(ref BuiltInOff);
                return;
            }
            var target = BuiltInTracks.CorrectedPath(videoPath, t, File.Exists, ownEarlier);
            if (target == null)
            {
                rec.Status = BuiltInStatus.LeftAlone;
                rec.Note = "not corrected: both names for its corrected copy are taken by other files";
                Interlocked.Increment(ref BuiltInOff);
                return;
            }
            rec.File = target;
            if (_countOnly)
            {
                rec.Status = BuiltInStatus.WouldFix;
                rec.Note = $"would write a corrected copy, {Path.GetFileName(target)} - not written: scan run";
                Interlocked.Increment(ref BuiltInFixed);
                return;
            }
            var temp = target + Leftovers.TempSuffix;
            try
            {
                File.WriteAllBytes(temp, new UTF8Encoding(false).GetBytes(SrtTimes.Shift(m.Text, m.Result.OffsetMs)));
                // Only this track's own earlier copy can be there (CorrectedPath). Swapped in one step, so a failure
                // leaves the earlier copy rather than none.
                if (File.Exists(target)) File.Replace(temp, target, null);
                else File.Move(temp, target);
                rec.Status = BuiltInStatus.Fixed;
                rec.Note = $"wrote a corrected copy, {Path.GetFileName(target)} (every cue {SrtTimes.Describe(m.Result.OffsetMs)}); the video is unchanged";
                Interlocked.Increment(ref BuiltInFixed);
                WorkDone.Add(WorkDone.TimingFixed, 1, target, $"corrected copy of a built-in subtitle, every cue {SrtTimes.Describe(m.Result.OffsetMs)}");
                Note(target, state);
                try { NewFileWritten?.Invoke(videoPath); } catch (Exception) { }
            }
            catch (Exception ex)
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
                rec.Status = BuiltInStatus.Failed;
                rec.Note = "couldn't write its corrected copy: " + ex.Message;
                Interlocked.Increment(ref Failed);
            }
        }

        private static string Would(ref int counter, string text)
        {
            Interlocked.Increment(ref counter);
            return text;
        }

        // "en", "eng" and "English" alike; "" for anything else.
        private static string LanguageOf(string token)
        {
            if (Languages.IsKnown(token)) return Languages.Normalize(token);
            return Languages.All.FirstOrDefault(l => string.Equals(l.Name, token, StringComparison.OrdinalIgnoreCase))?.Code ?? string.Empty;
        }

        private string Shift(MeasuredSubtitle sub, SrtAdCleaner.SrtFile file, SubremoverState state)
        {
            if (file.Lossy) return " - not moved: its text is damaged, and writing it back would lose letters";
            try
            {
                var temp = sub.Path + Leftovers.TempSuffix;
                File.WriteAllBytes(temp, SrtAdCleaner.Encode(file, SrtTimes.Shift(file.Text, sub.Result.OffsetMs)));
                var replaced = BackupManager.Replace(sub.Path, temp, _backupMode, _backupFolder, state);
                if (!replaced.Success)
                {
                    Interlocked.Increment(ref Failed);
                    return " - couldn't change it: " + replaced.Message;
                }
                SubtitleAdFiles.RecordBackup(state, sub.Path, replaced, string.Format(ShiftNote, SrtTimes.Describe(sub.Result.OffsetMs)));
                Interlocked.Increment(ref Shifted);
                WorkDone.Add(WorkDone.TimingFixed, 1, sub.Path, $"moved every cue {SrtTimes.Describe(sub.Result.OffsetMs)}");
                Note(sub.Path, state);
                return (replaced.BackupPath != null ? $" (backup: {replaced.BackupPath})" : " (no backup kept)") +
                       (UnixPermissions.IsWarning(replaced.Message) ? " - " + replaced.Message : "");
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref Failed);
                return " - couldn't change it: " + ex.Message;
            }
        }

        private string Delete(MeasuredSubtitle sub, SubremoverState state)
        {
            var removed = BackupManager.Remove(sub.Path, _backupMode, _backupFolder, state);
            if (!removed.Success)
            {
                Interlocked.Increment(ref Failed);
                return " - couldn't delete it: " + removed.Message;
            }
            var off = sub.Result.Verdict == TimingVerdict.Drifts ? "drifts" : sub.Result.Verdict == TimingVerdict.Shift
                ? "off by " + SrtTimes.Describe(-sub.Result.OffsetMs) : "doesn't match the speech";
            SubtitleAdFiles.RecordBackup(state, sub.Path, removed,
                sub.WayOff ? string.Format(WayOffNote, sub.Result.Needs())
                : sub.KeptInSync ? string.Format(DeleteNote, off, sub.KeptInstead) : string.Format(BetterCopyNote, off, sub.KeptInstead));
            Interlocked.Increment(ref Deleted);
            if (sub.WayOff) Interlocked.Increment(ref WayOffDeleted);
            lock (state) state.TimingChecked.Remove(sub.Path);
            return removed.BackupPath != null ? $" (backup: {removed.BackupPath})" : " (no backup kept)";
        }

        private void Note(string path, SubremoverState state)
        {
            if (_countOnly) return;
            var stamp = MovedVideos.StampOrNull(path);
            if (stamp == null) return;
            lock (state) state.TimingChecked[path] = stamp;
        }

        /// <summary>
        /// The dialogue of the video's main audio track as a <see cref="SpeechTrack"/>: the centre channel of 5.1 and 7.1
        /// audio (where films put the dialogue), else everything mixed to mono; 200 Hz - 3.5 kHz, 8 kHz.
        /// </summary>
        /// <param name="alsoWrite">Built-in text tracks to write out as .srt in the same read of the video (track index, file).</param>
        private async Task<(SpeechTrack Speech, string Language)> ReadSpeech(string videoPath, CancellationToken ct, IList<KeyValuePair<int, string>> alsoWrite = null)
        {
            var probe = await _runner.RunFfprobe(new List<string>
            {
                "-v", "error", "-select_streams", "a", "-show_entries", "stream=index,channels:stream_disposition=default:stream_tags=language",
                "-of", "csv=p=0", videoPath
            }, ct).ConfigureAwait(false);
            if (!probe.Success)
            {
                _log.Error($"SubRemover: ffprobe failed for {videoPath} (exit {probe.ExitCode}): {probe.StdErr}");
                return (null, null);
            }
            var streams = probe.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Split(','))
                .Where(p => p.Length >= 2 && int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out _))
                .Select(p => (Index: int.Parse(p[0], CultureInfo.InvariantCulture),
                    Channels: int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var c) ? c : 2,
                    Default: p.Length > 2 && p[2].Trim() == "1",
                    Language: p.Length > 3 ? p[3].Trim() : ""))
                .ToList();
            if (streams.Count == 0)
            {
                _log.Info($"SubRemover: {videoPath} has no audio; its subtitle timing can't be checked");
                return (null, null);
            }
            var audio = streams.FirstOrDefault(s => s.Default);
            if (!streams.Any(s => s.Default)) audio = streams[0];

            var filter = (audio.Channels >= 6 ? "pan=mono|c0=c2," : "") + "highpass=f=200,lowpass=f=3500";
            var args = new List<string>
            {
                "-hide_banner", "-nostdin", "-v", "error", "-i", videoPath, "-map", "0:" + audio.Index.ToString(CultureInfo.InvariantCulture),
                "-vn", "-sn", "-dn", "-af", filter, "-ac", "1", "-ar", SpeechTrack.SampleRate.ToString(CultureInfo.InvariantCulture),
                "-f", "s16le", "pipe:1"
            };
            if (alsoWrite != null)
                foreach (var o in alsoWrite)
                    args.AddRange(new[] { "-map", "0:" + o.Key.ToString(CultureInfo.InvariantCulture), "-c:s", "srt", "-f", "srt", o.Value });
            var (result, track) = await _runner.RunFfmpegBinary(args, SpeechTrack.FromPcm, ct, StallAfter).ConfigureAwait(false);
            if (!result.Success || track == null || track.Level.Length == 0)
            {
                if (result.ExitCode == -1 && track == null) lock (_stalled) _stalled.Add(videoPath);
                _log.Error($"SubRemover: couldn't read the audio of {videoPath} (exit {result.ExitCode}): {result.StdErr}");
                return (null, null);
            }
            return (track, Languages.Normalize(audio.Language));
        }

        /// <summary>A video's audio read is stopped once ffmpeg gave nothing for this long: a stuck share doesn't hold the run for hours.</summary>
        public static readonly TimeSpan StallAfter = TimeSpan.FromMinutes(10);

        /// <summary>A read that took this long is logged even when nothing changed.</summary>
        public static readonly TimeSpan SlowRead = TimeSpan.FromMinutes(10);

        // Videos whose read was stopped for giving nothing: not read a second time in this run.
        private readonly HashSet<string> _stalled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private bool LastReadStalled(string videoPath)
        {
            lock (_stalled) return _stalled.Contains(videoPath);
        }

        private static string Took(TimeSpan t) => t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0} min" : $"{Math.Max(1, t.TotalSeconds):0} s";

        private static void DeleteFolder(string dir)
        {
            try { if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception) { }
        }

        /// <summary>"3 subtitle files moved, 1 deleted..." for the logs and the settings page.</summary>
        public string Describe() =>
            (_countOnly
                ? $"{FilesChecked} subtitle files of {VideosChecked} videos checked: {Shifted} would be moved, {Deleted} deleted, {LeftAlone} left alone (need more than a shift); nothing changed"
                : $"{FilesChecked + FilesFromPlan} subtitle files of {VideosChecked + FromPlan} videos checked: {Shifted} moved, {Deleted} deleted, {LeftAlone} left alone (need more than a shift)") +
            (WayOffDeleted > 0 ? $", {WayOffDeleted} of the deleted {(_countOnly ? "would go" : "went")} for being way off (English)" : "") +
            (FromPlan > 0 ? $", {FromPlan} videos done from the scan run without measuring again" : "") +
            (Rescanned > 0 ? $", {Rescanned} measured again because the video or a subtitle file changed since the scan" : "") +
            (SkippedCopies > 0 ? $", {SkippedCopies} copies of built-in subtitles taken as in sync without measuring" : "") +
            (BuiltInVideos > 0
                ? $"; built-in subtitles of {BuiltInVideos} videos: {BuiltInChecked} text tracks measured, {BuiltInGood} in sync, " +
                  $"{BuiltInFixed} off and {(_countOnly ? "would get" : "got")} a corrected .srt, {BuiltInCovered} off but a file in their language is in sync, " +
                  $"{BuiltInOff} off in a way a shift can't fix or left alone" + (BuiltInPicture > 0 ? $", {BuiltInPicture} picture tracks not readable" : "") +
                  (BuiltInNotKept > 0 ? $", {BuiltInNotKept} not measured (not a language you keep)" : "")
                : "") +
            (MarkedForFinder > 0 ? $"; {MarkedForFinder} videos with no subtitle in sync in a language {(_countOnly ? "would be" : "were")} marked for Find subtitles to look for a better one" : "") +
            (Failed > 0 ? $", {Failed} couldn't be read or changed" : "");
    }
}
