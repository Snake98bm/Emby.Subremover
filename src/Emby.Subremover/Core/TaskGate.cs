using System;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.Subremover.Core
{
    /// <summary>
    /// Emby can run different scheduled tasks at the same time. Removing and restoring both change videos and the
    /// record of backups, so only one of them may run at once.
    /// </summary>
    public static class TaskGate
    {
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private static volatile string _holder;

        /// <summary>Takes the gate if it is free; never waits. <paramref name="who"/> names the task for a run waiting on it.</summary>
        public static bool TryEnter(string who = null)
        {
            if (!Gate.Wait(0)) return false;
            _holder = who;
            return true;
        }

        /// <summary>
        /// Waits for the gate for at most <paramref name="max"/>, then takes it. False when the time ran out. Cancelling
        /// the token throws <see cref="OperationCanceledException"/>, as stopping the task in Emby should.
        /// </summary>
        public static async Task<bool> WaitAsync(TimeSpan max, CancellationToken cancellationToken, string who = null)
        {
            if (!await Gate.WaitAsync(max, cancellationToken).ConfigureAwait(false)) return false;
            _holder = who;
            return true;
        }

        public static void Exit()
        {
            _holder = null;
            Gate.Release();
        }

        /// <summary>Whether some SubRemover task holds the gate right now (remove, restore, ads, timing or deleting backups).</summary>
        public static bool IsBusy => Gate.CurrentCount == 0;

        /// <summary>The name of the task holding the gate, when it gave one; null when free or unnamed.</summary>
        public static string Holder => IsBusy ? _holder : null;

        /// <summary>What a refused task tells the user.</summary>
        public const string BusyMessage = "another SubRemover task is running - try again when it has finished";

        /// <summary>
        /// How long the scheduled SubTools run waits for another SubTools task (the ad or timing task, a restore) before it
        /// gives up for the day. Long enough for a slow ad pass over a big library, short enough that it never runs into the
        /// next day's run.
        /// </summary>
        public static readonly TimeSpan RunWaitsAtMost = TimeSpan.FromHours(6);
    }
}
