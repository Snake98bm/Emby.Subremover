using Emby.Subremover.Core;
using Xunit;
using static Emby.Subremover.Tests.TestData;

namespace Emby.Subremover.Tests;

/// <summary>
/// Videos whose picture and sound stop before the end their file gives (Dec 21 2026: Ghostbusters II, 6499.5 s given,
/// 3480.2 s there; A Knight's Tale, 7959.1 s given, 7928.9 s there).
/// </summary>
public class DamagedVideoTests
{
    private const string Video = @"\\nas\Emby\Movies\Ghostbusters II (1989)\Ghostbusters II (1989).mkv";
    private static FileStamp Stamp(long size = 1000) => new() { Size = size, LastWriteTicksUtc = 42 };

    private static (ProbeResult Before, ProbeResult After) Lengths(string before, string after)
    {
        var b = Movie(Sub(2, "eng"), Sub(3, "fre"));
        b.format.duration = before;
        var a = Movie(Sub(2, "eng"));
        a.format.duration = after;
        return (b, a);
    }

    [Fact]
    public void A_file_cut_short_by_more_than_a_minute_looks_damaged()
    {
        var (before, after) = Lengths("6499.5", "3480.2");
        var asked = false;
        var reason = RemuxVerifier.Verify(before, after, 1, 1000, 990, _ => { asked = true; return null; });
        Assert.True(asked);
        Assert.Equal("looks damaged (picture and sound stop at 3480.2s of 6499.5s; replace the file)", reason);
        Assert.True(FailedVideos.LooksDamaged(reason));
    }

    [Fact]
    public void A_small_gap_passes_when_the_originals_picture_and_sound_end_there()
    {
        var (before, after) = Lengths("7959.1", "7928.9");
        Assert.Null(RemuxVerifier.Verify(before, after, 1, 1000, 990, _ => true));
        // Also when no subtitle track was removed: the header simply gives more than the file holds.
        Assert.Null(RemuxVerifier.Verify(before, Movie(Sub(2, "eng"), Sub(3, "fre")).With("7928.9"), 0, 1000, 990, _ => true));
    }

    [Fact]
    public void A_small_gap_still_fails_when_it_cant_be_shown_nothing_is_lost()
    {
        var (before, after) = Lengths("7959.1", "7928.9");
        Assert.Equal("duration changed (7959.1s -> 7928.9s)", RemuxVerifier.Verify(before, after, 1, 1000, 990, _ => false));
        Assert.Equal("duration changed (7959.1s -> 7928.9s)", RemuxVerifier.Verify(before, after, 1, 1000, 990, _ => null));
        Assert.Equal("duration changed (7959.1s -> 7928.9s)", RemuxVerifier.Verify(before, after, 1, 1000, 990));
        Assert.False(FailedVideos.LooksDamaged("the rewritten file failed verification (duration changed (7959.1s -> 7928.9s))"));
    }

    [Fact]
    public void A_long_subtitle_tail_still_passes_but_only_with_a_removed_subtitle()
    {
        var (before, after) = Lengths("7200", "7050");
        Assert.Null(RemuxVerifier.Verify(before, after, 1, 1000, 990, _ => true));
        var same = Movie(Sub(2, "eng"), Sub(3, "fre")).With("7050");
        Assert.StartsWith(RemuxVerifier.DamagedReasonStart, RemuxVerifier.Verify(before, same, 0, 1000, 990, _ => true));
    }

    [Fact]
    public void A_longer_file_is_never_called_damaged()
    {
        var (before, after) = Lengths("3600", "3800");
        Assert.Equal("duration changed (3600.0s -> 3800.0s)", RemuxVerifier.Verify(before, after, 1, 1000, 990, _ => true));
    }

    [Fact]
    public void Failures_written_before_this_version_are_read_as_damaged_by_their_numbers()
    {
        Assert.True(FailedVideos.LooksDamaged("the rewritten file failed verification (duration changed (6499.5s -> 3480.2s)); the original was left unchanged"));
        Assert.False(FailedVideos.LooksDamaged("the rewritten file failed verification (duration changed (7959.1s -> 7928.9s)); the original was left unchanged"));
        Assert.False(FailedVideos.LooksDamaged("ffmpeg exit 1: something"));
        Assert.False(FailedVideos.LooksDamaged(null));
    }

    [Fact]
    public void A_damaged_video_is_skipped_after_one_run_until_its_file_changes()
    {
        var state = new SubremoverState();
        FailedVideos.Record(state, Video, Stamp(), "the video looks damaged (picture and sound stop at 3480.2s of 6499.5s; replace the file)", "subremover-1.txt", DateTime.UtcNow);
        Assert.True(FailedVideos.ShouldSkip(state, Video, Stamp(), 2));
        Assert.True(FailedVideos.ShouldSkip(state, Video, Stamp(), 0)); // even with "stop trying" off: no run can fix it
        Assert.False(FailedVideos.ShouldSkip(state, Video, Stamp(2000), 2)); // a new copy is tried
        FailedVideos.Forget(state, Video);
        Assert.False(FailedVideos.ShouldSkip(state, Video, Stamp(), 2));
    }
}

internal static class ProbeLength
{
    public static ProbeResult With(this ProbeResult probe, string duration)
    {
        probe.format.duration = duration;
        return probe;
    }
}
