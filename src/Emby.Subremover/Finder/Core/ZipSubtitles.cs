using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;

namespace Emby.Subremover.Finder.Core
{
    /// <summary>
    /// The source answered and the file came, but it holds nothing to use (a RAR archive, a season pack without this
    /// episode...). That is the subtitle's fault, not the source's: it doesn't count towards "failed downloads in a row".
    /// </summary>
    public class UnusableDownloadException : IOException
    {
        public UnusableDownloadException(string message) : base(message) { }
    }

    /// <summary>
    /// SubDL and SubSource hand a subtitle over as a zip (or RAR). This takes the one .srt the video needs out of it, in
    /// memory: nothing in the archive is written anywhere or run, a name that is hidden, a full path or climbs out with
    /// ".." is passed over, and what is taken must be subtitle text (<see cref="SubtitleContent"/>). Only .srt is taken,
    /// because that is what SubFinder can check and save.
    /// </summary>
    public static class ZipSubtitles
    {
        /// <summary>No subtitle is this big; a bigger zip or file is something else.</summary>
        public const int MaxZipBytes = 20_000_000;
        public const int MaxSubtitleBytes = 5_000_000;

        private static readonly Regex SeasonEpisode = new Regex(@"(?:^|[^a-z0-9])s(\d{1,2})[ ._-]?e(\d{1,3})(?:[^0-9]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex CrossForm = new Regex(@"(?:^|[^0-9])(\d{1,2})x(\d{2,3})(?:[^0-9]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>True when the bytes start like a zip file ("PK").</summary>
        public static bool IsZip(byte[] bytes) => bytes != null && bytes.Length >= 4 && bytes[0] == (byte)'P' && bytes[1] == (byte)'K';

        /// <summary>True when the bytes start like a RAR file, which isn't supported.</summary>
        public static bool IsRar(byte[] bytes) => bytes != null && bytes.Length >= 4 && bytes[0] == (byte)'R' && bytes[1] == (byte)'a' && bytes[2] == (byte)'r' && bytes[3] == (byte)'!';

        /// <summary>
        /// The subtitle for the video out of a download. A plain .srt (not zipped) is passed through. For an episode,
        /// a zip with several files (a season pack) gives the file named for that episode; one with a single .srt gives
        /// that one. A movie zip with several .srt files gives the biggest one that isn't marked forced.
        /// </summary>
        /// <exception cref="IOException">Nothing usable is in it.</exception>
        /// <param name="allowRar">"Allow RAR files" (Accounts tab): a RAR archive is opened like a zip, with <see cref="RarSubtitles"/>'s checks.</param>
        public static byte[] Pick(byte[] download, int? season, int? episode, bool isEpisode, bool allowRar = false)
        {
            var picked = PickBytes(download, season, episode, isEpisode, allowRar);
            // Whatever the name said: it must really be subtitle text (no program, script or archive dressed as .srt).
            var notText = SubtitleContent.WhyNot(picked);
            if (notText != null) throw new UnusableDownloadException((IsZip(download) || IsRar(download) ? "the subtitle in the archive: " : "the download: ") + notText);
            return picked;
        }

        private static byte[] PickBytes(byte[] download, int? season, int? episode, bool isEpisode, bool allowRar)
        {
            if (download == null || download.Length == 0) throw new IOException("the download was empty");
            if (download.Length > MaxZipBytes) throw new UnusableDownloadException("the download is over 20 MB, so it isn't a subtitle");
            if (IsRar(download))
            {
                if (!allowRar) throw new UnusableDownloadException("the download is a RAR archive, and RAR files aren't allowed (Accounts tab)");
                return RarSubtitles.Pick(download, season, episode, isEpisode);
            }
            if (!IsZip(download))
            {
                if (download.Length > MaxSubtitleBytes) throw new UnusableDownloadException("the file is over 5 MB, so it isn't a subtitle");
                return download;
            }

            using (var zip = new ZipArchive(new MemoryStream(download, false), ZipArchiveMode.Read))
            {
                var srts = zip.Entries
                    .Where(e => e.Length > 0 && e.Length <= MaxSubtitleBytes && string.Equals(Path.GetExtension(e.Name), ".srt", StringComparison.OrdinalIgnoreCase))
                    .Where(e => SubtitleContent.PlainArchiveName(e.FullName))
                    .ToList();
                if (srts.Count == 0)
                {
                    var other = zip.Entries.Select(e => Path.GetExtension(e.Name)).Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    throw new UnusableDownloadException("the zip has no .srt subtitle" + (other.Count > 0 ? $" (only {string.Join(", ", other)})" : ""));
                }

                var chosen = Choose(srts.Select(e => (e.FullName, e.Length)).ToList(), season, episode, isEpisode);
                if (chosen == null)
                    throw new UnusableDownloadException(isEpisode
                        ? $"the zip has {srts.Count} subtitles and none is named for S{season:00}E{episode:00}"
                        : "the zip has no subtitle to use");
                var entry = srts.First(e => e.FullName == chosen);
                using (var stream = entry.Open())
                    return ReadCapped(stream, "zip");
            }
        }

        /// <summary>A file out of an archive, read no further than <see cref="MaxSubtitleBytes"/> whatever the archive says its size is.</summary>
        internal static byte[] ReadCapped(Stream stream, string what)
        {
            using (var memory = new MemoryStream())
            {
                var buffer = new byte[81920];
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    memory.Write(buffer, 0, n);
                    if (memory.Length > MaxSubtitleBytes) throw new UnusableDownloadException($"the subtitle in the {what} is over 5 MB");
                }
                return memory.ToArray();
            }
        }

        /// <summary>Which of the zip's .srt files (name, size) is the video's, or null.</summary>
        internal static string Choose(IList<(string Name, long Size)> srts, int? season, int? episode, bool isEpisode)
        {
            if (srts.Count == 0) return null;
            if (isEpisode)
            {
                if (season.HasValue && episode.HasValue)
                {
                    var named = srts.Where(s => NamesEpisode(s.Name, season.Value, episode.Value)).ToList();
                    if (named.Count > 0) return Best(named);
                }
                // Not named for the episode: only a zip of one file can be taken as it (the timing check still judges it).
                // One whose name says another episode is never it.
                if (srts.Count == 1 && !NamesAnyEpisode(srts[0].Name)) return srts[0].Name;
                return null;
            }
            return Best(srts);
        }

        // Forced (foreign parts only) and SDH copies go last; then the biggest, which has the most lines.
        private static string Best(IEnumerable<(string Name, long Size)> files) =>
            files.OrderBy(f => Regex.IsMatch(f.Name, @"(^|[^a-z])forced([^a-z]|$)", RegexOptions.IgnoreCase) ? 1 : 0)
                 .ThenByDescending(f => f.Size)
                 .Select(f => f.Name)
                 .FirstOrDefault();

        /// <summary>The file name says this season and episode ("S01E02", "s1e2", "1x02").</summary>
        public static bool NamesEpisode(string name, int season, int episode)
        {
            foreach (var (s, e) in EpisodesIn(name))
                if (s == season && e == episode) return true;
            return false;
        }

        public static bool NamesAnyEpisode(string name) => EpisodesIn(name).Any();

        private static IEnumerable<(int Season, int Episode)> EpisodesIn(string name)
        {
            var file = Path.GetFileName(name ?? "");
            foreach (Match m in SeasonEpisode.Matches(file))
                yield return (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
            foreach (Match m in CrossForm.Matches(file))
                yield return (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
        }
    }
}
