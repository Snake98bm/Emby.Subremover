using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Emby.Subremover.Core
{
    /// <summary>A picture subtitle track that can be read with OCR for Emby's subtitle search.</summary>
    public class OcrOffer
    {
        public string VideoPath { get; set; }
        public int StreamIndex { get; set; }
        public string Language { get; set; }
        public string TesseractLanguage { get; set; }
        public bool IsForced { get; set; }
        public bool IsHearingImpaired { get; set; }
        public string Description { get; set; }

        /// <summary>The picture tracks in a video that can be OCR'd into the searched language.</summary>
        public static List<OcrOffer> For(ProbeResult probe, string videoPath, string searchedLanguage)
        {
            var language = Languages.Normalize(searchedLanguage);
            var tesseract = Languages.TesseractCode(language);
            if (tesseract == null) return new List<OcrOffer>();

            // Tracks without a language are offered too: most of them are in the video's main language.
            return probe.streams
                .Where(s => s.IsSubtitle && SubtitlePlanner.IsPictureCodec(s.codec_name) && !s.IsCommentary && (s.Language == language || s.Language == "und"))
                .Select(s => new OcrOffer
                {
                    VideoPath = videoPath,
                    StreamIndex = s.index,
                    Language = language,
                    TesseractLanguage = Languages.TesseractCode(language, s.KindName + " " + s.Tag("language")),
                    IsForced = s.IsForced,
                    IsHearingImpaired = s.IsHearingImpaired,
                    Description = $"OCR of the built-in subtitles {s.Describe()}"
                })
                .ToList();
        }

        /// <summary>
        /// The offer an id asks for, made again from the video: only the path, the track number and the searched language
        /// are taken from the id, and the track must be one that would be offered. Null when it wouldn't be.
        /// </summary>
        public static OcrOffer Verified(OcrOffer asked, ProbeResult probe) =>
            For(probe, asked.VideoPath, asked.Language).FirstOrDefault(o => o.StreamIndex == asked.StreamIndex);

        // Made new each time Emby starts: an id is only good for the search it came from.
        private static readonly byte[] Secret = NewSecret();

        private static byte[] NewSecret()
        {
            var secret = new byte[32];
            using (var random = System.Security.Cryptography.RandomNumberGenerator.Create()) random.GetBytes(secret);
            return secret;
        }

        private static string Sign(string text)
        {
            using (var hmac = new System.Security.Cryptography.HMACSHA256(Secret))
                return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }

        // The id Emby hands back when the offer is picked. The path goes last because it may contain '|'. Signed: a search is
        // only made for a video the user may open, so an id made up for another video must not work.
        public string ToId()
        {
            var text = string.Join("|", StreamIndex, Language, TesseractLanguage, IsForced, IsHearingImpaired, VideoPath);
            return Convert.ToBase64String(Encoding.UTF8.GetBytes("2|" + Sign(text) + "|" + text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <exception cref="ArgumentException">Not an id one of this server's searches made since Emby started.</exception>
        public static OcrOffer FromId(string id)
        {
            var base64 = id.Replace('-', '+').Replace('_', '/');
            base64 += new string('=', (4 - base64.Length % 4) % 4);
            var whole = Encoding.UTF8.GetString(Convert.FromBase64String(base64)).Split(new[] { '|' }, 3);
            if (whole.Length != 3 || whole[0] != "2" || !Same(whole[1], Sign(whole[2])))
                throw new ArgumentException("Not a subtitle SubTools offered since Emby started; search again");
            var parts = whole[2].Split(new[] { '|' }, 6);
            if (parts.Length != 6) throw new ArgumentException("Not a SubRemover OCR id: " + id);
            return new OcrOffer
            {
                StreamIndex = int.Parse(parts[0]),
                Language = parts[1],
                TesseractLanguage = parts[2],
                IsForced = bool.Parse(parts[3]),
                IsHearingImpaired = bool.Parse(parts[4]),
                VideoPath = parts[5]
            };
        }

        // Takes as long whether the first or the last letter differs.
        private static bool Same(string a, string b)
        {
            if (a.Length != b.Length) return false;
            var different = 0;
            for (var i = 0; i < a.Length; i++) different |= a[i] ^ b[i];
            return different == 0;
        }
    }
}
