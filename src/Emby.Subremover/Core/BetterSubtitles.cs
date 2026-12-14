using System;
using System.Collections.Generic;
using System.Linq;

namespace Emby.Subremover.Core
{
    /// <summary>A video whose subtitles in some language are all off in a way a move can't fix.</summary>
    public class BetterWantedVideo
    {
        /// <summary>The languages ("eng") that have no subtitle in sync.</summary>
        public List<string> Languages { get; set; } = new List<string>();

        /// <summary>When the timing check first found it.</summary>
        public DateTime SinceUtc { get; set; }

        /// <summary>When the timing check last looked at it.</summary>
        public DateTime CheckedUtc { get; set; }

        /// <summary>The files that are off, as they were then. A subtitle file of the language that isn't one of these is new.</summary>
        public List<string> OffFiles { get; set; } = new List<string>();

        /// <summary>What is off, in words: "Movie.eng.srt: timing drifts…", "built-in track 3 (eng): no clear match".</summary>
        public List<string> Why { get; set; } = new List<string>();
    }

    /// <summary>
    /// "Have Find subtitles look for a better one": the timing check marks each video and language whose subtitles are
    /// all off in a way a move can't fix (they drift or jump, or don't match the speech), files and built-in tracks
    /// alike. Find subtitles then looks for that language again as if the video had none, and keeps only a download that
    /// matches the speech. Once one is there, the next timing check finds it in sync and the mark goes; the copy that is
    /// off goes by "delete an out-of-sync copy when another in the same language is in sync". Pure, so it can be tested
    /// without Emby.
    /// </summary>
    public static class BetterSubtitles
    {
        private static readonly StringComparer Ci = StringComparer.OrdinalIgnoreCase;

        /// <summary>
        /// The languages of one video that have a regular subtitle (not SDH, forced, commentary...) that is off in a way a
        /// move can't fix, and none that is in sync or was moved into sync. Files with no language in their name are left
        /// out: their language can't be told.
        /// </summary>
        /// <param name="files">The video's .srt files, measured and decided (<see cref="SubtitleTimingFiles.Decide"/>).</param>
        /// <param name="builtIn">The video's built-in tracks as last recorded, or null when they aren't checked.</param>
        /// <returns>Each such language with what is off in it.</returns>
        public static Dictionary<string, List<(string Path, string Why)>> OffLanguages(IEnumerable<MeasuredSubtitle> files, IEnumerable<BuiltInTrackRecord> builtIn)
        {
            var good = new HashSet<string>(Ci);
            var off = new Dictionary<string, List<(string Path, string Why)>>(Ci);
            void Off(string language, string path, string why)
            {
                if (!off.TryGetValue(language, out var list)) off[language] = list = new List<(string, string)>();
                list.Add((path, why));
            }

            foreach (var f in files ?? Enumerable.Empty<MeasuredSubtitle>())
            {
                var language = Languages.Normalize(f.Language);
                if (string.IsNullOrEmpty(f.Language) || language == "und" || f.Special != null) continue;
                if (f.IsCopy || f.Action == TimingAction.Shift || (f.Action == TimingAction.Keep && f.Result?.Verdict == TimingVerdict.InSync))
                    good.Add(language);
                else if (IsUnfixable(f)) Off(language, f.Path, $"{f.Name}: {f.Result.Describe()}");
            }
            foreach (var t in builtIn ?? Enumerable.Empty<BuiltInTrackRecord>())
            {
                var language = Languages.Normalize(t.Language);
                if (string.IsNullOrEmpty(t.Language) || language == "und" || t.Special != null) continue;
                if (t.Status == BuiltInStatus.Good || t.Status == BuiltInStatus.Fixed || t.Status == BuiltInStatus.Covered || t.Status == BuiltInStatus.WouldFix)
                    good.Add(language);
                else if (t.Status == BuiltInStatus.Drifts || t.Status == BuiltInStatus.NoMatch)
                    Off(language, null, $"built-in track {t.Index} ({language}): {t.Measured ?? t.Status}");
            }
            foreach (var language in good) off.Remove(language);
            return off;
        }

        /// <summary>
        /// Off in a way a move can't fix: it drifts or jumps, or doesn't match the speech at all (a clear "no match",
        /// not a file too short to tell). Also a file deleted as way off.
        /// </summary>
        internal static bool IsUnfixable(MeasuredSubtitle f)
        {
            var r = f.Result;
            if (r == null || f.Cues < SubtitleSync.MinCues) return false;
            if (f.Action != TimingAction.LeaveAlone && f.Action != TimingAction.Delete) return false;
            return r.Verdict == TimingVerdict.Drifts || (r.Verdict == TimingVerdict.Unsure && r.Confidence > 0);
        }

        /// <summary>
        /// Brings one video's mark up to date after its subtitles were checked: set, changed, or taken off when every
        /// language has a subtitle in sync again. A video that was marked before keeps the time it was first marked.
        /// </summary>
        /// <returns>The languages marked now (empty when none).</returns>
        public static List<string> Note(SubremoverState state, string videoPath, IEnumerable<MeasuredSubtitle> files,
            IEnumerable<BuiltInTrackRecord> builtIn, DateTime nowUtc)
        {
            var off = OffLanguages(files, builtIn);
            lock (state)
            {
                if (off.Count == 0)
                {
                    state.BetterWanted.Remove(videoPath);
                    return new List<string>();
                }
                state.BetterWanted.TryGetValue(videoPath, out var was);
                state.BetterWanted[videoPath] = new BetterWantedVideo
                {
                    Languages = off.Keys.OrderBy(l => l, Ci).ToList(),
                    SinceUtc = was?.SinceUtc ?? nowUtc,
                    CheckedUtc = nowUtc,
                    OffFiles = off.Values.SelectMany(v => v).Where(v => v.Path != null).Select(v => v.Path).Distinct(Ci).ToList(),
                    Why = off.Values.SelectMany(v => v).Select(v => v.Why).ToList()
                };
                return off.Keys.OrderBy(l => l, Ci).ToList();
            }
        }

        /// <summary>
        /// The marked languages Find subtitles should look for again: ones it looks for, with no new subtitle file of that
        /// language next to the video since the mark (a regular one, not forced, that isn't one of the files that are off).
        /// A new one is left to the next timing check.
        /// </summary>
        /// <param name="wanted">The languages Find subtitles looks for.</param>
        /// <param name="filesNow">The subtitle files next to the video now, with their language.</param>
        public static List<string> StillWanted(BetterWantedVideo record, IEnumerable<string> wanted, IEnumerable<(string Path, string Language, bool Forced)> filesNow)
        {
            if (record == null) return new List<string>();
            var want = new HashSet<string>((wanted ?? Enumerable.Empty<string>()).Select(Languages.Normalize), Ci);
            var offFiles = new HashSet<string>(record.OffFiles ?? new List<string>(), Ci);
            var now = (filesNow ?? Enumerable.Empty<(string Path, string Language, bool Forced)>()).ToList();
            return record.Languages
                .Select(Languages.Normalize)
                .Where(l => want.Contains(l))
                .Where(l => !now.Any(f => !f.Forced && Languages.Normalize(f.Language) == l && !offFiles.Contains(f.Path)))
                .Distinct(Ci)
                .ToList();
        }
    }
}

namespace Emby.Subremover.Core
{
    /// <summary>The list on the Subtitle files tab: videos marked for Find subtitles to look for a better subtitle.</summary>
    public sealed class BetterSubtitlesReport
    {
        /// <summary>"Have Find subtitles look for a better one" is on.</summary>
        public bool Enabled { get; set; }

        /// <summary>Every marked video.</summary>
        public int Marked { get; set; }

        /// <summary>Of those: Find subtitles looks for them (not given up, nothing new there yet).</summary>
        public int Looking { get; set; }

        /// <summary>Of those: a new subtitle is there, for the next timing check to judge.</summary>
        public int NewThere { get; set; }

        /// <summary>Of those: nothing better found yet (Not found tab).</summary>
        public int NothingYet { get; set; }

        public List<BetterSubtitlesItem> Items { get; set; } = new List<BetterSubtitlesItem>();

        /// <summary>How many items are listed at most.</summary>
        public const int MaxItems = 500;

        /// <summary>What Find subtitles knows of a video.</summary>
        public sealed class FinderView
        {
            /// <summary>The languages it looks for.</summary>
            public ISet<string> Wanted { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public bool TestMode { get; set; }
            public Func<string, bool> GaveUp { get; set; } = _ => false;
            public Func<string, bool> Trying { get; set; } = _ => false;
        }

        /// <param name="finder">Null when Find subtitles isn't set up or loaded.</param>
        /// <param name="filesNow">The subtitle files next to a video now, with their language.</param>
        public static BetterSubtitlesReport Build(IDictionary<string, BetterWantedVideo> marked, bool enabled, FinderView finder,
            Func<string, IEnumerable<(string Path, string Language, bool Forced)>> filesNow)
        {
            var report = new BetterSubtitlesReport { Enabled = enabled, Marked = marked.Count };
            foreach (var pair in marked.OrderByDescending(p => p.Value.SinceUtc).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                var path = pair.Key;
                var record = pair.Value;
                string status;
                var state = "busy";
                if (!enabled)
                {
                    status = "Not looked for: the setting above is off.";
                    state = "off";
                }
                else if (finder == null)
                {
                    status = "Not looked for: Find subtitles isn't set up yet (languages and an account on its tab).";
                    state = "off";
                }
                else
                {
                    var wantedHere = record.Languages.Where(l => finder.Wanted.Contains(Languages.Normalize(l))).ToList();
                    IEnumerable<(string Path, string Language, bool Forced)> files;
                    try { files = filesNow(path)?.ToList(); }
                    catch (Exception) { files = null; }
                    var still = BetterSubtitles.StillWanted(record, finder.Wanted, files);
                    if (wantedHere.Count == 0)
                    {
                        status = $"Not looked for: Find subtitles doesn't look for {string.Join(", ", record.Languages)} (its Matching tab).";
                        state = "off";
                    }
                    else if (still.Count == 0)
                    {
                        status = "A new subtitle is there: the next timing check decides whether it is in sync.";
                        state = "new";
                        report.NewThere++;
                    }
                    else if (finder.GaveUp(path))
                    {
                        status = "Nothing better found yet. Find subtitles looks again later (Not found tab).";
                        state = "nothing";
                        report.NothingYet++;
                    }
                    else if (finder.Trying(path))
                    {
                        status = "A download didn't match the speech: Find subtitles tries another in its next run.";
                        report.Looking++;
                    }
                    else if (finder.TestMode)
                    {
                        status = "Waiting: Find subtitles' Test mode is on (Run tab), so it only says what it would download.";
                        report.Looking++;
                    }
                    else
                    {
                        status = "Find subtitles looks for a better one in its next run.";
                        report.Looking++;
                    }
                }
                if (report.Items.Count >= MaxItems) continue;
                report.Items.Add(new BetterSubtitlesItem
                {
                    File = System.IO.Path.GetFileName(path),
                    Folder = System.IO.Path.GetDirectoryName(path),
                    Languages = string.Join(", ", record.Languages),
                    Why = record.Why.ToList(),
                    Since = record.SinceUtc.ToLocalTime().ToString("d MMM yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                    Status = status,
                    State = state
                });
            }
            return report;
        }
    }

    public sealed class BetterSubtitlesItem
    {
        public string File { get; set; }
        public string Folder { get; set; }
        public string Languages { get; set; }
        public List<string> Why { get; set; }
        public string Since { get; set; }
        public string Status { get; set; }

        /// <summary>"busy" (being looked for), "new" (a new file waits for the timing check), "nothing" or "off".</summary>
        public string State { get; set; }
    }
}
