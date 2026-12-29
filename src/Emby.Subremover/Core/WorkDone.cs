using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Emby.Subremover.Core
{
    /// <summary>
    /// What SubTools has done over all its runs, for the boxes above the tabs: kept in "Subremover.work-done.txt" in
    /// Emby's plugin settings folder, one line per number (name, a tab, the number). Not in the run's own state, which a
    /// running task holds in memory. Test modes never count.
    /// </summary>
    public static class WorkDone
    {
        public const string FileName = "Subremover.work-done.txt";
        public const string TracksRemoved = "tracksRemoved";
        public const string VideosRewritten = "videosRewritten";
        public const string OcrFiles = "ocrFiles";
        public const string AdLines = "adLines";
        public const string TimingFixed = "timingFixed";
        private const string SinceTicks = "sinceUtcTicks";

        private static readonly object Lock = new object();
        private static string _folder;

        public sealed class Totals
        {
            internal Dictionary<string, long> Numbers = new Dictionary<string, long>(StringComparer.Ordinal);
            public long this[string name] => Numbers.TryGetValue(name, out var n) ? n : 0;

            /// <summary>When counting began (the oldest run log that was there); null before anything was counted.</summary>
            public DateTime? SinceUtc => this[SinceTicks] > 0 ? new DateTime(this[SinceTicks], DateTimeKind.Utc) : (DateTime?)null;
        }

        /// <summary>
        /// Called once as the plugin starts. The first time, the numbers begin with what the run logs still there say.
        /// </summary>
        public static void Start(string folder, string logDirectory)
        {
            lock (Lock)
            {
                _folder = folder;
                try
                {
                    if (string.IsNullOrEmpty(folder) || File.Exists(Path.Combine(folder, FileName))) return;
                    Write(FromLogs(logDirectory, DateTime.UtcNow));
                }
                catch (Exception)
                {
                    // Only numbers on the settings page; counting starts from nothing.
                }
            }
        }

        public static void Add(string name, long count = 1)
        {
            if (count <= 0) return;
            lock (Lock)
            {
                if (_folder == null) return;
                try
                {
                    var all = Read();
                    if (all[SinceTicks] == 0) all.Numbers[SinceTicks] = DateTime.UtcNow.Ticks;
                    all.Numbers[name] = all[name] + count;
                    Write(all);
                }
                catch (Exception)
                {
                    // A number on the settings page must never stop a run.
                }
            }
        }

        /// <param name="path">The file it was done to, for the list behind the number (<see cref="WorkItems"/>).</param>
        /// <param name="detail">What was done, in a line.</param>
        public static void Add(string name, long count, string path, string detail)
        {
            if (count <= 0) return;
            Add(name, count);
            WorkItems.Add(name, count, path, detail);
        }

        public static Totals Load()
        {
            lock (Lock)
            {
                try { return _folder == null ? new Totals() : Read(); }
                catch (Exception) { return new Totals(); }
            }
        }

        private static Totals Read()
        {
            var all = new Totals();
            var path = Path.Combine(_folder, FileName);
            if (!File.Exists(path)) return all;
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
            {
                var tab = line.IndexOf('\t');
                if (tab > 0 && long.TryParse(line.Substring(tab + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                    all.Numbers[line.Substring(0, tab)] = n;
            }
            return all;
        }

        private static void Write(Totals all)
        {
            var path = Path.Combine(_folder, FileName);
            File.WriteAllText(path + ".tmp", string.Concat(all.Numbers.Select(kv => kv.Key + "\t" + kv.Value.ToString(CultureInfo.InvariantCulture) + "\n")), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
            else File.Move(path + ".tmp", path);
        }

        // ---- what finished runs wrote at the end of their logs (a test run words each of these differently)

        private static readonly (Regex Line, string Name)[] LogNumbers =
        {
            (new Regex(@"^\s+video files rewritten:\s+(\d+)"), VideosRewritten),
            (new Regex(@"^\s+subtitle tracks removed:\s+(\d+)"), TracksRemoved),
            (new Regex(@"^\s+OCR subtitle files made:\s+(\d+)"), OcrFiles),
            (new Regex(@"\b(\d+) ad lines removed from \d+ of \d+ subtitle files"), AdLines),
            (new Regex(@"subtitle files of \d+ videos checked: (\d+) moved,"), TimingFixed),
            (new Regex(@"\b(\d+) off and got a corrected \.srt"), TimingFixed)
        };

        internal static Totals FromLogs(string logDirectory, DateTime nowUtc)
        {
            var all = new Totals();
            var oldest = nowUtc;
            foreach (var name in RunLog.ListFiles(logDirectory).Where(n => RunLog.IsOfKind(n, "subremover")))
            {
                try
                {
                    var counted = new HashSet<int>();
                    var testTotals = false;
                    foreach (var line in RunLog.ReadAll(logDirectory, name).Split('\n'))
                    {
                        if (line.Contains("Totals - what a real run would do:")) testTotals = true;
                        for (var i = 0; i < LogNumbers.Length; i++)
                        {
                            var m = LogNumbers[i].Line.Match(line);
                            // The result can be in a log twice; it counts once.
                            if (!m.Success || (testTotals && i < 3) || !counted.Add(i)) continue;
                            all.Numbers[LogNumbers[i].Name] = all[LogNumbers[i].Name] + long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                        }
                    }
                    var written = File.GetLastWriteTimeUtc(Path.Combine(logDirectory, name));
                    if (written < oldest) oldest = written;
                }
                catch (Exception)
                {
                    // One log that can't be read is left out.
                }
            }
            all.Numbers[SinceTicks] = oldest.Ticks;
            return all;
        }
    }
}
