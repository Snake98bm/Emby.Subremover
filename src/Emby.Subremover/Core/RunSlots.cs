using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.Subremover.Core
{
    /// <summary>
    /// What the three queues of a side-by-side SubTools run share (Run tab, "Run steps side by side"):
    /// <list type="bullet">
    /// <item>one lock per video, so no two queues work on the same video at once (a rewrite while another queue reads its
    /// audio would fail, or read half a file);</item>
    /// <item>"Heavy NAS jobs at once": rewrites, OCR and audio reads for timing, across all queues.</item>
    /// </list>
    /// A video's lock is always taken before a heavy slot, so two queues can't wait on each other.
    /// Null outside such a run: then nothing is shared and nothing waits.
    /// </summary>
    public sealed class RunSlots
    {
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _videos =
            new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);
        private readonly SemaphoreSlim _heavy;

        public RunSlots(int heavyJobsAtOnce)
        {
            HeavyJobsAtOnce = Math.Max(1, Math.Min(8, heavyJobsAtOnce));
            _heavy = new SemaphoreSlim(HeavyJobsAtOnce, HeavyJobsAtOnce);
        }

        public int HeavyJobsAtOnce { get; }

        /// <summary>The slots of the side-by-side run going now; null when none is.</summary>
        public static RunSlots Current { get; set; }

        /// <summary>How many heavy jobs run right now (for the status line and tests).</summary>
        public int HeavyRunning => HeavyJobsAtOnce - _heavy.CurrentCount;

        /// <summary>Takes the video's lock, then (when <paramref name="heavy"/>) a heavy slot. Dispose to give both back.</summary>
        public async Task<IDisposable> Enter(string path, bool heavy, CancellationToken ct)
        {
            var video = _videos.GetOrAdd(path ?? "", _ => new SemaphoreSlim(1, 1));
            await video.WaitAsync(ct).ConfigureAwait(false);
            if (!heavy) return new Release(video, null);
            try
            {
                await _heavy.WaitAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                video.Release();
                throw;
            }
            return new Release(video, _heavy);
        }

        /// <summary><see cref="Enter"/> on <see cref="Current"/>, or nothing to wait for outside a side-by-side run.</summary>
        public static Task<IDisposable> EnterCurrent(string path, bool heavy, CancellationToken ct) =>
            Current?.Enter(path, heavy, ct) ?? Task.FromResult<IDisposable>(new Release(null, null));

        private sealed class Release : IDisposable
        {
            private SemaphoreSlim _video;
            private SemaphoreSlim _heavy;

            public Release(SemaphoreSlim video, SemaphoreSlim heavy)
            {
                _video = video;
                _heavy = heavy;
            }

            public void Dispose()
            {
                Interlocked.Exchange(ref _heavy, null)?.Release();
                Interlocked.Exchange(ref _video, null)?.Release();
            }
        }
    }

    /// <summary>What each queue of a side-by-side run is doing, for the status line: "Find subtitles 40% · Videos checked: 12 of 800, 2 changed · Subtitle files checked: 11 of 12 videos".</summary>
    public sealed class RunLanes
    {
        public volatile string Find;
        public volatile string Videos;
        private int _filesQueued;
        private int _filesDone;
        public volatile bool FilesOn;

        public void FileQueued() => Interlocked.Increment(ref _filesQueued);
        public void FileDone() => Interlocked.Increment(ref _filesDone);

        private static string Number(int n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// Every video is checked, and only a few need a change: both numbers, and the most a run may change when that is set.
        /// </summary>
        /// <remarks>The limit holds back changes to video files only: the checking goes on, and the line says so.</remarks>
        public static string VideosChecked(int done, int total, ChangeLimit limit, bool testOnly) =>
            $"Videos checked: {Number(done)} of {Number(total)}, {Number(limit.Changed)} {(testOnly ? "would change" : "changed")}" +
            (limit.Max <= 0 ? ""
                : !limit.Reached ? $" (at most {Number(limit.Max)} per run)"
                : $" (the most for one run; still checking{(limit.Waiting > 0 ? $", {Number(limit.Waiting)} left for later runs" : "")})");

        public string Describe()
        {
            var parts = new System.Collections.Generic.List<string>();
            if (!string.IsNullOrEmpty(Find)) parts.Add(Find);
            if (!string.IsNullOrEmpty(Videos)) parts.Add(Videos);
            if (FilesOn) parts.Add($"Subtitle files checked: {Number(Volatile.Read(ref _filesDone))} of {Number(Volatile.Read(ref _filesQueued))} videos");
            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }
    }
}
