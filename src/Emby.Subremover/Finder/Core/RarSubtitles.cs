using System;
using System.IO;
using System.Linq;
using SharpCompress.Archives.Rar;
using SharpCompress.Readers;

namespace Emby.Subremover.Finder.Core
{
    /// <summary>
    /// The subtitle out of a RAR archive (SubDL's season packs are often RAR), when "Allow RAR files" is on. Read in
    /// memory only, with checks: nothing is written to disk or run, only plain .srt files are looked at, a name that
    /// climbs out of its folder or is a full path is passed over, an encrypted archive or file is refused, and the
    /// archive may hold at most <see cref="MaxEntries"/> entries. The download itself is already at most 20 MB and the
    /// file read out of it at most 5 MB, whatever the archive says. A multi-part (split) archive is refused.
    /// </summary>
    public static class RarSubtitles
    {
        /// <summary>More entries than this is no subtitle pack.</summary>
        public const int MaxEntries = 500;

        /// <exception cref="UnusableDownloadException">Nothing usable, or the archive fails a check.</exception>
        public static byte[] Pick(byte[] download, int? season, int? episode, bool isEpisode)
        {
            try
            {
                using (var archive = RarArchive.Open(new MemoryStream(download, false), new ReaderOptions { LeaveStreamOpen = false }))
                {
                    if (archive.IsMultipartVolume()) throw new UnusableDownloadException("the RAR archive is split into parts, which isn't supported");
                    var entries = archive.Entries.Take(MaxEntries + 1).ToList();
                    if (entries.Count > MaxEntries) throw new UnusableDownloadException($"the RAR archive has more than {MaxEntries} files, so it isn't a subtitle pack");
                    if (entries.Any(e => e.IsEncrypted)) throw new UnusableDownloadException("the RAR archive is password-protected");

                    var srts = entries
                        .Where(e => !e.IsDirectory && SubtitleContent.PlainArchiveName(e.Key) && e.Size > 0 && e.Size <= ZipSubtitles.MaxSubtitleBytes
                                    && string.Equals(Path.GetExtension(e.Key), ".srt", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (srts.Count == 0)
                    {
                        var other = entries.Where(e => !e.IsDirectory).Select(e => Path.GetExtension(e.Key ?? "")).Where(x => !string.IsNullOrEmpty(x))
                            .Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
                        throw new UnusableDownloadException("the RAR archive has no .srt subtitle" + (other.Count > 0 ? $" (only {string.Join(", ", other)})" : ""));
                    }

                    var chosen = ZipSubtitles.Choose(srts.Select(e => (e.Key, e.Size)).ToList(), season, episode, isEpisode);
                    if (chosen == null)
                        throw new UnusableDownloadException(isEpisode
                            ? $"the RAR archive has {srts.Count} subtitles and none is named for S{season:00}E{episode:00}"
                            : "the RAR archive has no subtitle to use");
                    var entry = srts.First(e => e.Key == chosen);
                    using (var stream = entry.OpenEntryStream())
                        return ZipSubtitles.ReadCapped(stream, "RAR archive");
                }
            }
            catch (UnusableDownloadException) { throw; }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                // A damaged, encrypted-header or otherwise unreadable archive is the subtitle's fault, not the source's.
                throw new UnusableDownloadException("the RAR archive couldn't be read: " + ex.Message);
            }
        }
    }
}
