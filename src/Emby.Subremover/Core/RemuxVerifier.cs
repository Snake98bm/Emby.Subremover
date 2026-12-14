using System;
using System.Collections.Generic;
using System.Linq;

namespace Emby.Subremover.Core
{
    public static class RemuxVerifier
    {
        public const double DurationToleranceSeconds = 5;

        /// <returns>null when the new file looks correct, otherwise the reason it was rejected.</returns>
        /// <param name="mediaEndsBy">
        /// Whether the original's video and audio end where the new file ends (its length in seconds): true, false, or null
        /// when that can't be told. A subtitle track can run on past the movie (a last line after the credits), so the
        /// container is longer than the picture and sound; once that track is removed the file is rightly shorter. Anything
        /// but a clear true keeps "duration changed".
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
                    // Shorter only because a removed subtitle ran past the end: nothing of the picture or sound is missing.
                    var subtitleTail = d2.Value < d1.Value && removedSubtitles > 0
                                       && mediaEndsBy?.Invoke(d2.Value) == true;
                    if (!subtitleTail) return $"duration changed ({d1:F1}s -> {d2:F1}s)";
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
