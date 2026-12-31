using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Subremover.Core;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;

namespace Emby.Subremover
{
    public enum Outcome
    {
        AlreadyDone,
        NothingToDo,
        WouldChange,
        Changed,
        Failed,

        /// <summary>Left alone: it failed "Stop trying a video after" runs in a row (Errors tab).</summary>
        SkippedAfterFailures,

        /// <summary>Left alone for now: not enough free disk space to rewrite it. Not a failure of the video.</summary>
        NoSpace,

        /// <summary>Moved or deleted while the run was going: nothing to do any more, and no failure.</summary>
        Gone,

        /// <summary>Its video file needs a change, but this run has changed as many as it may: a later run does it.</summary>
        OverLimit,

        /// <summary>Its media share went away while the run was going: done once it's back, or by the next run. Not a failure of the video.</summary>
        ShareAway
    }

    public class MediaProcessor
    {
        private const string TempSuffix = Leftovers.TempSuffix;

        private readonly FfmpegRunner _runner;
        private readonly ILibraryMonitor _libraryMonitor;
        private readonly IProviderManager _providerManager;
        private readonly IFileSystem _fileSystem;
        private readonly IJsonSerializer _json;
        private readonly ILogger _log;
        private readonly Tessdata _tessdata;
        private readonly SearchOcrStore _searchOcr;
        private readonly HashMatchedSubtitles _hashSubtitles;

        /// <summary>What this processor did (or would do in test mode) so far; one processor is made per run.</summary>
        public RunTotals Totals { get; } = new RunTotals();

        // Why each video that failed in this run failed, for the Errors tab. Several videos are checked at once.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _problems =
            new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private void NoteProblem(string path, string problem) => _problems[path] = problem;

        /// <summary>
        /// "OCR is the last resort": what Find subtitles looks for and has given up on, read once for this run. Null when
        /// Find subtitles isn't in use: then no OCR waits for it.
        /// </summary>
        public FindFirstInfo FindFirst { get; set; }

        /// <summary>"Max videos to change per run"; null when the run has none.</summary>
        public ChangeLimit Limit { get; set; }

        private bool LimitReached => Limit?.Reached == true;

        /// <summary>Why <paramref name="path"/> failed in this run, if it did; forgotten once taken.</summary>
        public string TakeProblem(string path) => _problems.TryRemove(path, out var p) ? p : null;

        private readonly OtherPluginRecord _otherPlugin;

        public MediaProcessor(FfmpegRunner runner, ILibraryMonitor libraryMonitor, IProviderManager providerManager,
            IFileSystem fileSystem, IJsonSerializer json, ILogger log, Tessdata tessdata, SearchOcrStore searchOcr = null,
            Func<ILogger, HashMatchedSubtitles> hashSubtitles = null, OtherPluginRecord otherPlugin = null)
        {
            _otherPlugin = otherPlugin;
            _hashSubtitles = hashSubtitles?.Invoke(log);
            _tessdata = tessdata;
            _searchOcr = searchOcr;
            _runner = runner;
            _libraryMonitor = libraryMonitor;
            _providerManager = providerManager;
            _fileSystem = fileSystem;
            _json = json;
            _log = log;
        }

        /// <summary>
        /// What a run really does to videos. With one Test mode of steps 2 and 3 on and the other off, the testing step's
        /// part is left out here (and only logged, from <see cref="FullSettingsFrom"/>). These settings also make the
        /// signature, so turning such a Test mode off later checks every video again.
        /// </summary>
        public static PlannerSettings SettingsFrom(PluginOptions o)
        {
            var s = FullSettingsFrom(o);
            if (!o.VideoStepsPartlyTest) return s;
            if (o.TracksTestOnly) s = WithoutRemoving(s);
            if (o.ExtractTestOnly)
            {
                s.ExtractTextSubtitles = false;
                s.RemoveExtractedFromVideo = false;
                s.GuessForFilesOnly = false;
            }
            if (o.OcrTestOnly)
            {
                s.OcrPictureSubtitles = false;
                s.OcrLastResort = false;
                s.OcrReplaceExisting = false;
                s.OcrRedoOlder = "";
            }
            return s;
        }

        /// <summary>Everything steps 2 and 3 would do with every Test mode off: what a test-only part is planned from.</summary>
        public static PlannerSettings FullSettingsFrom(PluginOptions o) => o.RunRemoveTracks ? SettingsWithRemoving(o) : WithoutRemoving(SettingsWithRemoving(o));

        // "Remove unwanted subtitle tracks from videos" is off: nothing that rewrites a video stays on. Languages are
        // still guessed, but only to name extracted files.
        private static PlannerSettings WithoutRemoving(PlannerSettings s)
        {
            s.LeaveVideoAlone = true;
            s.RemoveExtractedFromVideo = false;
            s.MakeRegularDefault = false;
            s.GuessForFilesOnly = s.GuessLanguages;
            s.FixWrongTags = false;
            s.RemoveUnknownWrongTags = false;
            s.CheckEveryTextSubtitle = false;
            return s;
        }

        private static PlannerSettings SettingsWithRemoving(PluginOptions o) => new PlannerSettings
        {
            KeepLanguages = PlannerSettings.ParseLanguages(o.KeepLanguages),
            KeepUndefined = o.KeepUndefined,
            KeepForcedAnyLanguage = o.KeepForcedAnyLanguage,
            RemoveHearingImpaired = o.RemoveHearingImpaired,
            RemoveHearingImpairedAlways = o.RemoveHearingImpairedAlways,
            RemoveCommentary = o.RemoveCommentary,
            ExtractTextSubtitles = o.ExtractTextSubtitles,
            RemoveExtractedFromVideo = o.ExtractTextSubtitles && o.RemoveExtractedFromVideo,
            OcrPictureSubtitles = o.OcrPictureSubtitles,
            OcrReplaceExisting = o.OcrExistingFile == ExistingOcrFile.Replace,
            OcrRedoOlder = o.OcrExistingFile == ExistingOcrFile.RedoIfMadeByAnOlderOcr ? OcrVersion.Current + "/" + o.OcrModel : "",
            MakeRegularDefault = o.MakeRegularDefault,
            MarkDefaultInName = o.MarkDefaultInName,
            GuessLanguages = o.GuessLanguages,
            GuessForFilesOnly = o.GuessLanguages && o.GuessForFilesOnly,
            FixWrongTags = o.WrongLanguageTags == WrongLanguageTags.FixTheTag,
            RemoveUnknownWrongTags = o.WrongLanguageTags == WrongLanguageTags.FixTheTag && o.RemoveWrongTagsLeftUndefined,
            CheckEveryTextSubtitle = o.WrongLanguageTags == WrongLanguageTags.FixTheTag && o.CheckEveryTextSubtitle,
            PreferExistingFiles = o.PreferExistingFiles,
            OcrLastResort = o.OcrPictureSubtitles && o.OcrLastResort,
            DefaultLanguage = string.IsNullOrWhiteSpace(o.DefaultLanguage) ? null : Languages.Normalize(o.DefaultLanguage),
            DefaultLanguageFallbacks = o.DefaultLanguageOrder().Skip(1).ToList()
        };

        /// <summary>Checks and, when needed, changes one video.</summary>
        public async Task<Outcome> Process(BaseItem item, PluginOptions options, SubremoverState state, StateStore store, CancellationToken ct)
        {
            var video = await Check(item, options, state, store, ct).ConfigureAwait(false);
            return await Change(video, options, state, store, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Reads a video and decides what to do with it. Several videos may be checked at once: it only reads the shared
        /// state, under its lock (a video with nothing to do is noted as done).
        /// </summary>
        public async Task<Checked> Check(BaseItem item, PluginOptions options, SubremoverState state, StateStore store, CancellationToken ct)
        {
            var path = item.Path;
            bool restored;
            lock (state) restored = state.IsRestored(path);
            if (restored)
            {
                _log.Debug("SubRemover: {0} was restored from its backup, leaving it alone", path);
                return Checked.Finished(Outcome.AlreadyDone);
            }

            var stamp = FileStamp.Of(path);
            RecheckOcrWait(path, options, state, stamp);
            bool alreadyDone;
            lock (state) alreadyDone = state.Processed.TryGetValue(path, out var done) && done.Matches(stamp);
            if (alreadyDone) return Checked.Finished(Outcome.AlreadyDone);

            bool skip;
            int failedRuns;
            lock (state)
            {
                skip = FailedVideos.ShouldSkip(state, path, stamp, options.MaxFailedAttempts);
                failedRuns = skip ? state.Failures[path].Count : 0;
            }
            if (skip)
            {
                // One pre-built string: paths may contain braces.
                _log.Info($"SubRemover: skipping {path}: it failed {failedRuns} runs in a row (Stop trying a video after: {options.MaxFailedAttempts}). " +
                          "Retry it on the Errors tab; it's also tried again if the file changes.");
                return Checked.Finished(Outcome.SkippedAfterFailures);
            }

            // Known from an earlier run to need a change to the video file, and this run may change no more: not read again
            // (over the network that takes a while, every night, for each video that waits).
            if (LimitReached)
            {
                bool stillWaits;
                lock (state) stillWaits = state.WaitingForChange.TryGetValue(path, out var noted) && noted.Matches(stamp);
                if (stillWaits) return Checked.Finished(Outcome.OverLimit);
            }

            var before = await Probe(path, ct).ConfigureAwait(false);
            if (before == null) return Checked.Finished(Outcome.Failed);

            // What the run does, and (with one Test mode of steps 2 and 3 on) everything it would do, to log the rest.
            var settings = SettingsFrom(options);
            var full = options.VideoStepsPartlyTest ? FullSettingsFrom(options) : settings;
            // A guess only for file names is no use when nothing is extracted, and reading the video costs time. Guessed
            // as for every step, so the part that only tests is logged as it would really be done.
            var rules = new GuessRules
            {
                GuessUntagged = options.GuessLanguages && (!full.GuessForFilesOnly || options.ExtractTextSubtitles),
                UntaggedFilesOnly = full.GuessForFilesOnly,
                FixWrongTags = full.FixWrongTags,
                RemoveUnknownWrongTags = full.RemoveUnknownWrongTags,
                CheckEveryTextSubtitle = full.CheckEveryTextSubtitle
            };
            // Counted into the run's totals when the video takes its turn (Change), not now: videos are checked ahead,
            // and one that the run never reaches (limit, stop) must not be counted.
            var guessed = new RunTotals();
            if (rules.GuessUntagged || rules.FixWrongTags)
                await GuessLanguages(path, before, full, rules, guessed, ct).ConfigureAwait(false);

            var redoOlder = options.OcrExistingFile == ExistingOcrFile.RedoIfMadeByAnOlderOcr && _searchOcr != null;
            var searchRecords = redoOlder ? _searchOcr.Load() : new System.Collections.Generic.List<SearchOcrRecord>();
            // Current if a run made it with today's OCR, or the subtitle search saved today's OCR into it.
            bool OcrFileIsCurrent(string f) =>
                state.OcrFileIsCurrent(f, options.OcrModel)
                || searchRecords.Any(r => string.Equals(r.FilePath, f, StringComparison.OrdinalIgnoreCase) && OcrVersion.IsCurrent(r, options.OcrModel));
            SubtitlePlan MakePlan(PlannerSettings settings)
            {
                SubtitlePlan made;
                // Outside the lock: it lists the video's folder.
                DateTime? waitingSince;
                lock (state) waitingSince = state.OcrWaiting.TryGetValue(path, out var w) ? w.SinceUtc : (DateTime?)null;
                var holds = settings.OcrLastResort
                    ? OcrLastResort.Holds(path, before, OcrLastResort.FileNamesNextTo(path), FindFirst, item is Movie || item is Episode, waitingSince)
                    : null;
                lock (state)
                {
                    var existing = options.PreferExistingFiles ? ExistingSubtitles.Find(path, state.MadeFileSet()) : null;
                    made = SubtitlePlanner.Plan(before, settings, path, existing, OcrFileIsCurrent, holds);
                }

                // Files Emby saved from the subtitle search, made by an older OCR: redone in place, like our own OCR files.
                if (redoOlder && settings.OcrPictureSubtitles)
                    made.Ocr.AddRange(SearchOcrRedo.Jobs(path, before, searchRecords, options.OcrModel)
                        .Where(j => !made.Ocr.Any(o => string.Equals(o.OutputPath, j.OutputPath, StringComparison.OrdinalIgnoreCase))));
                return made;
            }
            var plan = MakePlan(settings);
            // Everything, with the part a Test mode leaves out: only logged.
            var whole = options.VideoStepsPartlyTest ? MakePlan(full) : plan;

            // The video is about to be rewritten: the last chance for a perfect (hash) match. A download is planned with.
            // Not once the limit is reached: then nothing is rewritten in this run.
            if (whole.NeedsRemux && !LimitReached && options.DownloadHashMatchedSubtitles && _hashSubtitles != null && IsOriginal(path, state)
                && !_hashSubtitles.AlreadyChecked(path))
            {
                var languages = HashMatchedSubtitles.LanguagesToSearch(settings.KeepLanguages,
                    before.streams.Where(s => s.IsSubtitle && SubtitlePlanner.IsTextCodec(s.codec_name)).Select(s => s.Language),
                    ExistingSubtitles.Find(path, new string[0]).Keys);
                // Test mode for steps 3 to 5 only logs it, unless its subtitle files exception is on: then the subtitles
                // come down now, while the video is still the original, so a later real run can't miss them.
                var mode = options.ChangesSubtitleFiles ? HashMode.Download : HashMode.LogOnly;
                var lookup = await _hashSubtitles.Lookup(item, languages, mode, ct, options.HashDownloadsPerDay).ConfigureAwait(false);
                if (lookup.Check == HashCheck.TryLater) return new Checked { Outcome = Outcome.NothingToDo, Guessed = guessed };
                if (lookup.Downloaded.Count > 0)
                {
                    plan = MakePlan(settings);
                    whole = options.VideoStepsPartlyTest ? MakePlan(full) : plan;
                }
            }

            // Noted now, also for a video that is changed below: its OCR still follows once Find subtitles found nothing.
            // A video that waited before keeps the time it began to wait. OCR that only tests waits the same way.
            var waiting = whole.OcrWaitingLanguages();
            lock (state)
            {
                if (waiting.Count == 0) state.OcrWaiting.Remove(path);
                else
                    state.OcrWaiting[path] = new OcrWaitingVideo
                    {
                        Languages = waiting,
                        SinceUtc = state.OcrWaiting.TryGetValue(path, out var was) ? was.SinceUtc : DateTime.UtcNow,
                        Stamp = stamp
                    };
            }

            // One pre-built string: paths may contain braces.
            var tested = options.VideoStepsPartlyTest ? DescribeTestedPart(path, whole, options) : null;
            if (!plan.NeedsRemux) lock (state) state.WaitingForChange.Remove(path);
            if (!plan.HasWork)
            {
                if (whole.OcrHeld.Count > 0) _log.Info("SubRemover: {0}", DescribeHeld(path, whole));
                if (tested != null) _log.Info(tested);
                else if (whole.OcrHeld.Count == 0) _log.Debug("SubRemover: nothing to do for {0}", path);
                // Marked done also when a part only tested: the settings signature changes when that Test mode goes off,
                // and every video is checked again then.
                if (!options.VideoStepsTestOnly)
                {
                    lock (state)
                    {
                        state.Processed[path] = stamp;
                        store.Save(state);
                    }
                }
                return new Checked { Outcome = tested != null ? Outcome.WouldChange : Outcome.NothingToDo, Guessed = guessed };
            }

            // One that will be left for a later run gets its own line instead (LeaveForLater).
            if (!plan.NeedsRemux || !LimitReached) LogPlan(path, plan, options.VideoStepsTestOnly);
            if (tested != null) _log.Info(tested);
            if (options.VideoStepsTestOnly) return new Checked { Outcome = Outcome.WouldChange, Plan = plan, Guessed = guessed };
            return new Checked { Item = item, Path = path, Before = before, Plan = plan, Guessed = guessed, Stamp = stamp };
        }

        /// <summary>
        /// "OCR is the last resort": a video whose OCR waited for Find subtitles is looked at again, without reading the
        /// video. Once Find subtitles has found nothing (or no longer looks), its "already done" mark comes off, so it is
        /// planned again and OCR runs.
        /// </summary>
        private void RecheckOcrWait(string path, PluginOptions options, SubremoverState state, FileStamp stamp)
        {
            OcrWaitingVideo waiting;
            lock (state)
            {
                if (!state.OcrWaiting.TryGetValue(path, out waiting)) return;
                // Another file is at this path now (a better copy, say). Find subtitles starts again with it, and so
                // does the wait: its note is made anew when the video is planned, which a changed video always is.
                if (waiting.Stamp != null && stamp != null && !waiting.Stamp.Matches(stamp))
                {
                    state.OcrWaiting.Remove(path);
                    return;
                }
            }
            var result = options.OcrPictureSubtitles && options.OcrLastResort
                ? OcrLastResort.Recheck(path, waiting.Languages, OcrLastResort.FileNamesNextTo(path), FindFirst, waiting.SinceUtc)
                : OcrWait.Release;
            if (result == OcrWait.StillWaiting) return;
            lock (state)
            {
                // Released: the note stays until the video is planned again, which needs the time it began to wait.
                if (result == OcrWait.Found) state.OcrWaiting.Remove(path);
                else state.Processed.Remove(path);
            }
            // One pre-built string: paths may contain braces.
            var languages = string.Join(", ", waiting.Languages);
            _log.Info(result == OcrWait.Found
                ? $"SubRemover: {path}: a text subtitle file is there now ({languages}), so no OCR is needed"
                : $"SubRemover: {path}: Find subtitles has no subtitle for it ({languages}), so OCR takes over");
        }

        /// <summary>
        /// With one Test mode of steps 2 and 3 on: what its step would have done to this video and didn't, as one log
        /// line. Null when it would have done nothing.
        /// </summary>
        internal static string DescribeTestedPart(string path, SubtitlePlan whole, PluginOptions options)
        {
            string Streams(IEnumerable<ProbeStream> s) => string.Join(", ", s.Select(x => x.Describe()));
            string Files<T>(IEnumerable<T> jobs, Func<T, ProbeStream> stream, Func<T, string> output) =>
                string.Join(", ", jobs.Select(j => stream(j).Describe() + " -> " + Path.GetFileName(output(j))));
            var lines = new List<string>();
            if (options.TracksTestOnly)
            {
                if (whole.Remove.Count > 0) lines.Add("remove:  " + Streams(whole.Remove));
                else if (whole.NeedsRemux) lines.Add("rewrite: default track or language tags would change");
            }
            if (options.ExtractTestOnly && whole.Extract.Count > 0) lines.Add("extract: " + Files(whole.Extract, j => j.Stream, j => j.OutputPath));
            if (options.OcrTestOnly && whole.Ocr.Count > 0) lines.Add("ocr:     " + Files(whole.Ocr, j => j.Stream, j => j.OutputPath));
            if (lines.Count == 0) return null;
            var which = new List<string>();
            if (options.TracksTestOnly || (options.ExtractTestOnly && options.RunRemoveTracks)) which.Add("step 2");
            if (options.OcrTestOnly || (options.ExtractTestOnly && !options.RunRemoveTracks)) which.Add("steps 3 to 5");
            return $"SubRemover [TEST MODE for {string.Join(" and ", which)} - not done] {path}" + string.Concat(lines.Select(l => "\n    " + l));
        }

        internal static string DescribeHeld(string path, SubtitlePlan plan)
        {
            string Tracks(OcrHold why) => string.Join(", ", plan.OcrHeld.Where(h => h.Why == why).Select(h => h.Stream.Describe()));
            var there = Tracks(OcrHold.TextFileThere);
            var wait = Tracks(OcrHold.WaitingForFind);
            return path + ": no OCR " +
                   (there.Length > 0 ? "for " + there + " (a text subtitle file in that language is already there)" : "") +
                   (there.Length > 0 && wait.Length > 0 ? "; none yet " : wait.Length > 0 ? "yet " : "") +
                   (wait.Length > 0 ? "for " + wait + " (Find subtitles looks first; OCR follows if it finds nothing)" : "");
        }

        /// <summary>
        /// Changes a checked video: extract, OCR, rewrite. One video at a time (the run calls it in turn), while the next
        /// videos are being checked.
        /// </summary>
        public async Task<Outcome> Change(Checked video, PluginOptions options, SubremoverState state, StateStore store, CancellationToken ct)
        {
            lock (Totals)
            {
                if (video.Guessed != null) Totals.Add(video.Guessed);
                // Test mode: what the plan would do.
                if (video.Outcome == Outcome.WouldChange && video.Plan != null) Totals.AddPlan(video.Plan);
            }
            if (video.Outcome != null) return video.Outcome.Value;
            var path = video.Path;
            // Its turn now. Should this fail, the next run looks at it anew.
            lock (state) state.WaitingForChange.Remove(path);

            // AudioRemover rewrites videos the same way; two rewrites of one file at once would lose one of them.
            if (OtherToolIsWorkingOn(path))
            {
                _log.Info("SubRemover: AudioRemover is changing {0} right now; leaving it for the next run", path);
                return Outcome.NothingToDo;
            }

            // The plan was made for the file as it was checked. A new copy put in its place since (Radarr, a new rip)
            // needs a plan of its own: the next run makes it.
            var now = video.Stamp != null ? FileStamp.OrNull(path) : null;
            if (video.Stamp != null && now == null)
            {
                // Not there at all: its share went away since the check (the run then does it later), or it was moved.
                NoteProblem(path, "the file couldn't be reached any more when its turn came");
                return Outcome.Failed;
            }
            if (video.Stamp != null && !video.Stamp.Matches(now))
            {
                _log.Info("SubRemover: {0} changed after it was checked (replaced by a new copy?); leaving it for the next run", path);
                return Outcome.NothingToDo;
            }

            // A video that an earlier swap left without its file (the share went away in between) comes first.
            foreach (var line in Leftovers.PutBackMissing(state)) _log.Warn("SubRemover: " + line);

            lock (state)
            {
                state.InProgress = path;
                store.Save(state);
            }
            try
            {
                return await Apply(video.Item, path, video.Before, video.Plan, options, state, store, ct, video.Stamp).ConfigureAwait(false);
            }
            finally
            {
                // Catches temp files from any step that was cancelled or failed part-way.
                foreach (var file in Leftovers.Clean(path)) _log.Debug("SubRemover: deleted leftover {0}", file);
                // With the share away nothing could be tidied up: noted still, so it's done once the share is back.
                var reached = Directory.Exists(Path.GetDirectoryName(path));
                lock (state)
                {
                    if (reached) state.InProgress = null;
                    store.Save(state);
                }
            }
        }

        /// <summary>
        /// "Max videos to change per run" is reached: notes that this video still needs its change, so later runs don't
        /// read it again before it is its turn. Nothing of the plan is done: its subtitle files belong with the change.
        /// </summary>
        public Outcome LeaveForLater(Checked video, PluginOptions options, SubremoverState state, StateStore store)
        {
            // Already noted by an earlier run.
            if (video.Outcome == Outcome.OverLimit) return Outcome.OverLimit;
            // Test mode has no path or stamp here: it notes nothing.
            if (!options.VideoStepsTestOnly && video.Path != null && video.Stamp != null)
            {
                lock (state)
                {
                    state.WaitingForChange[video.Path] = video.Stamp;
                    store.Save(state);
                }
                // One pre-built string: paths may contain braces.
                _log.Info($"SubRemover: {video.Path} needs a change to the video file; left for a later run (this run already changed {Limit?.Max})");
            }
            return Outcome.OverLimit;
        }

        /// <summary>What checking a video found: either the outcome already, or the plan to apply.</summary>
        public sealed class Checked
        {
            public Outcome? Outcome { get; set; }
            public BaseItem Item { get; set; }
            public string Path { get; set; }
            public ProbeResult Before { get; set; }
            public SubtitlePlan Plan { get; set; }

            /// <summary>What reading the subtitle text found (languages guessed, wrong tags, SDH), for the run's totals.</summary>
            public RunTotals Guessed { get; set; }

            /// <summary>The video's size and date when it was checked: a file replaced since is left for the next run.</summary>
            public FileStamp Stamp { get; set; }

            /// <summary>The video file itself would be rewritten, not only subtitle files saved next to it.</summary>
            public bool RewritesVideo => Plan?.NeedsRemux == true;

            public static Checked Finished(Outcome outcome) => new Checked { Outcome = outcome };
        }

        /// <summary>
        /// AudioRemover's temporary file next to the video, still being written: it's rewriting that video at this moment.
        /// One left behind by a crash stops being written to, so it doesn't block the video for good.
        /// </summary>
        internal static bool OtherToolIsWorkingOn(string path, DateTime? nowUtc = null)
        {
            var temp = new FileInfo(path + ".audioremover-tmp");
            return temp.Exists && (nowUtc ?? DateTime.UtcNow) - temp.LastWriteTimeUtc < TimeSpan.FromMinutes(10);
        }

        /// <summary>
        /// Not yet rewritten by SubRemover (no backup of it) or AudioRemover (no backup beside it): its hash is still the
        /// one subtitle sites know. Videos changed before hashes were kept are passed over.
        /// </summary>
        private bool IsOriginal(string path, SubremoverState state)
        {
            lock (state)
            {
                // A backup made before 1.0.8 has no record of the rewritten file: the video then counts as changed.
                var stamp = MovedVideos.StampOrNull(path);
                if (BackupLedger.For(state, path).Any(b => b.Result == null || BackupLedger.IsOurOutput(b, stamp))) return false;
            }
            // With a backup folder there's nothing next to the video; AudioRemover's record tells.
            return !File.Exists(path + ".audioremover.bak") && _otherPlugin?.Wrote(path, MovedVideos.StampOrNull(path)) != true;
        }

        private async Task<Outcome> Apply(BaseItem item, string path, ProbeResult before, SubtitlePlan plan, PluginOptions options,
            SubremoverState state, StateStore store, CancellationToken ct, FileStamp checkedStamp = null)
        {
            // Before anything is written: is there room for the new file (and the backup copy)? A full disk leaves the
            // video alone until a later run; it doesn't count as a failure of the video.
            if (plan.NeedsRemux)
            {
                bool keepsBackup;
                lock (state) keepsBackup = BackupLedger.OriginalOf(state, path, MovedVideos.StampOrNull(path), File.Exists, out _, _otherPlugin) != null;
                var noRoom = FreeSpace.ProblemFor(path, options.BackupMode, options.BackupFolder, keepsBackup, (long)options.KeepFreeGb << 30);
                if (noRoom != null)
                {
                    _log.Warn($"SubRemover: left {path} unchanged: {noRoom}. It is tried again in the next run.");
                    return Outcome.NoSpace;
                }
            }

            // What was made next to the video, for the backup's note in the restore list.
            var made = new List<MadeFile>();
            foreach (var job in plan.Extract)
            {
                bool ours;
                lock (state) ours = state.MadeFileSet().Contains(job.OutputPath);
                NowWorking.VideoStep(path, "Saving a subtitle from");
                var extracted = await Extract(path, job, before.FrameCountsAreCurrent, ours, ct).ConfigureAwait(false);
                if (extracted == ExtractOutcome.Failed) return Outcome.Failed;
                if (extracted == ExtractOutcome.KeepTrackInVideo && plan.Remove.Remove(job.Stream)) plan.Keep.Add(job.Stream);
                if (extracted == ExtractOutcome.Done || extracted == ExtractOutcome.KeptExisting)
                    made.Add(new MadeFile { Path = job.OutputPath });
                // Only a file SubRemover wrote is an exact copy of the track: one that was already there (downloaded, or
                // another tool's) may be for another release, so it must still be measured and may be deleted.
                if (extracted == ExtractOutcome.Done)
                    lock (state) state.MadeFileSet().Add(job.OutputPath);
            }

            // OCR before the remux: the stream indexes in the plan belong to the original file.
            var ocrFailed = false;
            foreach (var job in plan.Ocr)
            {
                job.Models = options.OcrModel;
                NowWorking.VideoStep(path, "Reading picture subtitles (OCR) of");
                var problem = await SubtitleOcr.Run(_runner, _tessdata, path, job, ct).ConfigureAwait(false);
                if (problem == null)
                {
                    _log.Info("SubRemover: OCR {0} -> {1}", job.Stream.Describe(), job.OutputPath);
                    lock (Totals) Totals.AddOcr(job.OutputPath);
                    WorkDone.Add(WorkDone.OcrFiles, 1, job.OutputPath, "made from " + job.Stream.Describe());
                    made.Add(new MadeFile { Path = job.OutputPath, Ocr = true });
                    if (job.SearchRecord != null)
                    {
                        // Still Emby's file (it shows up as a downloaded subtitle); only its record changes.
                        var redone = job.SearchRecord;
                        var text = File.ReadAllText(job.OutputPath);
                        _searchOcr.Update(list =>
                        {
                            foreach (var r in list.Where(r => string.Equals(r.VideoPath, redone.VideoPath, StringComparison.OrdinalIgnoreCase) && r.StreamIndex == redone.StreamIndex))
                            {
                                var fresh = OcrVersion.Record(job.Models);
                                r.Version = fresh.Version; r.Model = fresh.Model; r.MadeUtc = fresh.MadeUtc;
                                r.TextHash = OcrVersion.TextHash(text);
                                r.FilePath = job.OutputPath;
                            }
                        });
                    }
                    else
                    {
                        lock (state)
                        {
                            state.MadeFileSet().Add(job.OutputPath);
                            state.OcrFiles[job.OutputPath] = OcrVersion.Record(job.Models);
                        }
                    }
                }
                else
                {
                    _log.Warn("SubRemover: OCR of {0} in {1} failed: {2}. Will retry next run.", job.Stream.Describe(), path, problem);
                    NoteProblem(path, $"OCR of {job.Stream.Describe()} failed: {problem}");
                    ocrFailed = true;
                    lock (Totals) Totals.OcrFailed++;
                }
            }

            if (plan.NeedsRemux)
            {
                var notes = BackupNotes.Describe(path, plan, made, options.OcrModel);
                NowWorking.VideoStep(path, plan.Remove.Count > 0 ? "Removing subtitles from" : "Rewriting");
                if (!await RemuxAndSwap(path, before, plan, options, state, notes, ct, checkedStamp, store).ConfigureAwait(false)) return Outcome.Failed;
                lock (Totals) Totals.AddRemux(plan);
                WorkDone.Add(WorkDone.VideosRewritten);
                WorkDone.Add(WorkDone.TracksRemoved, plan.Remove.Count, path, string.Join(", ", plan.Remove.Select(s => s.Describe())));
            }

            lock (state)
            {
                // Our own rewrite changed the file: a video whose OCR waits is still the same video.
                var now = FileStamp.Of(path);
                if (state.OcrWaiting.TryGetValue(path, out var waits)) waits.Stamp = now;
                if (!ocrFailed)
                {
                    state.Processed[path] = now;
                    store.Save(state);
                }
            }

            _providerManager.QueueRefresh(item.InternalId, new MetadataRefreshOptions(_fileSystem)
            {
                MetadataRefreshMode = MetadataRefreshMode.Default,
                ReplaceAllMetadata = false
            }, RefreshPriority.Normal);

            return ocrFailed ? Outcome.Failed : Outcome.Changed;
        }

        private async Task GuessLanguages(string path, ProbeResult probe, PlannerSettings settings, GuessRules rules, RunTotals found, CancellationToken ct)
        {
            var readings = await SubtitleLanguageGuessing.Run(_runner, path, probe, ct, rules, s => SubtitlePlanner.MightKeep(s, settings))
                .ConfigureAwait(false);
            foreach (var r in readings)
            {
                var guess = r.Guess;
                var sdh = guess.SdhReason != null ? $"; looks like SDH ({guess.SdhReason})" : "";
                var onlyFiles = rules.UntaggedFilesOnly ? ". Only used to name its extracted file; the track stays as it is" : "";
                var wrongTagOutcome = !rules.FixWrongTags
                    ? ". Left as tagged (Subtitles tagged with the wrong language: Leave them); only used to name its extracted file"
                    : guess.Language != null ? ". The tag is fixed" : r.Stream.RemoveAsWrongTag ? ". It gets no language and is removed" : ", so it gets no language";
                if (guess.SdhReason != null) found.SdhSpotted++;
                // One pre-built strings: paths may contain braces.
                if (r.Tag == "und")
                {
                    if (guess.Language != null) found.LanguagesGuessed++;
                    _log.Info(guess.Language != null
                        ? $"SubRemover: {path} track #{r.Stream.index} has no language set; guessed {Languages.NameOf(guess.Language)} ({guess.Reason}){sdh}{onlyFiles}"
                        : $"SubRemover: {path} track #{r.Stream.index} has no language set and stays that way: {guess.Reason}{sdh}");
                }
                else if (r.WrongTag)
                {
                    found.WrongTags++;
                    if (rules.FixWrongTags) found.WrongTagsFixed++;
                    _log.Info(guess.Language != null
                        ? $"SubRemover: {path} track #{r.Stream.index} is tagged {Languages.NameOf(r.Tag)} but reads as {Languages.NameOf(guess.Language)} ({guess.Reason}){sdh}{wrongTagOutcome}"
                        : $"SubRemover: {path} track #{r.Stream.index} is tagged {Languages.NameOf(r.Tag)} but its text isn't {Languages.NameOf(r.Tag)} " +
                          $"({guess.Hits[r.Tag]} of {guess.Words} words are common {Languages.NameOf(r.Tag)} words); its language is unknown{sdh}" +
                          (rules.FixWrongTags ? wrongTagOutcome : ". Left as tagged (Subtitles tagged with the wrong language: Leave them); it gets no extracted file"));
                }
                else if (guess.SdhReason != null)
                {
                    _log.Info($"SubRemover: {path} track #{r.Stream.index} ({Languages.NameOf(r.Tag)}) shares its language with another track{sdh}");
                }
                else
                {
                    _log.Debug($"SubRemover: {path} track #{r.Stream.index} shares its language with another track; its text agrees with its tag ({guess.Language ?? "can't tell: " + guess.Reason})");
                }
            }
        }

        // Logged as one pre-built string: paths and titles may contain braces that would break format placeholders.
        private void LogPlan(string path, SubtitlePlan plan, bool dryRun) => _log.Info(DescribePlan(path, plan, dryRun));

        internal static string DescribePlan(string path, SubtitlePlan plan, bool dryRun)
        {
            string Streams(System.Collections.Generic.IEnumerable<ProbeStream> s) => s.Any() ? string.Join(", ", s.Select(x => x.Describe())) : "none";
            string Files(System.Collections.Generic.IEnumerable<(ProbeStream Stream, string Output)> jobs) =>
                jobs.Any() ? string.Join(", ", jobs.Select(j => j.Stream.Describe() + " -> " + Path.GetFileName(j.Output))) : "none";

            return "SubRemover " + (dryRun ? "[TEST MODE - no changes] " : "") + path +
                   "\n    keep:    " + Streams(plan.Keep) +
                   "\n    remove:  " + Streams(plan.Remove) +
                   "\n    extract: " + Files(plan.Extract.Select(e => (e.Stream, e.OutputPath))) +
                   "\n    ocr:     " + Files(plan.Ocr.Select(e => (e.Stream, e.OutputPath))) +
                   (plan.OcrHeld.Any(h => h.Why == OcrHold.TextFileThere)
                       ? "\n    no ocr:  " + Streams(plan.OcrHeld.Where(h => h.Why == OcrHold.TextFileThere).Select(h => h.Stream)) + " (a text subtitle file in that language is already there)" : "") +
                   (plan.OcrHeld.Any(h => h.Why == OcrHold.WaitingForFind)
                       ? "\n    ocr later: " + Streams(plan.OcrHeld.Where(h => h.Why == OcrHold.WaitingForFind).Select(h => h.Stream)) + " (Find subtitles looks first; OCR follows if it finds nothing)" : "") +
                   (plan.NewDefault != null ? "\n    default: " + plan.NewDefault.Describe() : "") +
                   (plan.LeftToExistingFiles.Count > 0
                       ? "\n    existing: " + string.Join(", ", plan.LeftToExistingFiles.Select(kv => kv.Key + " -> " + kv.Value)) +
                         " (no file of ours in that language" + (plan.ClearDefault.Count > 0 ? "; default flag off " + Streams(plan.ClearDefault) : "") +
                         (plan.DefaultStaysOn.Count > 0 ? "; default flag stays on " + Streams(plan.DefaultStaysOn) + ": MP4 always keeps one subtitle on" : "") + ")"
                       : "") +
                   (plan.LanguageChanges().Count > 0 ? "\n    language: " + Streams(plan.Keep.Where(s => s.LanguageGuessed)) + " written into the video" : "");
        }

        /// <summary>How long the "does the picture end there" ffprobe may take: a damaged file can keep it reading for minutes.</summary>
        private static readonly TimeSpan MediaEndsByLimit = TimeSpan.FromMinutes(2);

        /// <summary>A rewrite that has read and written nothing for this long is stuck (hung share or file): stopped, the video failed.</summary>
        internal static readonly TimeSpan RewriteStall = TimeSpan.FromMinutes(10);

        /// <summary>The same for extracting a subtitle. Longer: where the reads can't be seen (not Windows or Linux), only the
        /// file's size says whether ffmpeg gets on, and it often stays at 0 bytes until the end.</summary>
        internal static readonly TimeSpan ExtractStall = TimeSpan.FromMinutes(30);

        // Do the original's video and audio end where the new file ends? Null when ffprobe can't say (errors, no packets,
        // too slow); only a clear true lets a shorter file pass.
        private bool? MediaEndsBy(string path, ISet<int> media, double newEndSeconds, CancellationToken ct)
        {
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(MediaEndsByLimit);
                try
                {
                    var result = _runner.RunFfprobe(RemuxVerifier.PacketsFromArgs(path, newEndSeconds), limit.Token).GetAwaiter().GetResult();
                    if (!result.Success) return null;
                    var ends = RemuxVerifier.MediaEndsBy(result.StdOut, result.StdErr, media, newEndSeconds);
                    if (ends == true) _log.Info("SubRemover: {0}: the new file is shorter, but the original's picture and sound end there too (a removed subtitle ran on past them, or the file's header gives more than it holds), so nothing is lost", path);
                    return ends;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { return null; }
            }
        }

        /// <summary>The last video or audio packet near <paramref name="seconds"/>; Read is false when ffprobe couldn't say.</summary>
        private (bool Read, double? Last) Tail(string path, ISet<int> media, double seconds, CancellationToken ct)
        {
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(MediaEndsByLimit);
                try
                {
                    var result = _runner.RunFfprobe(RemuxVerifier.PacketsFromArgs(path, seconds), limit.Token).GetAwaiter().GetResult();
                    if (!result.Success || !string.IsNullOrWhiteSpace(result.StdErr)) return (false, null);
                    return (true, RemuxVerifier.LastMediaPacket(result.StdOut, media));
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (false, null); }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { return (false, null); }
            }
        }

        /// <summary>The new file's picture and sound reach the length its header gives (see <see cref="RemuxVerifier.CheckNewFileWhole"/>).</summary>
        private string CheckNewTail(string temp, ISet<int> newMedia, double newLength, Func<bool?> sameAsOriginal, CancellationToken ct)
        {
            var tail = Tail(temp, newMedia, newLength, ct);
            return RemuxVerifier.CheckNewFileWhole(newLength, tail.Read, tail.Last, sameAsOriginal);
        }

        private async Task<ProbeResult> Probe(string path, CancellationToken ct)
        {
            var result = await _runner.RunFfprobe(FfmpegArgs.Probe(path), ct).ConfigureAwait(false);
            if (!result.Success)
            {
                _log.Error("SubRemover: ffprobe failed for {0} (exit {1}): {2}", path, result.ExitCode, result.StdErr);
                NoteProblem(path, $"ffprobe couldn't read the file (exit {result.ExitCode}): {result.StdErr}");
                return null;
            }
            try
            {
                return _json.DeserializeFromString<ProbeResult>(result.StdOut);
            }
            catch (Exception ex)
            {
                _log.ErrorException("SubRemover: could not read ffprobe output for {0}", ex, path);
                NoteProblem(path, "couldn't read ffprobe's output: " + ex.Message);
                return null;
            }
        }

        private enum ExtractOutcome
        {
            Done,
            /// <summary>A complete file was already there: the track can go, but SubRemover didn't write that file.</summary>
            KeptExisting,
            Failed,
            KeepTrackInVideo
        }

        private async Task<ExtractOutcome> Extract(string videoPath, ExtractJob job, bool compareCount, bool existingIsOurs, CancellationToken ct)
        {
            var isAss = !job.ConvertToSrt;
            if (File.Exists(job.OutputPath))
            {
                // Someone else's file, or one cut short earlier: it never replaces the embedded track unless it's complete.
                var existingProblem = OutputChecks.CheckSubtitleFile(job.OutputPath, job.Stream, isAss, compareCount);
                // Someone else's file can only stand in for the track when it could be compared with the track's statistics.
                if (existingProblem == null && !existingIsOurs && !OutputChecks.HasStatistics(job.Stream))
                    existingProblem = "it can't be checked against the track (the video has no statistics for it)";
                if (existingProblem == null)
                {
                    _log.Info("SubRemover: {0} already exists and looks complete, not overwriting", job.OutputPath);
                    return existingIsOurs ? ExtractOutcome.Done : ExtractOutcome.KeptExisting;
                }
                _log.Warn("SubRemover: existing {0} looks incomplete ({1}). Leaving that file alone and keeping {2} in the video.",
                    job.OutputPath, existingProblem, job.Stream.Describe());
                return ExtractOutcome.KeepTrackInVideo;
            }

            var temp = job.OutputPath + TempSuffix;
            var result = await _runner.RunFfmpeg(FfmpegArgs.Extract(videoPath, job.Stream.index, temp, job.ConvertToSrt), ct, null, temp, ExtractStall).ConfigureAwait(false);
            var problem = !result.Success
                ? $"ffmpeg exit {result.ExitCode}: {result.StdErr}"
                : OutputChecks.TruncationMessage(result.StdErr) ?? OutputChecks.CheckSubtitleFile(temp, job.Stream, isAss, compareCount);

            if (problem == null)
            {
                File.Move(temp, job.OutputPath);
                _log.Info("SubRemover: extracted {0} -> {1}", job.Stream.Describe(), job.OutputPath);
                lock (Totals) Totals.AddExtracted(job.OutputPath);
                return ExtractOutcome.Done;
            }

            _log.Error("SubRemover: extracting {0} from {1} failed ({2}). Video left unchanged.", job.Stream.Describe(), videoPath, problem);
            NoteProblem(videoPath, $"extracting {job.Stream.Describe()} failed: {problem}");
            TryDelete(temp);
            return ExtractOutcome.Failed;
        }

        private async Task<bool> RemuxAndSwap(string path, ProbeResult before, SubtitlePlan plan, PluginOptions options, SubremoverState state,
            List<string> notes, CancellationToken ct, FileStamp checkedStamp = null, StateStore store = null)
        {
            var muxer = FfmpegArgs.MuxerFor(path);
            if (muxer == null)
            {
                _log.Warn("SubRemover: unsupported container for {0}, skipping", path);
                NoteProblem(path, "unsupported container");
                return false;
            }

            var temp = path + TempSuffix;
            TryDelete(temp);
            var beforeBytes = new FileInfo(path).Length;
            // Streams ffmpeg writes anew or can't copy into the same kind of file; to every index below they count as left out.
            var leftOut = FfmpegArgs.LeftOutOfCopy(before, muxer);
            var removedIndexes = plan.Remove.Select(s => s.index).Concat(leftOut).Distinct().ToList();
            var attach = new List<FfmpegArgs.Attachment>();
            _libraryMonitor.ReportFileSystemChangeBeginning(path);
            try
            {
                var keptAttachments = before.streams.Count(st => st.codec_type == "attachment");
                foreach (var pic in before.streams.Where(st => leftOut.Contains(st.index) && st.IsAttachedPicture))
                {
                    var file = path + ".pic" + pic.index + TempSuffix;
                    var got = await _runner.RunFfmpeg(FfmpegArgs.ExtractPicture(path, pic.index, file), ct, null, file, RewriteStall).ConfigureAwait(false);
                    if (!got.Success || !File.Exists(file))
                    {
                        NoteProblem(path, $"couldn't keep its cover picture #{pic.index} (exit {got.ExitCode}: {got.StdErr}); the original was left unchanged");
                        return false;
                    }
                    attach.Add(new FfmpegArgs.Attachment
                    {
                        StreamIndex = pic.index, File = file, TypeIndex = keptAttachments + attach.Count,
                        MimeType = pic.Tag("mimetype") ?? (pic.codec_name == "png" ? "image/png" : "image/jpeg"),
                        Name = pic.Tag("filename") ?? ("cover" + attach.Count + (pic.codec_name == "png" ? ".png" : ".jpg"))
                    });
                }
                var fastStart = (muxer == "mp4" || muxer == "mov") && FfmpegArgs.IndexAtFront(path);
                var result = await _runner.RunFfmpeg(FfmpegArgs.Remux(path, temp, muxer, removedIndexes, plan.DefaultChanges(), plan.LanguageChanges(), before.NotDefault(), attach, fastStart), ct, null, temp, RewriteStall).ConfigureAwait(false);
                var failure = !result.Success ? $"exit {result.ExitCode}: {result.StdErr}" : OutputChecks.TruncationMessage(result.StdErr);
                if (failure != null)
                {
                    _log.Error("SubRemover: ffmpeg failed for {0} ({1}). Original left unchanged.", path, failure);
                    NoteProblem(path, "rewriting the video with ffmpeg failed: " + failure);
                    TryDelete(temp);
                    return false;
                }

                var after = await Probe(temp, ct).ConfigureAwait(false);
                var media = new HashSet<int>(before.streams.Where(st => (st.codec_type == "video" && !st.IsAttachedPicture) || st.codec_type == "audio").Select(st => st.index));
                var newMedia = new HashSet<int>(media.Select(i => FfmpegArgs.OutputIndex(i, removedIndexes)));
                // Both files end alike near a point (a kept subtitle running on past the picture in both is fine).
                bool? SameTailAt(double seconds)
                {
                    var o = Tail(path, media, seconds, ct);
                    var n = Tail(temp, newMedia, seconds, ct);
                    return RemuxVerifier.SameTail(o.Read, o.Last, n.Read, n.Last);
                }
                var endsBy = new Dictionary<double, bool?>();
                var problem = RemuxVerifier.Verify(before, after, plan.Remove.Count, beforeBytes, new FileInfo(temp).Length,
                                  seconds => endsBy.TryGetValue(seconds, out var known) ? known
                                      : endsBy[seconds] = MediaEndsBy(path, media, seconds, ct) ?? SameTailAt(seconds))
                              ?? (after?.DurationSeconds is double newLength
                                  ? CheckNewTail(temp, newMedia, newLength, () => SameTailAt(newLength), ct)
                                  : null)
                              ?? RemuxVerifier.CheckSideData(before, after, removedIndexes)
                              ?? RemuxVerifier.CheckTracks(before, after, plan.Remove.Select(st => st.index))
                              ?? (plan.NewDefault != null
                                  ? RemuxVerifier.CheckDefault(after, FfmpegArgs.OutputIndex(plan.NewDefault.index, removedIndexes))
                                  : null)
                              ?? RemuxVerifier.CheckLanguages(after, plan.LanguageChanges().ToDictionary(
                                  l => FfmpegArgs.OutputIndex(l.Key, removedIndexes), l => l.Value))
                              ?? RemuxVerifier.CheckNotDefault(after, plan.ClearDefault.Select(s => FfmpegArgs.OutputIndex(s.index, removedIndexes)));
                if (problem != null)
                {
                    _log.Error("SubRemover: new file for {0} failed verification ({1}). Original left unchanged.", path, problem);
                    NoteProblem(path, problem.StartsWith(RemuxVerifier.DamagedReasonStart, StringComparison.Ordinal)
                        ? $"the video {problem}. It was left unchanged, and runs skip it until the file is replaced"
                        : $"the rewritten file failed verification ({problem}); the original was left unchanged");
                    TryDelete(temp);
                    return false;
                }

                // replaced while ffmpeg ran: the new file holds the old copy's tracks, so it must not take the new copy's place
                if (checkedStamp != null && !checkedStamp.Matches(FileStamp.OrNull(path)))
                {
                    if (FileStamp.OrNull(path) == null) _log.Warn("SubRemover: {0} couldn't be reached any more after it was rewritten; it was left as it is", path);
                    else _log.Warn("SubRemover: {0} was replaced while it was being rewritten; the new copy was left as it is", path);
                    TryDelete(temp);
                    return false;
                }

                return Swap(path, temp, options, state, notes, store);
            }
            catch (OperationCanceledException)
            {
                TryDelete(temp);
                throw;
            }
            finally
            {
                foreach (var a in attach) TryDelete(a.File);
                _libraryMonitor.ReportFileSystemChangeComplete(path, false);
            }
        }

        private bool Swap(string path, string temp, PluginOptions options, SubremoverState state, List<string> notes, StateStore store = null)
        {
            // The backup that holds this video's original is kept; a backup of an earlier file of the same name is not it.
            BackupEntry kept;
            bool replaced;
            var stamp = MovedVideos.StampOrNull(path);
            lock (state) kept = BackupLedger.OriginalOf(state, path, stamp, File.Exists, out replaced, _otherPlugin);
            bool ownFile;
            lock (state) ownFile = BackupLedger.For(state, path).Any(b => BackupLedger.IsOurOutput(b, stamp));
            if (kept != null && !ownFile)
                _log.Info("SubRemover: {0} was changed by AudioRemover (or only its date was reset) since SubTools wrote it; its first backup stays the original", path);
            if (replaced)
                _log.Info("SubRemover: {0} has a backup, but the file was replaced by a new copy since. The new copy gets its own backup; the older one stays on the restore list.", path);

            // Noted before the swap: if Emby stops hard in the middle, the next start knows which backup was being made.
            var planned = kept == null ? BackupPaths.For(path, options.BackupMode, options.BackupFolder) : null;
            if (planned != null && store != null)
                lock (state)
                {
                    state.InProgressBackup = planned;
                    store.Save(state);
                }
            var result = BackupManager.ReplaceVideo(path, temp, options.BackupMode, options.BackupFolder, kept?.BackupPath);
            lock (state)
            {
                var written = result.Success ? MovedVideos.StampOrNull(path) : null;
                BackupLedger.Record(state, path, result, kept, replaced, written, notes, stamp);
                Leftovers.NoteMissing(state, path, result);
                RewriteList.Add(path, stamp, written);
                state.InProgressBackup = null;
                store?.Save(state);
            }
            if (result.OlderBackupTo != null)
                _log.Info("SubRemover: the backup {0} belongs to an earlier file of that name; renamed it to {1}", result.OlderBackupFrom, result.OlderBackupTo);
            if (!result.Success)
            {
                _log.Error("SubRemover: {0}: {1}", path, result.Message);
                NoteProblem(path, "swapping in the new file failed: " + result.Message);
                return false;
            }

            if (result.Message != null)
            {
                if (UnixPermissions.IsWarning(result.Message)) _log.Warn("SubRemover: {0}: {1}", path, result.Message);
                else _log.Debug("SubRemover: {0}: {1}", path, result.Message);
            }
            _log.Info("SubRemover: updated {0}{1}", path, result.BackupPath != null ? " (backup: " + result.BackupPath + ")" : " (no backup kept)");
            return true;
        }

        private static void TryDelete(string path) => BackupManager.TryDelete(path);
    }
}
