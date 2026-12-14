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
