using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Emby.Notifications;
using MediaBrowser.Controller.Notifications;
using MediaBrowser.Model.Logging;

namespace Emby.Subremover.Core
{
    /// <summary>
    /// SubTools' event in Emby's own notifications (Settings → Notifications): "SubTools run had errors". Whatever the
    /// server admin set up there (email, Pushover, Telegram, the dashboard...) gets one message per run that had
    /// failures; nothing is sent while nobody has picked the event.
    /// </summary>
    public class ErrorNotificationTypes : INotificationTypeFactory
    {
        public const string EventId = "subtools.runerrors";
        public const string EventName = "SubTools run had errors";

        public List<NotificationTypeInfo> GetNotificationTypes(string language) => new List<NotificationTypeInfo>
        {
            new NotificationTypeInfo { Id = EventId, Name = EventName, CategoryId = NotificationCategory.Plugins, CategoryName = "Plugins" }
        };
    }

    /// <summary>What one run reports: built here so the text can be tested without Emby.</summary>
    public static class ErrorNotice
    {
        /// <summary>Videos named in one message; the rest are counted.</summary>
        public const int MaxListed = 10;

        /// <param name="failed">Videos that failed in this run, with why.</param>
        /// <param name="wholeRun">True when so many failed that it looks like a share, disk or ffmpeg problem.</param>
        /// <param name="noSpace">Videos left alone because the disk was too full.</param>
        /// <param name="shareProblem">Which media share went away during the run, or null.</param>
        /// <returns>Null when there's nothing to report.</returns>
        public static (string Title, string Text) Build(IReadOnlyList<(string Path, string Reason)> failed, bool wholeRun, int noSpace, string logFile, string shareProblem = null)
        {
            failed = failed ?? new List<(string, string)>();
            if (failed.Count == 0 && noSpace == 0 && shareProblem == null) return (null, null);

            var parts = new List<string>();
            if (shareProblem != null) parts.Add("the media share went away");
            if (failed.Count > 0) parts.Add($"{failed.Count} video{(failed.Count == 1 ? "" : "s")} failed");
            if (noSpace > 0) parts.Add($"{noSpace} skipped for lack of disk space");
            var title = "SubTools: " + string.Join(", ", parts);

            var sb = new StringBuilder();
            if (shareProblem != null)
                sb.AppendLine($"The run stopped early: {shareProblem}. Check that the share is up and that Emby can sign in to it.").AppendLine();
            if (wholeRun)
                sb.AppendLine("So many videos failed in one run that it looks like a problem with the share, the disk or ffmpeg rather than with the videos. Check that the library's share can be read and written.").AppendLine();
            foreach (var f in failed.Take(MaxListed))
                sb.AppendLine($"• {Name(f.Path)}: {FailedVideos.Shorten(f.Reason ?? "no reason given", 200)}");
            if (failed.Count > MaxListed) sb.AppendLine($"• …and {failed.Count - MaxListed} more");
            if (noSpace > 0)
            {
                if (failed.Count > 0) sb.AppendLine();
                sb.AppendLine($"{noSpace} video{(noSpace == 1 ? " was" : "s were")} left unchanged because the disk didn't have the free space set on the Backups tab. The next run tries again.");
            }
            sb.AppendLine().Append("Details: SubTools → Errors tab");
            if (!string.IsNullOrEmpty(logFile)) sb.Append($", run log {logFile}");
            sb.Append('.');
            return (title, sb.ToString());
        }

        /// <summary>The video's folder and file name: enough to find it, without the whole share path.</summary>
        internal static string Name(string path)
        {
            if (string.IsNullOrEmpty(path)) return "(unknown video)";
            var file = Path.GetFileName(path);
            var folder = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
            return string.IsNullOrEmpty(folder) ? file : folder + "/" + file;
        }

        /// <summary>Hands the message to Emby. A notification that can't be sent never breaks the run.</summary>
        public static void Send(INotificationManager notifications, ILogger log, string title, string text)
        {
            if (notifications == null || title == null) return;
            try
            {
                notifications.SendNotification(new NotificationRequest
                {
                    EventId = ErrorNotificationTypes.EventId,
                    Title = title,
                    Description = text,
                    Severity = LogSeverity.Error,
                    Date = DateTimeOffset.UtcNow
                });
                log?.Info("SubRemover: sent the notification \"{0}\" (Emby's Settings → Notifications decide where it goes)", title);
            }
            catch (Exception ex)
            {
                log?.Warn("SubRemover: the error notification couldn't be sent: {0}", ex.Message);
            }
        }
    }
}
