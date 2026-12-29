using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Emby.Subremover.Finder.Core;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Services;

namespace Emby.Subremover.Finder
{
    // ------------------------------------------------------------------------------------
    // Administrator-only endpoints for the settings page (Configuration/settings.html).
    // ------------------------------------------------------------------------------------

    [Route("/SubTools/Finder/Page", "GET", Summary = "Everything the settings page shows", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderGetSettingsPage : IReturn<FinderPageDto>
    {
    }

    [Route("/SubTools/Finder/Settings", "POST", Summary = "Saves the settings page", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderSaveSettings : IReturn<FinderSaveResultDto>
    {
        /// <summary>The settings as a JSON object of name → value text.</summary>
        public string Json { get; set; }
    }

    [Route("/SubTools/Finder/Run", "POST", Summary = "Starts a run", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderStartRun : IReturn<FinderRunStatusDto>
    {
    }

    [Route("/SubTools/Finder/Stop", "POST", Summary = "Stops the run", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderStopRun : IReturn<FinderRunStatusDto>
    {
    }

    [Route("/SubTools/Finder/Status", "GET", Summary = "The run status and today's downloads", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderGetRunStatus : IReturn<FinderRunStatusDto>
    {
    }

    [Route("/SubTools/Finder/Account/Test", "POST", Summary = "Signs in to the own OpenSubtitles account and asks what's left", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderTestSignIn : IReturn<FinderStatusDto>
    {
    }

    [Route("/SubTools/Finder/Source/Test", "POST", Summary = "Tests the SubDL or SubSource API key with one search", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderTestKey : IReturn<FinderStatusDto>
    {
        /// <summary>"subdl" or "subsource".</summary>
        public string Source { get; set; }
    }

    [Route("/SubTools/Finder/Source/Forget", "POST", Summary = "Forgets the saved SubDL or SubSource API key", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderForgetKey : IReturn<FinderSaveResultDto>
    {
        public string Source { get; set; }
    }

    [Route("/SubTools/Finder/Account/Forget", "POST", Summary = "Forgets the saved API key, username and password", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderForgetSignIn : IReturn<FinderSaveResultDto>
    {
    }

    [Route("/SubTools/Finder/Successes", "GET", Summary = "Subtitles kept, for the Successes tab", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderGetSuccesses : IReturn<FinderSuccessListDto>
    {
    }

    [Route("/SubTools/Finder/Successes/Remove", "POST", Summary = "Deletes the ticked subtitles and blocks them", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderRemoveSuccesses : IReturn<FinderStatusDto>
    {
        /// <summary>The ticked rows' ids, one per line, as FinderGetSuccesses listed them.</summary>
        public string Ids { get; set; }
    }

    [Route("/SubTools/Finder/Failures", "GET", Summary = "Videos with no usable subtitle, for the Errors tab", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderGetFailures : IReturn<FinderFailureListDto>
    {
        /// <summary>"checks" (default), "save", "nothing" or "all".</summary>
        public string Show { get; set; }
    }

    [Route("/SubTools/Finder/Failures/Retry", "POST", Summary = "Forgets the failures of the ticked videos and, if asked, retries them now", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderRetryFailures : IReturn<FinderStatusDto>
    {
        /// <summary>The ticked videos' paths, one per line, as FinderGetFailures listed them.</summary>
        public string Paths { get; set; }
        public bool Now { get; set; }
    }

    [Route("/SubTools/Finder/Rescan", "POST", Summary = "Looks again at which videos need a subtitle, in every video's folder; downloads nothing", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderStartRescan : IReturn<FinderStatusDto>
    {
    }

    [Route("/SubTools/Finder/Counts", "GET", Summary = "Videos still needing a subtitle, subtitles found, and errors, for the top of the page", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderGetCounts : IReturn<FinderCountsDto>
    {
    }

    [Route("/SubTools/Finder/LogView", "GET", Summary = "One run log, for the Logs tab", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderGetLogView : IReturn<FinderLogViewDto>
    {
        public string Name { get; set; }

        /// <summary>"all" (default) or "problems".</summary>
        public string Show { get; set; }
        public bool HideDetails { get; set; }
    }

    public class FinderPageDto
    {
        public string Title { get; set; }
        public string Description { get; set; }
        public List<FinderTabDto> Tabs { get; set; }
        public Dictionary<string, string> Values { get; set; }

        /// <summary>The secret settings that have a saved value (which is never sent).</summary>
        public List<string> SavedSecrets { get; set; }
        public List<FinderOptionDto> Libraries { get; set; }
        public List<FinderOptionDto> Languages { get; set; }
        public FinderStatusDto Status { get; set; }
        public FinderStatusDto Quota { get; set; }
        public List<string> Logs { get; set; }
    }

    public class FinderSaveResultDto
    {
        public bool Ok { get; set; }
        public string Message { get; set; }
        public Dictionary<string, string> Values { get; set; }
        public List<string> SavedSecrets { get; set; }
    }

    public class FinderStatusDto
    {
        public string Caption { get; set; }
        public string Text { get; set; }

        /// <summary>None, InProgress, Succeeded, Failed, Warning, Unknown.</summary>
        public string State { get; set; }
    }

    [Route("/SubTools/Finder/CountList", "GET", Summary = "What one of the numbers above the tabs is made of", IsHidden = true)]
    [Authenticated(Roles = "Admin")]
    public class FinderGetCountList : IReturn<CountListDto>
    {
        /// <summary>The number: one of the constants in <see cref="CountLists"/>.</summary>
        public string Kind { get; set; }

        /// <summary>Only rows with this text in the path or the details; empty for all.</summary>
        public string Find { get; set; }
    }

    public class FinderCountsDto
    {
        /// <summary>Videos of the chosen libraries with no subtitle in a wanted language; null until counted (or nothing chosen).</summary>
        public int? StillNeeded { get; set; }

        /// <summary>When it was counted, or that it is being counted.</summary>
        public string StillNeededNote { get; set; }
        public bool Counting { get; set; }

        /// <summary>Subtitles downloaded and kept (the Successes tab).</summary>
        public int Found { get; set; }

        /// <summary>Of <see cref="Found"/>, the subtitles whose timing was moved to fit the video before they were saved.</summary>
        public int Fixed { get; set; }

        /// <summary>Videos on the Not found tab.</summary>
        public int Errors { get; set; }

        // ---- the other steps, over all runs since Since

        public long TracksRemoved { get; set; }
        public long VideosRewritten { get; set; }
        public long OcrFiles { get; set; }
        public long AdLines { get; set; }

        /// <summary>Subtitles moved to fit the speech: those found (<see cref="Fixed"/>) and those of the timing step.</summary>
        public long TimingFixed { get; set; }

        /// <summary>Videos on SubTools' own Errors tab; null when that couldn't be read.</summary>
        public int? VideoErrors { get; set; }
        public string Since { get; set; }
        public string Problem { get; set; }
    }

    public class FinderRunStatusDto
    {
        public FinderStatusDto Status { get; set; }
        public FinderStatusDto Quota { get; set; }
    }

    public class FinderSuccessListDto
    {
        public int Total { get; set; }
        public List<FinderSuccessRowDto> Items { get; set; }

        /// <summary>Something to say after the count, or null.</summary>
        public string Note { get; set; }
        public string LogText { get; set; }
        public string LogOpenUrl { get; set; }
        public string LogDownloadUrl { get; set; }
    }

    public class FinderSuccessRowDto
    {
        public string Id { get; set; }
        public string File { get; set; }
        public string Folder { get; set; }
        public string Video { get; set; }
        public string When { get; set; }
        public string Language { get; set; }
        public string Match { get; set; }
        public string Account { get; set; }
        public string Release { get; set; }
        public string Timing { get; set; }
        public bool Shifted { get; set; }
        public bool Missing { get; set; }
        public string LogName { get; set; }
        public string LogUrl { get; set; }

        /// <summary>The run log's lines about this video, kept with the subtitle (from 1.3.0-beta.6); null before.</summary>
        public List<string> LogLines { get; set; }
    }

    public class FinderFailureListDto
    {
        public int MaxRuns { get; set; }
        public int RetryDays { get; set; }
        public int Checks { get; set; }

        /// <summary>Videos whose subtitle couldn't be saved next to them.</summary>
        public int NotSaved { get; set; }
        public int Nothing { get; set; }
        public int Total { get; set; }
        public List<FinderFailureRowDto> Items { get; set; }
        public string LogText { get; set; }
        public string LogOpenUrl { get; set; }
        public string LogDownloadUrl { get; set; }
    }

    public class FinderFailureRowDto
    {
        public string Path { get; set; }
        public string File { get; set; }
        public string Folder { get; set; }
        public string Kind { get; set; }
        public int Count { get; set; }
        public bool Skipped { get; set; }
        public string LastFailed { get; set; }
        public string TriedAgain { get; set; }
        public string LastReason { get; set; }
        public List<FinderFailureAttemptDto> Attempts { get; set; }
    }

    public class FinderFailureAttemptDto
    {
        public string When { get; set; }
        public string Reason { get; set; }
        public string LogName { get; set; }
        public string LogUrl { get; set; }
    }

    public class FinderLogViewDto
    {
        public string Name { get; set; }
        public string Text { get; set; }
        public string OpenUrl { get; set; }
        public string DownloadUrl { get; set; }
    }

    public class FinderSettingsApi : IService
    {
        private readonly IJsonSerializer _json;
        private readonly string _logDirectory;

        // What the Successes tab may spend finding out which of its files are gone.
        private static readonly TimeSpan MissingFilesTime = TimeSpan.FromSeconds(3);

        public FinderSettingsApi(IJsonSerializer json, IApplicationPaths appPaths)
        {
            _json = json;
            _logDirectory = Emby.Subremover.RunLog.FolderIn(appPaths.PluginConfigurationsPath);
        }

        private static FinderModule FinderModule => FinderModule.Instance ?? throw new InvalidOperationException("SubFinder isn't loaded.");

        public object Get(FinderGetSettingsPage request)
        {
            var plugin = FinderModule;
            var options = plugin.OptionsForEditing();
            return new FinderPageDto
            {
                Title = "SubTools v" + FinderModule.VersionText + ": Find subtitles",
                Description = FinderPluginOptions.PageDescription,
                Tabs = SettingsLayout.Page(),
                Values = SettingsLayout.Values(options),
                SavedSecrets = SettingsLayout.SavedSecrets(options),
                Libraries = plugin.LibraryChoices(),
                Languages = FinderModule.LanguageChoicesFor(options.WantedLanguages),
                Status = plugin.CurrentStatus(),
                Quota = plugin.QuotaStatus(),
                Logs = SafeLogList()
            };
        }

        public object Post(FinderSaveSettings request)
        {
            var plugin = FinderModule;
            Dictionary<string, string> values;
            try
            {
                values = string.IsNullOrEmpty(request.Json) ? new Dictionary<string, string>() : _json.DeserializeFromString<Dictionary<string, string>>(request.Json);
            }
            catch (Exception ex)
            {
                return new FinderSaveResultDto { Ok = false, Message = "Couldn't read the settings: " + ex.Message };
            }

            var options = plugin.OptionsForEditing();
            var problem = SettingsLayout.Apply(options, values);
            if (problem != null) return new FinderSaveResultDto { Ok = false, Message = "Not saved: " + problem };

            plugin.Save(options);
            var saved = plugin.OptionsForEditing();
            return new FinderSaveResultDto { Ok = true, Message = "Saved.", Values = SettingsLayout.Values(saved), SavedSecrets = SettingsLayout.SavedSecrets(saved) };
        }

        public object Post(FinderStartRun request)
        {
            var status = FinderModule.RunNow();
            return new FinderRunStatusDto { Status = status, Quota = FinderModule.QuotaStatus() };
        }

        public object Post(FinderStopRun request)
        {
            var status = FinderModule.Stop();
            return new FinderRunStatusDto { Status = status, Quota = FinderModule.QuotaStatus() };
        }

        public object Get(FinderGetCounts request) => FinderModule.Counts();

        public object Get(FinderGetCountList request) => CountLists.Build(FinderModule, request.Kind, request.Find);

        public object Post(FinderStartRescan request) => FinderModule.StartRescan();

        public object Get(FinderGetRunStatus request) => new FinderRunStatusDto { Status = FinderModule.CurrentStatus(), Quota = FinderModule.QuotaStatus() };

        public async Task<object> Post(FinderTestSignIn request)
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
                return await FinderModule.TestSignIn(timeout.Token).ConfigureAwait(false);
        }

        public async Task<object> Post(FinderTestKey request)
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
                return await FinderModule.TestKey(request.Source, timeout.Token).ConfigureAwait(false);
        }

        public object Post(FinderForgetKey request)
        {
            var status = FinderModule.ForgetKey(request.Source);
            var saved = FinderModule.OptionsForEditing();
            return new FinderSaveResultDto { Ok = status.State == "Succeeded", Message = status.Text, Values = SettingsLayout.Values(saved), SavedSecrets = SettingsLayout.SavedSecrets(saved) };
        }

        public object Post(FinderForgetSignIn request)
        {
            var status = FinderModule.ForgetSignIn();
            var saved = FinderModule.OptionsForEditing();
            return new FinderSaveResultDto { Ok = true, Message = status.Text, Values = SettingsLayout.Values(saved), SavedSecrets = SettingsLayout.SavedSecrets(saved) };
        }

        public object Get(FinderGetSuccesses request)
        {
            var plugin = FinderModule;
            var key = plugin.LogLinkKey.Current(DateTime.UtcNow);
            var logs = new HashSet<string>(SafeLogList());
            var all = plugin.Successes();
            // "The file is no longer there" is looked up for as many rows as a few seconds allow, so a share that is slow
            // to answer doesn't keep the list from showing.
            var missing = new MissingFiles(MissingFilesTime);
            return new FinderSuccessListDto
            {
                Total = all.Count,
                Items = all.Take(FinderModule.ListLimit).Select(e => new FinderSuccessRowDto
                {
                    Id = e.Id,
                    File = Path.GetFileName(e.SavedPath ?? ""),
                    Folder = Path.GetDirectoryName(e.SavedPath ?? e.VideoPath ?? ""),
                    Video = Path.GetFileName(e.VideoPath ?? ""),
                    When = FinderModule.When(e.Utc),
                    Language = Languages.NameOf(e.Language),
                    Match = e.Match,
                    Account = Accounts.Label(e.Account),
                    Release = (e.Provider ?? "") + ": " + (string.IsNullOrWhiteSpace(e.ReleaseName) ? "(no name)" : e.ReleaseName) + (e.Sdh ? " (SDH)" : ""),
                    Timing = Failures.Shorten(e.Reason, 300),
                    Shifted = e.Result == DownloadResults.Shifted,
                    Missing = missing.IsMissing(e.SavedPath),
                    LogName = e.LogFile,
                    LogUrl = e.LogFile != null && logs.Contains(e.LogFile) ? FinderGetSubFinderLog.Link(e.LogFile, key, download: false) : null,
                    LogLines = e.LogLines
                }).ToList(),
                // Set after the rows above were made: only then is it known whether the time ran out.
                Note = missing.GaveUp ? "The media folders were slow to answer, so not every file was looked for." : null,
                LogText = plugin.SuccessLog.ReadNewestFirst(),
                LogOpenUrl = FinderGetSubFinderLog.Link(EventLog.SuccessesName, key, download: false),
                LogDownloadUrl = FinderGetSubFinderLog.Link(EventLog.SuccessesName, key, download: true)
            };
        }

        public object Post(FinderRemoveSuccesses request) =>
            FinderModule.RemoveSuccesses((request.Ids ?? "").Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()));

        public object Get(FinderGetFailures request)
        {
            var plugin = FinderModule;
            var options = plugin.Options;
            var key = plugin.LogLinkKey.Current(DateTime.UtcNow);
            var logs = new HashSet<string>(SafeLogList());
            var all = plugin.FailedVideoList();
            var show = (request.Show ?? "").ToLowerInvariant();
            var kind = show == FailureKinds.Nothing || show == FailureKinds.Save ? show : FailureKinds.Checks;
            var listed = show == "all" ? all : all.Where(kv => kv.Value.Kind == kind).ToList();
            return new FinderFailureListDto
            {
                MaxRuns = options.MaxFailedRuns,
                RetryDays = options.RetryNothingDays,
                Checks = all.Count(kv => kv.Value.Kind == FailureKinds.Checks),
                NotSaved = all.Count(kv => kv.Value.Kind == FailureKinds.Save),
                Nothing = all.Count(kv => kv.Value.Kind == FailureKinds.Nothing),
                Total = listed.Count,
                Items = listed.Take(FinderModule.ListLimit).Select(kv => new FinderFailureRowDto
                {
                    Path = kv.Key,
                    File = Path.GetFileName(kv.Key),
                    Folder = Path.GetDirectoryName(kv.Key),
                    Kind = kv.Value.Kind,
                    Count = kv.Value.Count,
                    // Counted in runs: failed checks, and downloads that were spent and couldn't be saved.
                    Skipped = kv.Value.Kind != FailureKinds.Nothing && options.MaxFailedRuns > 0 && kv.Value.Count >= options.MaxFailedRuns,
                    LastFailed = FinderModule.When(kv.Value.LastUtc),
                    TriedAgain = TriedAgain(kv.Value, options),
                    LastReason = Failures.Shorten(kv.Value.LastReason()),
                    Attempts = (kv.Value.Attempts ?? new List<FailedAttempt>()).AsEnumerable().Reverse().Select(a => new FinderFailureAttemptDto
                    {
                        When = FinderModule.When(a.Utc),
                        Reason = Failures.Shorten(a.Reason, 4000),
                        LogName = a.LogFile,
                        // Older run logs are deleted (30 kept); no link to one that's gone.
                        LogUrl = a.LogFile != null && logs.Contains(a.LogFile) ? FinderGetSubFinderLog.Link(a.LogFile, key, download: false) : null
                    }).ToList()
                }).ToList(),
                LogText = plugin.FailureLog.ReadNewestFirst(),
                LogOpenUrl = FinderGetSubFinderLog.Link(EventLog.FailuresName, key, download: false),
                LogDownloadUrl = FinderGetSubFinderLog.Link(EventLog.FailuresName, key, download: true)
            };
        }

        /// <summary>When a video on the Errors tab gets its next turn, where that isn't a count of runs.</summary>
        internal static string TriedAgain(FailedVideo failed, FinderPluginOptions options)
        {
            if (failed.Kind == FailureKinds.Nothing)
                return options.RetryNothingDays <= 0 ? "not asked again until you retry it"
                    : "asked again after " + failed.LastUtc.AddDays(options.RetryNothingDays).ToLocalTime().ToString("d MMM", CultureInfo.InvariantCulture);
            // Held back before anything was downloaded: every run looks again, and that costs nothing.
            if (failed.Kind == FailureKinds.Save && failed.Count == 0)
                return "no download was used; tried again by itself once a file can be saved there";
            if (failed.Kind == FailureKinds.Checks && failed.Count == 0)
                return "no download was used; tried again by itself in the next run";
            return null;
        }

        public object Post(FinderRetryFailures request) =>
            FinderModule.RetryFailed((request.Paths ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries), request.Now);

        public object Get(FinderGetLogView request)
        {
            var logs = SafeLogList();
            var name = logs.Contains(request.Name) ? request.Name : logs.FirstOrDefault();
            if (name == null) return new FinderLogViewDto { Text = "No runs yet." };

            var key = FinderModule.LogLinkKey.Current(DateTime.UtcNow);
            string text;
            try
            {
                text = RunLog.CutForDisplay(FilterLog(RunLog.ReadAll(_logDirectory, name), request.Show, request.HideDetails));
            }
            catch (Exception ex) { text = "Couldn't read the run log: " + ex.Message; }
            return new FinderLogViewDto
            {
                Name = name,
                Text = text,
                OpenUrl = FinderGetSubFinderLog.Link(name, key, download: false),
                DownloadUrl = FinderGetSubFinderLog.Link(name, key, download: true)
            };
        }

        private static readonly Regex EntryStart = new Regex(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} (\w+)", RegexOptions.CultureInvariant);

        /// <summary>The log with only its warnings and errors, and/or without its Debug lines. A line that doesn't start
        /// with a time belongs to the entry before it.</summary>
        internal static string FilterLog(string log, string show, bool hideDetails)
        {
            var problemsOnly = string.Equals(show, "problems", StringComparison.OrdinalIgnoreCase);
            if (!problemsOnly && !hideDetails) return log;
            var kept = new List<string>();
            var keeping = true;
            foreach (var line in (log ?? string.Empty).Replace("\r\n", "\n").Split('\n'))
            {
                var m = EntryStart.Match(line);
                if (m.Success)
                {
                    var level = m.Groups[1].Value;
                    keeping = !(hideDetails && level == "Debug") && (!problemsOnly || level == "Warn" || level == "Error" || level == "Fatal");
                }
                if (keeping) kept.Add(line);
            }
            return kept.Count == 0 ? "Nothing to show with this filter." : string.Join(Environment.NewLine, kept);
        }

        private List<string> SafeLogList()
        {
            try { return RunLog.ListFiles(_logDirectory).ToList(); }
            catch { return new List<string>(); }
        }
    }
}
