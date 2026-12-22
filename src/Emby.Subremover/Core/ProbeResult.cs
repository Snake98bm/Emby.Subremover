using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Emby.Subremover.Core
{
    // Property names deliberately match ffprobe's JSON keys so any JSON serializer can bind them without attributes.
    public class ProbeResult
    {
        public List<ProbeStream> streams { get; set; } = new List<ProbeStream>();
        public ProbeFormat format { get; set; }

        public int Count(string codecType) =>
            streams.Count(s => string.Equals(s.codec_type, codecType, StringComparison.OrdinalIgnoreCase));

        /// <summary>Video, audio and subtitle streams whose default flag is off: kept that way in a rewrite (see <see cref="FfmpegArgs.Remux"/>).</summary>
        public IEnumerable<int> NotDefault() =>
            streams.Where(s => (s.codec_type == "video" || s.codec_type == "audio" || s.codec_type == "subtitle")
                               && (s.disposition == null || !s.disposition.TryGetValue("default", out var d) || d == 0))
                   .Select(s => s.index);

        public double? DurationSeconds =>
            double.TryParse(format?.duration, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : (double?)null;

        /// <summary>
        /// Matroska NUMBER_OF_FRAMES statistics are written by mkvmerge/MakeMKV. ffmpeg copies them unchanged when it
        /// rewrites or trims a file, so they can be stale in files last written by ffmpeg ("Lavf" encoder).
        /// </summary>
        public bool FrameCountsAreCurrent
        {
            get
            {
                string encoder = null;
                if (format?.tags != null)
                {
                    foreach (var kv in format.tags)
                    {
                        if (string.Equals(kv.Key, "encoder", StringComparison.OrdinalIgnoreCase)) encoder = kv.Value;
                    }
                }
                return encoder == null || encoder.IndexOf("Lavf", StringComparison.OrdinalIgnoreCase) < 0;
            }
        }
    }

    public class ProbeFormat
    {
        public string duration { get; set; }
        public string format_name { get; set; }
        public Dictionary<string, string> tags { get; set; }
    }

    public class ProbeSideData
    {
        public string side_data_type { get; set; }
    }

    public class ProbeStream
    {
        public int index { get; set; }
        public string codec_type { get; set; }
        public string codec_name { get; set; }
        public string codec_tag_string { get; set; }
        public int width { get; set; }
        public int height { get; set; }
        public Dictionary<string, string> tags { get; set; }
        public Dictionary<string, int> disposition { get; set; }
        public List<ProbeSideData> side_data_list { get; set; }

        public bool HasSideData(string type) =>
            side_data_list != null && side_data_list.Any(d => string.Equals(d?.side_data_type, type, StringComparison.OrdinalIgnoreCase));

        public bool IsSubtitle => string.Equals(codec_type, "subtitle", StringComparison.OrdinalIgnoreCase);

        /// <summary>A cover picture stored in the file (Matroska attachment, MP4 cover art): one frame, not a picture track.</summary>
        public bool IsAttachedPicture => Disposition("attached_pic");

        public string Tag(string name)
        {
            if (tags == null) return null;
            foreach (var kv in tags)
            {
                if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)) return kv.Value;
            }
            return null;
        }

        public bool Disposition(string name)
        {
            if (disposition == null) return false;
            foreach (var kv in disposition)
            {
                if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)) return kv.Value != 0;
            }
            return false;
        }

        public string Language => Languages.Normalize(Tag("language"));

        /// <summary>Set when the file had no language for this track and SubRemover gave it the guessed one.</summary>
        public bool LanguageGuessed { get; set; }

        /// <summary>The language guessed from the text of a track with none set, also when the track itself keeps "und".</summary>
        public string GuessedLanguage { get; set; }

        /// <summary>The language tag the file had before SubRemover changed it ("und" when none); null when unchanged.</summary>
        public string TagBeforeGuess { get; set; }

        /// <summary>
        /// "...remove the ones whose real language can't be told": clearly not its tagged language, and no other language
        /// could be told either.
        /// </summary>
        public bool RemoveAsWrongTag { get; set; }

        /// <summary>
        /// Set when the text of a track with no language set reads like SDH. Only names its extracted file: the track
        /// itself isn't treated as SDH, so it's never removed for it.
        /// </summary>
        public bool LooksHearingImpaired { get; set; }

        public string Title => Tag("title") ?? string.Empty;

        public bool IsForced => Disposition("forced") || Title.IndexOf("forced", StringComparison.OrdinalIgnoreCase) >= 0;

        public bool IsHearingImpaired =>
            Disposition("hearing_impaired")
            || Title.IndexOf("SDH", StringComparison.OrdinalIgnoreCase) >= 0
            || Title.IndexOf("hearing impaired", StringComparison.OrdinalIgnoreCase) >= 0
            || Title.IndexOf("deaf", StringComparison.OrdinalIgnoreCase) >= 0
            || ClosedCaptions.IsMatch(Title);

        // "English (CC)", "English [CC]": closed captions are SDH under another name. Capitals and a separate word only.
        private static readonly Regex ClosedCaptions = new Regex(@"\bCC\b", RegexOptions.CultureInvariant);

        public bool IsCommentary =>
            Disposition("comment") || Title.IndexOf("commentary", StringComparison.OrdinalIgnoreCase) >= 0;

        public string Describe() =>
            $"#{index} {Language}{(LanguageGuessed ? (TagBeforeGuess != null && TagBeforeGuess != "und" ? $" (was {TagBeforeGuess})" : " (guessed)") :GuessedLanguage == "und" ? $" (text isn't {Language})" : GuessedLanguage != null ? $" (looks {GuessedLanguage})" : "")} {codec_name}{(IsForced ? " forced" : "")}{(IsHearingImpaired ? " SDH" : LooksHearingImpaired ? " (looks SDH)" : "")}" +
            $"{(Disposition("comment") && Title.IndexOf("comment", StringComparison.OrdinalIgnoreCase) < 0 ? " commentary" : "")}" +
            $"{(Title.Length > 0 ? " \"" + Title + "\"" : "")}";
    }
}
