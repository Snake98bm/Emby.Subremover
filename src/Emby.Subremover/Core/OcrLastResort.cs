using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Emby.Subremover.Finder.Core;

namespace Emby.Subremover.Core
{
    /// <summary>Why a picture track isn't turned into text (OCR) in this run.</summary>
    public enum OcrHold
    {
        /// <summary>A real text subtitle file in its language is already next to the video.</summary>
        TextFileThere,

        /// <summary>Find subtitles still has to look for a subtitle in its language; OCR follows if it finds none.</summary>
        WaitingForFind
    }

    /// <summary>What Find subtitles looks for and has given up on, as far as OCR needs to know. One is made per run.</summary>
    public sealed class FindFirstInfo
    {
        /// <summary>The languages Find subtitles looks for.</summary>
        public ISet<string> Wanted { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A text subtitle with no language counts as every language (Find subtitles' own setting).</summary>
        public bool UntaggedCounts { get; set; } = true;

        /// <summary>A picture subtitle counts as having one, so Find subtitles never looks for these videos.</summary>
        public bool PictureCounts { get; set; }

        /// <summary>Whether Find subtitles looks at this video at all (its libraries and path filter).</summary>
        public Func<string, bool> InScope { get; set; } = _ => true;

        /// <summary>Whether Find subtitles has stopped trying this video for now (the Not found tab).</summary>
        public Func<string, bool> GaveUp { get; set; } = _ => false;

        /// <summary>
        /// Whether Find subtitles is in the middle of trying this video: a download of it failed the checks, and it
        /// tries another one in its next run. Such a video waits until it has given up.
        /// </summary>
        public Func<string, bool> Trying { get; set; } = _ => false;

        /// <summary>
        /// When Find subtitles last began a run that went through its whole list (not stopped early by the download
        /// limit). A video that waited since before that and still has no answer isn't one it looks for: OCR goes ahead.
        /// </summary>
        public DateTime? FullPassStartedUtc { get; set; }

        /// <summary>
        /// Whether Find subtitles went through its whole list since the video began to wait, and has nothing going
        /// for it: it doesn't look for this video, so nothing is gained by waiting longer.
        /// </summary>
        public bool PassedOver(string videoPath, DateTime? waitingSinceUtc) =>
            waitingSinceUtc.HasValue && FullPassStartedUtc.HasValue && FullPassStartedUtc.Value > waitingSinceUtc.Value
            && !Trying(videoPath);
    }

    /// <summary>A video whose OCR waits for Find subtitles.</summary>
    public class OcrWaitingVideo
    {
        public List<string> Languages { get; set; } = new List<string>();

        /// <summary>When it began to wait.</summary>
        public DateTime SinceUtc { get; set; }

        /// <summary>
        /// The video file as it is while it waits (after SubTools' own rewrite, if there was one). Another file at the
        /// same path, a better copy say, begins its own wait. Null in a note from before this was kept.
        /// </summary>
        public FileStamp Stamp { get; set; }
    }

    /// <summary>What re-checking a waiting video found.</summary>
    public enum OcrWait
    {
        /// <summary>Find subtitles still has to look.</summary>
        StillWaiting,

        /// <summary>A text subtitle file is there now for every language that waited: no OCR needed.</summary>
        Found,

        /// <summary>Find subtitles found nothing (or doesn't look any more): the video is planned again, and OCR runs.</summary>
        Release
    }

    /// <summary>
    /// "OCR is the last resort": a picture subtitle is only read by OCR when there is no real text subtitle in its
    /// language and Find subtitles has had its turn without finding one. Pure, so it can be tested without Emby.
    /// </summary>
    public static class OcrLastResort
    {
        private static readonly HashSet<string> TextExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".srt", ".ass", ".ssa", ".vtt", ".smi", ".sub"
        };

        // OCR files carry one of these markers ("Movie.pgs.eng.srt").
        private static readonly HashSet<string> OcrMarkers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "pgs", "dvd", "dvb", "xsub" };

        /// <summary>One subtitle file next to a video.</summary>
        public sealed class Sidecar
        {
            public SubtitleTrack Track { get; set; }

            /// <summary>Made by OCR, going by its name.</summary>
            public bool IsOcr { get; set; }
        }

        /// <summary>The names of the files in the video's folder; empty when it can't be listed.</summary>
        public static List<string> FileNamesNextTo(string videoPath)
        {
            try
            {
                var dir = Path.GetDirectoryName(videoPath);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return new List<string>();
                // Every file, filtered later: a search pattern is case-sensitive on Linux.
                return Directory.EnumerateFiles(dir).Select(Path.GetFileName).ToList();
            }
            catch (Exception)
            {
                return new List<string>();
            }
        }

        /// <summary>The text subtitle files among <paramref name="fileNames"/> that belong to the video.</summary>
        public static List<Sidecar> Sidecars(string videoPath, IEnumerable<string> fileNames)
        {
            var name = Path.GetFileNameWithoutExtension(videoPath);
            var all = (fileNames ?? Enumerable.Empty<string>()).ToList();
            var found = new List<Sidecar>();
            foreach (var file in all)
            {
                var ext = Path.GetExtension(file);
                if (!TextExtensions.Contains(ext)) continue;
                var stem = Path.GetFileNameWithoutExtension(file);
                if (!stem.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                if (stem.Length > name.Length && stem[name.Length] != '.') continue;
                // "Movie.eng.sub" with a "Movie.eng.idx" next to it is a picture subtitle (VobSub), not text.
                if (string.Equals(ext, ".sub", StringComparison.OrdinalIgnoreCase)
                    && all.Any(f => string.Equals(f, stem + ".idx", StringComparison.OrdinalIgnoreCase))) continue;
                var suffix = stem.Substring(name.Length);
                found.Add(new Sidecar
                {
                    Track = SubtitleNeeds.FromFileName(suffix),
                    IsOcr = suffix.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries).Any(OcrMarkers.Contains)
                });
            }
            return found;
        }

        /// <summary>
        /// The languages whose picture tracks aren't read by OCR now, and why. Only full (not forced) picture tracks
        /// are held: a forced track only has the foreign lines, and no downloaded subtitle replaces it.
        /// </summary>
        /// <param name="find">What Find subtitles does, or null when it isn't in use: then only files that are there count.</param>
        /// <param name="isMovieOrEpisode">Find subtitles only looks for movies and episodes.</param>
        /// <param name="waitingSinceUtc">When this video began to wait, if it is waiting already.</param>
        public static Dictionary<string, OcrHold> Holds(string videoPath, ProbeResult probe, IEnumerable<string> fileNames, FindFirstInfo find,
            bool isMovieOrEpisode = true, DateTime? waitingSinceUtc = null)
        {
            var holds = new Dictionary<string, OcrHold>(StringComparer.OrdinalIgnoreCase);
            var subtitles = probe.streams.Where(s => s.IsSubtitle).ToList();
            var languages = subtitles.Where(s => SubtitlePlanner.IsPictureCodec(s.codec_name) && !s.IsForced)
                .Select(s => s.Language).Where(l => l != "und").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (languages.Count == 0) return holds;

            var sidecars = Sidecars(videoPath, fileNames);
            foreach (var language in languages.Where(l => HasTextFile(sidecars, l))) holds[language] = OcrHold.TextFileThere;

            if (find == null || !isMovieOrEpisode || find.PictureCounts || !find.InScope(videoPath) || find.GaveUp(videoPath)) return holds;
            // It went through its whole list while this video waited, and said nothing about it: it doesn't look for it.
            if (find.PassedOver(videoPath, waitingSinceUtc)) return holds;

            // What Find subtitles sees: the tracks in the video and every subtitle file next to it, OCR files included.
            var has = subtitles.Select(s => new SubtitleTrack
            {
                Language = s.Language,
                IsText = SubtitlePlanner.IsTextCodec(s.codec_name),
                IsForced = s.IsForced
            }).Concat(sidecars.Select(f => f.Track));
            var missing = new HashSet<string>(SubtitleNeeds.Missing(find.Wanted, has, find.UntaggedCounts).Select(Languages.Normalize),
                StringComparer.OrdinalIgnoreCase);
            foreach (var language in languages.Where(l => !holds.ContainsKey(l) && missing.Contains(l))) holds[language] = OcrHold.WaitingForFind;
            return holds;
        }

        /// <summary>
        /// A look at a video that waited for Find subtitles, without reading the video again: only its folder and what
        /// Find subtitles says about it.
        /// </summary>
        /// <param name="waiting">The languages that waited.</param>
        /// <param name="waitingSinceUtc">When the video began to wait.</param>
        public static OcrWait Recheck(string videoPath, IEnumerable<string> waiting, IEnumerable<string> fileNames, FindFirstInfo find,
            DateTime? waitingSinceUtc = null)
        {
            var sidecars = Sidecars(videoPath, fileNames);
            var left = (waiting ?? Enumerable.Empty<string>()).Where(l => !HasTextFile(sidecars, l)).ToList();
            if (left.Count == 0) return OcrWait.Found;
            if (find == null || find.PictureCounts || !find.InScope(videoPath) || find.GaveUp(videoPath)) return OcrWait.Release;
            if (find.PassedOver(videoPath, waitingSinceUtc)) return OcrWait.Release;

            // No longer looked for: its language was unticked, or a file with no language now counts for it.
            var missing = new HashSet<string>(SubtitleNeeds.Missing(find.Wanted, sidecars.Select(f => f.Track), find.UntaggedCounts).Select(Languages.Normalize),
                StringComparer.OrdinalIgnoreCase);
            return left.All(missing.Contains) ? OcrWait.StillWaiting : OcrWait.Release;
        }

        // A full text subtitle in the language that OCR didn't make.
        private static bool HasTextFile(IEnumerable<Sidecar> sidecars, string language) =>
            sidecars.Any(f => !f.IsOcr && !f.Track.IsForced
                              && string.Equals(Languages.Normalize(f.Track.Language), language, StringComparison.OrdinalIgnoreCase));
    }
}
