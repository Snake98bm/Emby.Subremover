using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Subremover.Finder.Core;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Tasks;

namespace Emby.Subremover.Finder.ScheduledTasks
{
    /// <summary>
    /// "Find subtitles": goes through the chosen libraries in the chosen order and downloads a checked .srt file for each
    /// video that needs one, until the day's downloads are used up. Started by SubFinder's own timer shortly before the
    /// daily limit resets, by Run now, or by a schedule you add under Scheduled Tasks.
    /// </summary>
    public class FindSubtitlesTask : IScheduledTask
    {
        private readonly ILibraryManager _libraryManager;
        private readonly ILogger _embyLog;
        private readonly string _logDirectory;
        private readonly string _configFolder;
        private readonly ISubtitleManager _subtitles;
        private readonly IFfmpegManager _ffmpeg;
        private readonly IJsonSerializer _json;
        private readonly IProviderManager _providerManager;
        private readonly IFileSystem _fileSystem;
        private readonly IUserManager _users;
        private readonly IUserDataManager _userData;

        public FindSubtitlesTask(ILibraryManager libraryManager, ILogManager logManager, IFfmpegManager ffmpegManager, IJsonSerializer json,
            IApplicationPaths appPaths, ISubtitleManager subtitleManager, IProviderManager providerManager, IFileSystem fileSystem,
            IUserManager users, IUserDataManager userData)
        {
            _libraryManager = libraryManager;
            _embyLog = logManager.GetLogger("SubFinder");
            _logDirectory = Emby.Subremover.RunLog.FolderIn(appPaths.PluginConfigurationsPath);
            _configFolder = appPaths.PluginConfigurationsPath;
            _subtitles = subtitleManager;
            _ffmpeg = ffmpegManager;
            _json = json;
            _providerManager = providerManager;
            _fileSystem = fileSystem;
            _users = users;
            _userData = userData;
        }

        public string Name => "Find subtitles";
        public string Key => "SubToolsFindSubtitles";
        public string Description =>
            "Downloads a matching, checked .srt subtitle for videos that have none, within the daily download limit. " +
            "It is also the first step of SubTools' own run (the SubTools run task), which is the one to schedule; on a day " +
            "without such a run SubTools starts this one by itself shortly before the limit resets. Configure under Plugins → SubTools, Find subtitles tab.";
        public string Category => "SubTools";

        // No trigger of its own: SubFinder's timer starts it by UTC time, which an Emby trigger (local time) can't follow.
        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();

        public async Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            // Two copies of SubTools in the plugins folder would both change the same files: nothing runs (banner on the page).
            var twoCopies = Emby.Subremover.Plugin.BlockedBecause();
            if (twoCopies != null) throw new InvalidOperationException(twoCopies);
            var plugin = FinderModule.Instance;
            var blocked = plugin.Blocked();
            if (blocked != null)
            {
                // Nothing is written: the state and record files are the old plugin's too while it runs.
                _embyLog.Warn("SubTools: finding subtitles is off: " + blocked);
                return;
            }
            // Started with "Find subtitles now" / "Find subtitles only": no folder is opened for videos Emby already lists a subtitle for.
            var quick = plugin.TakeStartedByHand();
            var summary = await RunOnce(plugin.OptionsForRun(), plugin.TakeRetryPaths(), null, false, cancellationToken, progress, quick).ConfigureAwait(false);
            if (summary == null) _embyLog.Info("SubFinder: not started: a SubTools run is finding subtitles right now");
        }

        // One at a time: this task, or the first step of a SubTools run. Both write the same state and download record.
        private static int _running;

        /// <summary>A find is going right now: this task, or the first step of a SubTools run.</summary>
        internal static bool Busy => Volatile.Read(ref _running) != 0;

        /// <summary>
        /// One run: by this task, or as the first step of a SubTools run.
        /// </summary>
        /// <param name="retry">Only these videos, ticked on the Not found tab; null otherwise.</param>
        /// <param name="only">Only these videos (ones Emby just added); null for every video.</param>
        /// <param name="asStep">The first step of a SubTools run, which carries on whatever this finds.</param>
        /// <param name="quick">
        /// Started by hand: only the videos Emby lists without a subtitle in a wanted language (and the ones marked for a better
        /// one or on the Not found tab) are looked at, so no folder on the share is opened for the thousands that have one.
        /// </param>
        /// <returns>What it did; null when it didn't start because another one is going.</returns>
        internal async Task<RunSummary> RunOnce(FinderPluginOptions options, ISet<string> retry, ISet<string> only, bool asStep,
            CancellationToken cancellationToken, IProgress<double> progress, bool quick = false)
        {
            // A moment's wait: Retry and Remove on the page hold this for an instant while they save.
            for (var tries = 0; !TryBegin(); tries++)
            {
                if (tries >= 50) return null;
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
            try
            {
                return await RunLocked(options, retry, only, asStep, cancellationToken, progress, quick).ConfigureAwait(false);
            }
            finally
            {
                End();
            }
        }

        /// <summary>
        /// Takes the one-at-a-time place a find holds, for something that changes the same state and record files
        /// (Retry and Remove on the page). False when a find is going.
        /// </summary>
        internal static bool TryBegin() => Interlocked.CompareExchange(ref _running, 1, 0) == 0;

        internal static void End() => Interlocked.Exchange(ref _running, 0);

        private async Task<RunSummary> RunLocked(FinderPluginOptions options, ISet<string> retry, ISet<string> only, bool asStep,
            CancellationToken cancellationToken, IProgress<double> progress, bool quick)
        {
            var plugin = FinderModule.Instance;
            var startedUtc = DateTime.UtcNow;
            var store = new FinderStateStore(_configFolder, _json);
            using (var log = new RunLog(_logDirectory, RunLog.RunLogPrefix, _embyLog))
            {
                log.Summary("SubFinder {0}: {1}{2}{3}. Details: {4}", FinderModule.VersionText,
                    options.TestMode ? "test run (nothing is downloaded)" : "finding subtitles",
                    retry != null ? $", retrying {retry.Count} video{(retry.Count == 1 ? "" : "s")} from the Not found tab"
                    : only != null ? $" for {only.Count} video{(only.Count == 1 ? "" : "s")} just added to the library" : "",
                    asStep ? " (first step of a SubTools run)" : quick && retry == null && only == null ? ", started by hand: only videos that need one" : "", log.FileName);
                FinderStateFile state;
                try
                {
                    state = store.Load();
                }
                catch (Exception ex)
                {
                    // Not a run on an empty state: saving that would write over the Errors list, and videos that kept
                    // failing would use downloads again. Nothing is saved; Emby shows the task as failed with this reason.
                    log.Error("SubFinder didn't run: " + ex.Message);
                    throw;
                }
                // A retry from the Errors tab and a test run leave the list and the version alone.
                if (retry == null && only == null && !options.TestMode)
                {
                    var forgotten = Failures.ForgetAfterUpdate(state, FinderModule.VersionText, options.RetryAfterUpdate);
                    if (forgotten.Count > 0)
                    {
                        log.Summary("SubFinder was updated to {0}: trying the {1} video{2} on the Not found tab again.", FinderModule.VersionText,
                            forgotten.Count, forgotten.Count == 1 ? "" : "s");
                        var failureLog = plugin.FailureLog;
                        foreach (var line in Emby.Subremover.Core.HistoryFold.LinesFor("FORGOTTEN ", forgotten,
                                     "SubFinder was updated to " + FinderModule.VersionText + ", so this run tries it again"))
                            failureLog.Write(line);
                    }
                }
                RunSummary summary;
                try
                {
                    summary = await Run(log, options, state, store, retry, only, cancellationToken, progress, quick).ConfigureAwait(false);
                }
                // Only Stop ends a run this way. The same error from something that gave up waiting is a failure.
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    store.Save(state);
                    log.Summary("SubFinder: stopped. What it had done is kept.");
                    throw;
                }
                catch (Exception ex)
                {
                    log.ErrorException("SubFinder: the run failed", ex);
                    var problem = ex is OperationCanceledException ? "something it was waiting for gave no answer in time" : ex.Message;
                    summary = new RunSummary { Problem = problem, LogFile = log.FileName, TestMode = options.TestMode };
                }
                summary.FinishedUtc = DateTime.UtcNow;
                summary.LogFile = log.FileName;
                state.LastRun = summary;
                // A real run by SubTools: the daily start of its own isn't needed while these keep coming.
                // Through the whole list, for real: every video it looks for has had its turn.
                if (retry == null && only == null && !options.TestMode && summary.Problem == null && string.IsNullOrEmpty(summary.Stopped))
                    state.LastFullPassStartedUtc = summary.ListStartedUtc ?? startedUtc;
                // Not a run for a few new videos: that one didn't go through the list.
                if (asStep && only == null && !options.TestMode && summary.Problem == null) state.LastStepUtc = summary.FinishedUtc;
                store.Save(state);
                log.Summary("SubFinder finished: {0}", summary.Problem != null ? "didn't run: " + summary.Problem : SubtitleFinder.Describe(summary));
                return summary;
            }
        }

        // For a run started by hand: may this video need a download? Only Emby's own list of its subtitles is read
        // (embyTracks; null when Emby has no item for it, which always stays in).
        internal static bool QuickMayNeed(string path, IEnumerable<SubtitleTrack> embyTracks, IList<string> languages, FinderPluginOptions options,
            ICollection<string> marked, ICollection<string> notFound)
        {
            if (embyTracks == null) return true;
            if (marked != null && marked.Contains(path)) return true;
            // Kept, so a video that has its subtitle now comes off the Not found tab as in any run.
            if (notFound != null && notFound.Contains(path)) return true;
            return SubtitleNeeds.Missing(languages, embyTracks, options.UntaggedCounts, options.PictureSubtitlesCount).Count > 0;
        }

        private async Task<RunSummary> Run(RunLog log, FinderPluginOptions options, FinderStateFile state, FinderStateStore store, ISet<string> retry,
            ISet<string> only, CancellationToken ct, IProgress<double> progress, bool quick)
        {
            var languages = options.WantedLanguageList().ToList();
            if (string.IsNullOrWhiteSpace(options.Libraries) || languages.Count == 0)
                return new RunSummary { Problem = "tick libraries on SubTools' Run tab and choose languages to find (Find subtitles tab, Matching) first", TestMode = options.TestMode };

            var record = new DownloadRecord(_configFolder, _json);
            // Read now: a record that can't be read stops the run here, before anything is asked for or downloaded.
            record.Open();
            var shared = new SharedHashStore(_configFolder, _json);
            var nowUtc = DateTime.UtcNow;
            var dayStart = RunSchedule.LastMidnightUtc(nowUtc);

            // ---- the sources, own account first, each with what it may download in this run
            var sources = new List<SourceBudget>();
            string ownProblem = null;
            if (options.UseOwnAccount)
            {
                if (!options.OwnAccountReady)
                {
                    log.Warn("SubFinder: the own OpenSubtitles account is switched on but its API key, username or password is missing (Find subtitles → Accounts tab); not used");
                    state.OwnQuota = new QuotaSnapshot { CheckedUtc = nowUtc, Problem = "the API key, username or password is missing" };
                }
                else
                {
                    var own = new OpenSubtitlesSource(options.OwnApiKey, options.OwnUserName, options.OwnPassword, FinderModule.UserAgent, log,
                        path => shared.OriginalHashOf(path) ?? OpenSubtitlesHash.Compute(path));
                    try
                    {
                        var quota = await own.GetQuota(ct).ConfigureAwait(false);
                        state.OwnQuota = new QuotaSnapshot { Remaining = quota.Remaining, Allowed = quota.Allowed, ResetUtc = quota.ResetUtc, CheckedUtc = nowUtc };
                        var left = Budget.ForOwn(quota.Remaining, options.OwnDailyLimit, record.CountSince(Accounts.Own, dayStart));
                        log.Info($"SubFinder's own account: {OpenSubtitlesSource.DescribeQuota(quota)} This run may use {Show(left)}.");
                        sources.Add(new SourceBudget(own, left));
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        // Logged once, shown on the Run tab, and the run carries on with Emby's account.
                        ownProblem = ex is OperationCanceledException ? "OpenSubtitles gave no answer in time" : ex.Message;
                        state.OwnQuota = new QuotaSnapshot { CheckedUtc = nowUtc, Problem = ownProblem };
                        log.Warn($"SubFinder: the own OpenSubtitles account can't be used: {ownProblem}" +
                                 (options.UseEmbyAccount ? ". Carrying on with Emby's account." : ""));
                        FailureLogFile().Write($"SOURCE   {Accounts.Label(Accounts.Own)}: {ownProblem} [{log.FileName}]");
                    }
                }
            }
            if (options.UseEmbyAccount)
            {
                var usedHere = record.CountSince(Accounts.Emby, dayStart);
                var usedElsewhere = shared.DownloadsSince(dayStart);
                var left = Budget.ForEmby(options.EmbyDailyLimit, options.EmbyLeaveUnused, usedHere, usedElsewhere);
                log.Info($"Emby's account: daily limit {(options.EmbyDailyLimit <= 0 ? "none" : options.EmbyDailyLimit.ToString())}; since midnight UTC SubFinder used {usedHere} " +
                         $"and SubRemover/AudioRemover {usedElsewhere}; {options.EmbyLeaveUnused} left unused on purpose. This run may use {Show(left)}.");
                // SubTools' own SubDL and SubSource sources take the place of Emby downloaders of the same sites.
                var skip = new List<string>();
                if (options.SubDlReady) skip.Add("subdl");
                if (options.SubSourceReady) skip.Add("subsource");
                var emby = new SourceBudget(new EmbySubtitleSource(_subtitles, log, skip), left) { UsedElsewhere = () => shared.DownloadsSince(dayStart) };
                emby.Recount();
                sources.Add(emby);
            }
            AddKeySource(options.UseSubDl, options.SubDlApiKey, Accounts.SubDl, options.SubDlDailyLimit,
                () => new SubDlSource(options.SubDlApiKey, FinderModule.UserAgent, log, allowRar: options.AllowRarFiles), sources, record, dayStart, log);
            AddKeySource(options.UseSubSource, options.SubSourceApiKey, Accounts.SubSource, options.SubSourceDailyLimit,
                () => new SubSourceSource(options.SubSourceApiKey, FinderModule.UserAgent, log,
                    pacer: RequestPacer.For(Accounts.Label(Accounts.SubSource), options.SubSourceRequestsPerMinute, options.SubSourceRequestsPerHour), allowRar: options.AllowRarFiles), sources, record, dayStart, log);
            if (sources.Count == 0)
                return new RunSummary
                {
                    Problem = ownProblem != null
                        ? $"the own OpenSubtitles account couldn't be used ({ownProblem.TrimEnd('.', ' ')}) and no other source is on (Find subtitles → Accounts tab)"
                        : "there's no source to download with: turn one on and set it up (Find subtitles → Accounts tab)",
                    TestMode = options.TestMode
                };
            // In the order on the Accounts tab.
            var order = Accounts.Order(options.SourceOrder);
            sources = sources.OrderBy(b => order.IndexOf(b.Source.Account)).ToList();
            log.Info("SubFinder: sources in order: " + string.Join(", ", sources.Select(b => Accounts.Label(b.Source.Account))));

            // ---- the videos, in the chosen order
            var videos = VideoList.Find(_libraryManager, options, retry ?? only, log);
            var paths = videos.Select(v => v.Path).ToList();
            // A show folder Emby matched to another show: every search would go by the wrong show's ids.
            if (options.SkipMismatchedShows) videos = SkipMismatchedShows(videos, options, log);
            // Only with the whole list: with a few videos every other one would look moved or gone.
            if (!options.TestMode && retry == null && only == null)
            {
                var followed = record.FollowMoves(paths, File.Exists) + Failures.FollowMoves(state, paths, File.Exists);
                // Moved or deleted, and no longer in Emby: off the Not found list. After moves are followed.
                var listed = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
                var left = paths.Count == 0 ? new List<string>() : Emby.Subremover.Core.GoneVideos.Find(state.Failures.Keys.ToList(),
                    p => listed.Contains(p) || _libraryManager.FindByPath(p, false) != null,
                    GoneFromEmby.Folders(_libraryManager), File.Exists, Emby.Subremover.Core.GoneVideos.FolderIsUp);
                foreach (var p in left) Failures.Forget(state, p);
                if (left.Count > 0)
                {
                    log.Info($"SubFinder: {left.Count} video{(left.Count == 1 ? "" : "s")} taken off the Not found list: {GoneFromEmby.Why}");
                    foreach (var line in Emby.Subremover.Core.HistoryFold.LinesFor("FORGOTTEN ", left, GoneFromEmby.Why)) FailureLogFile().Write(line);
                }
                if (followed > 0) log.Info($"SubFinder: {followed} moved or renamed video{(followed == 1 ? "" : "s")} kept their download record");
            }
            if (options.NextUpFirst)
            {
                var marked = ProcessingOrder.MarkNextUp(videos, VideoList.WatchedLately(_libraryManager, _users, _userData, 30, log));
                log.Info($"SubFinder: {marked} next episode{(marked == 1 ? "" : "s")} of shows being watched go first");
            }
            videos = ProcessingOrder.Sort(videos, options.OrderGroup, options.OrderWithin, options.NextUpFirst);
            log.Info($"SubFinder: {videos.Count} movies and episodes; order: {SettingsLayout.Describe(nameof(FinderPluginOptions.OrderGroup)).Options.First(o => o.Value == options.OrderGroup.ToString()).Name}, " +
                     $"{SettingsLayout.Describe(nameof(FinderPluginOptions.OrderWithin)).Options.First(o => o.Value == options.OrderWithin.ToString()).Name}; " +
                     $"languages: {string.Join(", ", languages)}");

            // Languages SubTools' timing check found off in a way a move can't fix: looked for again, as if the video had none.
            var better = BetterWanted(log);

            // Started by hand: straight to the videos that need a download. Which subtitles a video has is taken from what
            // Emby knows, so no folder on the share is opened for the ones that have one. A video whose subtitle Emby hasn't
            // noticed yet stays in: its folder is looked in as always before anything is downloaded.
            if (quick && retry == null && only == null)
            {
                var before = videos.Count;
                // With "Rescan media" done, the videos it found without one too (a subtitle Emby still lists but that is gone).
                var rescanned = FinderModule.Instance?.RescannedNeeds();
                videos = videos.Where(v => (rescanned != null && rescanned.Contains(v.Path)) ||
                    QuickMayNeed(v.Path, v.Item is BaseItem ? VideoList.EmbyTracksOf(v) : null, languages, options, better?.Keys, state.Failures?.Keys)).ToList();
                log.Info($"SubFinder: started by hand, so only the {videos.Count} of {before} videos that Emby lists without a " +
                         $"{string.Join("/", languages)} subtitle (or that are marked for a better one, or on the Not found tab) are looked at; " +
                         $"the other {before - videos.Count} already have one");
            }

            // Where a search that was cut off left off. Not for a test run, a retry or a few new videos: those do their own list.
            var place = options.TestMode || retry != null || only != null ? null
                : new FindPlace(_configFolder, FindPlaceKey(options, languages));
            if (place != null)
            {
                place.KeepOnly(paths);
                videos = place.Arrange(videos, DateTime.UtcNow, out var fresh, out var toGo, out var again);
                if (fresh + again > 0)
                    log.Info($"SubFinder: the last search was cut off, so this one carries on where it stopped: {toGo} video{(toGo == 1 ? "" : "s")} still to do" +
                             (fresh > 0 ? $"; {fresh} had their turn in the past {FindPlace.Fresh.TotalHours:0} hours" : "") +
                             (again > 0 ? $"; {again} had theirs longer ago and get another after that" : ""));
            }

            var settings = new FinderSettings
            {
                TestMode = options.TestMode,
                DownloadsPerVideo = options.DownloadsPerVideo,
                // A retry from the Errors tab does the ticked videos, however many.
                SearchesPerRun = retry != null ? 0 : options.SearchesPerRun,
                DownloadsPerRun = retry != null ? 0 : options.DownloadsPerRun,
                MaxFailedRuns = retry != null ? 0 : options.MaxFailedRuns,
                RetryNothingDays = options.RetryNothingDays,
                // A retry from the Errors tab already does the ticked videos.
                RetryErrorsWhenDone = retry == null && options.RetryErrorsWhenDone,
                RetryErrorDownloads = options.RetryErrorDownloads,
                Matching = new MatchingRules { HashOnly = options.HashOnly, AllowHearingImpaired = options.AllowHearingImpaired, AllowMachineTranslated = options.AllowMachineTranslated },
                Checks = new CheckSettings { ToleranceMs = options.TimingToleranceMs, Unsure = options.UnsureTiming, CheckTiming = options.CheckTiming },
                AdRules = options.RemoveAds ? AdRules() : null
            };

            var stillNeeded = options.TestMode ? null : FinderModule.Instance?.StillNeeded;
            var speech = new SpeechReader(Emby.Subremover.Core.FfmpegRunner.FromEmby(_ffmpeg));
            // A library folder that is already away while others are there isn't waited for: it may be gone for good.
            // One pre-built string: paths may contain braces.
            var share = new Emby.Subremover.Core.ShareWatch(Emby.Subremover.Core.ShareWatch.WorthWaitingFor(GoneFromEmby.Folders(_libraryManager)), line => log.Warn("SubFinder: " + line), waits: true);
            var finder = new SubtitleFinder(sources, record, state, settings, log, log.FileName)
            {
                // In a side-by-side SubTools run, reading a video's audio waits for that video and a heavy NAS slot.
                ReadSpeech = async (video, token) =>
                {
                    using (await Emby.Subremover.Core.RunSlots.EnterCurrentForAudio(video.Path, token).ConfigureAwait(false))
                        return await speech.Read(video.Path, token).ConfigureAwait(false);
                },
                FailureLog = FailureLogFile(),
                SuccessLog = new EventLog(_logDirectory, EventLog.SuccessesName),
                Place = place,
                SaveState = () => { store.Save(state); stillNeeded?.Save(); },
                IsThere = File.Exists,
                // The media share went away (a switch or the NAS restarts): looked at every few minutes until it's back.
                ShareIsAway = path => !share.CanReach(path),
                WaitForShare = (away, token) => share.WaitUntilBack(away, Emby.Subremover.Core.NowWorking.Queue.Find, token),
                Saved = (video, path) =>
                {
                    // In the count at once: with another language still missing it stays on the list.
                    stillNeeded?.Set(video.Path, SubtitleNeeds.Missing(languages, VideoList.TracksOf(video), options.UntaggedCounts, options.PictureSubtitlesCount).Count > 0);

                    // So Emby lists the new subtitle without waiting for a library scan.
                    if (video.Item is BaseItem item)
                        _providerManager.QueueRefresh(item.InternalId, new MetadataRefreshOptions(_fileSystem)
                        {
                            MetadataRefreshMode = MetadataRefreshMode.Default,
                            ReplaceAllMetadata = false
                        }, RefreshPriority.Normal);
                }
            };


            IList<string> Needs(VideoRef video)
            {
                // Not "needs nothing": that would take it off the Errors tab and start its count of failed runs again.
                if (!File.Exists(video.Path)) return null;
                // A video Emby only just added, whose tracks it hasn't read yet: a subtitle built into it would be
                // missed and a download spent on it. The next run looks again.
                if (only != null && video.Item is BaseItem added && added.GetMediaStreams().Count == 0)
                    throw new InvalidOperationException("Emby hasn't read its tracks yet");
                var missing = SubtitleNeeds.Missing(languages, VideoList.TracksOf(video), options.UntaggedCounts, options.PictureSubtitlesCount);
                stillNeeded?.Set(video.Path, missing.Count > 0);
                if (better == null || !better.TryGetValue(video.Path, out var off)) return missing;
                var files = SubtitleNeeds.FilesWithPathsNextTo(video.Path).Select(f => (f.Path, f.Track.Language, f.Track.IsForced));
                var again = Emby.Subremover.Core.BetterSubtitles.StillWanted(off, languages, files)
                    .Where(l => !missing.Contains(l, StringComparer.OrdinalIgnoreCase)).ToList();
                if (again.Count == 0) return missing;
                log.Info($"SubFinder: {video.Path}: its {string.Join(", ", again)} subtitle is off in a way a move can't fix (SubTools' timing check); looking for a better one");
                return missing.Concat(again).ToList();
            }

            try
            {
                await finder.Run(videos, Needs, progress, ct).ConfigureAwait(false);
                if (finder.Totals.Stopped == null) place?.Finished(videos.Select(v => v.Path));
                finder.Totals.ListStartedUtc = finder.EarliestTurnUtc;
            }
            finally
            {
                stillNeeded?.Save();
                place?.Save();
                // Also when the run was stopped: what the accounts said last is what the Run tab shows.
                foreach (var s in sources)
                {
                    if (s.Source.Account == Accounts.Own && s.LastQuota != null && state.OwnQuota != null)
                    {
                        state.OwnQuota.Remaining = s.LastQuota.Remaining ?? state.OwnQuota.Remaining;
                        state.OwnQuota.ResetUtc = s.LastQuota.ResetUtc ?? state.OwnQuota.ResetUtc;
                        state.OwnQuota.CheckedUtc = DateTime.UtcNow;
                    }
                    if (s.Source.Account == Accounts.Emby && s.Refused) state.EmbyRefusedUtc = DateTime.UtcNow;
                }
            }
            return finder.Totals;
        }

        // What decides whether a video needs a subtitle and where it's looked for: when that changes, every video gets its turn again.
        internal static string FindPlaceKey(FinderPluginOptions options, IEnumerable<string> languages) => string.Join("|",
            string.Join(",", languages), options.UntaggedCounts, options.PictureSubtitlesCount,
            options.UseOwnAccount, options.UseEmbyAccount, options.SubDlReady, options.SubSourceReady,
            options.HashOnly, options.AllowHearingImpaired, options.AllowMachineTranslated);

        // One list of ad lines for both tools: "Text to remove" on the Subtitle files tab, with its two credit settings.
        private static SubtitleAdRules AdRules()
        {
            var tools = Emby.Subremover.Plugin.Instance?.Options;
            return tools == null
                ? new SubtitleAdRules(SubtitleAdRules.DefaultList)
                : new SubtitleAdRules(tools.SubtitleAdText, tools.RemoveSubtitleCredits, tools.RemoveCaptionCredits);
        }

        /// <summary>
        /// "Have Find subtitles look for a better one" (Subtitle files tab): the videos SubTools' timing check marked, or
        /// null when that is off or the list can't be read (then nothing is looked for again).
        /// </summary>
        private static Dictionary<string, Emby.Subremover.Core.BetterWantedVideo> BetterWanted(RunLog log)
        {
            var plugin = Emby.Subremover.Plugin.Instance;
            if (plugin == null || !plugin.Options.FindBetterWhenOff) return null;
            try
            {
                var marked = plugin.BetterWanted();
                if (marked.Count > 0)
                    log.Info($"SubFinder: {marked.Count} video{(marked.Count == 1 ? " has" : "s have")} subtitles that are off in a way a move can't fix " +
                             "(SubTools' timing check): their languages are looked for again");
                return marked;
            }
            catch (Exception ex)
            {
                log.Warn($"SubFinder: SubTools' list of subtitles that are off can't be read ({ex.Message}); they aren't looked for again this run");
                return null;
            }
        }

        /// <summary>SubDL or SubSource, when it's on and has its key, with what's left of its own daily cap.</summary>
        private static void AddKeySource(bool on, string key, string account, int dailyLimit, Func<ISubtitleSource> make,
            List<SourceBudget> sources, DownloadRecord record, DateTime dayStart, RunLog log)
        {
            if (!on) return;
            var label = Accounts.Label(account);
            if (string.IsNullOrWhiteSpace(key))
            {
                log.Warn($"SubFinder: {label} is switched on but has no API key (Find subtitles → Accounts tab); not used");
                return;
            }
            var used = record.CountSince(account, dayStart);
            var left = Budget.ForCap(dailyLimit, used);
            log.Info($"{label}: {used} downloaded since midnight UTC; daily cap {(dailyLimit <= 0 ? "none" : dailyLimit.ToString())}. This run may use {Show(left)}.");
            sources.Add(new SourceBudget(make(), left));
        }

        /// <summary>The videos without the episodes of shows whose folder names another show; one warning per show.</summary>
        private List<VideoRef> SkipMismatchedShows(List<VideoRef> videos, FinderPluginOptions options, RunLog log)
        {
            var keep = new List<VideoRef>(videos.Count);
            foreach (var show in videos.GroupBy(v => v.IsEpisode ? v.SeriesFolder ?? "" : null))
            {
                string why = null;
                if (!string.IsNullOrEmpty(show.Key))
                {
                    var first = show.First();
                    var folder = show.Key.TrimEnd('\\', '/').Split('\\', '/').Last();
                    if (!ShowMatch.Confirmed(options.ConfirmedShowFolders, folder) && !ShowMatch.NamesId(folder, first.SeriesImdbId, first.SeriesTmdbId, first.SeriesTvdbId))
                        why = ShowMatch.WhyNot(folder, first.SeriesName, first.SeriesOriginalTitle);
                }
                if (why == null) { keep.AddRange(show); continue; }
                log.Warn($"SubFinder: skipped {show.Count()} episode{(show.Count() == 1 ? "" : "s")} in {show.Key}: {why}");
                try { FailureLogFile().Write($"SKIPPED  {show.Key}: {show.Count()} episodes: {why} [{log.FileName}]"); } catch (Exception) { }
            }
            return keep;
        }

        private EventLog FailureLogFile() => new EventLog(_logDirectory, EventLog.FailuresName);

        private static string Show(int downloads) => downloads >= Budget.NoLimit ? "any number of downloads" : downloads + (downloads == 1 ? " download" : " downloads");
    }
}
