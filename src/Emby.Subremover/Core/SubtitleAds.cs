using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Emby.Subremover.Core
{
    /// <summary>
    /// What "Remove ads from subtitle files" takes out of an .srt file: lines with an entry from the "Text to remove" list
    /// (subtitle sites, ad wording), "Subtitles by" / "Synced by" credits, and, if asked, TV captioning credits. A cue with
    /// such a line goes as a whole: ads like "Support us and become VIP member / to remove all ads from ..." are split over
    /// two lines, and only one of them names the site.
    /// </summary>
    public sealed class SubtitleAdRules
    {
        /// <summary>The list the settings page starts with: the sites and ad wording found in real subtitle files.</summary>
        public static readonly string DefaultList = string.Join("\n", new[]
        {
            "opensubtitles", "open subtitles", "open-subtitles", "osdb.link", "addic7ed", "admitme", "flixify", "allsubs",
            "tvsubtitles", "subscene", "seriessub", "podnapisi", "titlovi", "napiprojekt", "subdl", "subsmax", "uksubtitles",
            "isubdb", "yify", "yts", "rarbg", "tbi-torrents", "advertise your product", "become VIP member", "remove all ads",
            "please rate this subtitle", @"/downloaded from\s+(www\.|https?:|[\w-]+\.(com|org|net|app|tv))/", @"/admit\w*\.app/",
            "4kvod", "streamingsites", "filebot", "thepiratebay", "tusubtitulo", "swesub", "forom.com"
        });

        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
        private const int MaxEntries = 300;
        private const int MaxEntryLength = 200;

        // "Subtitles by X", "Sync & corrections by X", "== sync, corrected by X ==", "Synchro: X".
        // Only at the start of a line, so dialogue like "He was corrected by his teacher" stays.
        internal static readonly Regex Credit = new Regex(
            @"^(?:subtitles?|subs|sub-titles|subtitled|transcript(?:ion)?|corrections?|resync(?:ed)?|" +
            @"re-sync(?:ed)?|sync(?:ed|hronized|hronised|hro)?|ocr)\b[^.!?]{0,40}?\bby\b" +
            @"|^(?:synchro|syncro|transcript)\s*:|^(?:subtitles?|subs)\s*:" +
            // "Precisely Synchronized by X", "... Syncro: X": anywhere in the line, as dialogue never says it.
            @"|\b(?:re-?)?(?:synchroni[sz]ed|synced|resynced)\s+by\b|\bsyncro\s*:|\bsubtitles?\s+by\b",
            Options, RegexTimeout);

        // "Encoded by X", "Created and Encoded by X", "Translated by X", "Final edit by X": words dialogue uses too. Dialogue
        // has them mostly as a sentence carried over from the line before ("...the downdraft / created by a helicopter,"), so
        // they only count with a capital letter and a name after "by", not "the", "a" or "what's".
        internal static readonly Regex WeakCredit = new Regex(
            @"^(?:translation|translated|timing|timed|ripped|(?:re-?)?encoded|corrected|edited|edits?|created|shared|uploaded|provided|" +
            @"initial\s+edits?|final\s+edit)\b[^.!?]{0,40}?\bby\b",
            Options, RegexTimeout);

        // "Exclusive UHD REGRADED BluRay Encoded By SOMEONE": further on in the line, only near the start or end of the file.
        private static readonly Regex EncodedBy = new Regex(@"\b(?:re-?)?encoded\s+by\b", Options, RegexTimeout);

        private static bool IsEncoderTag(string line)
        {
            var m = EncodedBy.Match(line);
            return m.Success && char.IsUpper(line[m.Index]) && AName(line.Substring(m.Index + m.Length), true);
        }

        private static readonly Regex NotAName = new Regex(
            @"^\W*(?:the|a|an|what|what's|whatever|whoever|doing|being|using|making|his|her|him|their|them|" +
            @"our|us|my|me|your|you|its|it|itself|himself|herself|themselves|ourselves|myself|yourself|everyone|everybody|someone|somebody|people|others|man|men|women|nature|and|this|that|these|those|some|one|any|all|each|every|no|hand|far|accident|mistake)\b",
            RegexOptions.CultureInvariant, RegexTimeout); // lowercase only: "by The Subs Team" and "by A.B. Someone" are names

        // An e-mail address (name@site.com) or an international phone number (+ and 10 or more digits, spaces and dashes allowed).
        internal static readonly Regex ContactDetails = new Regex(
            @"[\w.+-]+@[\w-]+(?:\.[\w-]+)*\.[a-z]{2,}\b|(?<![\w+])\+\d(?:[\s-]?\d){9,}",
            Options, RegexTimeout);

        // "Watch free HD Movies and TV Shows at SomeSite.com": the site's name changes all the time, the sentence doesn't.
        internal static readonly Regex SiteAd = new Regex(
            @"\b(?:watch|stream|download)\b[^.!?]{0,60}\b(?:movies|tv\s*shows|series|episodes|films)\b[^.!?]{0,40}?\b(?:at|on|from|visit)\s+" +
            @"(?:https?://)?(?:www\.)?[\w-]+\.(?:com|net|org|tv|to|cc|me|io|co|app|site|online|xyz|info|ws|ru|link|club|live)\b",
            Options, RegexTimeout);

        // Credits whose first word dialogue uses too ("Sync your steps by counting", "Corrections made by the teacher").
        private static readonly Regex SoftCredit = new Regex(@"^(?:corrections?|transcript(?:ion)?|sync|synchro|ocr)\b", Options, RegexTimeout);

        private static bool IsWeakCredit(string start, bool nameOnly)
        {
            if (start.Length == 0 || !char.IsUpper(start[0])) return false;
            var m = WeakCredit.Match(start);
            return m.Success && AName(start.Substring(m.Index + m.Length), nameOnly);
        }

        private static bool AName(string after, bool capital)
        {
            if (NotAName.IsMatch(after)) return false;
            if (!capital) return true;
            var first = after.FirstOrDefault(char.IsLetterOrDigit);
            return first != default(char) && !char.IsLower(first);
        }

        private static bool IsCredit(string start, bool surely)
        {
            var m = Credit.Match(start);
            if (!m.Success) return false;
            if (surely || !SoftCredit.IsMatch(start)) return true;
            // In the middle of the film: only with a name after it.
            return char.IsUpper(start[0]) && AName(start.Substring(m.Index + m.Length), true);
        }

        // Nothing on the line but the address or number and a word or two ("EMail - name@site.com").
        private static bool OnlyContact(string line) =>
            ContactDetails.IsMatch(line)
            && (line.IndexOf('\u00A9') >= 0 || Regex.Matches(ContactDetails.Replace(line, " "), @"\p{L}{2,}").Count <= 3);

        // "Captioned by Media Access Group at WGBH", "Captioning sponsored by ...", "Captioning made possible by ...".
        internal static readonly Regex CaptionCredit = new Regex(
            @"^(?:closed[\s-]+)?caption(?:s|ed|ing)?\b[^.!?]{0,60}?\b(?:by|sponsored|possible|provided|performed)\b" +
            @"|media access group|national captioning institute|\bncicap\b|\bwgbh\b",
            Options, RegexTimeout);

        // What's in front of a credit: "- ", "== ", "[", "~ ".
        private static readonly Regex LeadingMarks = new Regex(@"^[\s\-=~*#\[\(""'♪>|_.]+", RegexOptions.CultureInvariant);

        // Lines found in every film: an entry that takes any of them would cut dialogue.
        private static readonly string[] OrdinaryLines =
        {
            "I love you.", "Okay.", "What are you doing?", "Thank you.", "Come on, let's go.", "- Yes. - No.", "Where are you?",
            "I downloaded it from the internet.", "Did you see the website?", "We're going to the movies.", "Watch out!",
            "Hold on.", "Subtitles", "Can you support us?", "Rate it.", "Open the door!", "Sync your watches.", "a", "1"
        };

        private static readonly Regex NestedRepeat = new Regex(
            @"\((?:[^()\\]|\\.)*(?:[+*]|\{\d+,\d*\})(?:[^()\\]|\\.)*\)(?:[+*]|\{\d+,\d*\})", RegexOptions.CultureInvariant, RegexTimeout);

        private sealed class Rule
        {
            public string Entry;
            public Regex Regex;
            public bool SwitchedOff;
        }

        private readonly List<Rule> _rules = new List<Rule>();
        private readonly bool _credits;
        private readonly bool _captionCredits;

        public SubtitleAdRules(string list, bool credits = true, bool captionCredits = false)
        {
            _credits = credits;
            _captionCredits = captionCredits;
            var entries = Lines(list);
            var problems = new List<string>();
            if (entries.Count > MaxEntries)
            {
                problems.Add($"only the first {MaxEntries} entries are used; the other {entries.Count - MaxEntries} are skipped");
                entries = entries.Take(MaxEntries).ToList();
            }
            foreach (var entry in entries)
            {
                var problem = Build(entry, out var regex);
                if (problem != null) problems.Add($"'{(entry.Length <= 60 ? entry : entry.Substring(0, 57) + "...")}' {problem}");
                else _rules.Add(new Rule { Entry = entry, Regex = regex });
            }
            Problems = problems;
            Signature = string.Join("\n", entries) + $"\ncredits={credits}\ncaptions={captionCredits}\nbuiltin={BuiltInVersion}";
        }

        /// <summary>Release credits go too.</summary>
        public bool Credits => _credits;

        /// <summary>Entries that are skipped, each with the reason, for the run log.</summary>
        public IReadOnlyList<string> Problems { get; }

        // One more whenever the built-in patterns change, so files checked by an older version are checked again.
        private const int BuiltInVersion = 2;

        /// <summary>Changes whenever what's removed changes, so files checked before are checked again.</summary>
        public string Signature { get; }

        /// <summary>A list's lines, trimmed, each once.</summary>
        public static List<string> Lines(string text) =>
            (text ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>The entry reads as a pattern (/.../), not as plain text.</summary>
        internal static bool IsRegex(string entry) => entry.Length > 2 && entry[0] == '/' && entry[entry.Length - 1] == '/';

        private static string Build(string entry, out Regex regex)
        {
            regex = null;
            if (entry.Length > MaxEntryLength) return $"is longer than {MaxEntryLength} characters";
            string pattern;
            if (IsRegex(entry))
            {
                pattern = entry.Substring(1, entry.Length - 2);
                if (NestedRepeat.IsMatch(pattern)) return "has a repeat inside a repeat, like (a+)+, which can take forever: write it without";
            }
            else
            {
                // Whole words only, so "yts" doesn't take "Bytes"; a space matches any gap.
                pattern = @"(?<![\p{L}\p{N}])" + Regex.Escape(entry).Replace(@"\ ", @"[\s._-]+") + @"(?![\p{L}\p{N}])";
            }
            try
            {
                regex = new Regex(pattern, Options, RegexTimeout);
            }
            catch (ArgumentException ex)
            {
                return "isn't a valid regular expression (" + ex.Message + ")";
            }
            try
            {
                if (regex.IsMatch(string.Empty)) return "also matches nothing at all, which would remove every line";
                var ordinary = OrdinaryLines.FirstOrDefault(regex.IsMatch);
                if (ordinary != null) return $"would remove ordinary dialogue like '{ordinary}'";
                regex.IsMatch(new string('a', 40) + "!");
                return null;
            }
            catch (RegexMatchTimeoutException)
            {
                return "is too slow";
            }
        }

        /// <summary>Why this subtitle line is an ad ("addic7ed", "credit", "captioning credit"), or null when it isn't.</summary>
        public string Match(string line) => Match(line, true, true);

        /// <param name="atEdge">The line is in one of the first or last few cues, where release credits are. In between, words
        /// dialogue uses too ("Created by", "Timing by") only count with a name after them, in a cue of their own.</param>
        /// <param name="alone">The cue has no other line.</param>
        public string Match(string line, bool atEdge, bool alone)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            foreach (var rule in _rules)
            {
                if (rule.SwitchedOff) continue;
                try
                {
                    if (rule.Regex.IsMatch(line)) return rule.Entry;
                }
                catch (RegexMatchTimeoutException)
                {
                    rule.SwitchedOff = true;
                }
            }
            var start = LeadingMarks.Replace(line, "");
            try
            {
                if (_captionCredits && CaptionCredit.IsMatch(start)) return "captioning credit";
                // A caption credit is never taken for a release credit: it only goes with its own switch.
                if (_credits && !CaptionCredit.IsMatch(start) && (IsCredit(start, atEdge) && (atEdge || alone || !SoftCredit.IsMatch(start))
                    || (atEdge || alone) && IsWeakCredit(start, !atEdge))) return "credit";
                // An uploader's contact line: "© P@rM!NdeR ™ Mobile - +919815899536 EMail - name@hotmail.com". Dialogue
                // doesn't read out a whole e-mail address or a 10-digit international number.
                if (_credits && (atEdge ? ContactDetails.IsMatch(line) : alone && OnlyContact(line))) return "contact details";
                if (_credits && atEdge && IsEncoderTag(line)) return "credit";
                if (SiteAd.IsMatch(line)) return "ad for a streaming site";
            }
            catch (RegexMatchTimeoutException)
            {
            }
            return null;
        }
    }

    /// <summary>One cue taken out of a subtitle file.</summary>
    public sealed class RemovedCue
    {
        public int Number { get; set; }
        public string Time { get; set; }
        public string Text { get; set; }
        public string Rule { get; set; }
    }

    /// <summary>A cue that stays: its position from 1, when it starts, and its lines without markup.</summary>
    public sealed class KeptCue
    {
        public int Number { get; set; }
        public double Seconds { get; set; }
        public List<string> Lines { get; set; }
    }

    public sealed class SrtCleanResult
    {
        public string Text { get; set; }
        public int Cues { get; set; }
        public List<RemovedCue> Removed { get; } = new List<RemovedCue>();

        /// <summary>So many cues would go that it can't be ads (or nothing would be left): the file must stay as it is.</summary>
        public bool TooMuch => Removed.Count > 0 && (Removed.Count >= Cues || (Removed.Count > 5 && Removed.Count * 5 > Cues));

        /// <summary>Every cue that stays, with its position, for the suggestions.</summary>
        public List<KeptCue> Kept { get; } = new List<KeptCue>();
    }

    /// <summary>Takes the cues the rules call ads out of an .srt file's text; everything else stays exactly as it was.</summary>
    public static class SrtAdCleaner
    {
        private static readonly Regex Markup = new Regex(@"<[^>]*>|\{[^}]*\}", RegexOptions.CultureInvariant);
        private static readonly Regex Number = new Regex(@"^\s*\d+\s*$", RegexOptions.CultureInvariant);

        // Zero bytes and other control characters some files are padded with at the end: not text, so not matched or logged.
        private static readonly Regex Unprintable = new Regex(@"[\p{Cc}�]+", RegexOptions.CultureInvariant);

        /// <summary>A removed cue's text for the run log: on one line, and cut short if a broken file made it huge.</summary>
        public static string ForLog(string text)
        {
            text = Regex.Replace(Unprintable.Replace(text ?? string.Empty, " "), @"\s{2,}", " ").Trim();
            return text.Length <= 160 ? text : text.Substring(0, 157).TrimEnd() + "...";
        }

        // "00:00:01,000 --> 00:00:03,000" at the start of a line, in any of the forms players read.
        private static readonly Regex TimingLine = new Regex(@"^[ \t\uFEFF]*\d[\d:.,]*[ \t]*-->[ \t]*\d", RegexOptions.CultureInvariant);

        /// <summary>First and last cues that count as the edge of a film, where release credits are.</summary>
        public const int EdgeCues = 8;

        private static readonly Regex StartTime = new Regex(@"^[ \t\uFEFF]*(\d{1,3}):(\d{1,2}):(\d{1,2})", RegexOptions.CultureInvariant);

        // When a cue starts, in whole seconds; a time in another form counts as late.
        private static double SecondsOf(string timing)
        {
            var m = StartTime.Match(timing);
            int Part(int i) => int.Parse(m.Groups[i].Value, System.Globalization.CultureInfo.InvariantCulture);
            return m.Success ? Part(1) * 3600 + Part(2) * 60 + Part(3) : double.MaxValue;
        }

        private struct Line
        {
            public int Start;     // in the file's text
            public int End;       // after the line end
            public string Text;   // without the line end
        }

        private sealed class Cue
        {
            public int Start;               // of its number line, or of its timing without one
            public int End;                 // where the next cue starts
            public int NumberLine = -1;     // index of the line with its number
            public int TimingLine;
        }

        // CR LF, LF, CR, and CR CR LF (line ends changed twice by a wrong conversion) each end one line.
        private static List<Line> LinesOf(string text)
        {
            var lines = new List<Line>();
            var start = 0;
            while (start < text.Length)
            {
                var end = start;
                while (end < text.Length && text[end] != '\r' && text[end] != '\n') end++;
                var next = end;
                while (next < text.Length && text[next] == '\r') next++;
                if (next < text.Length && text[next] == '\n') next++;
                else if (next > end + 1) next = end + 1;   // CR CR without an LF: two line ends of an old Mac file
                lines.Add(new Line { Start = start, End = next, Text = text.Substring(start, end - start) });
                start = next;
            }
            return lines;
        }

        private const int TagCues = 10;

        // A ripper's tag typed out letter by letter, several times in the film: "©", "© P", "© P@", ... "© P@rM!NdeR". The
        // longest line that starts with ©, if at least ten cues are it or the beginning of it. Lyrics whose note was read as
        // a © are all different, so they never are.
        private static string TypedTag(List<List<string>> texts)
        {
            var tag = texts.Where(t => t.Count == 1 && t[0][0] == '\u00A9').Select(t => t[0]).OrderByDescending(t => t.Length).FirstOrDefault();
            return tag != null && tag.Length >= 6 && texts.Count(t => IsPartOf(tag, t)) >= TagCues
                   && texts.Where(t => IsPartOf(tag, t)).Select(t => t[0]).Distinct().Count() >= 3 ? tag : null;
        }

        private static bool IsPartOf(string tag, List<string> text) =>
            text.Count == 1 && text[0][0] == '\u00A9' && tag.StartsWith(text[0], StringComparison.Ordinal);

        /// <summary>
        /// A cue starts at every timing line (with the number above it), as players read the file, whether or not a blank line
        /// comes before it. What stays is copied from the file as it is; only the cue numbers are counted again.
        /// </summary>
        public static SrtCleanResult Clean(string srt, SubtitleAdRules rules)
        {
            srt = srt ?? string.Empty;
            var lines = LinesOf(srt);
            var cues = new List<Cue>();
            for (var i = 0; i < lines.Count; i++)
            {
                if (!TimingLine.IsMatch(lines[i].Text)) continue;
                var cue = new Cue { TimingLine = i, Start = lines[i].Start };
                var above = i - 1;
                if (above >= 0 && Number.IsMatch(lines[above].Text.TrimStart('\uFEFF')) && (cues.Count == 0 || above > cues[cues.Count - 1].TimingLine))
                {
                    // A file without cue numbers can have dialogue that is only a number ("42") as its last line.
                    var numbered = cues.Count == 0 || cues[0].NumberLine >= 0;
                    if (numbered || lines[above - 1].Text.Trim().Length == 0)
                    {
                        cue.NumberLine = above;
                        cue.Start = lines[above].Start;
                    }
                }
                if (cues.Count > 0) cues[cues.Count - 1].End = cue.Start;
                cues.Add(cue);
            }
            if (cues.Count > 0) cues[cues.Count - 1].End = srt.Length;

            var result = new SrtCleanResult { Cues = cues.Count, Text = srt };
            var kept = new List<Cue>();
            var texts = new List<List<string>>();
            foreach (var cue in cues)
            {
                var plain = new List<string>();
                for (var i = cue.TimingLine + 1; i < lines.Count && lines[i].Start < cue.End; i++)
                {
                    var text = Unprintable.Replace(Markup.Replace(lines[i].Text, ""), "").Trim();
                    if (text.Length > 0) plain.Add(text);
                }
                texts.Add(plain);
            }
            var tag = rules.Credits ? TypedTag(texts) : null;
            for (var c = 0; c < cues.Count; c++)
            {
                var cue = cues[c];
                var plain = texts[c];
                var edge = c < EdgeCues || c >= cues.Count - EdgeCues;
                var rule = plain.Select(l => rules.Match(l, edge, plain.Count == 1)).FirstOrDefault(r => r != null)
                           ?? (tag != null && IsPartOf(tag, plain) ? "a ripper's tag" : null);
                if (rule != null)
                {
                    result.Removed.Add(new RemovedCue
                    {
                        Number = c + 1,
                        Time = lines[cue.TimingLine].Text.Split(new[] { "-->" }, StringSplitOptions.None)[0].Trim(),
                        Text = string.Join(" / ", plain),
                        Rule = rule
                    });
                    continue;
                }
                result.Kept.Add(new KeptCue { Number = c + 1, Seconds = SecondsOf(lines[cue.TimingLine].Text), Lines = plain });
                kept.Add(cue);
            }
            if (result.Removed.Count == 0) return result;

            // Numbered cues are numbered again from 1, as players expect.
            var renumber = kept.All(c => c.NumberLine >= 0);
            var output = new StringBuilder(srt.Length);
            if (cues[0].Start > 0) output.Append(srt, 0, cues[0].Start);
            var n = 0;
            foreach (var cue in kept)
            {
                n++;
                if (!renumber)
                {
                    output.Append(srt, cue.Start, cue.End - cue.Start);
                    continue;
                }
                var line = lines[cue.NumberLine];
                output.Append(n.ToString(System.Globalization.CultureInfo.InvariantCulture));
                output.Append(srt, line.Start + line.Text.Length, cue.End - line.Start - line.Text.Length);
            }
            // Whatever the file ends with after the last cue ("\r\n", "\r\n\r\n", nothing) stays.
            if (kept.Count > 0 && kept[kept.Count - 1] != cues[cues.Count - 1])
            {
                var ending = srt.Substring(srt.TrimEnd('\r', '\n', ' ', '\t').Length);
                while (output.Length > 0 && (output[output.Length - 1] == '\r' || output[output.Length - 1] == '\n' || output[output.Length - 1] == ' ' || output[output.Length - 1] == '\t')) output.Length--;
                output.Append(ending);
            }
            result.Text = output.ToString();
            return result;
        }

        // ---- the file itself, read and written back in the encoding it had

        public sealed class SrtFile
        {
            public string Text;
            public Encoding Encoding;
            public byte[] Preamble;

            /// <summary>Damaged UTF-16: written back, letters would be lost, so the file isn't changed.</summary>
            public bool Lossy;
        }

        // Some editors put the mark on a file that is something else. Then, byte for byte as well; the mark stays. (UTF-16 is
        // two bytes a letter, so there only one that was cut off or damaged fails: read it leniently, as text it must stay.)
        private static SrtFile AfterMark(byte[] bytes, int mark, Encoding strict, Encoding encoding)
        {
            var preamble = bytes.Take(mark).ToArray();
            try
            {
                return new SrtFile { Text = strict.GetString(bytes, mark, bytes.Length - mark), Encoding = encoding, Preamble = preamble };
            }
            catch (ArgumentException)
            {
                if (mark == 3)
                {
                    var latin1 = Encoding.GetEncoding(28591);
                    return new SrtFile { Text = latin1.GetString(bytes, mark, bytes.Length - mark), Encoding = latin1, Preamble = preamble };
                }
                return new SrtFile { Text = encoding.GetString(bytes, mark, bytes.Length - mark), Encoding = encoding, Preamble = preamble, Lossy = true };
            }
        }

        public static SrtFile Read(string path) => Decode(File.ReadAllBytes(path));

        /// <summary>
        /// UTF-8 or UTF-16 with a byte order mark, UTF-8 without one, and anything else (Windows-1252, Korean, Polish...)
        /// byte for byte as Latin-1, so writing it back changes no byte but the cues taken out.
        /// </summary>
        public static SrtFile Decode(byte[] bytes)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return AfterMark(bytes, 3, new UTF8Encoding(false, true), new UTF8Encoding(false));
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return AfterMark(bytes, 2, new UnicodeEncoding(false, false, true), new UnicodeEncoding(false, false));
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                return AfterMark(bytes, 2, new UnicodeEncoding(true, false, true), new UnicodeEncoding(true, false));
            try
            {
                var strict = new UTF8Encoding(false, true);
                return new SrtFile { Text = strict.GetString(bytes), Encoding = new UTF8Encoding(false), Preamble = new byte[0] };
            }
            catch (DecoderFallbackException)
            {
                var latin1 = Encoding.GetEncoding(28591);
                return new SrtFile { Text = latin1.GetString(bytes), Encoding = latin1, Preamble = new byte[0] };
            }
        }

        public static byte[] Encode(SrtFile file, string text) => file.Preamble.Concat(file.Encoding.GetBytes(text)).ToArray();
    }

    /// <summary>One line "Find ads in subtitle files" suggests for the "Text to remove" list.</summary>
    public sealed class SubtitleAdSuggestion
    {
        public string Entry { get; set; }
        public int Titles { get; set; }

        /// <summary>In how many subtitle lines it was found, over all files.</summary>
        public int Times { get; set; }
        public string Example { get; set; }
        public List<string> TitleNames { get; set; } = new List<string>();
    }

    /// <summary>
    /// Looks through what the list leaves for ads it misses: a web address, an e-mail address, or a credit-like line at the
    /// start or end of the file, that turns up in at least two different films or shows. One film is enough for a web address
    /// or a release credit at the start or end, or an address next to one ("Subtitle | www.somesite.com"): in between, a
    /// film's addresses are dialogue ("I read about this on gunsandammo.com"). A show's own plug for its website ("Log on to
    /// discovery.com/myshow") is in one show only, so it's never suggested.
    /// </summary>
    public sealed class SubtitleAdSuggestions
    {
        public const int MinTitles = 2;
        public const int MostShown = 60;

        /// <summary>The most films and shows named with a suggestion; all of them are counted.</summary>
        public const int MostNames = 50;

        private static readonly Regex Domain = new Regex(
            @"(?<![\w.@-])(?:https?://)?(?:www\.)?((?:[a-z0-9][a-z0-9-]*\.)+(?:com|net|org|info|biz|co|io|me|to|tv|cc|ws|ru|xyz|club|link|site|online|app|pl|ro|gr|tk|pt|br|fr|de|it|es|nl|se|in|uk))(?![\w-])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex Email = new Regex(@"[\w.+-]+@([\w-]+\.)+[a-z]{2,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex CreditWords = new Regex(
            @"\b(?:by|subtitles?|subs|sync\w*|download\w*|visit|support|subscribe|rate|watch|uploaded|ripped|encoded|team|presents?)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// A cue that starts before this counts as the start of the file. Most films have no subtitle this early, but a cue there
        /// is still far more often music, a sound or dialogue than an ad, so it also has to read like one.
        /// </summary>
        public const double EarlySeconds = 20;

        // What only the people who made the file write. "Subs" and "synced" can be dialogue, but hardly in the first or last cues.
        private static readonly Regex ReleaseWords = new Regex(
            @"\b(?:re-?)?encoded\b|\b(?:ripped|corrected|translated|adapted)\s+by\b|\b(?:translation|translate|adaptation|adaptarea|traducerea)\s*[:/]" +
            @"|\b(?:dvd|bd|br|hd|web)-?rip\b|\b(?:blu-?ray|x26[45]|1080p|2160p|720p)\b|\bsubs\b|\bsubtit\w+|\bsynced\b|\bsync\s+(?:by|checked)\b" +
            @"|\d\s*fps\b|^\W*(?:23[.,]976|24[.,]000|25[.,]000|29[.,]970?)\W*$|\u00A9",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // A sound, a song or on-screen music: "[tense music]", "(\"Time in a Bottle\" by Someone playing)", "♪ ... ♪".
        private static readonly Regex SoundOrSong = new Regex(@"^\W*[\[(♪♫#]|[♪♫]", RegexOptions.CultureInvariant);

        // Endings that are also words, so a missing space makes an address of dialogue ("Yes.To relieve stress"): only with www.
        private static readonly Regex WordEnding = new Regex(@"\.(?:to|me|it|in|is|es|de|se|co|io|link|club|live|app|site)$", RegexOptions.CultureInvariant);

        private sealed class Candidate
        {
            public bool Sure;   // one film is enough
            public string Example;
            public int Times;
            public readonly HashSet<string> Titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private readonly Dictionary<string, Candidate> _found = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);
        private readonly object _lock = new object();

        /// <param name="title">The film or show the file belongs to.</param>
        /// <param name="show">It's a show: a web address alone, in that show only, is its own plug.</param>
        public void Add(string title, SrtCleanResult result, bool show = false)
        {
            // Credits found at the start or end, with how often the same line comes back anywhere in the file.
            var lines = new Dictionary<string, (bool Sure, string Example)>(StringComparer.OrdinalIgnoreCase);
            foreach (var cue in result.Kept)
            {
                var edge = cue.Number <= 3 || cue.Number > result.Cues - 3 || cue.Seconds < EarlySeconds;
                foreach (var line in cue.Lines)
                {
                    // The list is matched line by line, so a suggestion is one line too.
                    if (line.Length < 6 || line.Length > 160 || SubtitleAdRules.CaptionCredit.IsMatch(line)) continue;
                    // "/Subtitles by Name/" is a line in italics here, but the list would take it for a pattern.
                    if (SubtitleAdRules.IsRegex(line)) continue;
                    var release = ReleaseWords.IsMatch(line) && !SoundOrSong.IsMatch(line);
                    var domain = Domain.Match(line);
                    if (domain.Success)
                    {
                        var entry = domain.Groups[1].Value.ToLowerInvariant();
                        var real = !WordEnding.IsMatch(entry) || domain.Value.IndexOf("www.", StringComparison.OrdinalIgnoreCase) >= 0
                                   || domain.Value.IndexOf("://", StringComparison.Ordinal) >= 0;
                        Count(entry, title, string.Join(" ", cue.Lines), real && (release || (edge && !show)));
                    }
                    else if (Email.IsMatch(line)) Count(line, title, string.Join(" ", cue.Lines), false);
                    else if (edge && (release || CreditWords.IsMatch(line)))
                        lines[line] = (release || (lines.TryGetValue(line, out var l) && l.Sure), string.Join(" ", cue.Lines));
                }
            }
            if (lines.Count == 0) return;
            foreach (var line in result.Kept.SelectMany(c => c.Lines))
                if (lines.TryGetValue(line, out var l)) Count(line, title, l.Example, l.Sure);
        }

        private void Count(string entry, string title, string example, bool sure)
        {
            lock (_lock)
            {
                if (!_found.TryGetValue(entry, out var c)) _found[entry] = c = new Candidate { Example = Shorten(example, 160) };
                c.Times++;
                c.Sure |= sure;
                c.Titles.Add(title);
            }
        }

        public List<SubtitleAdSuggestion> Waiting(SubtitleAdRules current)
        {
            lock (_lock)
            {
                return _found
                    .Where(f => f.Value.Sure || f.Value.Titles.Count >= MinTitles)
                    // Takes nothing the list doesn't already, and passes the same checks as anything typed into it.
                    .Where(f => !SubtitleAdRules.IsRegex(f.Key) && current.Match(f.Key) == null && new SubtitleAdRules(f.Key, false, false).Problems.Count == 0)
                    .OrderByDescending(f => f.Value.Titles.Count).ThenBy(f => f.Key, StringComparer.OrdinalIgnoreCase)
                    .Take(MostShown)
                    .Select(f => new SubtitleAdSuggestion
                    {
                        Entry = f.Key, Titles = f.Value.Titles.Count, Times = f.Value.Times, Example = f.Value.Example,
                        TitleNames = f.Value.Titles.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).Take(MostNames).ToList()
                    })
                    .ToList();
            }
        }

        internal static string Shorten(string text, int max) => text.Length <= max ? text : text.Substring(0, max) + "…";

        private static readonly Regex SeasonFolder = new Regex(@"^(season|series|staffel|saison|temporada|specials?)\b", RegexOptions.IgnoreCase);

        /// <summary>The file is in a season folder.</summary>
        public static bool IsShow(string path) => SeasonFolder.IsMatch(Path.GetFileName(Path.GetDirectoryName(path) ?? string.Empty) ?? "");

        /// <summary>"My Show" for "\\nas\Shows\My Show\Season 01\x.srt", "My Movie (2020)" for "\\nas\Movies\My Movie (2020)\x.srt".</summary>
        public static string TitleOf(string path)
        {
            var folder = Path.GetDirectoryName(path) ?? string.Empty;
            var name = Path.GetFileName(folder);
            if (SeasonFolder.IsMatch(name ?? ""))
                name = Path.GetFileName(Path.GetDirectoryName(folder) ?? string.Empty);
            return string.IsNullOrEmpty(name) ? path : name;
        }
    }
}
