using Emby.Subremover.Core;
using Xunit;

namespace Emby.Subremover.Tests;

public class ErrorNotificationTests
{
    [Fact]
    public void Nothing_to_report_sends_nothing()
    {
        var (title, text) = ErrorNotice.Build(new List<(string, string)>(), false, 0, "log.txt");
        Assert.Null(title);
        Assert.Null(text);
    }

    [Fact]
    public void A_failed_video_is_named_with_its_reason()
    {
        var path = Path.Combine("share", "Movies", "Alien (1979)", "Alien.mkv");
        var (title, text) = ErrorNotice.Build(new List<(string, string)> { (path, "ffmpeg couldn't read the file") }, false, 0, "subremover-1.txt");
        Assert.Equal("SubTools: 1 video failed", title);
        Assert.Contains("Alien (1979)/Alien.mkv: ffmpeg couldn't read the file", text);
        Assert.Contains("Errors tab", text);
        Assert.Contains("subremover-1.txt", text);
    }

    [Fact]
    public void Only_the_first_ten_are_listed_and_the_rest_counted()
    {
        var failed = Enumerable.Range(1, 13).Select(i => ($"/m/Movie {i}/movie{i}.mkv", "bad")).ToList();
        var (title, text) = ErrorNotice.Build(failed, false, 2, null);
        Assert.Equal("SubTools: 13 videos failed, 2 skipped for lack of disk space", title);
        Assert.Contains("movie10.mkv", text);
        Assert.DoesNotContain("movie11.mkv", text);
        Assert.Contains("and 3 more", text);
        Assert.Contains("2 videos were left unchanged", text);
    }

    [Fact]
    public void A_whole_run_problem_says_so()
    {
        var failed = Enumerable.Range(1, 30).Select(i => ($"/m/{i}.mkv", "share gone")).ToList();
        var (_, text) = ErrorNotice.Build(failed, true, 0, null);
        Assert.Contains("share, the disk or ffmpeg", text);
    }

    [Fact]
    public void The_event_is_offered_under_plugins()
    {
        var types = new ErrorNotificationTypes().GetNotificationTypes("en-US");
        var t = Assert.Single(types);
        Assert.Equal("plugins", t.CategoryId);
        Assert.Equal("SubTools run had errors", t.Name);
    }

    [Fact]
    public void A_share_that_went_away_is_reported_even_when_no_video_failed()
    {
        var (title, text) = ErrorNotice.Build(new List<(string, string)>(), false, 0, "log.txt", "the library folder X could not be reached any more");
        Assert.Contains("media share went away", title);
        Assert.Contains("library folder X", text);
    }
}
