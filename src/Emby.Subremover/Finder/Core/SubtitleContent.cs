using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Emby.Subremover.Finder.Core
{
    /// <summary>
    /// Every download, from any source and whether it came plain or out of a zip or RAR archive, must really be subtitle
    /// text before anything else looks at it: the name ".srt" alone proves nothing. A file is refused when it starts like
    /// a program, script or other archive (Windows .exe/.dll "MZ", Linux "ELF", macOS Mach-O, Java class, "#!" scripts,
    /// zip, RAR, 7z, gzip, PDF, Office), when it holds NUL or other control bytes that text never has, or when it has no
    /// timed lines ("00:01:02,345 --> ..."). Text in UTF-8, UTF-16 (with its byte-order mark) or an older one-byte
    /// codepage passes. Nothing is ever run, so this is about not keeping anything that isn't a subtitle next to a video.
    /// </summary>
    public static class SubtitleContent
    {
        /// <summary>More control bytes than this share (besides tab, line ends and form feed) is not text.</summary>
        public const double MaxControlShare = 0.001;

        private static readonly Regex TimingLine = new Regex(@"\d{1,2}:\d{2}:\d{2}[,.]\d{1,3}\s*-->\s*\d{1,2}:\d{2}:\d{2}", RegexOptions.CultureInvariant);

        private static readonly (byte[] Start, string What)[] Signatures =
        {
            (new byte[] { (byte)'M', (byte)'Z' }, "a Windows program (.exe/.dll)"),
            (new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' }, "a Linux program"),
            (new byte[] { 0xFE, 0xED, 0xFA, 0xCE }, "a macOS program"),
            (new byte[] { 0xFE, 0xED, 0xFA, 0xCF }, "a macOS program"),
            (new byte[] { 0xCE, 0xFA, 0xED, 0xFE }, "a macOS program"),
            (new byte[] { 0xCF, 0xFA, 0xED, 0xFE }, "a macOS program"),
            (new byte[] { 0xCA, 0xFE, 0xBA, 0xBE }, "a macOS or Java program"),
            (new byte[] { (byte)'#', (byte)'!' }, "a script"),
            (new byte[] { (byte)'P', (byte)'K' }, "a zip archive"),
            (new byte[] { (byte)'R', (byte)'a', (byte)'r', (byte)'!' }, "a RAR archive"),
            (new byte[] { (byte)'7', (byte)'z', 0xBC, 0xAF }, "a 7z archive"),
            (new byte[] { 0x1F, 0x8B }, "a gzip archive"),
            (new byte[] { (byte)'%', (byte)'P', (byte)'D', (byte)'F' }, "a PDF"),
            (new byte[] { 0xD0, 0xCF, 0x11, 0xE0 }, "an Office document"),
        };

        /// <summary>Why the bytes aren't subtitle text, or null when they are.</summary>
        public static string WhyNot(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return "it is empty";
            if (bytes.Length > 5 * 1024 * 1024) return "it is far too big for a subtitle";

            foreach (var (start, what) in Signatures)
                if (bytes.Length >= start.Length && start.Select((b, i) => bytes[i] == b).All(x => x))
                    return $"it is {what}, not a subtitle";

            string text;
            if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
            {
                // UTF-16 with its mark: the zero bytes are part of the text, so judge the decoded characters.
                if (bytes.Length % 2 != 0) return "it is not text (odd length for UTF-16)";
                text = new UnicodeEncoding(bytes[0] == 0xFE, false).GetString(bytes, 2, bytes.Length - 2);
                if (text.IndexOf('\0') >= 0) return "it is not text (it holds NUL bytes)";
                if (ControlShare(text.Select(c => (int)c), text.Length) > MaxControlShare) return "it is not text (it holds control bytes)";
            }
            else
            {
                if (Array.IndexOf(bytes, (byte)0) >= 0) return "it is not text (it holds NUL bytes, as binary files do)";
                if (ControlShare(bytes.Select(b => (int)b), bytes.Length) > MaxControlShare) return "it is not text (it holds control bytes, as binary files do)";
                // UTF-8 or a one-byte codepage: any byte 0x20-0xFF is a letter in some codepage, so the timing lines decide.
                text = Encoding.GetEncoding(28591).GetString(bytes);
            }

            if (!TimingLine.IsMatch(text)) return "it has no timed lines, so it isn't an .srt subtitle";
            return null;
        }

        private static double ControlShare(System.Collections.Generic.IEnumerable<int> units, int length)
        {
            if (length == 0) return 0;
            var control = units.Count(u => (u < 0x20 && u != '\t' && u != '\n' && u != '\r' && u != '\f') || u == 0x7F);
            return (double)control / length;
        }

        /// <summary>
        /// A name inside an archive that is safe to read: no full path, no drive, no "..", and nothing hidden (a name
        /// or folder starting with "." such as macOS "._x.srt" or "__MACOSX" leftovers).
        /// </summary>
        public static bool PlainArchiveName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            var n = name.Replace('\\', '/');
            if (n.StartsWith("/", StringComparison.Ordinal) || n.Contains(":")) return false;
            foreach (var part in n.Split('/'))
            {
                if (part == "..") return false;
                if (part.StartsWith(".", StringComparison.Ordinal)) return false;
                if (part.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)) return false;
            }
            return n.All(c => c >= 0x20 && c != 0x7F);
        }
    }
}
