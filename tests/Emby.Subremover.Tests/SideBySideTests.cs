using System.Collections.Concurrent;
using Emby.Subremover.Core;
using Emby.Subremover.ScheduledTasks;
using Xunit;

namespace Emby.Subremover.Tests;

/// <summary>SubTools 1.5: the run's steps as three queues side by side, sharing one lock per video and the heavy NAS slots.</summary>
public class SideBySideTests
{
    [Fact]
    public void Side_by_side_is_on_by_default_with_two_heavy_jobs()
    {
        var options = new PluginOptions();
        Assert.True(options.RunStepsSideBySide);
        Assert.Equal(2, options.HeavyNasJobsAtOnce);
        var run = SettingsLayout.Tabs.Single(t => t.Id == SettingsTabId.Run).Entries.Select(e => e.Item2).ToList();
        Assert.Contains(nameof(PluginOptions.RunStepsSideBySide), run);
        Assert.Contains(nameof(PluginOptions.HeavyNasJobsAtOnce), run);
    }

    [Fact]
    public async Task Two_queues_never_work_on_the_same_video_at_once()
    {
        var slots = new RunSlots(4);
        var first = await slots.Enter("/m/a.mkv", false, CancellationToken.None);
        var second = slots.Enter("/M/A.MKV", false, CancellationToken.None);
        await Task.Delay(50);
        Assert.False(second.IsCompleted);
        // Another video goes ahead meanwhile.
        using (await slots.Enter("/m/b.mkv", false, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5))) { }
        first.Dispose();
        (await second.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
    }

    [Fact]
    public async Task Heavy_jobs_are_capped_across_queues_but_light_ones_are_not()
    {
        var slots = new RunSlots(2);
        var a = await slots.Enter("/m/a.mkv", true, CancellationToken.None);
        var b = await slots.Enter("/m/b.mkv", true, CancellationToken.None);
        Assert.Equal(2, slots.HeavyRunning);
        var c = slots.Enter("/m/c.mkv", true, CancellationToken.None);
        await Task.Delay(50);
        Assert.False(c.IsCompleted);
        // A light job (writing a found subtitle) doesn't wait for a heavy slot.
        using (await slots.Enter("/m/d.mkv", false, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5))) { }
        a.Dispose();
        var third = await c.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, slots.HeavyRunning);
        third.Dispose();
        b.Dispose();
        Assert.Equal(0, slots.HeavyRunning);
        // Disposing twice gives nothing back twice.
        b.Dispose();
        Assert.Equal(0, slots.HeavyRunning);
    }

    [Fact]
    public async Task A_stopped_wait_for_a_heavy_slot_lets_go_of_the_video()
    {
        var slots = new RunSlots(1);
        var busy = await slots.Enter("/m/a.mkv", true, CancellationToken.None);
        using var cts = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slots.Enter("/m/b.mkv", true, cts.Token));
        busy.Dispose();
        // b's lock was given back: it can be taken again at once.
        using (await slots.Enter("/m/b.mkv", true, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5))) { }
    }

    [Fact]
    public async Task Outside_a_side_by_side_run_nothing_waits()
    {
        Assert.Null(RunSlots.Current);
        using var a = await RunSlots.EnterCurrent("/m/a.mkv", true, CancellationToken.None);
        using var b = await RunSlots.EnterCurrent("/m/a.mkv", true, CancellationToken.None);
    }

    [Fact]
    public void Ads_hand_each_video_to_timing_only_once_they_are_through_with_it()
    {
        var next = new BlockingCollection<string>();
        var passed = new List<int>();
        foreach (var video in RemoveSubtitlesTask.PassOn(new[] { "a", "b", "c" }, next))
        {
            // While "ads" works on a video, timing hasn't got it yet.
            Assert.DoesNotContain(video, next);
            passed.Add(next.Count);
        }
        Assert.Equal(new[] { 0, 1, 2 }, passed);
        Assert.Equal(new[] { "a", "b", "c" }, next.ToArray());
    }

    [Fact]
    public async Task Timing_leaves_a_heavy_slot_free_until_every_video_is_checked()
    {
        var slots = new RunSlots(2);
        var reading = await slots.EnterForAudio("/m/a.mkv", CancellationToken.None);
        var second = slots.EnterForAudio("/m/b.mkv", CancellationToken.None);
        Assert.False(second.IsCompleted);
        // The video queue gets its slot at once, though timing is still reading and another video waits for timing.
        var change = slots.Enter("/m/b.mkv", true, CancellationToken.None);
        Assert.True(change.IsCompleted);
        (await change).Dispose();
        Assert.False(second.IsCompleted);

        slots.VideosDone();
        slots.VideosDone();
        using (await second) Assert.Equal(2, slots.HeavyRunning);
        reading.Dispose();
        reading.Dispose();
        Assert.Equal(0, slots.HeavyRunning);
    }

    [Fact]
    public async Task With_one_heavy_slot_timing_still_gets_it()
    {
        var slots = new RunSlots(1);
        using (await slots.EnterForAudio("/m/a.mkv", CancellationToken.None)) Assert.Equal(1, slots.HeavyRunning);
        slots.VideosDone();
        Assert.Equal(0, slots.HeavyRunning);
    }

    [Fact]
    public async Task The_video_queue_never_waits_for_a_video_or_a_slot_in_use()
    {
        var slots = new RunSlots(2);
        // Find subtitles reads one video, timing wants another: one of them, and a slot stays free.
        var find = await slots.EnterForAudio("/m/a.mkv", CancellationToken.None);
        var timing = slots.EnterForAudio("/m/b.mkv", CancellationToken.None);
        Assert.False(timing.IsCompleted);
        Assert.Null(slots.TryEnter("/m/a.mkv"));
        // A failed try holds nothing.
        Assert.Equal(1, slots.HeavyRunning);
        using (var change = slots.TryEnter("/m/c.mkv"))
        {
            Assert.NotNull(change);
            Assert.Null(slots.TryEnter("/m/d.mkv"));
        }
        using (var d = slots.TryEnter("/m/d.mkv")) Assert.NotNull(d);
        find.Dispose();
        (await timing).Dispose();
        using (var a = slots.TryEnter("/m/a.mkv")) Assert.NotNull(a);
        Assert.Equal(0, slots.HeavyRunning);
        Assert.NotNull(RunSlots.TryEnterCurrent("/m/a.mkv"));
    }

    [Fact]
    public void The_status_line_shows_every_queue()
    {
        var lanes = new RunLanes { Find = "Find subtitles 40%", Videos = RunLanes.VideosChecked(187, 6919, new ChangeLimit(10, 4), false), FilesOn = true };
        lanes.FileQueued();
        lanes.FileQueued();
        lanes.FileDone();
        Assert.Equal("Find subtitles 40% · Videos checked: 187 of 6,919, 4 changed (at most 10 per run) · Subtitle files checked: 1 of 2 videos", lanes.Describe());
        Assert.Equal("Videos checked: 5 of 800, 0 would change", RunLanes.VideosChecked(5, 800, new ChangeLimit(0), true));
        Assert.Equal("Videos checked: 900 of 6,919, 10 changed (the most for one run; still checking, 23 left for later runs)",
            RunLanes.VideosChecked(900, 6919, new ChangeLimit(10, 10, 23), false));
        Assert.Null(new RunLanes().Describe());
    }
}
