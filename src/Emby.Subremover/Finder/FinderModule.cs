using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Emby.Subremover.Finder.Core;
using Emby.Subremover.Finder.ScheduledTasks;
using MediaBrowser.Common;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Tasks;

namespace Emby.Subremover.Finder
{
    /// <summary>
    /// SubFinder, moved into SubTools (1.3.0): finds matching .srt subtitles for videos that have none in the chosen
    /// languages. Keeps SubFinder's own settings (SubFinder.json), record and state files in Emby's plugin settings
    /// folder, so a server that had SubFinder carries on where it left off. Not a plugin of its own: SubTools' FinderModule
    /// makes it and adds its settings page.
    /// </summary>
    public class FinderModule
    {
        private readonly IApplicationHost _applicationHost;
        private readonly ILibraryManager _libraryManager;
        private readonly ILogger _logger;
        private readonly OptionsStore _store;
        private readonly string _logDirectory;
        private readonly string _configFolder;
        private readonly IJsonSerializer _json;

        public FinderModule(IApplicationHost applicationHost, ILibraryManager libraryManager)
        {
            _applicationHost = applicationHost;
            _libraryManager = libraryManager;
            var paths = applicationHost.Resolve<IApplicationPaths>();
            _json = applicationHost.Resolve<IJsonSerializer>();
            _configFolder = paths.PluginConfigurationsPath;
            _logDirectory = Emby.Subremover.RunLog.FolderIn(paths.PluginConfigurationsPath);
            _logger = applicationHost.Resolve<ILogManager>().GetLogger(Name);
            _store = new OptionsStore(_configFolder, "SubFinder", _json, _logger);
            StillNeeded = new StillNeededList(_configFolder);
            _stillNeeded = new BackgroundCount(ct =>
            {
                var videos = VideoList.StillNeeded(_libraryManager, Options, ct);
                // A run that began meanwhile keeps the list up to date by itself; the end of it counts again.
                if (!IsRunning) StillNeeded.Replace(videos, DateTime.UtcNow);
                return videos?.Count;
            });
            _goneNotFound = new GoneFromEmby(libraryManager);
            Instance = this;
            RunLog.KeepDays = () => Options.KeepLogDays;
        }

        public static FinderModule Instance { get; private set; }

        /// <summary>SubTools' version ("1.3.0", "1.3.0-beta.1").</summary>
        public static string VersionText => Emby.Subremover.Plugin.VersionText;

        /// <summary>What SubFinder calls itself to OpenSubtitles, which asks every program for a name and version. Not
        /// "SubFinder" alone: OpenSubtitles turns that name away (HTTP 403 "kong-user-agent-block"), as it does "curl".</summary>
        public static string UserAgent => "EmbySubFinder v" + VersionText.Split('-')[0];

        /// <summary>The name in logs and in Emby's log manager, as before the move.</summary>
        public string Name => "SubFinder";

        /// <summary>The old SubFinder plugin's id: while a version of it that still runs is installed, this stays off.</summary>
        internal static readonly Guid OldPluginId = new Guid("6d0b2a4e-9c1f-4f0e-8a57-3b6f1c2d9e84");

        /// <summary>The first SubFinder release that steps aside for SubTools.</summary>
        internal static readonly Version OldPluginStepsAsideFrom = new Version(1, 1, 0);

        /// <summary>
        /// Why finding subtitles is off here, or null: an older SubFinder plugin that still runs by itself is installed,
        /// and two of them would spend the same downloads.
        /// </summary>
        internal string Blocked()
        {
            try
            {
                var old = _applicationHost.Plugins?.FirstOrDefault(p => p.Id == OldPluginId);
                if (old == null || old.Version >= OldPluginStepsAsideFrom) return null;
                return $"the SubFinder plugin ({old.Version.ToString(3)}) is still installed and runs by itself. Uninstall it under " +
                       "Plugins (or let it update to 1.1, which steps aside), restart Emby, and SubTools takes over with the same settings.";
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal const string PageName = "SubToolsFinderSettings";

        internal IEnumerable<PluginPageInfo> GetPages() => new[]
        {
            new PluginPageInfo
            {
                Name = PageName,
                DisplayName = "SubTools: Find subtitles",
                EmbeddedResourcePath = "Emby.Subremover.Finder.Configuration.settings.html",
                IsMainConfigPage = false,
                // A tab of SubTools' page, not a sidebar item of its own.
                EnableInMainMenu = false
            },
            new PluginPageInfo
            {
                Name = PageName + "Js",
                EmbeddedResourcePath = "Emby.Subremover.Finder.Configuration.settings.js"
            }
        };

        public FinderPluginOptions Options => Shared(_store.Get());

        /// <summary>What is wrong with Find subtitles' settings file; null when all is well.</summary>
        internal string SettingsProblem => _store.Problem;

        /// <summary>For a run: throws when the settings can't be read just now, rather than run with a new install's.</summary>
        internal FinderPluginOptions OptionsForRun() => Shared(_store.GetForRun());

        internal FinderPluginOptions OptionsForEditing() => Shared(_store.GetCopy());

        private readonly object _mergeLock = new object();
        private volatile bool _listsMerged;

        // The libraries, path filter and days to keep logs are SubTools' own (Run tab): one list for every step.
        private FinderPluginOptions Shared(FinderPluginOptions options)
        {
            var plugin = Emby.Subremover.Plugin.Instance;
            if (plugin == null) return options;   // SubTools is still starting
            if (!_listsMerged)
            {
                lock (_mergeLock)
                {
                    if (!_listsMerged)
                    {
                        try
                        {
                            // What SubFinder.json holds, before SubTools' values go over it.
                            var tools = plugin.OptionsForEditing();
                            var note = SharedLists.MergeOnce(tools, _store.GetCopy());
                            if (note != null)
                            {
                                plugin.Save(tools);
                                if (note.Length > 0) _applicationHost.Resolve<ILogManager>().GetLogger(Name).Info("SubTools: " + note);
                            }
                            _listsMerged = true;
                        }
                        catch (Exception ex)
                        {
                            // Tried again after the next restart (not at every call); until then Find subtitles goes
                            // by SubTools' list as it is.
                            _listsMerged = true;
                            _applicationHost.Resolve<ILogManager>().GetLogger(Name).Warn("SubTools: couldn't carry Find subtitles' libraries over: " + ex.Message);
                        }
                    }
                }
            }
            return SharedLists.Apply(options, plugin.Options);
        }

        public void Save(FinderPluginOptions options)
        {
            _store.Save(options);
            // Other libraries or languages: what "Still needed" counted no longer holds.
            _stillNeeded?.Changed(DateTime.UtcNow);
        }

        internal FinderStateStore StateStore => new FinderStateStore(_configFolder, _json);
        internal DownloadRecord Record => new DownloadRecord(_configFolder, _json);
        internal EventLog FailureLog => new EventLog(_logDirectory, EventLog.FailuresName);
        internal EventLog SuccessLog => new EventLog(_logDirectory, EventLog.SuccessesName);

        // The task manager is looked up when needed rather than at startup, when not every service is ready yet.
        private IScheduledTaskWorker Worker() =>
            _applicationHost.Resolve<ITaskManager>().ScheduledTasks.FirstOrDefault(w => w.ScheduledTask is FindSubtitlesTask);

        // Emby has the Find subtitles task queued, running or stopping.
        private bool WorkerBusy
        {
            get
            {
                var worker = Worker();
                return worker != null && worker.State != TaskState.Idle;
            }
        }

        // Also as the first step of a SubTools run, which holds the same state in memory.
        internal bool IsRunning => FindSubtitlesTask.Busy || WorkerBusy;

        // ---- Run tab

        internal FinderStatusDto RunNow()
        {
            if (IsRunning) return CurrentStatus();
            var blocked = Blocked();
            if (blocked != null) return Status("Status", "Not started: " + blocked, "Failed");
            Interlocked.Exchange(ref _retryPaths, null);
            Interlocked.Exchange(ref _startedByHand, DateTime.UtcNow.Ticks);
            _applicationHost.Resolve<ITaskManager>().QueueIfNotRunning<FindSubtitlesTask>();
            return Status("Status", $"Started at {DateTime.Now:HH:mm}: straight to the videos that need a subtitle.", "InProgress");
        }

        /// <summary>
        /// The first step of a SubTools run: finds subtitles before anything is removed or read by OCR.
        /// </summary>
        /// <param name="only">Only these videos (ones Emby just added); null for every video.</param>
        /// <returns>What it did, or null with <paramref name="skipped"/> saying why it didn't run.</returns>
        internal async Task<(RunSummary Summary, string Skipped)> RunAsStep(ISet<string> only, CancellationToken ct, IProgress<double> progress)
        {
            var blocked = Blocked();
            if (blocked != null) return (null, blocked);
            var options = OptionsForEditing();
            if (string.IsNullOrWhiteSpace(options.Libraries) || !options.WantedLanguageList().Any())
                return (null, "it isn't set up yet: tick libraries on the Run tab and choose its languages on the Find subtitles tab (Matching)");
            if (!(Worker()?.ScheduledTask is FindSubtitlesTask task)) return (null, "its task isn't loaded yet");
            var summary = await task.RunOnce(options, null, only, true, ct, progress).ConfigureAwait(false);
            return summary == null ? (null, "a Find subtitles run is going already") : (summary, null);
        }

        /// <summary>
        /// Why the find step of a SubTools run won't download anything as things stand, for its line on the Run tab;
        /// null when it will. (Its Test mode is a tick box on that tab, so that isn't said here.)
        /// </summary>
        /// <summary>
        /// What Find subtitles knows of the videos marked for a better subtitle (Subtitle files tab), or null when it isn't
        /// set up or is waiting for an old SubFinder to go.
        /// </summary>
        internal Emby.Subremover.Core.BetterSubtitlesReport.FinderView BetterView()
        {
            if (Blocked() != null) return null;
            var options = Options;
            if (!options.WantedLanguageList().Any() || (!options.AnySourceReady)) return null;
            FinderStateFile state = null;
            try { state = StateStore.Load(); }
            catch (Exception) { }
            var now = DateTime.UtcNow;
            return new Emby.Subremover.Core.BetterSubtitlesReport.FinderView
            {
                Wanted = new HashSet<string>(options.WantedLanguageList(), StringComparer.OrdinalIgnoreCase),
                TestMode = options.TestMode,
                GaveUp = path => state != null && FindFirst.GaveUp(state, path, options.MaxFailedRuns, options.RetryNothingDays, now),
                Trying = path => state != null && FindFirst.Trying(state, path)
            };
        }

        internal string StepNote()
        {
            var blocked = Blocked();
            if (blocked != null) return "Off here: " + blocked;
            return StepNote(Options);
        }

        internal static string StepNote(FinderPluginOptions options)
        {
            if (!options.WantedLanguageList().Any())
                return "Not set up yet: choose the languages to find on the Find subtitles tab (Matching). Until then this step is skipped.";
            if (!options.AnySourceReady)
                return "Not set up yet: there's no source to download with (Find subtitles tab, Accounts). Until then this step finds nothing.";
            return null;
        }

        internal FinderStatusDto Stop()
        {
            var worker = Worker();
            if (worker == null || worker.State == TaskState.Idle) return CurrentStatus();
            _applicationHost.Resolve<ITaskManager>().Cancel(worker);
            return Status("Status", "Stopping…", "Warning");
        }

        internal FinderStatusDto CurrentStatus()
        {
            try
            {
                var blocked = Blocked();
                if (blocked != null) return Status("Status", "Finding subtitles is off here: " + blocked, "Warning");
                var worker = Worker();
                var now = Emby.Subremover.Core.NowWorking.Lines(Emby.Subremover.Core.NowWorking.Queue.Find);
                if (worker?.State == TaskState.Running)
                    return Status("Status", (worker.CurrentProgress.HasValue ? $"Running – {Math.Round(worker.CurrentProgress.Value)}% of the list looked at" : "Running") + now, "InProgress");
                if (worker?.State == TaskState.Cancelling) return Status("Status", "Stopping…", "Warning");
                if (FindSubtitlesTask.Busy) return Status("Status", "Running, as the first step of a SubTools run (Run tab)." + now, "InProgress");

                var last = StateStore.Load().LastRun;
                var result = worker?.LastExecutionResult;
                // Emby records stopped and crashed runs; our own summary is only written when a run ends by itself.
                if (result != null && result.Status != TaskCompletionStatus.Completed
                    && (last == null || result.EndTimeUtc.UtcDateTime > last.FinishedUtc.AddSeconds(5)))
                    return Status("Status", $"Last run {(result.Status == TaskCompletionStatus.Cancelled ? "was stopped" : "failed")} at {When(result.EndTimeUtc.UtcDateTime)}" +
                                            (string.IsNullOrEmpty(result.ErrorMessage) ? "" : ": " + result.ErrorMessage), "Warning");
                if (last == null) return Status("Status", "Not run yet.", "None");
                if (last.Problem != null) return Status("Status", $"Didn't run at {When(last.FinishedUtc)}: {last.Problem}", "Failed");
                return Status("Status", $"Last run {When(last.FinishedUtc)}: {SubtitleFinder.Describe(last)} Log: {last.LogFile}",
                    last.FailedChecks > 0 || last.NotSaved > 0 ? "Warning" : "Succeeded");
            }
            catch (Exception ex)
            {
                return Status("Status", "Status unavailable: " + ex.Message, "Unknown");
            }
        }

        /// <summary>Each account's downloads used and left today, and when the next run starts by itself.</summary>
        internal FinderStatusDto QuotaStatus()
        {
            try
            {
                var options = Options;
                var state = StateStore.Load();
                var record = Record;
                var now = DateTime.UtcNow;
                var dayStart = RunSchedule.LastMidnightUtc(now);
                var lines = new List<string>();
                var warn = false;

                if (options.UseOwnAccount)
                {
                    var used = record.CountSince(Accounts.Own, dayStart);
                    var q = state.OwnQuota;
                    if (!options.OwnAccountReady) { lines.Add("Own account: not set up yet (Find subtitles → Accounts tab)."); warn = true; }
                    else if (q == null) lines.Add($"Own account: {used} used today by SubFinder; not asked yet what's left (Test sign-in on Find subtitles → Accounts asks).");
                    else if (q.Problem != null) { lines.Add($"Own account: couldn't be used at {When(q.CheckedUtc)}: {q.Problem}"); warn = true; }
                    else
                        lines.Add($"Own account: {used} used today by SubFinder; " +
                                  (q.Remaining.HasValue ? $"{q.Remaining}{(q.Allowed.HasValue ? " of " + q.Allowed : "")} left" : "it didn't say how many are left") +
                                  $" when asked at {When(q.CheckedUtc)}" + (q.ResetUtc.HasValue ? $"; resets {When(q.ResetUtc.Value)} ({q.ResetUtc.Value:HH:mm} UTC)." : "."));
                }
                else lines.Add("Own account: off.");

                if (options.UseEmbyAccount)
                {
                    var usedHere = record.CountSince(Accounts.Emby, dayStart);
                    var usedElsewhere = new SharedHashStore(_configFolder, _json).DownloadsSince(dayStart);
                    var left = Budget.ForEmby(options.EmbyDailyLimit, options.EmbyLeaveUnused, usedHere, usedElsewhere);
                    var refused = state.EmbyRefusedUtc.HasValue && state.EmbyRefusedUtc.Value >= dayStart;
                    lines.Add($"Emby's account: {usedHere} used today by SubFinder, {usedElsewhere} by SubRemover/AudioRemover; " +
                              (refused ? $"the provider refused a download at {When(state.EmbyRefusedUtc.Value)}, so none are left until the reset"
                                  : left >= Budget.NoLimit ? "no limit set" : $"{left} left of {options.EmbyDailyLimit}" + (options.EmbyLeaveUnused > 0 ? $" (keeping {options.EmbyLeaveUnused} unused)" : "")) +
                              $"; resets {When(RunSchedule.NextMidnightUtc(now))} (00:00 UTC).");
                }
                else lines.Add("Emby's account: off.");

                lines.Add(KeySourceLine("SubDL", options.UseSubDl, options.SubDlApiKey, options.SubDlDailyLimit, record.CountSince(Accounts.SubDl, dayStart), ref warn));
                lines.Add(KeySourceLine("SubSource", options.UseSubSource, options.SubSourceApiKey, options.SubSourceDailyLimit, record.CountSince(Accounts.SubSource, dayStart), ref warn));

                lines.Add(options.DownloadsPerRun > 0
                    ? $"Each run downloads at most {options.DownloadsPerRun} in all (Downloads per run: Find subtitles → Settings tab); what's left waits for the next run."
                    : "Each run may use every download left (Downloads per run is 0).");

                if (RunSchedule.StepKeepsGoing(now, state.LastStepUtc))
                    lines.Add("Next run: with the next SubTools run (Run tab), as its first step.");
                else if (options.AutoStart)
                {
                    var next = RunSchedule.NextStartUtc(now, options.MinutesBeforeReset, options.FollowOwnReset, state.OwnQuota?.ResetUtc, state.StartedForResetUtc);
                    lines.Add(next <= now ? "Next run: starting within a few minutes." : $"Next run starts by itself {When(next)} ({next:HH:mm} UTC).");
                }
                else lines.Add("Next run: with the next SubTools run (Run tab).");

                return Status("Today's downloads", string.Join("\n", lines), warn ? "Warning" : "None");
            }
            catch (Exception ex)
            {
                return Status("Today's downloads", "Unavailable: " + ex.Message, "Unknown");
            }
        }

        private static string KeySourceLine(string label, bool on, string key, int dailyLimit, int used, ref bool warn)
        {
            if (!on) return label + ": off.";
            if (string.IsNullOrWhiteSpace(key)) { warn = true; return label + ": no API key yet (Find subtitles → Accounts tab)."; }
            return $"{label}: {used} used today" + (dailyLimit > 0 ? $" of the {dailyLimit} it may use; {Math.Max(0, dailyLimit - used)} left" : "; no daily cap set") + "; counted from 00:00 UTC.";
        }

        // ---- Accounts tab

        /// <summary>The Test key button of SubDL or SubSource: one search, no download.</summary>
        internal async Task<FinderStatusDto> TestKey(string source, CancellationToken ct)
        {
            var options = Options;
            var isSubDl = string.Equals(source, Accounts.SubDl, StringComparison.OrdinalIgnoreCase);
            if (!isSubDl && !string.Equals(source, Accounts.SubSource, StringComparison.OrdinalIgnoreCase))
                return Status("Key", "Unknown source: " + source, "Failed");
            var label = isSubDl ? "SubDL" : "SubSource";
            var key = isSubDl ? options.SubDlApiKey : options.SubSourceApiKey;
            if (string.IsNullOrWhiteSpace(key)) return Status(label, "Paste the API key first, then click Test key again.", "Warning");
            var log = _applicationHost.Resolve<ILogManager>().GetLogger(Name);
            try
            {
                var text = isSubDl
                    ? await new SubDlSource(key, UserAgent, log).Test(ct).ConfigureAwait(false)
                    : await new SubSourceSource(key, UserAgent, log).Test(ct).ConfigureAwait(false);
                var used = Record.CountSince(isSubDl ? Accounts.SubDl : Accounts.SubSource, RunSchedule.LastMidnightUtc(DateTime.UtcNow));
                var cap = isSubDl ? options.SubDlDailyLimit : options.SubSourceDailyLimit;
                var on = isSubDl ? options.UseSubDl : options.UseSubSource;
                return Status(label, text + $" SubFinder has downloaded {used} with it today" + (cap > 0 ? $" of the {cap} it may." : ".") +
                                     (on ? "" : " It's switched off, so runs don't use it yet."), "Succeeded");
            }
            catch (OperationCanceledException)
            {
                return Status(label, $"{label} gave no answer in time. Try again in a minute.", "Failed");
            }
            catch (Exception ex)
            {
                return Status(label, "The test failed: " + ex.Message, "Failed");
            }
        }

        /// <summary>Forgets the saved SubDL or SubSource key.</summary>
        internal FinderStatusDto ForgetKey(string source)
        {
            var options = OptionsForEditing();
            if (string.Equals(source, Accounts.SubDl, StringComparison.OrdinalIgnoreCase)) options.SubDlApiKey = string.Empty;
            else if (string.Equals(source, Accounts.SubSource, StringComparison.OrdinalIgnoreCase)) options.SubSourceApiKey = string.Empty;
            else return Status("Key", "Unknown source: " + source, "Failed");
            Save(options);
            return Status(Accounts.Label(source), "The saved API key is forgotten.", "Succeeded");
        }

        /// <summary>Signs in to the own account and asks what's left. Uses no download.</summary>
        internal async Task<FinderStatusDto> TestSignIn(CancellationToken ct)
        {
            const string caption = "Sign-in";
            var options = Options;
            if (!OpenSubtitlesSource.IsSetUp(options.OwnApiKey, options.OwnUserName, options.OwnPassword))
                return Status(caption, "Fill in the API key, username and password first, then click Test sign-in again.", "Warning");
            try
            {
                var source = new OpenSubtitlesSource(options.OwnApiKey, options.OwnUserName, options.OwnPassword, UserAgent,
                    _applicationHost.Resolve<ILogManager>().GetLogger(Name));
                var quota = await source.GetQuota(ct).ConfigureAwait(false);
                var signedIn = "Signed in. " + OpenSubtitlesSource.DescribeQuota(quota);
                try
                {
                    StateStore.Change(s => s.OwnQuota = new QuotaSnapshot { Remaining = quota.Remaining, Allowed = quota.Allowed, ResetUtc = quota.ResetUtc, CheckedUtc = DateTime.UtcNow });
                }
                catch (Exception ex)
                {
                    // The sign-in worked; only the note of it for the Run tab couldn't be kept.
                    return Status(caption, signedIn + " This couldn't be noted for the status: " + ex.Message, "Warning");
                }
                return Status(caption, signedIn, "Succeeded");
            }
            catch (OperationCanceledException)
            {
                return Status(caption, "Sign-in failed: OpenSubtitles gave no answer in time. Try again in a minute.", "Failed");
            }
            catch (Exception ex)
            {
                return Status(caption, "Sign-in failed: " + ex.Message, "Failed");
            }
        }

        /// <summary>Forgets the saved API key, username and password.</summary>
        internal FinderStatusDto ForgetSignIn()
        {
            var options = OptionsForEditing();
            options.OwnApiKey = string.Empty;
            options.OwnUserName = string.Empty;
            options.OwnPassword = string.Empty;
            Save(options);
            try
            {
                StateStore.Change(s => s.OwnQuota = null);
            }
            catch (Exception)
            {
                // The sign-in is forgotten all the same; the Run tab's line about the account goes with the next run.
            }
            return Status("Sign-in", "The saved API key, username and password are forgotten.", "Succeeded");
        }

        // ---- the counts above the tabs

        // "Still needed" goes through every video of the chosen libraries, so it is made in the background and kept a while.
        private readonly BackgroundCount _stillNeeded;
        private static readonly TimeSpan StillNeededMaxAge = TimeSpan.FromMinutes(30);

        /// <summary>The videos last counted as needing a subtitle: kept over restarts, and brought up to date by runs.</summary>
        internal StillNeededList StillNeeded { get; }

        /// <summary>Videos still needing a subtitle, subtitles found, and videos on the Errors tab.</summary>
        internal FinderCountsDto Counts()
        {
            var dto = new FinderCountsDto();
            var running = IsRunning;
            try
            {
                var state = StateStore.Load();
                dto.Errors = FailedVideoList(state).Count;
                // A run that ended since the last count changed what's needed.
                if (state.LastRun != null)
                {
                    _stillNeeded.Changed(state.LastRun.FinishedUtc);
                    _lastRunEndUtc = state.LastRun.FinishedUtc;
                }
            }
            catch (Exception ex) { dto.Problem = "The Errors list couldn't be read: " + ex.Message; }
            try
            {
                var found = Successes();
                dto.Found = found.Count;
                // Of those, the ones whose timing was moved to fit the video before they were saved.
                dto.Fixed = found.Count(e => e.Result == DownloadResults.Shifted);
            }
            catch (Exception ex) { dto.Problem = (dto.Problem == null ? "" : dto.Problem + " ") + "The list of subtitles found couldn't be read: " + ex.Message; }

            try { Emby.Subremover.Plugin.Instance?.AddCounts(dto); }
            catch (Exception ex) { dto.Problem = (dto.Problem == null ? "" : dto.Problem + " ") + ex.Message; }

            // The last number stays, also over a restart. A run takes videos off (and puts them on) as it goes; it is
            // counted anew once the run has ended.
            dto.StillNeeded = StillNeeded.Count;
            var rescan = Rescan;
            if (rescan != null && (rescan.Busy || !_lastRunEndUtc.HasValue || rescan.FinishedUtc > _lastRunEndUtc))
            {
                // "Rescan media": every video's folder was looked in, so it beats Emby's list until a run changes things.
                dto.Counting = rescan.Busy;
                dto.StillNeededNote = rescan.Busy ? $"rescanning media… {rescan.Done} of {rescan.Total}"
                    : rescan.Problem != null ? "rescan stopped: " + rescan.Problem
                    : "rescanned " + When(rescan.FinishedUtc.Value) + (running ? ", updated by this run" : "");
                return dto;
            }
            var still = _stillNeeded.Get(DateTime.UtcNow, StillNeededMaxAge, mayStart: !running);
            dto.Counting = still.Counting;
            dto.StillNeededNote = StillNeededNote(dto.StillNeeded, StillNeeded.CountedUtc, still, running);
            return dto;
        }

        internal static string StillNeededNote(int? value, DateTime? countedUtc, CountSnapshot count, bool running) =>
            count.Counting ? (value.HasValue ? "counting again…" : "counting…")
            : value.HasValue && countedUtc.HasValue ? "counted " + When(countedUtc.Value) +
                (running ? ", updated by this run" : count.Problem != null ? "; couldn't count again: " + count.Problem : "")
            : count.Problem != null ? "couldn't count: " + count.Problem
            : running ? "counted after this run"
            : count.CountedUtc.HasValue ? "choose libraries and languages first" : "";

        // ---- "Rescan media": which videos need a subtitle, looking in every video's folder; nothing is searched or downloaded

        internal sealed class RescanResult
        {
            public volatile bool Busy;
            public int Done;
            public int Total;
            public DateTime? FinishedUtc;
            public string Problem;
            public HashSet<string> Paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private RescanResult _rescan;
        private DateTime? _lastRunEndUtc;

        /// <summary>The last rescan (or the one going); null when there was none since Emby started.</summary>
        internal RescanResult Rescan => Volatile.Read(ref _rescan);

        /// <summary>The videos the last finished rescan found without a subtitle; null when there is none.</summary>
        internal ISet<string> RescannedNeeds()
        {
            var r = Rescan;
            return r == null || r.Busy || r.Problem != null ? null : r.Paths;
        }

        internal FinderStatusDto StartRescan()
        {
            var blocked = Blocked();
            if (blocked != null) return Status("Rescan", "Not started: " + blocked, "Failed");
            if (IsRunning) return Status("Rescan", "Not started: Find subtitles is running; it looks at the videos itself.", "Warning");
            var options = Options;
            var languages = options.WantedLanguageList().ToList();
            if (string.IsNullOrWhiteSpace(options.Libraries) || languages.Count == 0)
                return Status("Rescan", "Not started: tick libraries on the Run tab and choose languages (Matching) first.", "Failed");
            var job = new RescanResult { Busy = true };
            var old = Rescan;
            if (old != null && old.Busy) return Status("Rescan", $"Already rescanning: {old.Done} of {old.Total}.", "InProgress");
            Volatile.Write(ref _rescan, job);
            Task.Run(() =>
            {
                try
                {
                    var videos = VideoList.Find(_libraryManager, options, null, null);
                    job.Total = videos.Count;
                    foreach (var video in videos)
                    {
                        // Emby's list of its subtitles plus the files next to it now.
                        if (File.Exists(video.Path) &&
                            SubtitleNeeds.Missing(languages, VideoList.TracksOf(video), options.UntaggedCounts, options.PictureSubtitlesCount).Count > 0)
                            job.Paths.Add(video.Path);
                        Interlocked.Increment(ref job.Done);
                    }
                    var away = FolderThatIsAway(videos.Select(v => v.Path), GoneFromEmby.Folders(_libraryManager));
                    if (away != null)
                    {
                        // Its videos look gone, so the count would be too low: the list from before stays.
                        job.Problem = $"{away} can't be reached right now, so its videos couldn't be looked at. The count is as it was; rescan when the share is back.";
                        _logger.Warn("SubFinder: rescan of the media: " + job.Problem);
                        return;
                    }
                    StillNeeded.Replace(job.Paths, DateTime.UtcNow);
                }
                catch (Exception ex)
                {
                    job.Problem = ex.Message;
                    _logger.ErrorException("SubFinder: rescan of the media failed", ex);
                }
                finally
                {
                    job.FinishedUtc = DateTime.UtcNow;
                    job.Busy = false;
                }
            });
            return Status("Rescan", "Rescanning the media: each video's subtitles, also the files next to it. Nothing is downloaded.", "InProgress");
        }

        /// <summary>The library folder of a video whose file isn't there, when that whole folder can't be reached; null when none.</summary>
        internal static string FolderThatIsAway(IEnumerable<string> videos, IReadOnlyCollection<string> folders)
        {
            var missing = videos.Where(v => !File.Exists(v)).Select(v => folders.FirstOrDefault(f => v.StartsWith(f, StringComparison.OrdinalIgnoreCase)))
                .Where(f => f != null).Distinct(StringComparer.OrdinalIgnoreCase);
            return missing.FirstOrDefault(f =>
            {
                try { return !Emby.Subremover.Core.GoneVideos.FolderIsUp(f); }
                catch (Exception) { return true; }
            });
        }

        // ---- Successes tab

        public const int ListLimit = 300;

        /// <summary>Every subtitle kept, newest first.</summary>
        internal List<DownloadEntry> Successes() =>
            Record.All().Where(e => DownloadResults.IsSuccess(e.Result)).OrderByDescending(e => e.Utc).ToList();

        /// <summary>
        /// "Remove and try another": deletes the ticked subtitle files and marks them bad in the download record, so the
        /// next run picks a different one for those videos.
        /// </summary>
        internal FinderStatusDto RemoveSuccesses(IEnumerable<string> ids)
        {
            const string caption = "Found";
            // Held while the files are read and saved: a run that starts in that instant waits, rather than write over this.
            if (WorkerBusy || !FindSubtitlesTask.TryBegin()) return Status(caption, "Nothing removed: a run is going. Try again when it has finished.", "Warning");
            try
            {
                // Both files are read before anything is deleted: with one of them unreadable, nothing is.
                var store = StateStore;
                FinderStateFile state;
                RemovalResult result;
                try
                {
                    state = store.Load();
                    result = SuccessRemoval.Remove(Record, state, ids, SuccessLog);
                }
                catch (Exception ex)
                {
                    return Status(caption, "Nothing removed: " + ex.Message, "Failed");
                }
                if (result.Removed > 0) _stillNeeded.Changed(DateTime.UtcNow);
                if (result.Chosen == 0) return Status(caption, "Nothing removed: none of the ticked subtitles are on the list any more. Click Refresh.", "Warning");

                var text = result.Describe();
                try
                {
                    store.Save(state);
                }
                catch (Exception ex)
                {
                    return Status(caption, text + " The Not found tab couldn't be brought up to date: " + ex.Message, "Warning");
                }
                return Status(caption, text, result.Failed > 0 ? "Warning" : "Succeeded");
            }
            finally
            {
                FindSubtitlesTask.End();
            }
        }

        // ---- Errors tab

        // Set by "Retry now": the next run does only these videos.
        private HashSet<string> _retryPaths;

        internal ISet<string> TakeRetryPaths() => Interlocked.Exchange(ref _retryPaths, null);

        // Set by "Find subtitles now" / "Find subtitles only": that run goes straight to the videos that need a download.
        // Only for the run that click queued: one that starts later (the daily start) isn't a hand-started run.
        private long _startedByHand;

        internal bool TakeStartedByHand()
        {
            var at = Interlocked.Exchange(ref _startedByHand, 0);
            return at != 0 && DateTime.UtcNow.Ticks - at < TimeSpan.FromMinutes(2).Ticks;
        }

        internal List<KeyValuePair<string, FailedVideo>> FailedVideoList() => FailedVideoList(StateStore.Load());

        private readonly GoneFromEmby _goneNotFound;

        /// <summary>The Not found list without the videos that were moved or deleted and are no longer in Emby.</summary>
        private List<KeyValuePair<string, FailedVideo>> FailedVideoList(FinderStateFile state)
        {
            var gone = _goneNotFound.Among(state.Failures.Keys);
            var listed = state.Failures.Where(kv => !gone.Contains(kv.Key)).OrderByDescending(kv => kv.Value.LastUtc)
                .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToList();
            if (listed.Count < state.Failures.Count) ForgetGone(gone);
            return listed;
        }

        // Off the list for good. A run holds the state in memory, so meanwhile they are only left out of the list.
        private void ForgetGone(ICollection<string> gone)
        {
            if (WorkerBusy || !FindSubtitlesTask.TryBegin()) return;
            var dropped = new List<string>();
            try
            {
                var store = StateStore;
                var state = store.Load();
                dropped.AddRange(gone.Where(p => Failures.Forget(state, p)));
                if (dropped.Count > 0) store.Save(state);
            }
            catch (Exception) { return; }
            finally { FindSubtitlesTask.End(); }
            var log = FailureLog;
            foreach (var line in Emby.Subremover.Core.HistoryFold.LinesFor("FORGOTTEN ", dropped, GoneFromEmby.Why)) log.Write(line);
        }

        internal FinderStatusDto RetryFailed(IEnumerable<string> paths, bool runNow)
        {
            const string caption = "Not found";
            // A running task holds the state in memory and would write the failures back when it saves.
            // Held while the list is read and saved, as for Remove.
            if (WorkerBusy || !FindSubtitlesTask.TryBegin()) return Status(caption, "Nothing changed: a run is going. Try again when it has finished.", "Warning");
            var store = StateStore;
            List<string> chosen;
            try
            {
                var state = store.Load();
                chosen = (paths ?? Enumerable.Empty<string>())
                    .Select(p => state.Failures.Keys.FirstOrDefault(k => string.Equals(k, p?.Trim(), StringComparison.OrdinalIgnoreCase)))
                    .Where(p => p != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (chosen.Count == 0) return Status(caption, "Nothing changed: none of the ticked videos are on the list any more. Click Refresh.", "Warning");
                foreach (var p in chosen) Failures.Forget(state, p);
                store.Save(state);
            }
            catch (Exception ex)
            {
                return Status(caption, "Nothing changed: " + ex.Message, "Failed");
            }
            finally
            {
                FindSubtitlesTask.End();
            }

            var log = FailureLog;
            foreach (var line in Emby.Subremover.Core.HistoryFold.LinesFor(runNow ? "RETRY    " : "FORGOTTEN ", chosen,
                         runNow ? "retry started from the Not found tab" : "the next run tries it again"))
                log.Write(line);
            var what = chosen.Count == 1 ? "1 video" : chosen.Count + " videos";
            if (!runNow) return Status(caption, $"The next run tries {what} again.", "Succeeded");

            Interlocked.Exchange(ref _retryPaths, new HashSet<string>(chosen, StringComparer.OrdinalIgnoreCase));
            _applicationHost.Resolve<ITaskManager>().QueueIfNotRunning<FindSubtitlesTask>();
            return Status(caption, $"Retrying {what}, started at {DateTime.Now:HH:mm}, within today's downloads. Click Refresh when it's done; its log is on the Logs tab.", "InProgress");
        }

        // ---- lists for the page

        /// <summary>The libraries that can be picked: everything but music, books and photos.</summary>
        internal List<FinderOptionDto> LibraryChoices() =>
            _libraryManager.GetVirtualFolders()
                .Where(f => f.CollectionType != "music" && f.CollectionType != "books" && f.CollectionType != "photos")
                .Select(f => new FinderOptionDto { Value = f.ItemId, Name = f.Name })
                .ToList();

        // Codes saved earlier that aren't in the standard list stay selectable, so saving never drops them.
        internal static List<FinderOptionDto> LanguageChoicesFor(string selected)
        {
            var standard = Languages.All.Select(l => new FinderOptionDto { Value = l.Code, Name = $"{l.Name} ({l.Code})" });
            var extra = (selected ?? string.Empty).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(c => c.Trim())
                .Where(code => code.Length > 0 && Languages.All.All(l => l.Code != code))
                .Select(code => new FinderOptionDto { Value = code, Name = code });
            return standard.Concat(extra).ToList();
        }

        internal static FinderStatusDto Status(string caption, string text, string state) => new FinderStatusDto { Caption = caption, Text = text, State = state };

        internal static string When(DateTime utc) => utc.ToLocalTime().ToString("d MMM HH:mm");
    }
}
