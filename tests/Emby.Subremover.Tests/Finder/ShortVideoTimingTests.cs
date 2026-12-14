using Emby.Subremover.Finder.Core;
using Xunit;

namespace SubToolsFinder.Tests;

/// <summary>Short videos (the Pixar shorts) are checked as a whole: fewer lines, no start/middle/end split.</summary>
public class ShortVideoTimingTests
{
    [Fact]
    public void A_short_with_ten_lines_in_sync_is_measured_as_a_whole()
    {
        var cues = Film.Cues(10, 31);
        var speech = Film.Speech(cues);
        Assert.True(SubtitleSync.IsShort(speech));

        var r = SubtitleSync.Measure(speech, cues);

        Assert.Equal(TimingVerdict.InSync, r.Verdict);
        Assert.True(r.Whole);
        Assert.Single(r.PartOffsetsMs);
        Assert.Contains("checked as a whole", r.Describe());
    }

    [Fact]
    public void A_short_with_twenty_lines_or_more_off_by_two_seconds_is_moved()
    {
        var cues = Film.Cues(25, 32);
        var r = SubtitleSync.Measure(Film.Speech(cues), Film.Moved(cues, 2000));

        Assert.True(r.Whole);
        Assert.Equal(TimingVerdict.Shift, r.Verdict);
        Assert.InRange(r.OffsetMs, -2100, -1900);
    }

    [Fact]
    public void A_short_subtitle_for_something_else_is_still_unsure()
    {
        var cues = Film.Cues(12, 33);
        var r = SubtitleSync.Measure(Film.Speech(cues), Film.Cues(12, 77));
        Assert.Equal(TimingVerdict.Unsure, r.Verdict);
    }

    [Fact]
    public void A_feature_film_still_needs_twenty_lines()
    {
        var all = Film.Cues(300, 34);
        var speech = Film.Speech(all);
        Assert.False(SubtitleSync.IsShort(speech));

        var r = SubtitleSync.Measure(speech, all.Take(10).ToList());

        Assert.Equal(TimingVerdict.Unsure, r.Verdict);
        Assert.False(r.Whole);
    }

    [Fact]
    public void The_finder_keeps_a_short_videos_subtitle_with_few_lines()
    {
        var cues = Film.Cues(9, 35);
        var speech = Film.Speech(cues);

        var check = SubtitleCheck.Judge(Film.Srt(cues), "eng", false, (long)(speech.Seconds * 1000), speech, null, new CheckSettings());

        Assert.Equal(CheckVerdict.Keep, check.Verdict);
        Assert.Contains("checked as a whole", check.Reason);
    }

    [Fact]
    public void A_short_with_few_lines_is_not_moved_far_on_a_weak_guess()
    {
        // Fewer than 20 lines: only "about right as it is" counts, so a chance match 7 s away is never taken.
        var cues = Film.Cues(10, 36);
        var r = SubtitleSync.Measure(Film.Speech(cues), Film.Moved(cues, 7000));
        Assert.Equal(TimingVerdict.Unsure, r.Verdict);
    }

    [Fact]
    public void A_whole_films_subtitle_offered_for_a_short_is_rejected()
    {
        var film = Film.Cues(300, 37);
        var shortCues = film.Take(12).ToList();
        var speech = Film.Speech(shortCues);

        var check = SubtitleCheck.Judge(Film.Srt(film), "eng", false, (long)(speech.Seconds * 1000), speech, null, new CheckSettings());

        Assert.Equal(CheckVerdict.Reject, check.Verdict);
        Assert.Contains("longer cut or another video", check.Reason);
    }

    [Fact]
    public void A_short_is_never_moved_ten_seconds_or_more()
    {
        // Like Lifted (+88.5 s) and Knick Knack (-11.6 s): a clear match, but that far off on a short is another cut.
        var cues = Film.Cues(25, 38);
        foreach (var ms in new long[] { 12_000, -30_000, 88_000 })
            Assert.Equal(TimingVerdict.Unsure, SubtitleSync.Measure(Film.Speech(cues), Film.Moved(cues, ms)).Verdict);
    }

    [Fact]
    public void A_shorts_old_timing_rejection_no_longer_blocks_but_other_rejections_do()
    {
        DownloadEntry Old(string result, string reason, int check = 0) =>
            new DownloadEntry { Result = result, Reason = reason, TimingCheck = check };
        const long shortMs = 5 * 60_000, filmMs = 100 * 60_000;
        var timing = Old(DownloadResults.Rejected, "its timing couldn't be confirmed: only 8 lines, too few to measure");

        Assert.False(DownloadRecord.Blocks(timing, shortMs));
        Assert.True(DownloadRecord.Blocks(timing, filmMs));
        Assert.True(DownloadRecord.Blocks(timing, null));
        Assert.True(DownloadRecord.Blocks(Old(DownloadResults.Rejected, "its timing couldn't be confirmed: no clear match", DownloadEntry.ShortsCheck), shortMs));
        Assert.True(DownloadRecord.Blocks(Old(DownloadResults.Rejected, "it's French, not English"), shortMs));
        Assert.True(DownloadRecord.Blocks(Old(DownloadResults.Removed, "its timing drifts"), shortMs));
    }
}
