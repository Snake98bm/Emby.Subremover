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
