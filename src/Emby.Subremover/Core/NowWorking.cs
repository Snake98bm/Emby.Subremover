using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Emby.Subremover.Core
{
    /// <summary>
    /// The files being worked on right now, for the lines under "Running" on the settings pages. A side-by-side run has
    /// one or more in each of its queues.
    /// </summary>
    public static class NowWorking
    {
        /// <summary>The queues, in the order they are shown.</summary>
        public enum Queue { Find, Videos, SubtitleFiles }

        private sealed class Entry : IDisposable
        {
            public Queue Queue;
            public string Path;
            public string Doing;
            public void Dispose() { lock (Entries) Entries.Remove(this); }
        }

        private static readonly List<Entry> Entries = new List<Entry>();

        /// <param name="doing">What is being done, to be followed by the file's name: "Checking".</param>
        /// <returns>Dispose when done with the file.</returns>
        public static IDisposable Begin(Queue queue, string doing, string path)
        {
            var entry = new Entry { Queue = queue, Doing = doing, Path = path };
            lock (Entries) Entries.Add(entry);
            return entry;
        }

        /// <summary>The video the video queue has in hand goes on to its next step. Nothing when it isn't in hand.</summary>
        public static void VideoStep(string path, string doing)
        {
            lock (Entries)
                foreach (var e in Entries.Where(e => e.Queue == Queue.Videos && string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)))
                    e.Doing = doing;
        }

        /// <summary>One line for each file, each starting on a new line; empty when there is none.</summary>
        /// <param name="only">Only this queue; null for all.</param>
        public static string Lines(Queue? only = null)
        {
            lock (Entries)
                return string.Concat(Entries.Where(e => only == null || e.Queue == only).OrderBy(e => e.Queue)
                    .Select(e => "\n" + e.Doing + ": " + NameOf(e.Path)));
        }

        // Also a Windows path on another system (tests).
        private static string NameOf(string path) => Path.GetFileName((path ?? "").Replace('\\', '/'));
    }
}
