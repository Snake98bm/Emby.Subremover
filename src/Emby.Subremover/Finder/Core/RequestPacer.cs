using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.Subremover.Finder.Core
{
    /// <summary>
    /// Keeps a source under the requests a minute and an hour set on its card on the Accounts tab (only SubSource
    /// publishes such limits: 60 a minute, 1,800 an hour; OpenSubtitles limits a few a second, which a 429 already
    /// handles, and SubDL only a day). A short wait (up to
    /// <see cref="LongestWait"/>) is waited out; a longer one (the hour's requests are used up) raises
    /// <see cref="SourceBusyException"/>, so the run carries on with the other sources instead of standing still, and
    /// comes back to this one once the hour allows it again.
    /// </summary>
    public sealed class RequestPacer
    {
        public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(2);

        private readonly string _who;
        private readonly int _perMinute;
        private readonly int _perHour;
        private readonly Func<DateTime> _now;
        private readonly Func<TimeSpan, CancellationToken, Task> _wait;
        private readonly Queue<DateTime> _sent = new Queue<DateTime>();
        private readonly object _lock = new object();

        public RequestPacer(string who, int perMinute, int perHour, Func<DateTime> now = null, Func<TimeSpan, CancellationToken, Task> wait = null)
        {
            _who = who;
            _perMinute = Math.Max(0, perMinute);
            _perHour = Math.Max(0, perHour);
            _now = now ?? (() => DateTime.UtcNow);
            _wait = wait ?? ((time, ct) => Task.Delay(time, ct));
        }

        /// <summary>A pacer, or null when neither number is set (0 = no limit of SubTools' own).</summary>
        public static RequestPacer For(string who, int perMinute, int perHour) =>
            perMinute > 0 || perHour > 0 ? new RequestPacer(who, perMinute, perHour) : null;

        /// <summary>Waits, if need be, until one more request keeps within both numbers, and counts it.</summary>
        /// <exception cref="SourceBusyException">The wait would be longer than <see cref="LongestWait"/>.</exception>
        public async Task Take(CancellationToken ct)
        {
            var wait = WaitNeeded(_now());
            if (wait > LongestWait) throw new SourceBusyException(_who, _now() + wait, _perHour);
            if (wait > TimeSpan.Zero) await _wait(wait, ct).ConfigureAwait(false);
            lock (_lock) _sent.Enqueue(_now());
        }

        /// <summary>How long to wait before the next request.</summary>
        internal TimeSpan WaitNeeded(DateTime now)
        {
            lock (_lock)
            {
                while (_sent.Count > 0 && now - _sent.Peek() >= TimeSpan.FromHours(1)) _sent.Dequeue();
                var wait = TimeSpan.Zero;
                var times = _sent.ToArray();
                if (_perHour > 0 && times.Length >= _perHour)
                    wait = Max(wait, times[times.Length - _perHour] + TimeSpan.FromHours(1) - now);
                if (_perMinute > 0)
                {
                    var lastMinute = 0;
                    for (var i = times.Length - 1; i >= 0 && now - times[i] < TimeSpan.FromMinutes(1); i--) lastMinute++;
                    if (lastMinute >= _perMinute)
                        wait = Max(wait, times[times.Length - _perMinute] + TimeSpan.FromMinutes(1) - now);
                }
                return wait;
            }
        }

        private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
    }

    /// <summary>A source has used the requests set for this hour; it's left out until <see cref="UntilUtc"/>.</summary>
    public sealed class SourceBusyException : Exception
    {
        public SourceBusyException(string who, DateTime untilUtc, int perHour)
            : base($"{who} has made the {perHour} requests set for an hour; it's used again after {untilUtc.ToLocalTime():HH:mm}")
        {
            UntilUtc = untilUtc;
        }

        public DateTime UntilUtc { get; }
    }
}
