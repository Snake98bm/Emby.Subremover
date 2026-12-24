namespace Emby.Subremover.Core
{
    /// <summary>
    /// "Max videos to change per run": how many video files a run may still rewrite. Once that many are changed, the run
    /// goes on: it checks the other videos and does their subtitle files, and leaves the video files that need a change
    /// for a later run. Used by the run's video queue only; the videos being checked ahead just read <see cref="Reached"/>.
    /// </summary>
    public sealed class ChangeLimit
    {
        private volatile int _changed;
        private volatile int _waiting;

        /// <param name="max">Video files the run may change; 0 for no limit.</param>
        /// <param name="changed">Changed already, before an interrupted run was continued.</param>
        /// <param name="waiting">Left for a later run already, before an interrupted run was continued.</param>
        public ChangeLimit(int max, int changed = 0, int waiting = 0)
        {
            Max = max;
            _changed = changed;
            _waiting = waiting;
        }

        public int Max { get; }

        /// <summary>Video files changed so far (or that would be, in Test mode).</summary>
        public int Changed => _changed;

        /// <summary>Videos left for a later run because the limit was reached.</summary>
        public int Waiting => _waiting;

        public bool Reached => Max > 0 && _changed >= Max;

        public void CountChanged() => _changed = _changed + 1;
        public void CountWaiting() => _waiting = _waiting + 1;
    }
}
