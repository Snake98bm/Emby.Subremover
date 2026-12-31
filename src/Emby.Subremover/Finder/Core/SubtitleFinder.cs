using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Logging;

namespace Emby.Subremover.Finder.Core
{
    public sealed class FinderSettings
    {
        /// <summary>Only log what would be downloaded; nothing is downloaded, saved or recorded.</summary>
        public bool TestMode { get; set; }

        /// <summary>Downloads tried for one video and language in one run.</summary>
        public int DownloadsPerVideo { get; set; } = 2;

        /// <summary>A run stops after asking the sources about this many videos (0 = no limit): searches are free but not endless.</summary>
        public int SearchesPerRun { get; set; } = 200;

        /// <summary>A run stops after this many downloads from all sources together (0 = no limit): each one is checked against the speech.</summary>
        public int DownloadsPerRun { get; set; }

        public int MaxFailedRuns { get; set; } = 2;

        /// <summary>
        /// Once the run has been through every video (it wasn't stopped early), the videos it skipped because their
        /// downloads failed in too many runs are tried again with what is left of the day's downloads.
        /// </summary>
        public bool RetryErrorsWhenDone { get; set; }

        /// <summary>Downloads tried for one of those videos and language.</summary>
        public int RetryErrorDownloads { get; set; } = 2;
        public int RetryNothingDays { get; set; } = 30;
        public MatchingRules Matching { get; set; } = new MatchingRules();
        public CheckSettings Checks { get; set; } = new CheckSettings();

        /// <summary>Takes ads out of a subtitle before it is saved; null leaves them in.</summary>
        public SubtitleAdRules AdRules { get; set; }
    }

    /// <summary>One source and how many downloads the run may still make with it.</summary>
    /// <summary>The .srt and other text subtitle files a video has, held in memory while Emby saves a download beside it.</summary>
    internal sealed class EarlierFiles : IDisposable
    {
        private readonly Dictionary<string, (byte[] Bytes, DateTime Written)> _files = new Dictionary<string, (byte[], DateTime)>(StringComparer.OrdinalIgnoreCase);
        private readonly ILogger _log;
        private bool _keep;

        public EarlierFiles(string videoPath, ILogger log)
        {
            _log = log;
            try
            {
                foreach (var path in SubtitleNeeds.FilesWithPathsNextTo(videoPath).Select(f => f.Path))
                    if (new FileInfo(path).Length <= 5 * 1024 * 1024)
                        _files[path] = (File.ReadAllBytes(path), File.GetLastWriteTimeUtc(path));
            }
            catch (Exception ex) { _log?.Debug($"SubFinder: couldn't read the subtitle files of {videoPath}: {ex.Message}"); }
        }

        /// <summary>The download stays: what it took the place of isn't put back.</summary>
        public void Keep() => _keep = true;

        /// <summary>
        /// The download doesn't stay: the file it was written over is put back, and only that one. The video's other files may
        /// have been changed meanwhile by another step (ads taken out, timing moved), and that stays.
        /// </summary>
        public void PutBack(string savedPath)
        {
            _keep = true;
            if (savedPath != null && _files.TryGetValue(savedPath, out var file)) Restore(savedPath, file);
        }

        public void Dispose()
        {
            if (_keep) return;
            // The download failed, and nobody said which file it was writing: one left empty or gone was that one.
            foreach (var file in _files)
            {
                try { if (new FileInfo(file.Key) is var now && now.Exists && (now.Length > 0 || file.Value.Bytes.Length == 0)) continue; }
                catch (Exception) { continue; }
                Restore(file.Key, file.Value);
            }
        }

        private void Restore(string path, (byte[] Bytes, DateTime Written) file)
        {
            try
            {
                if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(file.Bytes)) return;
                SaveCheck.Write(path, file.Bytes);
                File.SetLastWriteTimeUtc(path, file.Written);
                _log?.Info($"SubFinder: put back {path}, which the download had taken the place of");
            }
            catch (Exception ex) { _log?.Error($"SubFinder: couldn't put back {path}: {ex.Message}"); }
        }
    }

    public sealed class SourceBudget
    {
        public SourceBudget(ISubtitleSource source, int downloads)
        {
            Source = source;
            Left = downloads;
            Start = downloads;
        }

        public ISubtitleSource Source { get; }
        public int Left { get; set; }

        /// <summary>Downloads made elsewhere on the same account since the day began, asked again before each download.</summary>
        public Func<int> UsedElsewhere { get; set; }
        private int? _elsewhere;

        /// <summary>Takes off what was downloaded elsewhere since this was last asked.</summary>
        public void Recount()
        {
            if (UsedElsewhere == null || Left >= Budget.NoLimit) return;
            int now;
            try { now = UsedElsewhere(); } catch (Exception) { return; }
            if (_elsewhere.HasValue && now > _elsewhere.Value) Left = Math.Max(0, Left - (now - _elsewhere.Value));
            _elsewhere = now;
        }
        public int Start { get; }
        public int Used { get; set; }

        /// <summary>Why the source is finished for this run, or null while it can still be used.</summary>
        public string Finished { get; set; }

        /// <summary>The source's own word on its allowance, from its last download.</summary>
        public QuotaInfo LastQuota { get; set; }

        /// <summary>The source refused a download because its day's allowance was gone.</summary>
        public bool Refused { get; set; }
        internal int FailuresInARow;
        internal int SearchFailuresInARow;

        public bool Usable => Finished == null && Left > 0;

        /// <summary>Can still be searched: it works, even if its downloads for the day (or this run) are used up.</summary>
        public bool CanSearch => Finished == null || Refused;

        /// <summary>Has used the requests set for this hour (Accounts tab): left out until then, not finished.</summary>
        public DateTime BusyUntilUtc { get; set; }
    }

    /// <summary>
    /// One run: goes through the videos in order and, for each language a video still needs, asks the sources for
    /// subtitles, downloads the best candidate, checks it, and keeps it or rejects it. The sources are used in the order
    /// given (the order on the Accounts tab); when one runs out the next takes over, in the middle of a video if
    /// need be. Knows nothing of Emby, so it can be tested with made-up sources.
    /// </summary>
    public sealed class SubtitleFinder
    {
        private readonly IList<SourceBudget> _sources;
        private readonly DownloadRecord _record;
        private readonly FinderStateFile _state;
        private readonly FinderSettings _settings;
        private readonly ILogger _log;
        private readonly string _logFile;

        // A subtitle that was downloaded and couldn't be written: the video is left for now, and two in a row end the run.
        private bool _stopVideo;
        private int _notSavedInARow;
        private int _notCheckedInARow;
        private string _endRun;

        // Whether a source was asked about the video in hand: only those count towards the most videos for one run.
        private bool _asked;

        // How the turn of the video in hand ended: a source has something for it but no downloads left, or a source that
        // used the hour's requests wasn't asked (then it hasn't had its turn yet).
        private bool _waits;
        private bool _missedSource;

        /// <summary>A source's searches, or its downloads, that may fail one after the other before it's left alone for the run.</summary>
        public const int FailuresInARowLimit = 3;

        /// <summary>Downloads in a row that may fail to be saved before the run ends: the media folders can't be written.</summary>
        public const int NotSavedInARowLimit = 2;

        /// <summary>
        /// So many videos in a row whose audio couldn't be read end the run. More than for saving: nothing was downloaded, and
        /// a season of damaged files next to each other says nothing about the rest (a share that is away is noticed before this).
        /// </summary>
        public const int NotCheckedInARowLimit = 10;

        /// <summary>
        /// Why a subtitle can't be written under this name, or null when it can. Asked before a download is spent on a
        /// subtitle SubFinder saves itself.
        /// </summary>
        public Func<string, string> CanSave { get; set; } = SaveCheck.WhyNot;

        /// <summary>The video's speech and length, read once per video and only when a download is to be checked.</summary>
        public Func<VideoRef, CancellationToken, Task<(SpeechTrack Speech, string Problem)>> ReadSpeech { get; set; }

        public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

        /// <summary>A little room between requests: providers turn away clients that ask too fast.</summary>
        public Func<CancellationToken, Task> Pause { get; set; } = ct => Task.Delay(TimeSpan.FromMilliseconds(600), ct);

        /// <summary>Called for each subtitle kept, so Emby can be told about the new file.</summary>
        public Action<VideoRef, string> Saved { get; set; }

        /// <summary>
        /// Whether a video's file can be seen now; asked before a video is put on the Not found list. One that was moved or
        /// deleted since the run began, or whose share dropped out, didn't fail. Null: not asked.
        /// </summary>
        public Func<string, bool> IsThere { get; set; }

        /// <summary>Whether a video's media share is away right now. Null: not asked.</summary>
        public Func<string, bool> ShareIsAway { get; set; }

        /// <summary>
        /// Waits until the share of at least one of these videos is back; false when it stays away too long. Null: no
        /// waiting, the next run looks again.
        /// </summary>
        public Func<IEnumerable<string>, CancellationToken, Task<bool>> WaitForShare { get; set; }

        // The share of the video in hand went away: its turn starts again once it is back.
        private bool _shareAway;

        private bool HasLeft(VideoRef video)
        {
            if (IsThere == null || IsThere(video.Path)) return false;
            if (ShareIsAway?.Invoke(video.Path) == true)
            {
                _shareAway = true;
                _stopVideo = true;
                return true;
            }
            Totals.NotThere++;
            _log.Info($"SubFinder: {video.Path} isn't there any more (moved, deleted, or its share is away); not put on the Not found list");
            return true;
        }

        public EventLog FailureLog { get; set; }
        public EventLog SuccessLog { get; set; }

        /// <summary>Which videos had their turn, so a search that is cut off carries on from there. Null: not kept.</summary>
        public FindPlace Place { get; set; }

        /// <summary>The earliest turn among the videos passed over because they had theirs just before this run; null for none.</summary>
        public DateTime? EarliestTurnUtc { get; private set; }

        /// <summary>Saves the state now and then, so a stopped run loses nothing.</summary>
        public Action SaveState { get; set; }

        public RunSummary Totals { get; } = new RunSummary();

        // Downloads to try for one video and language in the part of the run that is going.
        private int _perVideo;

        public SubtitleFinder(IList<SourceBudget> sources, DownloadRecord record, FinderStateFile state, FinderSettings settings, ILogger log, string logFile)
        {
            _sources = sources;
            _record = record;
            _state = state;
            _settings = settings;
            _log = log;
            _logFile = logFile;
        }

        /// <param name="needs">
        /// The languages a video still needs a subtitle in. Empty: it has what it needs. Null: the video can't be looked
        /// at right now (its file isn't there), so nothing is known and nothing is changed for it.
        /// </param>
        public async Task Run(IList<VideoRef> videos, Func<VideoRef, IList<string>> needs, IProgress<double> progress, CancellationToken ct)
        {
            Totals.TestMode = _settings.TestMode;
            Totals.Videos = videos.Count;
            Totals.LogFile = _logFile;
            _perVideo = _settings.DownloadsPerVideo;
            // Videos skipped because their downloads failed in too many runs. They get another go at the end, when asked for.
            var givenUp = new List<VideoRef>();
            var total = videos.Count;
            var position = 0;
            var lastSaved = DateTime.UtcNow;
            // Videos whose media share is away: they get their turn once it is back.
            var away = new List<VideoRef>();
            await PassAndWait(videos, false).ConfigureAwait(false);
            if (_settings.RetryErrorsWhenDone && !_settings.TestMode && Totals.Stopped == null && givenUp.Count > 0)
            {
                _log.Info($"SubFinder: no other video needs a download; trying the {givenUp.Count} skipped video{(givenUp.Count == 1 ? "" : "s")} on the Not found tab again, " +
                          $"up to {_settings.RetryErrorDownloads} download{(_settings.RetryErrorDownloads == 1 ? "" : "s")} each");
                _perVideo = Math.Max(1, _settings.RetryErrorDownloads);
                total += givenUp.Count;
                await PassAndWait(givenUp.ToList(), true).ConfigureAwait(false);
            }

            async Task PassAndWait(IList<VideoRef> list, bool again)
            {
                await Pass(list, again).ConfigureAwait(false);
                while (away.Count > 0 && Totals.Stopped == null)
                {
                    SaveState?.Invoke();
                    Place?.Save();
                    if (WaitForShare == null || !await WaitForShare(away.Select(v => v.Path).ToList(), ct).ConfigureAwait(false))
                    {
                        Totals.Stopped = "the media folders couldn't be reached any more; the next run carries on";
                        break;
                    }
                    var waited = away.ToList();
                    away.Clear();
                    _log.Info($"SubFinder: the media share is back; going on with the {waited.Count} video{(waited.Count == 1 ? "" : "s")} that waited for it");
                    position -= waited.Count;
                    await Pass(waited, again).ConfigureAwait(false);
                }
                Totals.NotThere += away.Count;
                away.Clear();
            }

            void PutOff(VideoRef video, bool again)
            {
                away.Add(video);
                if (!again) return;
                Totals.Skipped++;
                Totals.TriedAgain--;
            }

            async Task Pass(IList<VideoRef> list, bool again)
            {
            foreach (var video in list)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(100.0 * position++ / Math.Max(1, total));
                if (!_sources.Any(s => s.Usable))
                {
                    Totals.Stopped = WhyStopped();
                    break;
                }
                if (RunLimitReached)
                {
                    Totals.Stopped = $"it downloaded {DownloadsThisRun} subtitles, the most for one run; the next run carries on with what's left of the day's downloads";
                    break;
                }
                if (_settings.SearchesPerRun > 0 && Totals.Searched >= _settings.SearchesPerRun)
                {
                    Totals.Stopped = $"it asked about {Totals.Searched} videos, the most for one run; the next run carries on";
                    break;
                }

                if (!again && Place != null)
                {
                    Place.Reached(video.Path);
                    if (Place.HadTurn(video.Path, UtcNow(), out var turnUtc, out var end))
                    {
                        var onList = _state.Failures.ContainsKey(video.Path);
                        // Gone from the Not found list since: Retry was clicked, so it gets a new turn.
                        if (onList || (end != TurnEnd.NotFound && end != TurnEnd.GivenUp))
                        {
                            if (EarliestTurnUtc == null || turnUtc < EarliestTurnUtc) EarliestTurnUtc = turnUtc;
                            if (end == TurnEnd.GivenUp)
                            {
                                Totals.Skipped++;
                                givenUp.Add(video);
                            }
                            else Totals.DoneBefore++;
                            continue;
                        }
                    }
                }

                var stamp = FileStamp.OrNull(video.Path);
                if (again)
                {
                    Totals.Skipped--;
                    Totals.TriedAgain++;
                }
                else if (!_settings.TestMode && Failures.ShouldSkip(_state, video.Path, stamp, _settings.MaxFailedRuns, _settings.RetryNothingDays, UtcNow()))
                {
                    // Looked at before with nothing to show for it: no search, so the run gets on to other videos.
                    Totals.Skipped++;
                    if (_state.Failures.TryGetValue(video.Path, out var gaveUp) && gaveUp.Kind != FailureKinds.Nothing)
                    {
                        givenUp.Add(video);
                        Place?.Mark(video.Path, TurnEnd.GivenUp, UtcNow());
                    }
                    else Place?.Mark(video.Path, TurnEnd.NotFound, UtcNow());
                    continue;
                }

                IList<string> languages;
                try { languages = needs(video); }
                catch (Exception ex)
                {
                    _log.Warn($"SubFinder: couldn't tell which subtitles {video.Path} has ({ex.Message}); left for the next run");
                    continue;
                }
                if (languages == null && ShareIsAway?.Invoke(video.Path) == true)
                {
                    PutOff(video, again);
                    continue;
                }
                if (languages == null)
                {
                    // Its file isn't there: the share is off, or it was deleted and Emby hasn't noticed yet. That isn't
                    // "has what it needs", so it keeps its place on the Errors tab and its count of failed runs.
                    Totals.NotThere++;
                    _log.Debug($"SubFinder: {video.Path} isn't there right now; left for the next run");
                    continue;
                }
                if (languages.Count == 0)
                {
                    // It has its subtitle now (downloaded by hand, or by an earlier run): off the Errors tab.
                    if (!_settings.TestMode) Failures.Forget(_state, video.Path);
                    Place?.Mark(video.Path, TurnEnd.Done, UtcNow());
                    continue;
                }

                Totals.Needed++;
                (SpeechTrack Speech, string Problem)? speech = null;
                // This video's lines, for the Found tab when a subtitle is kept.
                (_log as RunLog)?.StartCapture();
                _stopVideo = false;
                _asked = false;
                _waits = false;
                _missedSource = false;
                _shareAway = false;
                using (Emby.Subremover.Core.NowWorking.Begin(Emby.Subremover.Core.NowWorking.Queue.Find, "Finding a subtitle for", video.Path))
                foreach (var language in languages)
                {
                    ct.ThrowIfCancellationRequested();
                    speech = await FindOne(video, language, stamp, speech, ct).ConfigureAwait(false);
                    // A download was spent and couldn't be saved: the next language would cost another and end the same way.
                    if (_stopVideo) break;
                }
                (_log as RunLog)?.StopCapture();
                if (_shareAway)
                {
                    Totals.Needed--;
                    PutOff(video, again);
                    continue;
                }
                if (_endRun != null)
                {
                    Totals.Stopped = _endRun;
                    break;
                }
                if (!_missedSource)
                    Place?.Mark(video.Path, _waits ? TurnEnd.Waiting : _state.Failures.ContainsKey(video.Path) ? TurnEnd.NotFound : TurnEnd.Done, UtcNow());
                // Saved as it goes (every 10 videos, and at least every 30 seconds): what was downloaded and tried
                // survives a restart, so the next run doesn't spend downloads on it again.
                if (position % 10 == 0 || DateTime.UtcNow - lastSaved > TimeSpan.FromSeconds(30))
                {
                    SaveState?.Invoke();
                    lastSaved = DateTime.UtcNow;
                }
            }
            }
            foreach (var s in _sources)
            {
                if (s.Source.Account == Accounts.Own) Totals.OwnUsed = s.Used;
                else if (s.Source.Account == Accounts.SubDl) Totals.SubDlUsed = s.Used;
                else if (s.Source.Account == Accounts.SubSource) Totals.SubSourceUsed = s.Used;
                else Totals.EmbyUsed = s.Used;
            }
            if (Totals.NotThere > 0)
                _log.Warn($"SubFinder: {Totals.NotThere} video file{(Totals.NotThere == 1 ? " wasn't" : "s weren't")} there when the run came to " +
                          $"{(Totals.NotThere == 1 ? "it" : "them")} (is the share they are on up?). Nothing was changed for {(Totals.NotThere == 1 ? "it" : "them")}; the next run looks again.");
            progress?.Report(100);
        }

        /// <summary>A source used the requests set for an hour: it sits out until then (said once per pause).</summary>
        private void Busy(SourceBudget budget, SourceBusyException ex)
        {
            if (budget.BusyUntilUtc <= UtcNow())
                _log.Info($"SubFinder: {ex.Message}; the other sources carry on and the videos it misses wait for the next run");
            budget.BusyUntilUtc = ex.UntilUtc;
            _missedSource = true;
        }

        /// <summary>Downloads made in this run, from every source.</summary>
        private int DownloadsThisRun => _sources.Sum(s => s.Used);

        /// <summary>"Downloads per run" reached: no more downloads in this run.</summary>
        private bool RunLimitReached => _settings.DownloadsPerRun > 0 && DownloadsThisRun >= _settings.DownloadsPerRun;

        private string WhyStopped()
        {
            if (_sources.Count == 0) return "there is no subtitle source to use";
            return "no downloads are left: " + string.Join("; ", _sources.Select(s =>
                $"{Accounts.Label(s.Source.Account)} {(s.Finished ?? (s.Start == 0 ? "had none left when the run started" : "has used the " + s.Start + " it had for this run"))}"));
        }

        /// <summary>The wider second search; what the first search offered is left out. A failure only skips it.</summary>
        private async Task<List<Candidate>> WiderSearch(SourceBudget budget, VideoRef video, string language, List<Candidate> already, CancellationToken ct)
        {
            try
            {
                var more = await budget.Source.SearchByTitle(video, language, ct).ConfigureAwait(false) ?? new List<Candidate>();
                await Pause(ct).ConfigureAwait(false);
                var seen = new HashSet<string>(already.Select(c => c.Provider + "|" + c.DownloadId), StringComparer.OrdinalIgnoreCase);
                return more.Where(c => seen.Add(c.Provider + "|" + c.DownloadId)).ToList();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (SourceBusyException ex)
            {
                Busy(budget, ex);
                return new List<Candidate>();
            }
            catch (Exception ex)
            {
                _log.Debug($"SubFinder: the wider search of {Accounts.Label(budget.Source.Account)} failed for {video.Path}: {Why(ex)}");
                return new List<Candidate>();
            }
        }

        /// <summary>
        /// What went wrong, for the log. A source that gives up waiting for its provider says so with the same error Stop
        /// raises; when Stop wasn't pressed that is a failure like any other, and its own words ("A task was canceled")
        /// would only mislead.
        /// </summary>
        private static string Why(Exception ex) =>
            ex is OperationCanceledException ? "it gave no answer in time" : ex.Message;

        // One video, one language. Returns the video's speech if it was read, for its next language.
        private async Task<(SpeechTrack, string)?> FindOne(VideoRef video, string language, FileStamp stamp, (SpeechTrack Speech, string Problem)? speech, CancellationToken ct)
        {
            var downloads = 0;
            var offered = 0;
            var rejections = new List<string>();
            var leftOutNotes = new List<string>();
            var searchedAny = false;
            var searchFailed = false;
            var notAllSearched = false;     // a source that is on wasn't asked (it stopped working, or the run's downloads ran out)
            string cantSave = null;         // why a file can't be written next to the video, once that is known
            string cantCheck = null;        // why the video's audio can't be read, once a download was held back for it
            string canSaveAs = null;        // the name a file was last found writable under
            var langName = Languages.NameOf(Languages.Normalize(language));

            // A video whose subtitle couldn't be saved before isn't even asked about until a file can be written next to
            // it. Finding that out costs nothing, so it's done in every run and the video carries on by itself once the
            // folder is put right.
            var failedToSave = !_settings.TestMode && _state.Failures.TryGetValue(video.Path, out var earlier) && earlier.Kind == FailureKinds.Save;

            foreach (var budget in _sources)
            {
                // A source that is only out of downloads is still asked: if it has one, the video waits for its downloads
                // instead of going on Not found. One that stopped working isn't asked, and then nothing is recorded either.
                if ((!budget.Usable && !budget.CanSearch) || budget.BusyUntilUtc > UtcNow())
                {
                    if (budget.BusyUntilUtc > UtcNow()) _missedSource = true;
                    notAllSearched = true;
                    continue;
                }
                if (downloads >= _perVideo || RunLimitReached)
                {
                    if (RunLimitReached) _waits = true;
                    notAllSearched = true;
                    break;
                }

                // A source that hands the file over leaves the saving to SubFinder (Emby's own search saves where Emby
                // is set to, which SubFinder can't know beforehand).
                var savesHere = !_settings.TestMode && !budget.Source.SavesItself;
                if (savesHere && failedToSave && cantSave == null && canSaveAs == null)
                {
                    var name = SubtitleNeeds.FileNameFor(video.Path, language, false, File.Exists);
                    cantSave = WhyNotSaved(name);
                    if (cantSave == null) canSaveAs = name;
                }
                if (savesHere && cantSave != null) continue;

                List<Candidate> found;
                try
                {
                    if (!_asked)
                    {
                        _asked = true;
                        Totals.Searched++;
                    }
                    found = await budget.Source.Search(video, language, ct).ConfigureAwait(false) ?? new List<Candidate>();
                    await Pause(ct).ConfigureAwait(false);
                }
                // Stop only when Stop was pressed. A source's own time limit raises the same error and is a failed search.
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (SourceBusyException ex)
                {
                    Busy(budget, ex);
                    notAllSearched = true;
                    continue;
                }
                catch (Exception ex)
                {
                    // A search that fails isn't the video's fault: the video waits for the next run. A source that says it
                    // can't be used, or fails three searches in a row, is done for this run; one slow answer isn't.
                    searchFailed = true;
                    var why = Why(ex);
                    if (ex is SourceUnavailableException || ++budget.SearchFailuresInARow >= FailuresInARowLimit)
                    {
                        budget.Finished = "couldn't be searched: " + why;
                        _log.Warn($"SubFinder: {Accounts.Label(budget.Source.Account)} couldn't be searched ({why}); not used again in this run");
                        FailureLog?.Write($"SOURCE   {Accounts.Label(budget.Source.Account)}: {why} [{_logFile}]");
                    }
                    else
                        _log.Warn($"SubFinder: {Accounts.Label(budget.Source.Account)} couldn't be searched for {video.Path} ({why}); the video waits for the next run");
                    continue;
                }

                budget.SearchFailuresInARow = 0;
                searchedAny = true;
                try { _record.LearnFileKeys(video.Path, found); } catch (Exception) { }
                var ranked = CandidateRanker.Rank(video, found, _settings.Matching, c => _record.WhyBlocked(video.Path, c, video.RuntimeMs), out var leftOut);
                offered += ranked.Count;
                foreach (var l in leftOut)
                {
                    leftOutNotes.Add(l.Reason);
                    _log.Debug($"SubFinder: not taking the {l.Candidate.Describe()} for {video.Path}: {l.Reason}");
                }
                if (ranked.Count == 0 && !video.IsEpisode)
                {
                    // Nothing usable: once more by title only, any year (a film listed under another year or other ids).
                    var wider = await WiderSearch(budget, video, language, found, ct).ConfigureAwait(false);
                    if (budget.BusyUntilUtc > UtcNow()) notAllSearched = true;
                    if (wider.Count > 0)
                    {
                        found = found.Concat(wider).ToList();
                        ranked = CandidateRanker.Rank(video, wider, _settings.Matching, c => _record.WhyBlocked(video.Path, c, video.RuntimeMs), out var widerLeftOut);
                        offered += ranked.Count;
                        foreach (var l in widerLeftOut)
                        {
                            leftOutNotes.Add(l.Reason);
                            _log.Debug($"SubFinder: not taking the {l.Candidate.Describe()} (wider search) for {video.Path}: {l.Reason}");
                        }
                        if (ranked.Count > 0)
                            _log.Info($"SubFinder: the wider search (title only, any year) of {Accounts.Label(budget.Source.Account)} found {ranked.Count} to try for {video.Path}");
                    }
                }
                if (ranked.Count == 0)
                {
                    _log.Debug($"SubFinder: {Accounts.Label(budget.Source.Account)} offers no usable {langName} subtitle for {video.Path}" +
                               (found.Count > 0 ? $" ({found.Count} offered, none usable)" : ""));
                    continue;
                }
                if (!budget.Usable)
                {
                    // Offered, but this source has no downloads left: the video waits for them (it isn't put on Not found).
                    _waits = true;
                    _log.Info($"SubFinder: {Accounts.Label(budget.Source.Account)} offers {ranked.Count} {langName} subtitle{(ranked.Count == 1 ? "" : "s")} for {video.Path} " +
                              $"but has no downloads left; the video waits for its next downloads");
                    continue;
                }

                if (_settings.TestMode)
                {
                    var best = ranked[0];
                    _log.Info($"SubFinder [TEST MODE - nothing downloaded]: would download the {best.Describe()} for {video.Path} with {Accounts.Label(budget.Source.Account)}" +
                              $" ({ranked.Count} to choose from; {best.Why})");
                    Totals.WouldDownload++;
                    budget.Left--;
                    budget.Used++;
                    return speech;
                }

                foreach (var candidate in ranked)
                {
                    budget.Recount();
                    if (!budget.Usable) _waits = true;
                    if (downloads >= _perVideo || !budget.Usable) break;
                    ct.ThrowIfCancellationRequested();

                    if (savesHere)
                    {
                        // Before a download is spent: can the file be written where it will go? A folder that is
                        // read-only or full would otherwise cost one of the day's downloads for each of its videos.
                        var name = SubtitleNeeds.FileNameFor(video.Path, language, candidate.HearingImpaired, File.Exists);
                        if (name != canSaveAs)
                        {
                            cantSave = WhyNotSaved(name);
                            if (cantSave != null) break;
                            canSaveAs = name;
                        }
                    }

                    if (speech == null && _settings.Checks.CheckTiming && ReadSpeech != null)
                    {
                        try { speech = await ReadSpeech(video, ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (Exception ex) { speech = (null, Why(ex)); }
                    }
                    if (_settings.Checks.CheckTiming && ReadSpeech != null && (speech?.Speech == null || speech.Value.Speech.Level.Length == 0))
                    {
                        // Without the audio this one would be turned down for something that isn't its fault: not downloaded.
                        var kept = _settings.Checks.Unsure == UnsureTiming.Keep
                                   || (_settings.Checks.Unsure == UnsureTiming.KeepHashMatches && candidate.Match == MatchKind.Hash);
                        if (!kept)
                        {
                            cantCheck = string.IsNullOrEmpty(speech?.Problem) ? "nothing could be read" : speech.Value.Problem;
                            continue;
                        }
                    }

                    // Emby's own search may write its file over one the video has: that one is put back unless the new one stays.
                    using var earlierFiles = budget.Source.SavesItself ? new EarlierFiles(video.Path, _log) : null;
                    _notCheckedInARow = 0;
                    Downloaded file;
                    try
                    {
                        file = await budget.Source.Download(video, candidate, ct).ConfigureAwait(false);
                        await Pause(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (QuotaUsedUpException ex)
                    {
                        budget.Finished = "refused a download: its allowance for the day is used up";
                        budget.Refused = true;
                        _waits = true;
                        budget.Left = 0;
                        if (ex.ResetUtc.HasValue) budget.LastQuota = new QuotaInfo { Remaining = 0, ResetUtc = ex.ResetUtc };
                        _log.Info($"SubFinder: {Accounts.Label(budget.Source.Account)} is out of downloads ({ex.Message}); " +
                                  (_sources.Any(s => s.Usable) ? "carrying on with " + Accounts.Label(_sources.First(s => s.Usable).Source.Account) : "nothing else to use"));
                        break;
                    }
                    catch (SourceUnavailableException ex)
                    {
                        budget.Finished = "can't be used: " + ex.Message;
                        _log.Warn($"SubFinder: {Accounts.Label(budget.Source.Account)} can't be used ({ex.Message}); not used again in this run");
                        FailureLog?.Write($"SOURCE   {Accounts.Label(budget.Source.Account)}: {ex.Message} [{_logFile}]");
                        break;
                    }
                    catch (SourceBusyException ex)
                    {
                        // The hour's requests are used: the video waits (something was on offer, so it isn't Not found).
                        Busy(budget, ex);
                        break;
                    }
                    catch (UnusableDownloadException ex)
                    {
                        // The file came but holds nothing to use: the next one is tried, and the source isn't blamed for it.
                        // The site counted the download all the same, so it comes off the day's allowance here too (SubDL
                        // refused at 50 when only the 41 usable ones had been counted).
                        var failure = Why(ex);
                        _log.Info($"SubFinder: the {candidate.Describe()} for {video.Path} can't be used: {failure}");
                        budget.FailuresInARow = 0;
                        if (candidate.CountsTowardsLimit) budget.Left--;
                        budget.Used++;
                        downloads++;
                        Record(video, candidate, DownloadResults.Failed, failure, null, 0, null, stamp, counted: true);
                        continue;
                    }
                    catch (Exception ex)
                    {
                        // Also a download the source gave up waiting for: that isn't Stop, and the next one is tried.
                        var failure = Why(ex);
                        _log.Warn($"SubFinder: downloading the {candidate.Describe()} for {video.Path} failed: {failure}");
                        Record(video, candidate, DownloadResults.Failed, failure, null, 0, null, stamp, counted: false);
                        // Three in a row is the source, not the subtitles.
                        if (++budget.FailuresInARow >= FailuresInARowLimit)
                        {
                            budget.Finished = $"failed {FailuresInARowLimit} downloads in a row: " + failure;
                            _log.Warn($"SubFinder: {Accounts.Label(budget.Source.Account)} failed {FailuresInARowLimit} downloads in a row; not used again in this run");
                            break;
                        }
                        continue;
                    }

                    budget.FailuresInARow = 0;
                    // Emby's downloaders other than OpenSubtitles don't come off Emby's count (OpenSubtitles' 20 a day).
                    if (candidate.CountsTowardsLimit) budget.Left--;
                    budget.Used++;
                    downloads++;
                    if (file.Quota != null)
                    {
                        budget.LastQuota = file.Quota;
                        // The account's own count wins over ours (downloads made elsewhere come off it too).
                        if (file.Quota.Remaining.HasValue && file.Quota.Remaining.Value < budget.Left) budget.Left = Math.Max(0, file.Quota.Remaining.Value);
                    }

                    // In a side-by-side SubTools run, the file is written while no other queue works on this video.
                    (Settled Outcome, string Why) settled;
                    using (await Emby.Subremover.Core.RunSlots.EnterCurrent(video.Path, false, ct).ConfigureAwait(false))
                    {
                        settled = Settle(video, candidate, language, file, speech, stamp);
                        if (settled.Outcome != Settled.Kept) earlierFiles?.PutBack(file.SavedPath);
                    }
                    var (outcome, why) = settled;
                    if (outcome == Settled.Kept)
                    {
                        earlierFiles?.Keep();
                        Failures.Forget(_state, video.Path);
                        _notSavedInARow = 0;
                        return speech;
                    }
                    if (outcome == Settled.NotSaved)
                    {
                        // The subtitle was good; it couldn't be written. Another download would end the same way and
                        // cost one more of the day's, so this video is left, and it isn't counted as failing the checks.
                        if (HasLeft(video)) _stopVideo = true;
                        else NotSaved(video, language, langName, stamp, why, spent: true);
                        return speech;
                    }
                    rejections.Add(why);
                }
            }

            if (_settings.TestMode)
            {
                if (offered == 0) Totals.NothingFound++;
                _log.Debug($"SubFinder [TEST MODE]: no usable {langName} subtitle is offered for {video.Path}");
                return speech;
            }

            if ((downloads > 0 || cantSave != null || cantCheck != null || offered == 0) && HasLeft(video)) return speech;
            if (downloads > 0)
            {
                Totals.FailedChecks++;
                var reason = $"{downloads} {langName} download{(downloads == 1 ? "" : "s")} failed the checks: " + string.Join(" | ", rejections);
                var record = Failures.Record(_state, video.Path, FailureKinds.Checks, language, stamp, reason, _logFile, UtcNow());
                _log.Info($"SubFinder: no {langName} subtitle kept for {video.Path}: {reason}");
                FailureLog?.Write($"FAILED   {video.Path}: {reason} (run {record.Count}" +
                                  (_settings.MaxFailedRuns > 0 ? $" of {_settings.MaxFailedRuns}" : "") + $") [{_logFile}]");
            }
            else if (cantSave != null)
            {
                // Nothing was downloaded for it, because the file couldn't have been written.
                NotSaved(video, language, langName, stamp, cantSave, spent: false);
            }
            else if (cantCheck != null)
            {
                NotChecked(video, language, langName, stamp, cantCheck);
            }
            else if (offered == 0 && searchedAny && !searchFailed && !notAllSearched)
            {
                Totals.NothingFound++;
                var reason = $"no usable {langName} subtitle is offered" +
                             (leftOutNotes.Count > 0 ? $" ({leftOutNotes.Count} offered but left out: {string.Join("; ", leftOutNotes.Distinct().Take(3))})" : "");
                Failures.Record(_state, video.Path, FailureKinds.Nothing, language, stamp, reason, _logFile, UtcNow());
                _log.Debug($"SubFinder: {reason} for {video.Path}; asked again in {_settings.RetryNothingDays} days");
                FailureLog?.Write($"NOTHING  {video.Path}: {reason} [{_logFile}]");
            }
            // Otherwise the downloads ran out before this video's turn: it waits for the next run, with nothing recorded.
            return speech;
        }

        /// <summary>Why a subtitle can't be written under this name, or null when it can.</summary>
        private string WhyNotSaved(string name)
        {
            try { return CanSave?.Invoke(name); }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>
        /// A subtitle for this video can't be written where it belongs. That isn't a subtitle failing the checks, so it
        /// has its own place on the Errors tab. It only counts as a failed run when a download was spent on it; one that
        /// was held back because the file couldn't have been written costs nothing and is looked at again in every run.
        /// </summary>
        private void NotSaved(VideoRef video, string language, string langName, FileStamp stamp, string why, bool spent)
        {
            Totals.NotSaved++;
            why = (why ?? string.Empty).Trim();
            var reason = spent
                ? $"the {langName} subtitle that passed the checks couldn't be saved: {why}"
                : $"no {langName} subtitle was downloaded, because it couldn't be saved next to the video: {why}";
            var known = _state.Failures.TryGetValue(video.Path, out var earlier) && earlier.Kind == FailureKinds.Save && earlier.LastReason() == reason;
            var record = Failures.Record(_state, video.Path, FailureKinds.Save, language, stamp, reason, _logFile, UtcNow(), counted: spent);
            if (known)
            {
                // Said before, and nothing has changed: once in the logs is enough.
                _log.Debug($"SubFinder: still no subtitle for {video.Path}: {reason}");
            }
            else
            {
                _log.Warn($"SubFinder: no subtitle for {video.Path}: {reason}");
                FailureLog?.Write($"NOT SAVED {video.Path}: {reason}" +
                                  (spent ? $" (run {record.Count}" + (_settings.MaxFailedRuns > 0 ? $" of {_settings.MaxFailedRuns}" : "") + ")" : "") + $" [{_logFile}]");
            }
            if (!spent) return;

            _stopVideo = true;
            if (++_notSavedInARow >= NotSavedInARowLimit)
                _endRun = $"{NotSavedInARowLimit} subtitles in a row were downloaded but couldn't be saved ({why.TrimEnd('.', ' ')}); " +
                          "check that Emby can write to the media folders and that they have room";
        }

        /// <summary>
        /// The video's audio couldn't be read, so nothing was downloaded: every subtitle would have failed the timing check.
        /// Not a failed run; the next run looks again.
        /// </summary>
        private void NotChecked(VideoRef video, string language, string langName, FileStamp stamp, string why)
        {
            why = (why ?? string.Empty).Trim();
            var reason = $"no {langName} subtitle was downloaded, because its timing couldn't be checked: the video's audio couldn't be read ({why})";
            var known = _state.Failures.TryGetValue(video.Path, out var earlier) && earlier.LastReason() == reason;
            Failures.Record(_state, video.Path, FailureKinds.Checks, language, stamp, reason, _logFile, UtcNow(), counted: false);
            if (known) _log.Debug($"SubFinder: {video.Path}: {reason}");
            else
            {
                _log.Warn($"SubFinder: {video.Path}: {reason}");
                FailureLog?.Write($"NOT CHECKED {video.Path}: {reason} [{_logFile}]");
            }
            // Its next language would end the same way. A video without audio says nothing about the next video.
            _stopVideo = true;
            if (why == SpeechReader.NoAudio) return;
            if (++_notCheckedInARow >= NotCheckedInARowLimit)
                _endRun = $"the audio of {NotCheckedInARowLimit} videos in a row couldn't be read ({why.TrimEnd('.', ' ')}); check that Emby can read the media folders";
        }

        private enum Settled
        {
            /// <summary>Saved (as it was, or moved to fit).</summary>
            Kept,
            /// <summary>Failed a check and was deleted.</summary>
            Rejected,
            /// <summary>Passed the checks but couldn't be written.</summary>
            NotSaved
        }

        /// <summary>Checks one downloaded file and keeps or rejects it.</summary>
        /// <returns>What became of it, and why when it wasn't kept.</returns>
        private (Settled Outcome, string Why) Settle(VideoRef video, Candidate candidate, string language, Downloaded file, (SpeechTrack Speech, string Problem)? speech, FileStamp stamp)
        {
            byte[] bytes;
            try
            {
                bytes = file.Bytes ?? (string.IsNullOrEmpty(file.SavedPath) ? null : File.ReadAllBytes(file.SavedPath));
            }
            catch (Exception ex)
            {
                bytes = null;
                _log.Warn($"SubFinder: couldn't read {file.SavedPath}: {ex.Message}");
            }
            if (bytes == null)
            {
                // Emby saved it somewhere it didn't say: it stays, unchecked.
                Totals.Kept++;
                Record(video, candidate, DownloadResults.Kept, "saved by Emby; SubFinder couldn't find the file to check it", null, 0, file.SavedPath, stamp);
                _log.Warn($"SubFinder: the {candidate.Describe()} for {video.Path} was saved by Emby, but not where SubFinder could check it");
                return (Settled.Kept, null);
            }

            var srt = SrtAdCleaner.Decode(bytes);
            var hash = DownloadRecord.TextHashOf(srt.Text);
            var isSrt = file.SavedPath == null || string.Equals(Path.GetExtension(file.SavedPath), ".srt", StringComparison.OrdinalIgnoreCase);
            CheckResult check;
            var sameAsBad = _record.WhyBlockedText(video.Path, hash, video.RuntimeMs);
            // Every source, plain or out of an archive: it must really be subtitle text, not a program or archive named .srt.
            var notText = isSrt ? SubtitleContent.WhyNot(bytes) : null;
            if (notText != null) check = new CheckResult { Verdict = CheckVerdict.Reject, Reason = notText };
            else if (sameAsBad != null) check = new CheckResult { Verdict = CheckVerdict.Reject, Reason = sameAsBad };
            else if (!isSrt) check = new CheckResult { Verdict = CheckVerdict.Reject, Reason = $"Emby saved it as {Path.GetExtension(file.SavedPath)}, which can't be checked" };
            else check = SubtitleCheck.Judge(srt.Text, language, candidate.Match == MatchKind.Hash, video.RuntimeMs, speech?.Speech, speech?.Problem, _settings.Checks);

            if (check.Verdict == CheckVerdict.Reject)
            {
                if (!string.IsNullOrEmpty(file.SavedPath)) TryDelete(file.SavedPath);
                Totals.Rejected++;
                Record(video, candidate, DownloadResults.Rejected, check.Reason, hash, 0, null, stamp);
                _log.Info($"SubFinder: rejected the {candidate.Describe()} downloaded for {video.Path}: {check.Reason}. It won't be downloaded for this video again.");
                FailureLog?.Write($"REJECTED {video.Path}: {candidate.Describe()}: {check.Reason} [{_logFile}]");
                return (Settled.Rejected, $"\"{candidate.ReleaseName}\": {check.Reason}");
            }

            var shifted = check.Verdict == CheckVerdict.Shift;
            var text = srt.Text;
            if (shifted) text = SrtTimes.Shift(text, check.OffsetMs);
            var adsRemoved = 0;
            if (_settings.AdRules != null)
            {
                try
                {
                    var cleaned = SrtAdCleaner.Clean(text, _settings.AdRules);
                    // A file that would lose a third of its lines isn't ads: left as it is.
                    if (cleaned.Removed.Count > 0 && !cleaned.TooMuch && cleaned.Removed.Count * 3 < Math.Max(1, cleaned.Cues))
                    {
                        text = cleaned.Text;
                        adsRemoved = cleaned.Removed.Count;
                    }
                }
                catch (Exception ex) { _log.Debug($"SubFinder: couldn't take the ads out of the subtitle for {video.Path}: {ex.Message}"); }
            }

            var savedPath = file.SavedPath;
            var adsNote = "";
            try
            {
                if (savedPath == null) savedPath = SubtitleNeeds.FileNameFor(video.Path, language, candidate.HearingImpaired, File.Exists);
                if (file.SavedPath == null || text != srt.Text)
                {
                    SaveCheck.Write(savedPath, SrtAdCleaner.Encode(srt, text));
                    if (file.SavedPath == null)
                    {
                        var note = Emby.Subremover.Core.UnixPermissions.CopyFrom(video.Path, savedPath);
                        if (Emby.Subremover.Core.UnixPermissions.IsWarning(note)) _log.Warn($"SubFinder: {savedPath}: {note}");
                        else if (note != null) _log.Debug($"SubFinder: {savedPath}: {note}");
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Error($"SubFinder: couldn't save the subtitle for {video.Path}: {ex.Message}");
                // A file Emby saved itself that is in sync as it is can stay: only taking the ads out of it failed.
                if (file.SavedPath == null || shifted || !File.Exists(file.SavedPath))
                {
                    // The subtitle was fine but couldn't be written: not a bad copy, so it isn't blocked. What Emby saved
                    // is out of sync and couldn't be put right; left there it would count as the video's subtitle.
                    if (file.SavedPath != null) TryDelete(file.SavedPath);
                    Record(video, candidate, DownloadResults.Failed, "couldn't save it: " + ex.Message, hash, 0, null, stamp);
                    return (Settled.NotSaved, ex.Message);
                }
                adsNote = $"; {adsRemoved} ad line{(adsRemoved == 1 ? "" : "s")} couldn't be taken out ({ex.Message})";
                adsRemoved = 0;
            }

            if (shifted) Totals.Shifted++; else Totals.Kept++;
            Record(video, candidate, shifted ? DownloadResults.Shifted : DownloadResults.Kept, check.Reason, hash, shifted ? check.OffsetMs : 0, savedPath, stamp);
            var notes = check.Reason + (adsRemoved > 0 ? $"; {adsRemoved} ad line{(adsRemoved == 1 ? "" : "s")} removed" : "") + adsNote;
            _log.Info($"SubFinder: kept the {candidate.Describe()} for {video.Path} -> {savedPath} ({notes}; with {Accounts.Label(candidate.Account)})");
            SuccessLog?.Write($"{(shifted ? "SHIFTED " : "KEPT    ")} {savedPath}: {candidate.Describe()}; {notes}; {Accounts.Label(candidate.Account)} [{_logFile}]");
            try { Saved?.Invoke(video, savedPath); } catch (Exception) { }
            return (Settled.Kept, null);
        }

        /// <param name="stamp">The video's size and date, so the entry only follows this same file when the video is moved.</param>
        private void Record(VideoRef video, Candidate c, string result, string reason, string textHash, long offsetMs, string savedPath, FileStamp stamp,
            bool counted = true)
        {
            try
            {
                _record.Add(new DownloadEntry
                {
                    VideoPath = video.Path,
                    Utc = UtcNow(),
                    Account = c.Account,
                    Provider = c.Provider,
                    SubtitleId = c.SubtitleId,
                    FileKey = c.FileKey,
                    ReleaseName = c.ReleaseName,
                    Language = Languages.Normalize(c.Language),
                    Match = Candidate.MatchWord(c.Match),
                    Sdh = c.HearingImpaired,
                    Score = c.Score,
                    TextHash = textHash,
                    Result = result,
                    Reason = reason,
                    TimingCheck = DownloadEntry.ShortsCheck,
                    OffsetMs = offsetMs,
                    SavedPath = savedPath,
                    VideoStamp = stamp,
                    LogFile = _logFile,
                    LogLines = DownloadResults.IsSuccess(result) ? (_log as RunLog)?.Captured() : null,
                    Counted = counted && c.CountsTowardsLimit
                });
            }
            catch (Exception ex)
            {
                _log.Error($"SubFinder: couldn't write the download record ({ex.Message}); this download may be tried again");
            }
        }

        private void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) { _log.Warn($"SubFinder: couldn't delete {path}: {ex.Message}"); }
        }

        /// <summary>"3 subtitles kept (1 moved to fit), 2 rejected..." for the log and the Run tab.</summary>
        public static string Describe(RunSummary t)
        {
            var sb = new StringBuilder();
            if (t.TestMode)
                sb.Append($"test mode: {t.WouldDownload} would be downloaded, nothing was");
            else
                sb.Append($"{t.Kept + t.Shifted} subtitle{(t.Kept + t.Shifted == 1 ? "" : "s")} kept" + (t.Shifted > 0 ? $" ({t.Shifted} moved to fit)" : "") + $", {t.Rejected} rejected");
            sb.Append($"; {t.Searched} videos asked about, {t.NothingFound} with nothing on offer");
            if (t.FailedChecks > 0) sb.Append($", {t.FailedChecks} whose downloads all failed the checks");
            if (t.NotSaved > 0) sb.Append($", {t.NotSaved} whose subtitle couldn't be saved (Not found tab)");
            if (t.TriedAgain > 0) sb.Append($", {t.TriedAgain} from the Not found tab tried again");
            if (t.Skipped > 0) sb.Append($", {t.Skipped} skipped (looked at before; Not found tab)");
            if (t.DoneBefore > 0) sb.Append($", {t.DoneBefore} already done before the search was cut off");
            if (t.NotThere > 0) sb.Append($", {t.NotThere} whose file wasn't there");
            sb.Append($". Downloads used: {t.OwnUsed} on SubFinder's own account, {t.EmbyUsed} on Emby's");
            if (t.SubDlUsed > 0) sb.Append($", {t.SubDlUsed} on SubDL");
            if (t.SubSourceUsed > 0) sb.Append($", {t.SubSourceUsed} on SubSource");
            if (t.TestMode) sb.Append(" (would be)");
            sb.Append('.');
            if (!string.IsNullOrEmpty(t.Stopped)) sb.Append(" Stopped early: " + t.Stopped + ".");
            return sb.ToString();
        }
    }
}
