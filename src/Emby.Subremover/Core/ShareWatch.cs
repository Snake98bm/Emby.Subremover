using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.Subremover.Core
{
    /// <summary>
    /// Notices a media share that goes away while a run is going. Every video on it would fail with the same error, so
    /// the run puts that share's videos off, with one line in the log. Libraries on other drives or shares go on. A run
    /// that waits (<see cref="WaitUntilBack"/>) looks again every <see cref="RetryEvery"/> and does them once the share is
    /// back; after <see cref="GiveUpAfter"/> they are left for the next run. Used by several threads.
    /// </summary>
    public sealed class ShareWatch
    {
        /// <summary>
        /// Windows can answer for a folder from its cache for some seconds after the share went away. This many files in a
        /// row that couldn't be reached count as "away" even while the folder still seems to be there.
        /// </summary>
        internal const int UnreachableInARow = 5;

        /// <summary>How often a run looks whether a share that went away is back.</summary>
        public static readonly TimeSpan RetryEvery = TimeSpan.FromMinutes(5);

        /// <summary>A share that stays away this long isn't waited for any more: the next run does its videos.</summary>
        public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(12);

        private readonly object _lock = new object();
        private readonly List<string> _folders;
        private readonly Func<string, bool> _folderIsUp;
        private readonly Action<string> _say;
        private readonly HashSet<string> _away = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _inARow = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        // Since when nothing on the folder could be read. Kept when the folder seems to be back, until a video on it is
        // reached: a share that only looks up isn't waited for without end.
        private readonly Dictionary<string, DateTime> _since = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly bool _waits;
        private readonly Func<DateTime> _utcNow;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;
        private DateTime _lookedUtc;

        /// <param name="libraryFolders">The ticked libraries' folders, each ending in a separator.</param>
        /// <param name="say">Gets the one line about folders that went away, and the one when they are back.</param>
        /// <param name="waits">The run waits for the share and does its videos later; false: it stops there.</param>
        public ShareWatch(IEnumerable<string> libraryFolders, Action<string> say, Func<string, bool> folderIsUp = null, bool waits = false,
            Func<DateTime> utcNow = null, Func<TimeSpan, CancellationToken, Task> delay = null)
        {
            _folders = (libraryFolders ?? Enumerable.Empty<string>()).Where(f => !string.IsNullOrWhiteSpace(f))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(f => f.Length).ToList();
            _say = say;
            _folderIsUp = folderIsUp ?? IsUp;
            _waits = waits;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _delay = delay ?? Task.Delay;
        }

        /// <summary>What the run's status says while a share is away, or null.</summary>
        public string Problem
        {
            get
            {
                lock (_lock)
                    return _away.Count == 0 ? null : Named(_away) + " could not be reached any more";
            }
        }

        private static string Named(ICollection<string> folders) =>
            (folders.Count == 1 ? "the library folder " : "the library folders ") + string.Join(", ", folders.OrderBy(f => f, StringComparer.OrdinalIgnoreCase));

        /// <summary>Whether this video's share is away, as far as known: looked at again every <see cref="RetryEvery"/>.</summary>
        public bool IsAway(string path)
        {
            lock (_lock)
            {
                LookAgain();
                return IsAwayNow(path);
            }
        }

        private bool IsAwayNow(string path) => _away.Count > 0 && FolderOf(path) is string folder && _away.Contains(folder);

        // Takes the folders that are back off the list. Only when the time for it has come, and in a run that waits.
        private void LookAgain()
        {
            if (!_waits || _away.Count == 0 || _utcNow() - _lookedUtc < RetryEvery) return;
            var back = _away.Where(Up).ToList();
            // After looking: a share that doesn't answer can take a minute to say so.
            _lookedUtc = _utcNow();
            if (back.Count == 0) return;
            foreach (var folder in back)
            {
                _away.Remove(folder);
                _inARow.Remove(folder);
            }
            _say?.Invoke(Named(back) + " can be reached again; going on with the videos there.");
        }

        /// <summary>
        /// Waits until the share of at least one of these videos is back, looking every <see cref="RetryEvery"/>.
        /// </summary>
        /// <param name="queue">Shows the wait among the lines of this queue.</param>
        /// <returns>False when all of them stayed away for <see cref="GiveUpAfter"/>.</returns>
        public async Task<bool> WaitUntilBack(IEnumerable<string> paths, NowWorking.Queue queue, CancellationToken ct)
        {
            var folders = paths.Select(FolderOf).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (folders.Count == 0) return false;
            if (!_waits) return !folders.All(f => f != null && IsAway(f));
            using (NowWorking.Begin(queue, $"Waiting for the media share, looking again every {RetryEvery.TotalMinutes:0} minutes",
                       (folders[0] ?? "").TrimEnd('\\', '/')))
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    TimeSpan wait;
                    lock (_lock)
                    {
                        // First: a share that looks up each time, while nothing on it can be read, would never be given up on.
                        if (folders.All(f => f != null && _away.Contains(f) && _utcNow() - _since[f] >= GiveUpAfter)) return false;
                        LookAgain();
                        if (folders.Any(f => f == null || !_away.Contains(f))) return true;
                        wait = _lookedUtc + RetryEvery - _utcNow();
                    }
                    await _delay(wait > TimeSpan.FromSeconds(1) ? wait : TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
                }
        }

        /// <summary>
        /// The videos that can be reached; those that can't come at the end, once their share is back. Ends early, without
        /// an error, when stopped.
        /// </summary>
        /// <param name="leftOut">Called for each video given up on.</param>
        public IEnumerable<string> Reachable(IEnumerable<string> videos, CancellationToken ct, Action leftOut = null)
        {
            var next = videos;
            while (true)
            {
                var away = new List<string>();
                foreach (var video in next)
                {
                    if (CanReach(video)) yield return video;
                    else away.Add(video);
                }
                if (away.Count == 0) yield break;
                bool back;
                try { back = WaitUntilBack(away, NowWorking.Queue.SubtitleFiles, ct).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { yield break; }
                if (!back)
                {
                    foreach (var _ in away) leftOut?.Invoke();
                    yield break;
                }
                next = away;
            }
        }

        /// <summary>A video failed: true when that is because its share is away.</summary>
        /// <param name="error">What was thrown, if anything.</param>
        public bool FailedByShare(string path, Exception error = null)
        {
            lock (_lock)
            {
                var folder = FolderOf(path);
                if (folder == null) return false;
                if (_away.Contains(folder)) return true;
                if (Up(folder))
                {
                    if (!CouldNotReach(error))
                    {
                        _inARow.Remove(folder);
                        return false;
                    }
                    _inARow.TryGetValue(folder, out var before);
                    _inARow[folder] = before + 1;
                    if (before + 1 < UnreachableInARow) return false;
                }
                GoneAway(folder);
                // Its other folders usually went with it: named in the same line, not each after a failure of its own.
                foreach (var other in _folders) if (!_away.Contains(other) && !Up(other)) GoneAway(other);
                _lookedUtc = _utcNow();
                _say?.Invoke(Problem + ". The videos in " + (_away.Count == 1 ? "it" : "them") +
                             " that weren't done yet " +
                             (_waits ? $"wait until it can be reached again: the run looks every {RetryEvery.TotalMinutes:0} minutes, for at most {GiveUpAfter.TotalHours:0} hours."
                                 : "are left for the next run; check that the share is up and that Emby can sign in to it."));
                return true;
            }
        }

        private void GoneAway(string folder)
        {
            _away.Add(folder);
            if (!_since.ContainsKey(folder)) _since[folder] = _utcNow();
        }

        /// <summary>A video was read without trouble.</summary>
        public void Worked(string path)
        {
            lock (_lock)
            {
                if ((_inARow.Count == 0 && _since.Count == 0) || !(FolderOf(path) is string folder)) return;
                _inARow.Remove(folder);
                if (!_away.Contains(folder)) _since.Remove(folder);
            }
        }

        /// <summary>Before working on a video: false when its share is away (looked at only when the file isn't there).</summary>
        public bool CanReach(string path)
        {
            if (IsAway(path)) return false;
            if (!File.Exists(path)) return !FailedByShare(path);
            lock (_lock) if (_since.Count > 0 && FolderOf(path) is string folder && !_away.Contains(folder)) _since.Remove(folder);
            return true;
        }

        /// <summary>A network or disk error, and not simply a file or folder that isn't there.</summary>
        internal static bool CouldNotReach(Exception error) =>
            error is IOException && !(error is FileNotFoundException) && !(error is DirectoryNotFoundException);

        private string FolderOf(string path) =>
            path == null ? null : _folders.FirstOrDefault(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase));

        private bool Up(string folder)
        {
            try { return _folderIsUp(folder); }
            catch (Exception) { return false; }
        }

        /// <summary>The folders that are up now; all of them when none is (the server or its share is down).</summary>
        public static List<string> WorthWaitingFor(IReadOnlyCollection<string> folders, Func<string, bool> folderIsUp = null)
        {
            var up = folders.Where(f => { try { return (folderIsUp ?? IsUp)(f); } catch (Exception) { return false; } }).ToList();
            return up.Count > 0 ? up : folders.ToList();
        }

        // There but empty counts as away: that is what a share that isn't mounted looks like on Linux. A \\server\share
        // path is either reached (listing it works) or not.
        private static bool IsUp(string folder)
        {
            if (!Directory.Exists(folder)) return false;
            return Directory.EnumerateFileSystemEntries(folder).Any() || folder.StartsWith(@"\\", StringComparison.Ordinal);
        }
    }
}
