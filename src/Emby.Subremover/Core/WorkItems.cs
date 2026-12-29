using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Emby.Subremover.Core
{
    /// <summary>One thing SubTools did: a file whose timing was moved, a video that lost tracks...</summary>
    public sealed class WorkItem
    {
        public DateTime Utc { get; set; }

        /// <summary>The number of <see cref="WorkDone"/> it is part of.</summary>
        public string Name { get; set; }
        public long Count { get; set; }
        public string Path { get; set; }

        /// <summary>What was done, in a line.</summary>
        public string Detail { get; set; }
    }

    /// <summary>
    /// What the numbers of <see cref="WorkDone"/> are made of, for the lists behind the boxes above the tabs: kept in
    /// "Subremover.work-items.txt" in Emby's plugin settings folder, one line for each, added to the end.
    /// </summary>
    public static class WorkItems
    {
        public const string FileName = "Subremover.work-items.txt";

        /// <summary>The newest ones kept; older ones leave as Emby starts.</summary>
        public const int Keep = 20000;

        private static readonly object Lock = new object();
        private static string _folder;

        /// <summary>
        /// Called once as the plugin starts. The first time, the lists begin with <paramref name="earlier"/>, as far as it
        /// isn't older than the numbers are.
        /// </summary>
        public static void Start(string folder, DateTime? sinceUtc, Func<IEnumerable<WorkItem>> earlier)
        {
            lock (Lock)
            {
                _folder = folder;
                if (string.IsNullOrEmpty(folder)) return;
                try
                {
                    if (!File.Exists(Path()))
                    {
                        Write(earlier().Where(i => i.Count > 0 && (sinceUtc == null || i.Utc >= sinceUtc)).OrderBy(i => i.Utc).ToList());
                        return;
                    }
                    var all = Read();
                    if (all.Count > Keep) Write(all.Skip(all.Count - Keep).ToList());
                }
                catch (Exception)
                {
                    // Only lists on the settings page; they start with what is done from now on.
                }
            }
        }

        public static void Add(string name, long count, string path, string detail)
        {
            lock (Lock)
            {
                if (string.IsNullOrEmpty(_folder)) return;
                try
                {
                    File.AppendAllText(Path(), Line(new WorkItem { Utc = DateTime.UtcNow, Name = name, Count = count, Path = path, Detail = detail }), new UTF8Encoding(false));
                }
                catch (Exception)
                {
                    // A list on the settings page must never stop a run.
                }
            }
        }

        /// <summary>Everything kept for this number, newest first.</summary>
        public static List<WorkItem> Load(string name)
        {
            lock (Lock)
            {
                if (string.IsNullOrEmpty(_folder)) return new List<WorkItem>();
                var all = Read().Where(i => i.Name == name).ToList();
                all.Reverse();
                return all;
            }
        }

        /// <summary>What the backups, the OCR record and the built-in tracks' record still tell about earlier runs.</summary>
        public static IEnumerable<WorkItem> Earlier(SubremoverState state, IEnumerable<BuiltInVideoRecord> builtIn)
        {
            foreach (var b in state.Backups)
            {
                foreach (var note in b.Changes ?? new List<string>())
                {
                    var item = FromNote(note);
                    if (item == null) continue;
                    item.Utc = b.AgeFromUtc();
                    item.Path = b.OriginalPath;
                    yield return item;
                }
            }
            foreach (var o in state.OcrFiles)
                yield return new WorkItem { Utc = o.Value.MadeUtc, Name = WorkDone.OcrFiles, Count = 1, Path = o.Key, Detail = "made from a picture subtitle" };
            foreach (var v in builtIn)
            {
                foreach (var t in v.Tracks.Where(t => t.Status == BuiltInStatus.Fixed))
                    yield return new WorkItem { Utc = v.CheckedUtc, Name = WorkDone.TimingFixed, Count = 1, Path = t.File ?? v.VideoPath, Detail = t.Note };
            }
        }

        private static readonly Regex AdNote = new Regex(@"^Subtitle file: (removed (\d+) ad lines?)", RegexOptions.CultureInvariant);
        private static readonly Regex TimingNote = new Regex(@"^Subtitle file: (moved every cue .*)", RegexOptions.CultureInvariant);
        private static readonly Regex TracksNote = new Regex(@"^Removed (\d+) subtitles?: ([^·]*)", RegexOptions.CultureInvariant);

        private static WorkItem FromNote(string note)
        {
            var m = AdNote.Match(note ?? "");
            if (m.Success) return new WorkItem { Name = WorkDone.AdLines, Count = Number(m.Groups[2].Value), Detail = m.Groups[1].Value };
            m = TimingNote.Match(note ?? "");
            if (m.Success) return new WorkItem { Name = WorkDone.TimingFixed, Count = 1, Detail = m.Groups[1].Value };
            m = TracksNote.Match(note ?? "");
            return m.Success ? new WorkItem { Name = WorkDone.TracksRemoved, Count = Number(m.Groups[1].Value), Detail = m.Groups[2].Value.Trim() } : null;
        }

        private static long Number(string text) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

        private static string Path() => System.IO.Path.Combine(_folder, FileName);

        private static string Line(WorkItem i) => string.Join("\t", i.Utc.Ticks.ToString(CultureInfo.InvariantCulture), i.Name,
            i.Count.ToString(CultureInfo.InvariantCulture), OneLine(i.Path), OneLine(i.Detail)) + "\n";

        private static string OneLine(string text) => (text ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

        private static void Write(List<WorkItem> items)
        {
            File.WriteAllText(Path() + ".tmp", string.Concat(items.Select(Line)), new UTF8Encoding(false));
            if (File.Exists(Path())) File.Replace(Path() + ".tmp", Path(), null);
            else File.Move(Path() + ".tmp", Path());
        }

        private static List<WorkItem> Read()
        {
            var items = new List<WorkItem>();
            if (!File.Exists(Path())) return items;
            foreach (var line in File.ReadAllLines(Path(), Encoding.UTF8))
            {
                var parts = line.Split('\t');
                // A line cut short (Emby was ended while it was written) is left out.
                if (parts.Length != 5 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || ticks > DateTime.MaxValue.Ticks) continue;
                items.Add(new WorkItem { Utc = new DateTime(ticks, DateTimeKind.Utc), Name = parts[1], Count = Number(parts[2]), Path = parts[3], Detail = parts[4] });
            }
            return items;
        }
    }
}
