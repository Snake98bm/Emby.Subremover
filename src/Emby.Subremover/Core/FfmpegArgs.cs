using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Emby.Subremover.Core
{
    public static class FfmpegArgs
    {
        private static readonly Dictionary<string, string> MuxerByExtension = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { ".mkv", "matroska" },
            { ".mk3d", "matroska" },
            { ".webm", "webm" },
            { ".mp4", "mp4" },
            { ".m4v", "mp4" },
            { ".mov", "mov" },
            { ".avi", "avi" },
            { ".ts", "mpegts" },
            { ".m2ts", "mpegts" },
            { ".mts", "mpegts" },
        };

        // MPEG-TS and AVI can't store a subtitle's default flag or language tag, so changing them there would fail
        // verification on every run.
        private static readonly HashSet<string> MuxersWithSubtitleFlags = new HashSet<string> { "matroska", "webm", "mp4", "mov" };

        public static bool CanSetSubtitleFlags(string path)
        {
            var muxer = MuxerFor(path);
            return muxer != null && MuxersWithSubtitleFlags.Contains(muxer);
        }

        /// <summary>
        /// MP4 and MOV always turn the first subtitle track on when none is marked default (ffmpeg's MP4 writer enables
        /// the first track of each kind), so there the last default subtitle flag can't be taken off.
        /// </summary>
        public static bool KeepsOneSubtitleOn(string path)
        {
            var muxer = MuxerFor(path);
            return muxer == "mp4" || muxer == "mov";
        }

        public static string MuxerFor(string path) =>
            MuxerByExtension.TryGetValue(Path.GetExtension(path) ?? "", out var muxer) ? muxer : null;

        public static IList<string> Probe(string input) => new List<string>
        {
            "-v", "error", "-print_format", "json", "-show_format", "-show_streams", input
        };

        /// <param name="setDefault">Default flags to change, by input stream index: true sets it, false clears it.</param>
        /// <param name="setLanguage">Language tags to write, by input stream index.</param>
        /// <param name="notDefault">
        /// Video, audio and subtitle streams (input index) whose default flag is off in the input. Each gets an explicit
        /// "-default": without any disposition argument, ffmpeg marks the first track of a kind default when none of that
        /// kind is, so a film that played without subtitles would start with them on.
        /// </param>
        public static IList<string> Remux(string input, string output, string muxer, IEnumerable<int> removeStreamIndexes,
            IDictionary<int, bool> setDefault = null, IDictionary<int, string> setLanguage = null, IEnumerable<int> notDefault = null)
        {
            var removed = removeStreamIndexes.OrderBy(i => i).ToList();
            // -xerror: a read that fails part way (the share drops) ends ffmpeg with a failure instead of a short file.
            var args = new List<string> { "-hide_banner", "-nostdin", "-v", "error", "-xerror", "-y", "-i", input, "-map", "0" };
            foreach (var index in removed)
            {
                args.Add("-map");
                args.Add("-0:" + index);
            }
            args.AddRange(new[] { "-c", "copy", "-map_metadata", "0", "-map_chapters", "0" });

            // "+default"/"-default" change only that flag; a plain value would also wipe forced and hearing_impaired.
            var changes = new SortedDictionary<int, bool>();
            foreach (var index in notDefault ?? Enumerable.Empty<int>())
                if (!removed.Contains(index)) changes[index] = false;
            foreach (var change in setDefault ?? new Dictionary<int, bool>()) changes[change.Key] = change.Value;
            foreach (var change in changes)
            {
                args.Add("-disposition:" + OutputIndex(change.Key, removed));
                args.Add(change.Value ? "+default" : "-default");
            }
            foreach (var language in (setLanguage ?? new Dictionary<int, string>()).OrderBy(l => l.Key))
            {
                args.Add("-metadata:s:" + OutputIndex(language.Key, removed));
                args.Add("language=" + language.Value);
            }
            // MP4 and MOV drop Dolby Vision's configuration record unless ffmpeg may write unofficial boxes.
            if (muxer == "mp4" || muxer == "mov") args.AddRange(new[] { "-strict", "unofficial" });
            args.AddRange(new[]
            {
                "-max_muxing_queue_size", "4096", "-f", muxer, output
            });
            return args;
        }

        /// <summary>Index a kept stream has in the remuxed file: removed streams before it shift it down.</summary>
        public static int OutputIndex(int inputIndex, IEnumerable<int> removedIndexes) =>
            inputIndex - removedIndexes.Count(i => i < inputIndex);

        /// <summary>Converts the first <paramref name="seconds"/> of several subtitle tracks to .srt files in one pass.</summary>
        public static IList<string> ReadSubtitleText(string input, IList<int> streamIndexes, IList<string> outputs, int seconds)
        {
            var args = new List<string> { "-hide_banner", "-nostdin", "-v", "error", "-y", "-i", input };
            for (var i = 0; i < streamIndexes.Count; i++)
            {
                args.AddRange(new[] { "-map", "0:" + streamIndexes[i], "-c:s", "srt", "-t", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "-f", "srt", outputs[i] });
            }
            return args;
        }

        // The format is given explicitly because the output is written to a temporary name first.
        public static IList<string> Extract(string input, int streamIndex, string output, bool convertToSrt) => new List<string>
        {
            "-hide_banner", "-nostdin", "-v", "error", "-xerror", "-y", "-i", input,
            "-map", "0:" + streamIndex, "-c:s", convertToSrt ? "srt" : "copy", "-f", convertToSrt ? "srt" : "ass", output
        };

        /// <summary>
        /// Several text subtitle tracks written out as .srt files in one read of the video: each pair is a stream index and
        /// the file to write it to.
        /// </summary>
        public static IList<string> ExtractToSrt(string input, IEnumerable<KeyValuePair<int, string>> outputs)
        {
            // -xerror: a read that fails part way ends with a failure, never a short subtitle file that replaces the track.
            var args = new List<string> { "-hide_banner", "-nostdin", "-v", "error", "-xerror", "-y", "-i", input };
            foreach (var o in outputs)
                args.AddRange(new[] { "-map", "0:" + o.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), "-c:s", "srt", "-f", "srt", o.Value });
            return args;
        }

        /// <summary>The subtitle tracks of a video, in ffprobe's "flat" format (see <see cref="BuiltInTracks.Parse"/>).</summary>
        public static IList<string> ProbeSubtitles(string input) => new List<string>
        {
            "-v", "error", "-select_streams", "s",
            "-show_entries", "stream=index,codec_name:stream_tags=language,title:stream_disposition=default,forced,hearing_impaired",
            "-of", "flat", input
        };

        // graphicsub2text exists only in Emby's ffmpeg build. The tessdata path is relative to the process working
        // directory because a Windows drive colon would need double escaping inside a filter graph.
        public static IList<string> Ocr(string input, int streamIndex, string tesseractLanguage, string output, string tessdataFolder = "tessdata") =>
            !Tessdata.IsLanguageName(tesseractLanguage) ? throw new System.ArgumentException("Not a Tesseract language: " + tesseractLanguage) : new List<string>
        {
            "-hide_banner", "-nostdin", "-v", "error", "-y", "-i", input,
            "-filter_complex",
            $"[0:{streamIndex}]graphicsub2text=tessdata_path={FilterPath(tessdataFolder)}/:language={tesseractLanguage}:ocr_mode=lstm:recognize=italic[ocr]",
            "-map", "[ocr]", "-c:s", "srt", "-f", "srt", output
        };

        /// <summary>
        /// A folder as a filter option's value inside a filter graph: forward slashes (Windows takes them too), then
        /// escaped once for the option (\ ' :) and once more for the graph (\ ' [ ] , ;), as ffmpeg's manual asks.
        /// A plain relative name such as "tessdata" comes out unchanged.
        /// </summary>
        internal static string FilterPath(string folder)
        {
            var value = (folder ?? string.Empty).Replace('\\', '/').TrimEnd('/');
            var forOption = System.Text.RegularExpressions.Regex.Replace(value, @"[\\':]", @"\$0");
            return System.Text.RegularExpressions.Regex.Replace(forOption, @"[\\'\[\],;]", @"\$0");
        }

        // .NET Standard 2.0 has no ProcessStartInfo.ArgumentList, so quote per the Windows/.NET argv rules.
        public static string ToCommandLine(IEnumerable<string> args) => string.Join(" ", args.Select(Quote));

        public static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return arg;

            var sb = new StringBuilder("\"");
            var backslashes = 0;
            foreach (var c in arg)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }
                if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                }
                else
                {
                    sb.Append('\\', backslashes);
                }
                backslashes = 0;
                sb.Append(c);
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }
}
