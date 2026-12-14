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
