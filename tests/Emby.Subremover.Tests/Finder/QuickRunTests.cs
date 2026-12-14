using Emby.Subremover.Finder;
using Emby.Subremover.Finder.Core;
using Emby.Subremover.Finder.ScheduledTasks;
using Xunit;

namespace SubToolsFinder.Tests;

// "Find subtitles now": straight to the videos that need a download, by what Emby knows of their subtitles.
public class QuickRunTests
{
    private static readonly string[] English = { "eng" };
    private static readonly FinderPluginOptions Options = new FinderPluginOptions();

    private static SubtitleTrack Text(string language) => new SubtitleTrack { Language = language, IsText = true };

    [Fact]
    public void A_video_emby_lists_with_the_language_is_left_out()
    {
        Assert.False(FindSubtitlesTask.QuickMayNeed("/m/a.mkv", new[] { Text("eng") }, English, Options, null, null));
    }

    [Fact]
    public void A_video_without_it_stays_in()
    {
        Assert.True(FindSubtitlesTask.QuickMayNeed("/m/a.mkv", new SubtitleTrack[0], English, Options, null, null));
        Assert.True(FindSubtitlesTask.QuickMayNeed("/m/a.mkv", new[] { Text("fre") }, English, Options, null, null));
    }

    [Fact]
    public void Marked_not_found_and_unknown_videos_stay_in()
    {
        var has = new[] { Text("eng") };
        Assert.True(FindSubtitlesTask.QuickMayNeed("/m/a.mkv", has, English, Options, new[] { "/m/a.mkv" }, null));
        Assert.True(FindSubtitlesTask.QuickMayNeed("/m/a.mkv", has, English, Options, null, new[] { "/m/a.mkv" }));
        Assert.True(FindSubtitlesTask.QuickMayNeed("/m/a.mkv", null, English, Options, null, null));
    }
}

// A kept subtitle carries its video's own lines from the run log.
public class CapturedLinesTests
{
    [Fact]
    public void Only_the_lines_between_start_and_stop_are_collected()
    {
        var dir = Path.Combine(Path.GetTempPath(), "subtools-capture-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var log = new Emby.Subremover.Finder.RunLog(dir, "subfinder", new MediaBrowser.Model.Logging.NullLogger());
            log.Info("before");
            Assert.Null(log.Captured());
            log.StartCapture();
            log.Info("searching {0}", "Movie (2000)");
            log.Info("kept");
            var lines = log.Captured();
            log.StopCapture();
            log.Info("after");
            Assert.Equal(2, lines.Count);
            Assert.EndsWith("searching Movie (2000)", lines[0]);
            Assert.Null(log.Captured());
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}

// "What's been going on": many videos done in one go fold into one line.
public class HistoryFoldTests
{
    [Fact]
    public void A_bulk_clear_becomes_one_line_and_single_lines_stay()
    {
        var lines = new List<string>();
        for (var i = 0; i < 40; i++) lines.Add($"2026-12-14 14:34:50  FORGOTTEN \\\\nas\\Movies\\M{i}\\M{i}.mkv: failures forgotten; the next run tries it again");
        lines.Add("2026-12-14 03:10:00  FAILED   \\\\nas\\Movies\\Alien\\Alien.mkv: output shorter than the original");
        lines.Add("2026-12-14 03:09:00  FAILED   \\\\nas\\Movies\\Other\\Other.mkv: output shorter than the original");
        var folded = EventLog.Fold(lines).ToList();
        Assert.Equal(3, folded.Count);
        Assert.Contains("40 videos (all at once): failures forgotten", folded[0]);
        Assert.Contains("Alien.mkv", folded[1]);
    }
}

// A removed subtitle that ran past the end of the movie makes the file shorter: not a damaged copy.
public class SubtitleTailTests
{
    private static Emby.Subremover.Core.ProbeResult Probe(double seconds, int subs) => new()
    {
        format = new Emby.Subremover.Core.ProbeFormat { duration = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        streams = new[] { new Emby.Subremover.Core.ProbeStream { index = 0, codec_type = "video" }, new Emby.Subremover.Core.ProbeStream { index = 1, codec_type = "audio" } }
            .Concat(Enumerable.Range(0, subs).Select(i => new Emby.Subremover.Core.ProbeStream { index = 2 + i, codec_type = "subtitle" })).ToList()
    };

    [Fact]
    public void Shorter_by_a_subtitle_tail_passes_and_real_truncation_fails()
    {
        var before = Probe(6994.1, 2);
        var after = Probe(6950.3, 1);
        Assert.Contains("duration changed", Emby.Subremover.Core.RemuxVerifier.Verify(before, after, 1, 100, 100));
        Assert.Null(Emby.Subremover.Core.RemuxVerifier.Verify(before, after, 1, 100, 100, t => true));
        Assert.Contains("duration changed", Emby.Subremover.Core.RemuxVerifier.Verify(before, after, 1, 100, 100, t => false));
        Assert.Contains("duration changed", Emby.Subremover.Core.RemuxVerifier.Verify(before, after, 1, 100, 100, t => null));
    }

    [Fact]
    public void Packets_after_the_time_of_video_or_audio_mean_the_media_goes_on()
    {
        var media = new HashSet<int> { 0, 1 };
        // Alien: last audio 6950.29, the new file 6950.3 long; the Greek subtitle (stream 2) goes on to 6994.
        Assert.True(Emby.Subremover.Core.RemuxVerifier.MediaEndsBy("0,6949.448\n1,6950.29\n2,6994.0\n", "", media, 6950.3));
        // Picture goes on past the new end: really cut short.
        Assert.False(Emby.Subremover.Core.RemuxVerifier.MediaEndsBy("0,3480.0\n0,3495.04\n", "", media, 3480.2));
        // Fails closed: nothing listed (Ghostbusters II), read errors, or the picture stops long before the new end.
        Assert.Null(Emby.Subremover.Core.RemuxVerifier.MediaEndsBy("", "", media, 3480.2));
        Assert.Null(Emby.Subremover.Core.RemuxVerifier.MediaEndsBy("2,3479.0\n", "", media, 3480.2));
        Assert.Null(Emby.Subremover.Core.RemuxVerifier.MediaEndsBy("0,3478.0\n", "0x00 at pos 14918069656 invalid as first byte of an EBML number", media, 3480.2));
        Assert.False(Emby.Subremover.Core.RemuxVerifier.MediaEndsBy("0,3410.0\n1,3412.5\n", "", media, 3480.2));
    }
}
