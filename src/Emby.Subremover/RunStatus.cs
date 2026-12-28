using System;
using Emby.Subremover.Core;
using Emby.Web.GenericEdit.Elements;
using MediaBrowser.Model.Tasks;

namespace Emby.Subremover
{
    /// <summary>The status line under the Run now button.</summary>
    public static class RunStatus
    {
        private const string Caption = "Status";

        public static StatusItem Started(DateTime nowLocal) =>
            new StatusItem(Caption, $"Started at {nowLocal:HH:mm}. Reopen this page to see progress and the result.", ItemStatus.InProgress);

        /// <param name="step">What a running run is doing right now ("finding subtitles"), or null.</param>
        /// <param name="now">The files being worked on, each on a line of its own (<see cref="NowWorking.Lines"/>).</param>
        public static StatusItem Describe(TaskState? state, double? progress, TaskResult lastTaskResult, RunSummary lastRun, string step = null, string now = null)
        {
            if (state == TaskState.Running)
                return new StatusItem(Caption, (progress.HasValue ? $"Running – {Math.Round(progress.Value)}% done" : "Running") +
                                               (string.IsNullOrEmpty(step) ? "" : $" ({step})") + now, ItemStatus.InProgress);

            if (state == TaskState.Cancelling)
                return new StatusItem(Caption, "Stopping…", ItemStatus.Warning);

            // Emby records cancelled and crashed runs; our own summary is only written when a run finishes normally.
            if (lastTaskResult != null && lastTaskResult.Status != TaskCompletionStatus.Completed
                && (lastRun == null || lastTaskResult.EndTimeUtc.UtcDateTime > lastRun.FinishedUtc.AddSeconds(5)))
            {
                var what = lastTaskResult.Status == TaskCompletionStatus.Cancelled ? "was cancelled" : "failed";
                var error = string.IsNullOrEmpty(lastTaskResult.ErrorMessage) ? "" : ": " + lastTaskResult.ErrorMessage;
                return new StatusItem(Caption, $"Last run {what} at {When(lastTaskResult.EndTimeUtc.UtcDateTime)}{error}", ItemStatus.Failed);
            }

            if (lastRun == null)
                return new StatusItem(Caption, "Not run yet", ItemStatus.None);

            var find = string.IsNullOrEmpty(lastRun.Find) ? "" : " Find subtitles: " + lastRun.Find;
            // The first step may have run before the problem with the others was found.
            if (lastRun.Problem != null)
                return new StatusItem(Caption, (lastRun.StoppedEarly
                    ? $"Last run stopped early at {When(lastRun.FinishedUtc)}: {lastRun.Problem}. {lastRun.Changed} changed before that. Log: {lastRun.LogFile}"
                    : $"Didn't run at {When(lastRun.FinishedUtc)}: {lastRun.Problem}") + (find.Length > 0 ? "." + find : ""), ItemStatus.Failed);

            var counts = lastRun.DryRun
                ? $"{lastRun.WouldChange} would change"
                : $"{lastRun.Changed} changed";
            var text = $"Last run {When(lastRun.FinishedUtc)}{(lastRun.DryRun ? " (steps 2 and 3 only tested)" : "")}: {counts}, " +
                       $"{lastRun.NothingToDo + lastRun.AlreadyDone} already fine, {lastRun.Failed} failed" +
                       (lastRun.Skipped > 0 ? $", {lastRun.Skipped} skipped after failing before (Errors tab)" : "") +
                       (lastRun.NoSpace > 0 ? $", {lastRun.NoSpace} left unchanged: not enough free disk space" : "") +
                       (lastRun.OverLimit > 0 ? $", {lastRun.OverLimit} left for later runs (Max videos to change per run)" : "") + $".{find} Log: {lastRun.LogFile}";
            return new StatusItem(Caption, text, lastRun.Failed > 0 || lastRun.NoSpace > 0 ? ItemStatus.Warning : ItemStatus.Succeeded);
        }

        private static string When(DateTime utc) => utc.ToLocalTime().ToString("d MMM HH:mm");
    }
}
