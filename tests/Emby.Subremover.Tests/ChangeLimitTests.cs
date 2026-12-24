using Emby.Subremover.Core;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Model.Logging;
using Xunit;

namespace Emby.Subremover.Tests;

/// <summary>1.6.3: "Max videos to change per run" holds back changes to video files, not the checking.</summary>
public class ChangeLimitTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("subtools-limit").FullName;
    private readonly string _video;
    private readonly StateStore _store;
    private readonly PluginOptions _options = new PluginOptions { DryRun = false, RemoveTracksTestMode = false };

    public ChangeLimitTests()
    {
        _video = Path.Combine(_folder, "Movie (2020).mkv");
        File.WriteAllText(_video, "video");
        _store = new StateStore(_folder, new TestJsonSerializer());
    }

    public void Dispose() => Directory.Delete(_folder, true);

    private static MediaProcessor Processor(ChangeLimit limit) =>
        new MediaProcessor(null, null, null, null, null, new NullLogger(), null) { Limit = limit };

    private MediaProcessor.Checked NeedsRewrite()
    {
        var plan = new SubtitlePlan();
        plan.Remove.Add(new ProbeStream { codec_type = "subtitle" });
        return new MediaProcessor.Checked { Path = _video, Plan = plan, Stamp = FileStamp.Of(_video) };
    }

    [Fact]
    public void The_limit_is_reached_at_that_many_changed_video_files()
    {
        var limit = new ChangeLimit(2);
        limit.CountChanged();
        limit.CountWaiting();
        Assert.False(limit.Reached);
        limit.CountChanged();
        Assert.True(limit.Reached);
        Assert.False(new ChangeLimit(0, 500).Reached);
        // A continued run counts what was changed before it was interrupted.
        Assert.True(new ChangeLimit(10, 10).Reached);
    }

    [Fact]
    public void Only_a_changed_video_file_counts_not_subtitle_files_saved_next_to_it()
    {
        Assert.True(NeedsRewrite().RewritesVideo);
        var ocrOnly = new SubtitlePlan();
        ocrOnly.Ocr.Add(new OcrJob());
        Assert.True(ocrOnly.HasWork);
        Assert.False(new MediaProcessor.Checked { Plan = ocrOnly }.RewritesVideo);
        Assert.False(MediaProcessor.Checked.Finished(Outcome.NothingToDo).RewritesVideo);
    }

    [Fact]
    public async Task A_video_left_for_later_is_kept_as_it_is_and_not_read_again_while_the_limit_is_reached()
    {
        var processor = Processor(new ChangeLimit(1, 1));
        var state = new SubremoverState();
        Assert.Equal(Outcome.OverLimit, processor.LeaveForLater(NeedsRewrite(), _options, state, _store));
        Assert.Equal("video", File.ReadAllText(_video));
        Assert.DoesNotContain(_video, state.Processed.Keys);

        // Saved, so the next night knows too. The processor has no ffprobe here: reading the video would throw.
        var saved = _store.Load();
        var again = await processor.Check(new Movie { Path = _video }, _options, saved, _store, CancellationToken.None);
        Assert.Equal(Outcome.OverLimit, again.Outcome);

        // With room for changes, or with another file in its place, it is read again.
        await Assert.ThrowsAnyAsync<Exception>(() => Processor(new ChangeLimit(1)).Check(new Movie { Path = _video }, _options, saved, _store, CancellationToken.None));
        File.WriteAllText(_video, "a better copy");
        await Assert.ThrowsAnyAsync<Exception>(() => processor.Check(new Movie { Path = _video }, _options, saved, _store, CancellationToken.None));
    }

    [Fact]
    public void Other_settings_or_a_recheck_forget_which_videos_wait()
    {
        SubremoverState Waiting() => new SubremoverState { SettingsSignature = "a", WaitingForChange = { [_video] = new FileStamp { Size = 1 } } };
        var state = Waiting();
        state.ApplySettingsSignature("a");
        Assert.Single(state.WaitingForChange);
        state.ApplySettingsSignature("b");
        Assert.Empty(state.WaitingForChange);
        state = Waiting();
        state.ForgetEverything();
        Assert.Empty(state.WaitingForChange);
    }

    [Fact]
    public void Test_mode_notes_nothing()
    {
        var state = new SubremoverState();
        var tested = new MediaProcessor.Checked { Outcome = Outcome.WouldChange, Plan = NeedsRewrite().Plan };
        Assert.Equal(Outcome.OverLimit, Processor(new ChangeLimit(1, 1)).LeaveForLater(tested, new PluginOptions(), state, _store));
        Assert.Empty(state.WaitingForChange);
    }
}
