using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Emby.Subremover.Core;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Notifications;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Tasks;

namespace Emby.Subremover.ScheduledTasks
{
    public class RemoveSubtitlesTask : IScheduledTask
    {
        private readonly ILibraryManager _libraryManager;
        private readonly ILogger _embyLog;
        private readonly string _logDirectory;
        private readonly StateStore _store;
        private readonly SearchOcrStore _searchOcr;
        private readonly CheckpointStore _checkpoints;
        private readonly Func<ILogger, MediaProcessor> _newProcessor;
        private readonly FfmpegRunner _runner;
        private readonly FailureLog _failureLog;
        private readonly string _configurations;
        private readonly IJsonSerializer _json;
        private readonly Action<string> _refresh;
        private readonly INotificationManager _notifications;
        private ILogger _log;

        public RemoveSubtitlesTask(ILibraryManager libraryManager, ILogManager logManager, IFfmpegManager ffmpegManager,
            ILibraryMonitor libraryMonitor, IProviderManager providerManager, IFileSystem fileSystem,
            IJsonSerializer json, IApplicationPaths appPaths, ISubtitleManager subtitleManager, INotificationManager notifications)
        {
            _notifications = notifications;
            _libraryManager = libraryManager;
            _embyLog = logManager.GetLogger("SubRemover");
            _log = _embyLog;
            _logDirectory = Emby.Subremover.RunLog.FolderIn(appPaths.PluginConfigurationsPath);
            _failureLog = new FailureLog(_logDirectory);
            _configurations = appPaths.PluginConfigurationsPath;
            _json = json;
            _refresh = SubtitleTimingTask.RefreshAction(libraryManager, providerManager, fileSystem);
            _store = new StateStore(appPaths.PluginConfigurationsPath, json);
            var runner = FfmpegRunner.FromEmby(ffmpegManager);
            _runner = runner;
            var tessdata = new Tessdata(Path.Combine(appPaths.DataPath, "subremover"));
            _searchOcr = new SearchOcrStore(appPaths.PluginConfigurationsPath, json);
            _checkpoints = new CheckpointStore(appPaths.PluginConfigurationsPath, json);
            var hashes = new OriginalHashStore(appPaths.PluginConfigurationsPath, json);
            _newProcessor = log => new MediaProcessor(runner, libraryMonitor, providerManager, fileSystem, json, log, tessdata, _searchOcr,
                l => new HashMatchedSubtitles(subtitleManager, hashes, l, "SubRemover"),
                new OtherPluginRecord(appPaths.PluginConfigurationsPath, json));
        }

        /// <summary>What the running run is doing right now, for the status line; null between steps and when idle.</summary>
        internal static volatile string Step;

        // The steps after the first share what is left of the task's progress bar.
        private sealed class ScaledProgress : IProgress<double>
        {
            private readonly IProgress<double> _inner;
            private readonly double _from;
            private readonly double _to;

            public ScaledProgress(IProgress<double> inner, double from, double to)
            {
                _inner = inner;
                _from = from;
                _to = to;
            }

            public void Report(double value) => _inner.Report(_from + Math.Max(0, Math.Min(100, value)) * (_to - _from) / 100.0);
        }

        /// <summary>How much of the progress bar the first step, Find subtitles, gets.</summary>
        internal const double FindShare = 10;

        /// <summary>How often steps 4 and 5 save what they did, so a run cut off by a restart carries on from there.</summary>
        internal static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(30);

        // The key is the old one, so a schedule set before 1.3 stays.
        public string Name => "SubTools run";
        public string Key => "SubremoverRemoveSubtitles";
        public string Description =>
            "Does every step ticked on SubTools' Run tab, in order: finds subtitles for videos that have none, removes unwanted " +
            "subtitle tracks, turns picture subtitles into text (OCR) where nothing was found, and cleans up subtitle files. " +
            "This is the one to schedule. Configure under Plugins → SubTools.";
        public string Category => "SubTools";

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();

        public async Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            // Two copies of SubTools in the plugins folder would both change the same files: nothing runs (banner on the page).
            var blocked = Plugin.BlockedBecause();
            if (blocked != null) throw new InvalidOperationException(blocked);
            // Set when NewVideoWatcher started this run: check only the videos Emby just added.
            var newVideos = Plugin.Instance.NewVideos.Take();
            // Set by "Retry now" on the Errors tab: the videos above are ones being retried, not new ones.
            var retry = Plugin.Instance.TakeRetryRun() && newVideos != null;

            using (var runLog = new RunLog(_logDirectory, "subremover", _embyLog))
            {
                // A full run (the 3 AM one) waits its turn behind another SubTools task, such as the ad task still going
                // from 2 AM, instead of skipping the whole day. Runs for new videos still hand their list back at once.
                var entered = TaskGate.TryEnter("the SubTools run");
                if (!entered && newVideos == null)
                    entered = await WaitForGate(runLog, cancellationToken, progress).ConfigureAwait(false);
                if (!entered)
                {
                    var busy = newVideos == null
                        ? $"another SubTools task was still running after {TaskGate.RunWaitsAtMost.TotalHours:0} hours of waiting, so this run was skipped"
                        : TaskGate.BusyMessage;
                    // Hand the new videos back to the watcher, which starts another run for them once the gate is free.
                    // Not left in Plugin.NewVideos: the next scheduled full run would take them and check only those.
                    if (newVideos != null) NewVideoWatcher.Requeue(newVideos);
                    runLog.Summary("SubRemover: {0}", busy);
                    var state = _store.Load();
                    state.LastRun = new RunSummary { FinishedUtc = DateTime.UtcNow, Problem = busy, LogFile = runLog.FileName };
                    _store.Save(state);
                    return;
                }

                _log = runLog;
                try
                {
                    await Run(runLog, newVideos, retry, cancellationToken, progress).ConfigureAwait(false);
                }
                finally
                {
                    Step = null;
                    _log = _embyLog;
                    TaskGate.Exit();
                }
            }
        }

        /// <summary>
        /// Waits, with the run shown as waiting, until the task holding the gate ends. True once this run holds the gate.
        /// </summary>
        internal static async Task<bool> WaitForGate(ILogger runLog, CancellationToken cancellationToken, IProgress<double> progress)
        {
            var holder = TaskGate.Holder ?? "another SubTools task";
            var started = DateTime.UtcNow;
            runLog.Info("SubRemover: waiting for {0} to finish (at most {1:0} hours) before this run starts", holder, TaskGate.RunWaitsAtMost.TotalHours);
            Step = "Waiting for " + holder + " to finish";
            progress?.Report(0);
            try
            {
                if (!await TaskGate.WaitAsync(TaskGate.RunWaitsAtMost, cancellationToken, "the SubTools run").ConfigureAwait(false))
                    return false;
            }
            finally
            {
                Step = null;
            }
            runLog.Info("SubRemover: waited {0:0} minutes for {1}; starting now", (DateTime.UtcNow - started).TotalMinutes, holder);
            return true;
        }

        private async Task Run(RunLog runLog, ISet<string> newVideos, bool retry, CancellationToken cancellationToken, IProgress<double> progress)
        {
            var options = Plugin.Instance.OptionsForRun();
            // Read once: a real run switches the setting off below, but this run still starts over.
            var recheckAll = options.ReprocessAll;
            var processor = _newProcessor(runLog);
            var version = typeof(Plugin).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            runLog.Summary("SubRemover {0} starting{1}{2}. Details: {3}", version,
                newVideos == null ? "" : retry ? " to retry videos from the Errors tab" : " for new videos added to the library",
                StepModes.AllTest(options) ? " in TEST MODE (no files will be changed)" : "", runLog.FileName);
            // Three Test modes, each for its own steps: the log says at the top which steps this run only tests.
            runLog.Summary("{0}", StepModes.Describe(options));
            // One pre-built string: values such as paths may contain braces.
            _log.Info("SubRemover settings for this run:\n    " + string.Join("\n    ", options.DescribeSettings(LibraryNames())));

            // "Continue an interrupted run where it stopped": at the step and video where it stopped. Runs for new videos do
            // their own short list. Loaded before step 1, so a run that got past it doesn't do it again.
            var signature = MediaProcessor.SettingsFrom(options).Signature();
            RunCheckpoint checkpoint = null;
            var continuing = false;
            if (newVideos == null && options.ResumeInterruptedRuns)
            {
                var key = RunCheckpoint.KeyFor(signature, options.VideoStepsTestOnly, options.Libraries, options.OnlyPathContains);
                checkpoint = _checkpoints.Load();
                if (checkpoint != null && (checkpoint.Key != key || checkpoint.DryRun != options.VideoStepsTestOnly || recheckAll))
                {
                    _log.Info(recheckAll
                        ? "SubRemover: an earlier run was interrupted, but 'Re-check every video' is on, so this run starts over"
                        : "SubRemover: an earlier run was interrupted, but the settings have changed since, so this run starts over");
                    checkpoint = null;
                }
                continuing = checkpoint != null;
                if (checkpoint == null)
                    checkpoint = new RunCheckpoint { Key = key, DryRun = options.VideoStepsTestOnly, StartedUtc = DateTime.UtcNow, LogFile = runLog.FileName };
            }

            // "Run steps side by side": Find subtitles, video rewrites (steps 2-3) and subtitle files (steps 4-5) each have
            // their own queue. They share one lock per video and "Heavy NAS jobs at once" (RunSlots).
            var sideBySide = options.RunStepsSideBySide;
            var lanes = sideBySide ? new RunLanes() : null;
            void ShowLanes() { if (lanes != null) Step = lanes.Describe(); }
            if (sideBySide)
            {
                RunSlots.Current = new RunSlots(options.HeavyNasJobsAtOnce);
                _log.Info($"SubRemover: steps side by side: Find subtitles, video rewrites and subtitle files each have their own queue; at most {RunSlots.Current.HeavyJobsAtOnce} heavy NAS job(s) at once");
            }
            // Stops the queues that run beside this one when the run ends early (stopped or failed).
            var lanesStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task<string> findTask = null;
            BlockingCollection<string> filesFeed = null;
            Task filesTask = null;
            try
            {
            // The first step: find subtitles, before anything is removed or read by OCR. Not for a retry from the Errors
            // tab, which is about rewriting those videos. Side by side, it runs beside the other steps.
            string found = null;
            // A failure of a video that was moved or deleted while the run was going isn't one.
            var gonePaths = LibraryFolders(_libraryManager, options);
            // One pre-built string: paths may contain braces.
            var share = new ShareWatch(gonePaths, line => _log.Warn("SubRemover: " + line), waits: true);
            // No media folder can be reached at the start: waited for like one that goes away later.
            if (Unreachable(gonePaths) != null && gonePaths.Count(f => share.FailedByShare(f)) == gonePaths.Count)
                await share.WaitUntilBack(gonePaths, NowWorking.Queue.Videos, cancellationToken).ConfigureAwait(false);
            if (options.RunFindSubtitles && !retry)
            {
                if (continuing && checkpoint.SkipsFind(DateTime.UtcNow))
                {
                    _log.Info($"SubRemover: step 1, Find subtitles, finished in the run interrupted at {checkpoint.StartedUtc.ToLocalTime():d MMM HH:mm}; not done again");
                }
                else if (sideBySide)
                {
                    lanes.Find = "Find subtitles";
                    ShowLanes();
                    var findProgress = new LaneProgress(p => { lanes.Find = $"Find subtitles {p:0}%"; ShowLanes(); });
                    var findToken = lanesStop.Token;
                    findTask = Task.Run(async () =>
                    {
                        var text = await FindSubtitlesFirst(options, newVideos, findToken, findProgress, ownStatus: false).ConfigureAwait(false);
                        // Saved with the run's next checkpoint: a restart after this doesn't find again the same day.
                        if (checkpoint != null) checkpoint.FindDone = true;
                        lanes.Find = "Find subtitles done";
                        ShowLanes();
                        return text;
                    });
                }
                else
                {
                    found = await FindSubtitlesFirst(options, newVideos, cancellationToken, new ScaledProgress(progress, 0, FindShare)).ConfigureAwait(false);
                    if (found != null) progress = new ScaledProgress(progress, FindShare, 100);
                    if (checkpoint != null)
                    {
                        checkpoint.FindDone = true;
                        try { _checkpoints.Save(checkpoint); } catch (Exception ex) { _log.Debug($"SubRemover: couldn't note the run's progress: {ex.Message}"); }
                    }
                }
            }

            if (StateStore.LastFallback != null)
            {
                _log.Warn("SubRemover: " + StateStore.LastFallback);
                StateStore.LastFallback = null;
            }
            var problem = Validate(options, LibraryFolders(_libraryManager, options), null, AllLibraryFolders(_libraryManager));
            if (problem != null)
            {
                if (findTask != null) found = await findTask.ConfigureAwait(false);
                _log.Error("SubRemover: {0}. Fix it under Plugins → SubTools.", problem);
                var failedState = _store.Load();
                failedState.LastRun = new RunSummary
                {
                    FinishedUtc = DateTime.UtcNow, DryRun = options.VideoStepsTestOnly, Problem = problem, LogFile = runLog.FileName,
                    Find = found
                };
                _store.Save(failedState);
                // Its own new checkpoint only: an interrupted run's keeps its place for when the problem is fixed.
                if (checkpoint != null && !continuing) _checkpoints.Delete();
                return;
            }
            // "OCR is the last resort": what Find subtitles looks for and gave up on, as it stands after its step.
            if (options.OcrPictureSubtitles && options.OcrLastResort)
            {
                processor.FindFirst = Finder.FindFirst.Build(Finder.FinderModule.Instance, _libraryManager, options.RunFindSubtitles, _log);
                _log.Info(processor.FindFirst != null
                    ? "SubRemover: OCR is the last resort: no OCR where a text subtitle file is there, or where Find subtitles still has to look"
                    : "SubRemover: OCR is the last resort: no OCR where a text subtitle file is there (Find subtitles isn't in use, so nothing waits for it)");
            }

            var state = _store.Load();
            // What a rewrite that was cut off left behind: by a hard stop of Emby, or by its share going away.
            void TidyInterrupted()
            {
                var putBack = Leftovers.PutBackMissing(state);
                foreach (var line in putBack) _log.Warn("SubRemover: " + line);
                if (putBack.Count > 0) lock (state) _store.Save(state);
                if (state.InProgress != null)
                {
                    var repaired = Leftovers.RepairSwap(state);
                    if (repaired != null) _log.Warn("SubRemover: " + repaired);
                    if (Leftovers.PutBackOriginal(state.InProgress)) _log.Warn("SubRemover: put the original of {0} back; an interrupted run had set it aside", state.InProgress);
                    foreach (var file in Leftovers.Clean(state.InProgress)) _log.Info("SubRemover: deleted leftover {0} from an interrupted run", file);
                    state.InProgress = null;
                    _store.Save(state);
                }
            }
            TidyInterrupted();

            if (options.BackupMode == BackupMode.BackupFolder && !options.VideoStepsTestOnly)
            {
                bool listed;
                lock (state) listed = state.Backups.Any(b => !string.IsNullOrEmpty(b.BackupPath) && BackupPaths.IsInside(b.BackupPath, options.BackupFolder));
                var unmounted = BackupPaths.MarkerProblem(options.BackupFolder, listed && !state.Backups.Where(b => BackupPaths.IsInside(b.BackupPath ?? "", options.BackupFolder)).Take(5).Any(b => File.Exists(b.BackupPath)));
                if (unmounted != null)
                {
                    if (findTask != null) found = await findTask.ConfigureAwait(false);
                    _log.Error("SubRemover: {0}.", unmounted);
                    state.LastRun = new RunSummary { FinishedUtc = DateTime.UtcNow, Problem = unmounted, LogFile = runLog.FileName, Find = found };
                    _store.Save(state);
                    if (checkpoint != null && !continuing) _checkpoints.Delete();
                    return;
                }
            }

            if (recheckAll && !options.VideoStepsTestOnly)
            {
                _log.Info("SubRemover: 'Re-check every video' is on - clearing the processed and restored lists");
                state.ForgetEverything();
                _store.Save(state);
                options.ReprocessAll = false;
                // The settings as they are now, not as this run started with them: Find subtitles may have taken hours,
                // and what was saved on the page meanwhile must stay.
                var current = Plugin.Instance.OptionsForEditing();
                current.ReprocessAll = false;
                Plugin.Instance.Save(current);
            }

            if (!options.VideoStepsTestOnly && state.ApplySettingsSignature(signature))
            {
                _log.Info("SubRemover: settings changed since the last run - checking every video again (restored videos stay untouched)");
            }
            if (!options.VideoStepsTestOnly) _store.Save(state);

            // Test mode checks the videos a real run would check now, without forgetting anything.
            var history = options.VideoStepsTestOnly ? state.PreviewFor(signature, recheckAll) : state;
            if (options.VideoStepsTestOnly && recheckAll) _log.Info("SubRemover: 'Re-check every video' is on - test mode includes videos already done or restored");

            var items = FindVideos(options, newVideos);
            // Every video, before an interrupted run's checked ones are left out below.
            var allPaths = items.Select(i => i.Path).ToList();
            var itemByPath = items.GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            if (newVideos != null)
            {
                _log.Info(retry
                        ? "SubRemover: {0} video{1} to retry; {2} of them in the selected libraries and path filter"
                        : "SubRemover: {0} new video{1} added; {2} of them in the selected libraries and path filter",
                    newVideos.Count, newVideos.Count == 1 ? "" : "s", items.Count);
            }
            _log.Info("SubRemover: {0} video files to check", items.Count);
            FollowMovedVideos(history, items, options.VideoStepsTestOnly);
            // Also at the start: a run that is stopped or fails never reaches the clean-up at its end, and old backups
            // then pile up for as long as no run finishes. After moved videos are followed, so their backups aren't
            // taken for gone.
            try { CleanOldBackups(options, state); }
            catch (Exception ex) { _log.ErrorException("SubRemover: cleaning up old backups failed", ex); }

            var counts = Enum.GetValues(typeof(Outcome)).Cast<Outcome>().ToDictionary(o => o, o => 0);
            // Each video's outcome as counted, so a video whose OCR came after Find subtitles moves to its new count.
            var firstOutcome = new Dictionary<string, Outcome>(StringComparer.OrdinalIgnoreCase);
            void Recount(string path, Outcome now)
            {
                lock (firstOutcome)
                {
                    if (!firstOutcome.TryGetValue(path, out var was) || was == now) return;
                    counts[was]--;
                    counts[now]++;
                    firstOutcome[path] = now;
                }
            }
            var limit = new ChangeLimit(LimitFor(options, newVideosOnly: newVideos != null));

            var total = items.Count;
            if (continuing)
            {
                var done = new HashSet<string>(checkpoint.Checked, StringComparer.OrdinalIgnoreCase);
                foreach (var kv in checkpoint.Counts)
                    if (Enum.TryParse(kv.Key, out Outcome o)) counts[o] = kv.Value;
                limit = new ChangeLimit(limit.Max,
                    checkpoint.VideosRewritten >= 0 ? checkpoint.VideosRewritten : counts[Outcome.Changed] + counts[Outcome.WouldChange],
                    counts[Outcome.OverLimit]);
                processor.Totals.CopyFrom(checkpoint.Totals);
                if (checkpoint.VideosDone)
                {
                    items = new List<BaseItem>();
                    _log.Info($"SubRemover: continuing the run interrupted at {checkpoint.StartedUtc.ToLocalTime():d MMM HH:mm}: steps 2 and 3 had " +
                              $"finished then ({done.Count} videos, details in {checkpoint.LogFile}); going on with the subtitle files of those videos.");
                }
                else
                {
                    items = items.Where(i => !done.Contains(i.Path)).ToList();
                    _log.Info($"SubRemover: continuing the run interrupted at {checkpoint.StartedUtc.ToLocalTime():d MMM HH:mm}: {done.Count} of {total} videos " +
                              $"were already checked then (their details are in {checkpoint.LogFile}); {items.Count} to go. The totals below include them.");
                }
            }

            processor.Limit = limit;
            var checkedBefore = total - items.Count;
            var checkedVideos = new List<string>();
            var lastSaved = DateTime.UtcNow;

            // This run's failures, counted towards "Stop trying a video after" once the run has finished (or stopped),
            // so a run where nearly everything failed can be told apart from a few bad videos.
            var failuresThisRun = new List<(string Path, FileStamp Stamp, string Reason)>();
            // Every failure of the run, for the one notification at its end.
            var failedForNotice = new List<(string Path, string Reason)>();
            var wholeRunProblem = false;
            // Videos whose share went away: done once it is back. Those cut off while being worked on may have left files behind.
            var away = new List<BaseItem>();
            var cutOff = new List<string>();
            // Nor is a failure of such a video one.
            Outcome UnlessGone(string path, Outcome outcome, Exception error = null)
            {
                if (outcome != Outcome.Failed) return outcome;
                if (share.FailedByShare(path, error)) return Outcome.ShareAway;
                if (!GoneVideos.LeftMeanwhile(path, gonePaths)) return outcome;
                // One pre-built string: paths may contain braces.
                _log.Info($"SubRemover: {path} was moved or deleted while this run was going; not counted as a failure");
                return Outcome.Gone;
            }
            void NoteOutcome(string path, Outcome outcome, string reason)
            {
                if (options.VideoStepsTestOnly) return;
                if (outcome == Outcome.Failed)
                {
                    FileStamp stamp = null;
                    try { stamp = FileStamp.Of(path); } catch (Exception) { }
                    failuresThisRun.Add((path, stamp, reason));
                    return;
                }
                if (outcome != Outcome.Changed && outcome != Outcome.NothingToDo && outcome != Outcome.AlreadyDone) return;
                // It worked now (it's on the done list): its earlier failures no longer count.
                bool forgot;
                lock (state)
                {
                    forgot = state.Processed.ContainsKey(path) && FailedVideos.Forget(state, path);
                    if (forgot) _store.Save(state);
                }
                if (forgot) _failureLog.Write($"WORKED   {path}: done now, its earlier failures are forgotten. Log: {runLog.FileName}");
            }
            void CountFailures()
            {
                if (failuresThisRun.Count == 0) return;
                failedForNotice.AddRange(failuresThisRun.Select(f => (f.Path, f.Reason)));
                var looked = checkedVideos.Count;
                // Also the few that failed later in a run like that (OCR after Find subtitles).
                if (wholeRunProblem || FailedVideos.LooksLikeWholeRunProblem(failuresThisRun.Count, looked))
                {
                    _log.Warn($"SubRemover: {failuresThisRun.Count} of the {looked} videos this run looked at failed. That looks like a problem " +
                              "with the share, the disk or ffmpeg rather than with the videos, so these failures don't count towards " +
                              "'Stop trying a video after'.");
                    wholeRunProblem = true;
                    _failureLog.Write($"RUN      {failuresThisRun.Count} of {looked} videos failed in one run; not counted against the videos (share, disk or ffmpeg problem?). Log: {runLog.FileName}");
                    failuresThisRun.Clear();
                    return;
                }
                var max = options.MaxFailedAttempts;
                var now = DateTime.UtcNow;
                // The file couldn't even be looked at when it failed: its share was away, which says nothing about the video.
                var away = failuresThisRun.RemoveAll(f => f.Stamp == null);
                if (away > 0)
                {
                    _log.Warn($"SubRemover: {away} video{(away == 1 ? "" : "s")} failed while the file couldn't be reached (is the share up?); not counted against {(away == 1 ? "it" : "them")}, and not put on the Errors tab.");
                    _failureLog.Write($"RUN      {away} video{(away == 1 ? "" : "s")} failed while the file couldn't be reached; not counted against {(away == 1 ? "it" : "them")} (share problem?). Log: {runLog.FileName}");
                }
                lock (state)
                {
                    foreach (var f in failuresThisRun)
                    {
                        var record = FailedVideos.Record(state, f.Path, f.Stamp, f.Reason, runLog.FileName, now);
                        var damaged = FailedVideos.LooksDamaged(f.Reason);
                        var stops = damaged || (max > 0 && record.Count >= max);
                        _failureLog.Write($"FAILED   {f.Path}: run {record.Count}" + (max > 0 ? $" of {max}" : "") + $" - {FailedVideos.Shorten(f.Reason, 2000)}" +
                                          (stops ? " - SKIPPED from now on until retried or the file changes" : "") + $". Log: {runLog.FileName}");
                        if (damaged)
                            _log.Warn($"SubRemover: {f.Path} looks damaged; later runs skip it until the file is replaced (Errors tab, Damaged files).");
                        else if (stops)
                            _log.Warn($"SubRemover: {f.Path} has failed {record.Count} runs in a row; later runs skip it until you retry it on the Errors tab or the file changes.");
                    }
                    _store.Save(state);
                }
                failuresThisRun.Clear();
            }
            void SaveCheckpoint()
            {
                if (checkpoint == null) return;
                checkpoint.Counts = counts.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value);
                checkpoint.VideosRewritten = limit.Changed;
                lock (processor.Totals) checkpoint.Totals = processor.Totals.Copy();
                try { _checkpoints.Save(checkpoint); } catch (Exception ex) { _log.Debug($"SubRemover: couldn't note the run's progress: {ex.Message}"); }
                lastSaved = DateTime.UtcNow;
            }

            // Side by side: steps 4 and 5 get each video as soon as steps 2 and 3 are through with it. A video whose OCR waits
            // for Find subtitles is held back until its OCR had its chance (below), so it is never rewritten while timed.
            var heldForOcr = new List<string>();
            if (sideBySide && (options.RemoveSubtitleAds || options.FixSubtitleTiming))
            {
                filesFeed = new BlockingCollection<string>();
                lanes.FilesOn = true;
                // Videos an interrupted run had already checked: their subtitle files come first.
                if (continuing)
                    foreach (var done in checkpoint.Checked.ToList())
                    {
                        filesFeed.Add(done);
                        lanes.FileQueued();
                    }
                var feed = filesFeed;
                var filesToken = lanesStop.Token;
                filesTask = Task.Run(() => SubtitleFilesQueue(options, state, feed, lanes, share, filesToken));
            }
            void ToFiles(string path)
            {
                if (filesFeed == null) return;
                bool waits;
                lock (state) waits = findTask != null && state.OcrWaiting.ContainsKey(path);
                if (waits)
                {
                    heldForOcr.Add(path);
                    return;
                }
                filesFeed.Add(path);
                lanes.FileQueued();
                ShowLanes();
            }

            // Several videos are checked at once (low priority, "Videos to check at once"); changes happen one at a time,
            // in order, here.
            var atOnce = Math.Max(1, Math.Min(8, options.VideosAtOnce));
            var position = 0;
            void ShowChecked()
            {
                if (lanes == null) return;
                lanes.Videos = RunLanes.VideosChecked(checkedBefore + position, total, limit, options.VideoStepsTestOnly);
                ShowLanes();
            }

            // The video is through steps 2 and 3: counted, noted for a continued run, and on to its subtitle files.
            void Finished(BaseItem item, Outcome outcome, bool rewrites, Exception unexpected)
            {
                outcome = UnlessGone(item.Path, outcome, unexpected);
                if (unexpected != null && outcome == Outcome.Failed) _log.ErrorException("SubRemover: unexpected error on {0}", unexpected, item.Path);
                var problem = processor.TakeProblem(item.Path);
                if (outcome == Outcome.ShareAway)
                {
                    // Not among the checked videos: its subtitle files can't be reached either.
                    away.Add(item);
                    cutOff.Add(item.Path);
                    return;
                }
                if (unexpected == null) share.Worked(item.Path);
                NoteOutcome(item.Path, outcome, problem ?? (unexpected == null ? null : "unexpected error: " + unexpected.Message));
                if (outcome == Outcome.SkippedAfterFailures && !options.VideoStepsTestOnly)
                    _failureLog.Write($"SKIPPED  {item.Path}: {SkipReason(state, item.Path)}. Log: {runLog.FileName}");
                counts[outcome]++;
                lock (firstOutcome) firstOutcome[item.Path] = outcome;
                checkedVideos.Add(item.Path);
                checkpoint?.Checked.Add(item.Path);
                ToFiles(item.Path);
                if (DateTime.UtcNow - lastSaved > TimeSpan.FromSeconds(30)) SaveCheckpoint();

                if (outcome == Outcome.OverLimit) limit.CountWaiting();
                else if (rewrites && (outcome == Outcome.Changed || outcome == Outcome.WouldChange))
                {
                    limit.CountChanged();
                    // One pre-built string, like the other lines here.
                    if (limit.Reached)
                        _log.Info($"SubRemover: {limit.Max} video files changed, the most for one run. Going on with checking the other videos and their subtitle files; video files that need a change wait for the next run.");
                }
                ShowChecked();
            }

            // The limit is for video files only: such a video waits for a later run, the checking and the subtitle files go on.
            bool Leaves(MediaProcessor.Checked video) => video.Outcome == Outcome.OverLimit || (video.RewritesVideo && limit.Reached);

            var queue = new VideoQueue<BaseItem, MediaProcessor.Checked>
            {
                PathOf = item => item.Path,
                Skip = item =>
                {
                    if (!share.IsAway(item.Path)) return false;
                    away.Add(item);
                    return true;
                },
                Check = (item, ct) => processor.Check(item, options, history, _store, ct),
                // Side by side: no other queue works on this video meanwhile, and a rewrite or OCR takes a heavy slot.
                NeedsSlot = video => video.Outcome == null && !Leaves(video),
                Show = item => NowWorking.Begin(NowWorking.Queue.Videos, "Checking", item.Path),
                Position = n =>
                {
                    progress.Report(PercentDone(checkedBefore + n - 1, total));
                    position = n;
                },
                PutOff = item =>
                {
                    // One pre-built string: paths may contain braces.
                    _log.Info($"SubRemover: {item.Path} gets its change later in this run: another step is reading it, or every heavy NAS slot is taken");
                    ShowChecked();
                },
                Do = async (item, video, failed) =>
                {
                    var outcome = Outcome.Failed;
                    if (failed == null)
                        try
                        {
                            outcome = Leaves(video)
                                ? processor.LeaveForLater(video, options, history, _store)
                                : await processor.Change(video, options, history, _store, cancellationToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) { failed = ex; }
                    Finished(item, outcome, video?.RewritesVideo == true, failed);
                }
            };
            try
            {
                await queue.Run(items, atOnce, cancellationToken).ConfigureAwait(false);
                // The share went away: look every few minutes, and do its videos when it is back.
                while (away.Count > 0)
                {
                    // Emby may well be restarted while this waits.
                    SaveCheckpoint();
                    progress.Report(PercentDone(total - away.Count, total));
                    if (lanes != null) lanes.Videos = $"{away.Count} videos wait for the media share";
                    ShowLanes();
                    if (!await share.WaitUntilBack(away.Select(i => i.Path), NowWorking.Queue.Videos, cancellationToken).ConfigureAwait(false)) break;
                    lock (state) if (state.InProgress == null || !share.IsAway(state.InProgress)) TidyInterrupted();
                    foreach (var path in cutOff.Where(p => !share.IsAway(p)).ToList())
                    {
                        cutOff.Remove(path);
                        try
                        {
                            using (await RunSlots.EnterCurrent(path, false, cancellationToken).ConfigureAwait(false))
                                foreach (var file in Leftovers.Clean(path)) _log.Info($"SubRemover: deleted leftover {file} from when the media share went away");
                        }
                        catch (IOException ex) { _log.Debug($"SubRemover: couldn't look for leftovers of {path}: {ex.Message}"); }
                    }
                    items = away.ToList();
                    away.Clear();
                    checkedBefore = total - items.Count;
                    position = 0;
                    _log.Info($"SubRemover: the media share is back; going on with the {items.Count} videos that waited for it");
                    ShowChecked();
                    await queue.Run(items, atOnce, cancellationToken).ConfigureAwait(false);
                }
                counts[Outcome.ShareAway] += away.Count;
            }
            catch (OperationCanceledException)
            {
                // Stopped: keep where it got to for next time.
                SaveCheckpoint();
                CountFailures();
                throw;
            }
            // Steps 2 and 3 are through: a run cut off from here on goes straight on with steps 4
            // and 5. The checkpoint goes once those are done too. A run for new videos never loaded it, so an interrupted
            // full run keeps its place.
            if (checkpoint != null)
            {
                checkpoint.VideosDone = true;
                SaveCheckpoint();
            }
            CountFailures();

            // A whole run knows every video there is: the records of those that left the library go.
            if (newVideos == null && !options.VideoStepsTestOnly)
            {
                try
                {
                    List<string> gone;
                    lock (state) gone = GoneVideos.Forget(state, allPaths, LibraryFolders(_libraryManager, options), File.Exists, GoneVideos.FolderIsUp);
                    if (gone.Count > 0)
                    {
                        _store.Save(state);
                        // One pre-built string: paths may contain braces.
                        _log.Info($"SubRemover: {gone.Count} video{(gone.Count == 1 ? " is" : "s are")} no longer in the library; forgot what was noted about {(gone.Count == 1 ? "it" : "them")}:" +
                                  string.Concat(gone.Take(10).Select(g => "\n    " + g)) + (gone.Count > 10 ? $"\n    and {gone.Count - 10} more" : ""));
                    }
                }
                catch (Exception ex) { _log.Debug($"SubRemover: couldn't clear the records of videos that are gone: {ex.Message}"); }
            }

            // Steps 4 and 5 go through every video this run checked, also those checked before it was interrupted. Both skip
            // the files they already did (they save as they go), so a continued run carries on where they stopped.
            if (sideBySide)
            {
                if (findTask != null)
                {
                    lanes.Videos = "Videos done, waiting for Find subtitles";
                    ShowLanes();
                    found = await findTask.ConfigureAwait(false);
                    findTask = null;
                    // OCR as the last resort, now that Find subtitles is through: the videos it held get their chance.
                    if (processor.FindFirst != null)
                    {
                        lanes.Videos = "OCR after Find subtitles";
                        ShowLanes();
                        await OcrAfterFind(processor, options, history, state, checkedVideos, itemByPath, (p, o, r) => { NoteOutcome(p, o, r); Recount(p, o); },
                            limit, UnlessGone, share, cancellationToken).ConfigureAwait(false);
                        CountFailures();
                    }
                }
                lanes.Videos = "Videos done";
                RunSlots.Current?.VideosDone();
                ShowLanes();
                if (filesFeed != null)
                {
                    foreach (var held in heldForOcr)
                    {
                        filesFeed.Add(held);
                        lanes.FileQueued();
                    }
                    filesFeed.CompleteAdding();
                    ShowLanes();
                    await filesTask.ConfigureAwait(false);
                    filesTask = null;
                }
            }
            else
            {
                var subtitleVideos = share.Reachable(checkpoint != null ? checkpoint.Checked.ToList() : checkedVideos, cancellationToken);
                if (options.RemoveSubtitleAds || options.FixSubtitleTiming) Step = "cleaning up subtitle files";
                if (options.RemoveSubtitleAds) RemoveSubtitleAds(options, state, subtitleVideos, cancellationToken);
                if (options.FixSubtitleTiming) await FixSubtitleTiming(options, state, subtitleVideos, share, cancellationToken).ConfigureAwait(false);
            }

            // The whole run is done: nothing to continue.
            if (checkpoint != null) _checkpoints.Delete();
            CleanOldBackups(options, state);

            state.LastRun = new RunSummary
            {
                FinishedUtc = DateTime.UtcNow,
                DryRun = options.VideoStepsTestOnly,
                Changed = counts[Outcome.Changed],
                WouldChange = counts[Outcome.WouldChange],
                NothingToDo = counts[Outcome.NothingToDo],
                AlreadyDone = counts[Outcome.AlreadyDone],
                Failed = counts[Outcome.Failed],
                Skipped = counts[Outcome.SkippedAfterFailures],
                NoSpace = counts[Outcome.NoSpace],
                OverLimit = counts[Outcome.OverLimit],
                LogFile = runLog.FileName,
                Find = found,
                StoppedEarly = share.Problem != null,
                // Most videos failed and the share is gone now: say so instead of only counting failures.
                Problem = share.Problem != null ? share.Problem + $"; {counts[Outcome.ShareAway]} videos are left for the next run"
                    : wholeRunProblem ? Unreachable(LibraryFolders(_libraryManager, options)) : null
            };
            _store.Save(state);

            progress.Report(100);
            runLog.Summary("SubRemover finished: {0} changed, {1} would change (test mode), {2} nothing to do, {3} already done, {4} failed, {5} skipped after failing before (Errors tab). Details: {6}",
                counts[Outcome.Changed], counts[Outcome.WouldChange], counts[Outcome.NothingToDo], counts[Outcome.AlreadyDone], counts[Outcome.Failed],
                counts[Outcome.SkippedAfterFailures], runLog.FileName);
            if (counts[Outcome.Gone] > 0)
                runLog.Summary("SubRemover: {0} video{1} moved or deleted while the run was going", counts[Outcome.Gone], counts[Outcome.Gone] == 1 ? " was" : "s were");
            if (counts[Outcome.ShareAway] > 0)
                runLog.Summary("SubRemover: {0} video{1} left for the next run because the media share went away", counts[Outcome.ShareAway], counts[Outcome.ShareAway] == 1 ? " was" : "s were");
            if (counts[Outcome.OverLimit] > 0)
                runLog.Summary("SubRemover: {0} video{1} a change to the video file and wait{2} for later runs (Max videos to change per run: {3})",
                    counts[Outcome.OverLimit], counts[Outcome.OverLimit] == 1 ? " needs" : "s need", counts[Outcome.OverLimit] == 1 ? "s" : "", limit.Max);
            if (counts[Outcome.NoSpace] > 0)
                runLog.Summary("SubRemover: {0} video{1} left unchanged because there wasn't enough free disk space to rewrite {2}. Free some space; the next run tries again.",
                    counts[Outcome.NoSpace], counts[Outcome.NoSpace] == 1 ? " was" : "s were", counts[Outcome.NoSpace] == 1 ? "it" : "them");
            _log.Info(processor.Totals.Describe(options.VideoStepsTestOnly));
            if (options.NotifyOnErrors && !options.VideoStepsTestOnly)
            {
                var (title, text) = ErrorNotice.Build(failedForNotice, wholeRunProblem, counts[Outcome.NoSpace], runLog.FileName,
                    share.Problem == null ? null : share.Problem + $"; {counts[Outcome.ShareAway]} videos are left for the next run");
                ErrorNotice.Send(_notifications, _log, title, text);
            }
            }
            finally
            {
                // Stopped or failed part-way: the queues beside this one stop too, and the run waits until they have.
                lanesStop.Cancel();
                filesFeed?.CompleteAdding();
                foreach (var lane in new Task[] { findTask, filesTask })
                {
                    if (lane == null) continue;
                    try { await lane.ConfigureAwait(false); } catch (Exception) { }
                }
                lanesStop.Dispose();
                RunSlots.Current = null;
            }
        }

        /// <summary>
        /// How far this run is, for "Running – N% done": the share of all videos. "Max videos to change per run" doesn't
        /// end a run, so it doesn't count here.
        /// </summary>
        /// <param name="checkedSoFar">Videos checked, with those an interrupted run had already checked.</param>
        internal static double PercentDone(int checkedSoFar, int total) =>
            Math.Max(0, Math.Min(100, 100.0 * checkedSoFar / Math.Max(1, total)));

        /// <returns>How many videos a run may change; 0 is no limit. A run for new videos does all of them.</returns>
        internal static int LimitFor(PluginOptions options, bool newVideosOnly) => newVideosOnly ? 0 : options.MaxItemsPerRun;

        /// <summary>
        /// The run's first step. Its details go to Find subtitles' own log; this run's log gets the outcome.
        /// </summary>
        /// <returns>What it did, for the status line; null when it didn't run.</returns>
        private async Task<string> FindSubtitlesFirst(PluginOptions options, ISet<string> newVideos, CancellationToken ct, IProgress<double> progress,
            bool ownStatus = true)
        {
            var finder = Finder.FinderModule.Instance;
            if (finder == null) return null;
            if (ownStatus) Step = "finding subtitles";
            try
            {
                // Step 1 goes by its own Test mode (Run tab), whatever the other Test modes say.
                var (summary, skipped) = await finder.RunAsStep(newVideos, ct, progress).ConfigureAwait(false);
                if (summary == null)
                {
                    _log.Info("SubRemover: step 1, Find subtitles, was skipped: {0}", skipped);
                    return null;
                }
                var text = summary.Problem != null ? "didn't run: " + summary.Problem : Finder.Core.SubtitleFinder.Describe(summary);
                // One pre-built string: the text may contain braces.
                _log.Info($"SubRemover: step 1, Find subtitles: {text} Details: {summary.LogFile}");
                return text;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Its own log has the details. The other steps don't depend on it.
                _log.Warn("SubRemover: step 1, Find subtitles, failed ({0}); carrying on with the other steps", ex.Message);
                return "failed: " + ex.Message;
            }
            finally
            {
                if (ownStatus) Step = null;
            }
        }

        /// <summary>A progress report that goes to a delegate straight away (Progress&lt;T&gt; would post it to a context).</summary>
        private sealed class LaneProgress : IProgress<double>
        {
            private readonly Action<double> _report;
            public LaneProgress(Action<double> report) => _report = report;
            public void Report(double value) => _report(value);
        }

        /// <summary>
        /// Side by side, after Find subtitles is through: the videos whose OCR waited for it (OCR is the last resort) are
        /// checked again with what it found, so those it gave up on get their OCR in this run, not the next.
        /// </summary>
        private async Task OcrAfterFind(MediaProcessor processor, PluginOptions options, SubremoverState history, SubremoverState state,
            IList<string> checkedVideos, IDictionary<string, BaseItem> itemByPath, Action<string, Outcome, string> noteOutcome, ChangeLimit limit,
            Func<string, Outcome, Exception, Outcome> unlessGone, ShareWatch share, CancellationToken ct)
        {
            List<string> waiting;
            lock (state) waiting = checkedVideos.Where(p => state.OcrWaiting.ContainsKey(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (waiting.Count == 0) return;
            processor.FindFirst = Finder.FindFirst.Build(Finder.FinderModule.Instance, _libraryManager, options.RunFindSubtitles, _log);
            var done = 0;
            foreach (var path in waiting)
            {
                ct.ThrowIfCancellationRequested();
                if (!itemByPath.TryGetValue(path, out var item)) continue;
                // Its share stays away: it keeps waiting for its OCR.
                if (!share.CanReach(path) && !await share.WaitUntilBack(new[] { path }, NowWorking.Queue.Videos, ct).ConfigureAwait(false)) continue;
                Outcome outcome;
                string unexpected = null;
                try
                {
                    using (await RunSlots.EnterCurrent(path, true, ct).ConfigureAwait(false))
                    using (NowWorking.Begin(NowWorking.Queue.Videos, "Checking", path))
                    {
                        var video = await processor.Check(item, options, history, _store, ct).ConfigureAwait(false);
                        // "Max videos to change per run" counts these too, when the video file itself changes.
                        var held = video.Outcome == Outcome.OverLimit || (video.RewritesVideo && limit.Reached);
                        outcome = held
                            ? processor.LeaveForLater(video, options, history, _store)
                            : await processor.Change(video, options, history, _store, ct).ConfigureAwait(false);
                        if (video.RewritesVideo && (outcome == Outcome.Changed || outcome == Outcome.WouldChange)) limit.CountChanged();
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    outcome = unlessGone(path, Outcome.Failed, ex);
                    if (outcome == Outcome.Failed) _log.ErrorException("SubRemover: unexpected error on {0}", ex, path);
                    unexpected = "unexpected error: " + ex.Message;
                }
                if (unexpected == null) outcome = unlessGone(path, outcome, null);
                noteOutcome(path, outcome, processor.TakeProblem(path) ?? unexpected);
                if (outcome == Outcome.Changed || outcome == Outcome.WouldChange) done++;
            }
            _log.Info($"SubRemover: OCR after Find subtitles: {waiting.Count} video(s) had waited for it; {done} changed now");
        }

        /// <summary>
        /// Side by side, steps 4 and 5 as their own queue: each video as steps 2 and 3 hand it on, ads first, then timing
        /// (a video's ads are cleaned before its timing is measured, while the next video's ads are already being done).
        /// </summary>
        private async Task SubtitleFilesQueue(PluginOptions options, SubremoverState state, BlockingCollection<string> feed, RunLanes lanes, ShareWatch share, CancellationToken ct)
        {
            IEnumerable<string> Counted(IEnumerable<string> videos)
            {
                foreach (var video in videos)
                {
                    yield return video;
                    lanes.FileDone();
                    Step = lanes.Describe();
                }
            }

            // A video whose share went away gets both steps once it is back.
            IEnumerable<string> Reachable(IEnumerable<string> videos) => share.Reachable(videos, ct, lanes.FileDone);

            var videosIn = Reachable(feed.GetConsumingEnumerable());
            if (options.RemoveSubtitleAds && options.FixSubtitleTiming)
            {
                var toTiming = new BlockingCollection<string>();
                var ads = Task.Run(() =>
                {
                    try { RemoveSubtitleAds(options, state, PassOn(videosIn, toTiming), ct); }
                    finally { toTiming.CompleteAdding(); }
                });
                try
                {
                    await FixSubtitleTiming(options, state, Counted(Reachable(toTiming.GetConsumingEnumerable())), share, ct).ConfigureAwait(false);
                }
                finally
                {
                    try { await ads.ConfigureAwait(false); } catch (OperationCanceledException) { }
                }
            }
            else if (options.RemoveSubtitleAds)
            {
                RemoveSubtitleAds(options, state, Counted(videosIn), ct);
            }
            else if (options.FixSubtitleTiming)
            {
                await FixSubtitleTiming(options, state, Counted(videosIn), share, ct).ConfigureAwait(false);
            }
        }

        /// <summary>Hands each video on to <paramref name="next"/> once the one taking it from here asks for the one after.</summary>
        internal static IEnumerable<string> PassOn(IEnumerable<string> videos, BlockingCollection<string> next)
        {
            foreach (var video in videos)
            {
                yield return video;
                if (!next.IsAddingCompleted) next.Add(video);
            }
        }

        internal static string Validate(PluginOptions o, IEnumerable<string> libraryFolders, Func<string, bool> folderExists = null,
            IEnumerable<string> everyLibraryFolder = null)
        {
            if (string.IsNullOrWhiteSpace(o.Libraries)) return "no libraries selected";
            var unreachable = Unreachable(libraryFolders, folderExists);
            if (unreachable != null) return unreachable + ". Nothing was changed";
            if (o.RunRemoveTracks && PlannerSettings.ParseLanguages(o.KeepLanguages).Count == 0) return "no languages to keep - refusing to remove every subtitle";
            if (o.BackupMode == BackupMode.BackupFolder && !Directory.Exists(o.BackupFolder)) return "backup folder '" + o.BackupFolder + "' does not exist";
            if (o.BackupMode == BackupMode.BackupFolder) return BackupPaths.OverlapProblem(o.BackupFolder, everyLibraryFolder ?? libraryFolders);
            return null;
        }

        /// <summary>
        /// A plain problem when none of the ticked libraries' folders can be opened (the media share is down or its
        /// sign-in failed): without it a run shows a green "0 changed" or thousands of failed videos.
        /// </summary>
        internal static string Unreachable(IEnumerable<string> libraryFolders, Func<string, bool> folderExists = null)
        {
            var folders = (libraryFolders ?? Enumerable.Empty<string>()).Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
            if (folders.Count == 0) return null;
            folderExists = folderExists ?? (f => { try { return Directory.Exists(f) && Directory.EnumerateFileSystemEntries(f).Any(); } catch { return false; } });
            var missing = folders.Where(f => !folderExists(f)).ToList();
            if (missing.Count < folders.Count) return null;
            return "the media folder" + (missing.Count == 1 ? "" : "s") + " cannot be reached (" + string.Join(", ", missing) +
                   "); check that the share is up and that Emby can sign in to it";
        }

        private Dictionary<string, string> LibraryNames() =>
            _libraryManager.GetVirtualFolders()
                .Where(f => f.ItemId != null)
                .GroupBy(f => f.ItemId)
                .ToDictionary(g => g.Key, g => g.First().Name);

        /// <param name="onlyThese">New videos only: still limited to the libraries and path filter.</param>
        private List<BaseItem> FindVideos(PluginOptions options, ISet<string> onlyThese) => FindVideos(_libraryManager, options, onlyThese, _log);

        /// <summary>The videos in the selected libraries and path filter that SubRemover can rewrite.</summary>
        internal static List<BaseItem> FindVideos(ILibraryManager libraryManager, PluginOptions options, ISet<string> onlyThese, ILogger log)
        {
            var folders = SelectedLibraries(libraryManager, options);
            // The settings list only has the libraries' ids; this names them. One pre-built string: paths may contain braces.
            log.Info("SubRemover libraries: " + (folders.Count == 0 ? "none found"
                : string.Join(", ", folders.Select(f => $"{f.Name} ({string.Join("; ", f.Locations ?? Array.Empty<string>())})"))));
            var locations = folders.SelectMany(f => f.Locations ?? Array.Empty<string>()).Select(WithTrailingSeparator).ToArray();

            var items = locations.Length == 0
                ? Array.Empty<BaseItem>()
                : libraryManager.GetItemList(new InternalItemsQuery
                {
                    Recursive = true,
                    MediaTypes = new[] { "Video" },
                    IsVirtualItem = false,
                    HasPath = true,
                    PathStartsWithAny = locations
                });

            if (items.Length == 0)
            {
                var ids = folders.Select(f => long.TryParse(f.ItemId, out var id) ? id : 0).Where(id => id != 0).ToArray();
                if (ids.Length > 0)
                {
                    items = libraryManager.GetItemList(new InternalItemsQuery
                    {
                        Recursive = true,
                        MediaTypes = new[] { "Video" },
                        IsVirtualItem = false,
                        AncestorIds = ids
                    });
                }
            }

            return items
                .Where(i => !i.IsShortcut && !string.IsNullOrEmpty(i.Path))
                .Where(i => PathFilter.Matches(i.Path, options.OnlyPathContains))
                // Never a backup copy: a backup folder inside a library would otherwise be rewritten night after night.
                .Where(i => options.BackupMode != BackupMode.BackupFolder || !BackupPaths.IsInside(i.Path, options.BackupFolder))
                // Before File.Exists, so a run for a few new videos doesn't touch every file on the share.
                .Where(i => onlyThese == null || onlyThese.Contains(i.Path))
                .Where(i => FfmpegArgs.MuxerFor(i.Path) != null && File.Exists(i.Path))
                .GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static List<MediaBrowser.Model.Entities.VirtualFolderInfo> SelectedLibraries(ILibraryManager libraryManager, PluginOptions options)
        {
            var selected = new HashSet<string>((options.Libraries ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()));
            return libraryManager.GetVirtualFolders().Where(f => selected.Contains(f.ItemId)).ToList();
        }

        /// <summary>The ticked libraries' folders, each ending in a separator.</summary>
        internal static List<string> LibraryFolders(ILibraryManager libraryManager, PluginOptions options) =>
            SelectedLibraries(libraryManager, options).SelectMany(f => f.Locations ?? Array.Empty<string>()).Select(WithTrailingSeparator).ToList();

        /// <summary>Every Emby library's folders, ticked here or not: Emby would list backups in any of them as videos.</summary>
        internal static List<string> AllLibraryFolders(ILibraryManager libraryManager) =>
            libraryManager.GetVirtualFolders().SelectMany(f => f.Locations ?? Array.Empty<string>()).Select(WithTrailingSeparator).ToList();

        private static string WithTrailingSeparator(string path)
        {
            if (path.EndsWith("/") || path.EndsWith("\\")) return path;
            return path + (path.Contains("/") ? "/" : "\\");
        }

        /// <summary>
        /// Follows videos moved or renamed on the share (see <see cref="MovedVideos.Reconnect"/>) for the restore task and
        /// "Clean up old backup files", so a moved video's backup is neither forgotten nor offered for deletion. Saves the
        /// state when something moved. Call while holding <see cref="TaskGate"/>.
        /// </summary>
        internal static List<MovedVideos.Move> FollowMoves(ILibraryManager libraryManager, PluginOptions options, SubremoverState state,
            StateStore store, SearchOcrStore searchOcr, ILogger log)
        {
            var paths = FindVideos(libraryManager, options, null, log).Select(i => i.Path).ToList();
            var seen = state.RenamesSeen;
            var moves = MovedVideos.Reconnect(state, paths, File.Exists, MovedVideos.StampOrNull);
            if (moves.Count == 0 && state.RenamesSeen == seen) return moves;
            store.Save(state);
            if (moves.Count == 0) return moves;
            searchOcr?.ApplyMoves(moves);
            MoveHashes(moves, log);
            log.Info($"SubRemover: {moves.Count} video{(moves.Count == 1 ? "" : "s")} moved since an earlier run; their records and backups now follow them" +
                     string.Concat(moves.Take(10).Select(m => $"\n    {m.From} -> {m.To}")) + (moves.Count > 10 ? $"\n    and {moves.Count - 10} more" : ""));
            return moves;
        }

        private static void MoveHashes(List<MovedVideos.Move> moves, ILogger log)
        {
            try { Plugin.Instance?.OriginalHashes?.ApplyMoves(moves.Select(m => new KeyValuePair<string, string>(m.From, m.To))); }
            catch (Exception ex) { log.Warn($"SubRemover: couldn't move the original hashes of moved videos: {ex.Message}"); }
        }

        // Videos moved on the share keep their "already done" record, backup, "restored" mark and the subtitle files made
        // for them. In test mode only the preview copy changes.
        private void FollowMovedVideos(SubremoverState state, IList<BaseItem> items, bool dryRun)
        {
            var seen = state.RenamesSeen;
            var moves = MovedVideos.Reconnect(state, items.Select(i => i.Path).ToList(), File.Exists, MovedVideos.StampOrNull);
            if (!dryRun && (moves.Count > 0 || state.RenamesSeen != seen)) _store.Save(state);
            if (moves.Count == 0) return;
            if (!dryRun)
            {
                _searchOcr.ApplyMoves(moves);
                MoveHashes(moves, _log);
            }
            // One pre-built string: paths may contain braces.
            _log.Info($"SubRemover: {moves.Count} video{(moves.Count == 1 ? "" : "s")} moved since an earlier run" +
                      (dryRun ? " (test mode: a real run would note this)" : "") + "; their records and backups now follow them:" +
                      string.Concat(moves.Take(10).Select(m => $"\n    {m.From} -> {m.To}")) +
                      (moves.Count > 10 ? $"\n    and {moves.Count - 10} more" : ""));
        }

        // "Remove ads from subtitle files": the .srt files of the videos this run checked, only those new or changed since
        // they were last checked. Test mode only logs what would go, unless it lets subtitle files be cleaned up.
        private void RemoveSubtitleAds(PluginOptions options, SubremoverState state, IEnumerable<string> videos, CancellationToken ct)
        {
            var testOnly = !options.ChangesSubtitleFiles;
            var rules = options.AdRules();
            foreach (var problem in rules.Problems) _log.Warn($"SubRemover: 'Text to remove' (subtitle files): {problem}");
            var files = new SubtitleAdFiles(rules, testOnly, options.BackupMode, options.BackupFolder, _log);
            files.Begin(state);
            var looked = 0;
            var lastSaved = DateTime.UtcNow;
            try
            {
                foreach (var video in videos)
                {
                    ct.ThrowIfCancellationRequested();
                    List<string> srts;
                    try { srts = SubtitleAdFiles.FilesFor(video); }
                    catch (Exception ex) { _log.Debug($"SubRemover: couldn't list the subtitle files of {video}: {ex.Message}"); continue; }
                    // Side by side: no other queue works on this video while its files are cleaned.
                    using (RunSlots.EnterCurrent(video, false, ct).GetAwaiter().GetResult())
                    {
                        foreach (var srt in srts.Where(s => files.NeedsCheck(s, state)))
                        using (NowWorking.Begin(NowWorking.Queue.SubtitleFiles, "Looking for ads in", srt))
                        {
                            looked++;
                            files.Clean(srt, video, state);
                        }
                    }
                    // Saved as it goes: a run cut off by a restart carries on with the files not done yet.
                    if (!testOnly && DateTime.UtcNow - lastSaved > SaveEvery)
                    {
                        lock (state) _store.Save(state);
                        lastSaved = DateTime.UtcNow;
                    }
                }
                // Stopped while waiting for a share: the list just ended.
                ct.ThrowIfCancellationRequested();
                if (looked > 0 || files.Failed > 0)
                    _log.Info("SubRemover: ads in subtitle files" + (testOnly ? " (test mode)" : "") + ": " + files.Describe());
            }
            finally
            {
                // Also when stopped: the files already changed must be on the restore list. Locked: side by side, the
                // other queues change the state meanwhile.
                if (!testOnly) lock (state) _store.Save(state);
            }
        }

        // "Fix subtitle file timing": the .srt files of the videos this run checked, only videos with a file new or changed
        // since it was last measured (reading the audio is the slow part). Test mode only logs what it would do, unless it
        // lets subtitle files be cleaned up.
        private async Task FixSubtitleTiming(PluginOptions options, SubremoverState state, IEnumerable<string> videos, ShareWatch share, CancellationToken ct)
        {
            var testOnly = !options.ChangesSubtitleFiles;
            var files = new SubtitleTimingFiles(_runner, testOnly, options.DeleteOutOfSyncDuplicates, options.DeleteOtherVersionSubtitles, options.BackupMode, options.BackupFolder, _log, options.DeleteWayOffSubtitles);
            files.SkipExtracted = options.SkipExtractedTimingCopies;
            files.UntaggedAudioIsEnglish = options.WayOffUntaggedAudioIsEnglish;
            files.MarkForFinder = options.FindBetterWhenOff;
            var builtIn = options.CheckBuiltInSubtitleTiming ? new BuiltInTimingStore(_configurations, _json) : null;
            if (builtIn != null)
            {
                // One pre-built string each: the messages may contain braces.
                builtIn.Warn = message => _log.Warn("SubRemover: " + message);
                if (builtIn.LoadProblem != null)
                    _log.Warn($"SubRemover: the record of built-in subtitle timing ({BuiltInTimingStore.FileName}) couldn't be read ({builtIn.LoadProblem}); every video's built-in subtitles are measured again");
            }
            files.BuiltIn = builtIn;
            files.KeepOnly = MediaProcessor.SettingsFrom(options);
            files.NewFileWritten = _refresh;
            files.Begin(state);
            var lastSaved = DateTime.UtcNow;
            var saveLock = new object();
            void SaveAsItGoes(bool always)
            {
                lock (saveLock)
                {
                    if (!always && DateTime.UtcNow - lastSaved < SaveEvery) return;
                    // What was measured, moved or deleted, and the built-in record: a continued run skips those videos.
                    if (!testOnly) lock (state) _store.Save(state);
                    builtIn?.Save();
                    lastSaved = DateTime.UtcNow;
                }
            }
            try
            {
                // Reading a video's audio is the slow part: "Videos measured at once" of them side by side, at low
                // priority, as Check timing now does.
                using (var slots = new SemaphoreSlim(Math.Max(1, Math.Min(8, options.TimingVideosAtOnce))))
                {
                    var running = new List<Task>();
                    foreach (var video in videos)
                    {
                        // Stopped: start nothing more; the videos being measured stop too (below).
                        try { await slots.WaitAsync(ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { break; }
                        running.RemoveAll(t => t.IsCompleted);
                        running.Add(Task.Run(async () =>
                        {
                            try
                            {
                                // Side by side: this video only, and one of the heavy NAS slots for reading its audio.
                                // Measured again when the share went away meanwhile (what was finished isn't done twice).
                                do
                                {
                                    using (await RunSlots.EnterCurrentForAudio(video, ct).ConfigureAwait(false))
                                    using (NowWorking.Begin(NowWorking.Queue.SubtitleFiles, "Checking subtitle timing of", video))
                                        await files.Check(video, state, true, ct).ConfigureAwait(false);
                                }
                                while (!share.CanReach(video) && await share.WaitUntilBack(new[] { video }, NowWorking.Queue.SubtitleFiles, ct).ConfigureAwait(false));
                            }
                            catch (OperationCanceledException)
                            {
                            }
                            catch (Exception ex)
                            {
                                _log.Error($"SubRemover: couldn't check the subtitle timing of {video}: {ex.Message}");
                            }
                            finally
                            {
                                // The place first: a save that fails must never lose one (after a few the run would wait for ever).
                                slots.Release();
                                try { SaveAsItGoes(false); }
                                catch (Exception ex) { _log.Warn($"SubRemover: couldn't save the record during the subtitle timing step: {ex.Message}"); }
                            }
                        }));
                    }
                    await Task.WhenAll(running).ConfigureAwait(false);
                }
                ct.ThrowIfCancellationRequested();
                if (files.FilesChecked > 0 || files.Failed > 0 || files.BuiltInVideos > 0)
                    _log.Info("SubRemover: subtitle file timing" + (testOnly ? " (test mode)" : "") + ": " + files.Describe());
            }
            finally
            {
                // Also when stopped: the files already moved or deleted must be on the restore list.
                SaveAsItGoes(true);
            }
        }

        /// <summary>
        /// Why a video is skipped, for the Errors tab's history: how many runs it failed and the last one's reason and
        /// log, so the line says what went wrong without looking it up.
        /// </summary>
        internal static string SkipReason(SubremoverState state, string path)
        {
            FailedVideo failed;
            lock (state) state.Failures.TryGetValue(path, out failed);
            var last = failed?.Attempts?.OrderBy(a => a.Utc).LastOrDefault();
            var runs = failed != null ? $"failed {failed.Count} run{(failed.Count == 1 ? "" : "s")} in a row" : "failed too many runs in a row";
            if (last == null || string.IsNullOrWhiteSpace(last.Reason)) return runs;
            return $"{runs}, last on {last.Utc.ToLocalTime():d MMM HH:mm}: {last.Reason.Trim()}" +
                   (string.IsNullOrEmpty(last.LogFile) ? "" : $" (that run's log: {last.LogFile})");
        }

        private void CleanOldBackups(PluginOptions options, SubremoverState state)
        {
            if (options.VideoStepsTestOnly)
            {
                foreach (var entry in OldBackups(options, state, DateTime.UtcNow))
                    _log.Info("SubRemover [TEST MODE]: would delete old backup {0}", entry.BackupPath);
                return;
            }
            var result = CleanOldBackups(options, state, _log, DateTime.UtcNow);
            if (result.Deleted + result.Gone > 0) _store.Save(state);
        }

        internal struct OldBackupResult
        {
            public int Deleted, Gone, Kept;
            public long Bytes;
        }

        /// <summary>The video (or subtitle file) of a backup is there. When it isn't, the backup may be the only copy.</summary>
        internal static bool OriginalIsThere(BackupEntry entry) => SafeExists(entry.OriginalPath);

        /// <summary>A subtitle file SubTools deleted on purpose is supposed to be missing; a video never is.</summary>
        internal static bool MayBeOnlyCopy(BackupEntry entry) => !SubtitleAdFiles.IsSubtitleBackup(entry) && !OriginalIsThere(entry);

        private static bool SafeExists(string path)
        {
            try { return File.Exists(path); } catch (Exception) { return false; }
        }

        /// <summary>The backups past their "Delete backups older than (days)". Subtitle-file backups have their own,
        /// usually longer, time: they're tiny.</summary>
        internal static List<BackupEntry> OldBackups(PluginOptions options, SubremoverState state, DateTime now)
        {
            int DaysFor(BackupEntry b) => SubtitleAdFiles.IsSubtitleBackup(b) ? options.SubtitleBackupRetentionDays : options.BackupRetentionDays;
            return state.Backups.Where(b => DaysFor(b) > 0 && b.AgeFromUtc() < now.AddDays(-DaysFor(b))).ToList();
        }

        /// <summary>
        /// Deletes the backups that are past their time. A backup only comes off the list when its file is really gone
        /// (deleted now, or its folder's listing confirms it isn't there); otherwise it stays and is tried again next
        /// time. The caller saves the state.
        /// </summary>
        /// <param name="only">When given, only the old backups it says yes to (the ones ticked on the clean-up list).</param>
        internal static OldBackupResult CleanOldBackups(PluginOptions options, SubremoverState state, ILogger log, DateTime now, Func<BackupEntry, bool> only = null)
        {
            var result = new OldBackupResult();
            foreach (var entry in OldBackups(options, state, now))
            {
                if (only != null && !only(entry)) continue;
                // The age rule on its own never deletes the only copy: a backup whose video is missing (a restore that
                // failed half-way, a moved folder) stays until the owner ticks it on the clean-up list.
                if (only == null && !SafeExists(entry.OriginalPath))
                {
                    result.Kept++;
                    log.Info("SubRemover: kept the old backup {0}: its video {1} isn't there", entry.BackupPath, entry.OriginalPath);
                    continue;
                }
                long bytes = 0;
                try { bytes = new FileInfo(entry.BackupPath).Length; } catch (Exception) { }
                var days = SubtitleAdFiles.IsSubtitleBackup(entry) ? options.SubtitleBackupRetentionDays : options.BackupRetentionDays;
                switch (BackupCleanup.Remove(entry.BackupPath, out var why))
                {
                    case BackupCleanup.Result.Deleted:
                        state.Backups.Remove(entry);
                        result.Deleted++;
                        result.Bytes += bytes;
                        log.Info("SubRemover: deleted backup older than {0} days: {1}", days, entry.BackupPath);
                        break;
                    case BackupCleanup.Result.AlreadyGone:
                        state.Backups.Remove(entry);
                        result.Gone++;
                        log.Info("SubRemover: backup older than {0} days was already gone, taken off the list: {1}", days, entry.BackupPath);
                        break;
                    default:
                        result.Kept++;
                        log.Warn("SubRemover: could not delete old backup {0} ({1}); it stays on the list and is tried again next run", entry.BackupPath, why);
                        break;
                }
            }
            return result;
        }
    }
}
