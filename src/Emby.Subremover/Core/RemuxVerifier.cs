using System;
using System.Collections.Generic;
using System.Linq;

namespace Emby.Subremover.Core
{
    public static class RemuxVerifier
    {
        public const double DurationToleranceSeconds = 5;

        /// <summary>
        /// A new file shorter than this by more is taken as a damaged original (cut short, or blank for its last part):
        /// a stream copy can only keep what is there, so trying again can't help. It goes on the Damaged files list.
        /// </summary>
        public const double DamagedGapSeconds = 60;

        /// <summary>How the reason for a damaged file starts (the Errors tab sorts those onto the Damaged files list).</summary>
        public const string DamagedReasonStart = "looks damaged";

        /// <returns>null when the new file looks correct, otherwise the reason it was rejected.</returns>
        /// <param name="mediaEndsBy">
        /// Whether the original's video and audio end where the new file ends (its length in seconds): true, false, or null
        /// when that can't be told. A subtitle track can run on past the movie (a last line after the credits), so the
        /// container is longer than the picture and sound; once that track is removed the file is rightly shorter. The same
        /// goes for a file whose header gives a few seconds more than its picture and sound (A Knight's Tale: 30 s). Anything
        /// but a clear true keeps "duration changed" for a gap up to <see cref="DamagedGapSeconds"/>, and "looks damaged"
        /// beyond it.
        /// </param>
        public static string Verify(ProbeResult before, ProbeResult after, int removedSubtitles, long beforeBytes, long afterBytes,
            Func<double, bool?> mediaEndsBy = null)
        {
            if (after == null || after.streams.Count == 0) return "new file has no streams";

            if (after.Count("video") != before.Count("video"))
                return $"video track count changed ({before.Count("video")} -> {after.Count("video")})";

            if (after.Count("audio") != before.Count("audio"))
                return $"audio track count changed ({before.Count("audio")} -> {after.Count("audio")})";

            var expectedSubs = before.Count("subtitle") - removedSubtitles;
            if (after.Count("subtitle") != expectedSubs)
                return $"expected {expectedSubs} subtitle tracks but found {after.Count("subtitle")}";

            var d1 = before.DurationSeconds;
            var d2 = after.DurationSeconds;
            if (d1.HasValue && d2.HasValue)
            {
                // A stream copy keeps the length; a few seconds covers rounding. A percentage would let a
                // 2-hour movie lose over a minute at the end without being noticed.
                if (Math.Abs(d1.Value - d2.Value) > DurationToleranceSeconds)
                {
                    var gap = d1.Value - d2.Value;
                    // Shorter, but the original's picture and sound end there too: nothing is missing. Up to a minute that is
                    // a header giving a little more than the file holds; beyond it, only a removed subtitle running on past
                    // the movie explains it.
                    var nothingLost = gap > 0 && (gap <= DamagedGapSeconds || removedSubtitles > 0)
                                      && mediaEndsBy?.Invoke(d2.Value) == true;
                    if (!nothingLost)
                        // Not damaged when the second look shows the original's own picture and sound go on past the new
                        // end (false): the read failed while the new file was written, an ordinary failure the next run
                        // tries again. ffmpeg runs with -xerror, so a failed read no longer leaves a short file behind.
                        return gap > DamagedGapSeconds && mediaEndsBy?.Invoke(d2.Value) != false
                            ? $"{DamagedReasonStart} (picture and sound stop at {d2:F1}s of {d1:F1}s; replace the file)"
                            : $"duration changed ({d1:F1}s -> {d2:F1}s)";
                }
            }

            if (afterBytes < beforeBytes / 2)
                return $"new file is less than half the original size ({beforeBytes} -> {afterBytes} bytes)";

            return null;
        }

        /// <summary>
        /// ffprobe arguments that list the packets from a little before <paramref name="newEndSeconds"/> (from the keyframe
        /// before it) for a minute: "stream index,pts time" lines.
        /// </summary>
        public static IList<string> PacketsFromArgs(string input, double newEndSeconds) => new List<string>
        {
            "-v", "error", "-read_intervals",
            Math.Max(0, newEndSeconds - 2 * DurationToleranceSeconds).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "%+60",
            "-show_entries", "packet=stream_index,pts_time", "-of", "csv=p=0", input
        };

        /// <summary>
        /// Whether the original's video and audio (<paramref name="mediaIndexes"/>) end where the new file ends, from
        /// <see cref="PacketsFromArgs"/>'s output. Fails closed: true only when ffprobe said nothing on stderr, listed
        /// video or audio packets, none of them later than the new end (plus the tolerance), and the last of them within
        /// the tolerance of it. A damaged file (no packets, read errors) or a gap before the new end is false or null.
        /// </summary>
        public static bool? MediaEndsBy(string csv, string stderr, ISet<int> mediaIndexes, double newEndSeconds)
        {
            if (!string.IsNullOrWhiteSpace(stderr)) return null;
            double? last = null;
            foreach (var line in (csv ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(',');
                if (parts.Length < 2 || !int.TryParse(parts[0], out var index) || !mediaIndexes.Contains(index)) continue;
                if (!double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t)) continue;
                if (last == null || t > last) last = t;
            }
            if (last == null) return null;
            if (last.Value > newEndSeconds + DurationToleranceSeconds) return false;
            return last.Value >= newEndSeconds - DurationToleranceSeconds;
        }

        /// <summary>The last video or audio packet time in <see cref="PacketsFromArgs"/>' output; no packets gives null.</summary>
        public static double? LastMediaPacket(string csv, ISet<int> mediaIndexes)
        {
            double? last = null;
            foreach (var line in (csv ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(',');
                if (parts.Length < 2 || !int.TryParse(parts[0], out var index) || !mediaIndexes.Contains(index)) continue;
                if (!double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t)) continue;
                if (last == null || t > last) last = t;
            }
            return last;
        }

        /// <summary>
        /// Whether the original and the new file end alike near one point: both have no video or audio there (a subtitle
        /// that is kept runs on past the picture in both), or their last such packets are within the tolerance. Null when
        /// either couldn't be read.
        /// </summary>
        public static bool? SameTail(bool originalRead, double? originalLast, bool newRead, double? newLast)
        {
            if (!originalRead || !newRead) return null;
            if (originalLast == null && newLast == null) return true;
            if (originalLast == null || newLast == null) return false;
            return Math.Abs(originalLast.Value - newLast.Value) <= DurationToleranceSeconds;
        }

        /// <summary>
        /// A problem when the new file's picture and sound don't reach the length its header gives (a read from the share
        /// failed while it was written and the header was written first) and the original doesn't end that way too.
        /// </summary>
        public static string CheckNewFileWhole(double? newLength, bool newRead, double? newLast, Func<bool?> sameAsOriginal)
        {
            if (!newLength.HasValue) return null;
            if (!newRead) return "the end of the new file couldn't be read";
            if (newLast.HasValue && Math.Abs(newLast.Value - newLength.Value) <= DurationToleranceSeconds) return null;
            return sameAsOriginal?.Invoke() == true
                ? null
                : $"the new file's picture and sound stop before its end ({(newLast.HasValue ? newLast.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "s" : "none near the end")} of {newLength.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)}s); a read may have failed while it was written";
        }

        /// <summary>Kinds of side data (Dolby Vision's "DOVI configuration record") a rewrite must keep on a video track.</summary>
        public static readonly string[] KeptSideData = { "DOVI configuration record" };

        /// <returns>A problem when a video track of the original carries side data in <see cref="KeptSideData"/> that the new file lost.</returns>
        public static string CheckSideData(ProbeResult before, ProbeResult after, IEnumerable<int> removedIndexes)
        {
            var removed = (removedIndexes ?? Enumerable.Empty<int>()).ToList();
            foreach (var stream in before.streams.Where(s => s.codec_type == "video"))
            {
                foreach (var kind in KeptSideData.Where(stream.HasSideData))
                {
                    var outIndex = FfmpegArgs.OutputIndex(stream.index, removed);
                    var now = after.streams.FirstOrDefault(s => s.index == outIndex);
                    if (now == null || !now.HasSideData(kind))
                        return $"the picture track #{outIndex} lost its {kind} (Dolby Vision)";
                }
            }
            return null;
        }

        /// <summary>
        /// Compares every kept track of the original with the new file, in kind and codec, the cover-picture mark, and the
        /// number of data tracks, so a cover turned into a picture track or an extra junk track is noticed. Tracks ffmpeg
        /// writes anew (MP4 chapter text, timecode) count as data tracks on both sides.
        /// </summary>
        public static string CheckTracks(ProbeResult before, ProbeResult after, IEnumerable<int> removedIndexes)
        {
            var removed = new HashSet<int>(removedIndexes ?? Enumerable.Empty<int>());
            string Key(ProbeStream s) => $"{s.codec_type}/{(s.codec_type == "data" ? "data" : s.codec_name)}{(s.IsAttachedPicture ? " (cover picture)" : "")}";
            var was = before.streams.Where(s => !removed.Contains(s.index)).Select(Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
            var now = after.streams.Select(Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
            if (was.SequenceEqual(now)) return null;
            var gone = was.ToList();
            foreach (var k in now) gone.Remove(k);
            var added = now.ToList();
            foreach (var k in was) added.Remove(k);
            return "the tracks changed beyond the subtitles" + (gone.Count > 0 ? "; lost: " + string.Join(", ", gone) : "") +
                   (added.Count > 0 ? "; new: " + string.Join(", ", added) : "");
        }

        /// <returns>A problem unless every stream in <paramref name="languages"/> (by output index) has that language.</returns>
        public static string CheckLanguages(ProbeResult after, IDictionary<int, string> languages)
        {
            foreach (var expected in languages)
            {
                var stream = after.streams.FirstOrDefault(s => s.index == expected.Key);
                if (stream == null || !string.Equals(stream.Language, expected.Value, StringComparison.OrdinalIgnoreCase))
                    return $"expected stream #{expected.Key} to have language {expected.Value} but found {stream?.Language ?? "no stream"}";
            }
            return null;
        }

        /// <returns>A problem if any of the streams (by output index) is still flagged default.</returns>
        public static string CheckNotDefault(ProbeResult after, IEnumerable<int> outputIndexes)
        {
            var still = outputIndexes.Where(i => after.streams.Any(s => s.index == i && s.Disposition("default"))).ToList();
            return still.Count == 0 ? null : $"expected #{string.Join(", #", still)} to lose the default flag";
        }

        /// <returns>A problem unless the subtitle at <paramref name="outputIndex"/> is the only one flagged default.</returns>
        public static string CheckDefault(ProbeResult after, int outputIndex)
        {
            var flagged = after.streams.Where(s => s.IsSubtitle && s.Disposition("default")).Select(s => s.index).ToList();
            return flagged.Count == 1 && flagged[0] == outputIndex
                ? null
                : $"expected only subtitle #{outputIndex} to be default but found {(flagged.Count == 0 ? "none" : "#" + string.Join(", #", flagged))}";
        }
    }
}
