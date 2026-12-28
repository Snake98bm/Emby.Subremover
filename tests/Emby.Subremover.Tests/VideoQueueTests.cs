using Emby.Subremover.Core;
using Xunit;

namespace Emby.Subremover.Tests;

/// <summary>1.6.5: slow audio reads in the other queues never hold up the checking of videos.</summary>
[Collection("Work done")]
public class VideoQueueTests : IDisposable
{
    private readonly List<string> _done = new();
    private readonly List<string> _putOff = new();
    private readonly List<string> _checks = new();
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    public void Dispose() => RunSlots.Current = null;

    // Videos named "change..." need their file changed; the others are only checked.
    private VideoQueue<string, bool> Queue(Func<string, Task>? change = null) => new()
    {
        PathOf = v => v,
        Check = (v, _) =>
        {
            lock (_checks) _checks.Add(v);
            return v.StartsWith("broken") ? throw new IOException("unreadable") : Task.FromResult(v.StartsWith("change"));
        },
        NeedsSlot = c => c,
        PutOff = v => { lock (_done) _putOff.Add(v); },
        Do = async (v, c, failed) =>
        {
            if (c && change != null) await change(v);
            lock (_done) _done.Add(failed == null ? v : v + ": " + failed.Message);
        }
    };

    private async Task Until(Func<bool> reached)
    {
        var end = DateTime.UtcNow + Soon;
        while (true)
        {
            lock (_done) if (reached()) return;
            Assert.True(DateTime.UtcNow < end, "the queue stood still at: " + string.Join(", ", _done));
            await Task.Delay(5);
        }
    }

    [Fact]
    public async Task Seen_live_Find_and_timing_read_for_hours_and_every_video_is_still_checked_and_changed()
    {
        RunSlots.Current = new RunSlots(2);
        // Two long audio reads want a slot each, as on Dec 24.
        using var find = await RunSlots.EnterCurrentForAudio("other1", CancellationToken.None);
        var timing = RunSlots.EnterCurrentForAudio("other2", CancellationToken.None);
        await Queue().Run(new[] { "a", "change1", "b", "change2", "c" }, 4, CancellationToken.None).WaitAsync(Soon);
        Assert.Equal(new[] { "a", "change1", "b", "change2", "c" }, _done);
        Assert.Empty(_putOff);
        Assert.False(timing.IsCompleted);
        find.Dispose();
        (await timing).Dispose();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(1)]    // a single slot, taken by the read
    public async Task A_video_another_queue_is_reading_is_put_off_and_done_when_it_is_free(int heavy)
    {
        RunSlots.Current = new RunSlots(heavy);
        var read = await RunSlots.EnterCurrentForAudio("change1", CancellationToken.None);
        var run = Queue().Run(new[] { "a", "change1", "b", "c" }, 2, CancellationToken.None);
        await Until(() => _done.Count == 3);
        Assert.Equal(new[] { "a", "b", "c" }, _done);
        Assert.Equal(new[] { "change1" }, _putOff);
        Assert.False(run.IsCompleted);

        read.Dispose();
        await run.WaitAsync(Soon);
        Assert.Equal(new[] { "a", "b", "c", "change1" }, _done);
        // Looked at anew before its change.
        Assert.Equal(2, _checks.Count(c => c == "change1"));
        Assert.Equal(0, RunSlots.Current.HeavyRunning);
    }

    [Fact]
    public async Task Changes_never_run_at_the_same_time_and_a_failed_check_is_handed_on()
    {
        var running = 0;
        await Queue(async _ =>
        {
            Assert.Equal(1, Interlocked.Increment(ref running));
            await Task.Delay(5);
            Interlocked.Decrement(ref running);
        }).Run(new[] { "change1", "broken", "change2", "change3" }, 4, CancellationToken.None).WaitAsync(Soon);
        Assert.Equal(new[] { "change1", "broken: unreadable", "change2", "change3" }, _done);
    }

    [Fact]
    public async Task Once_a_share_is_away_no_more_of_its_videos_are_checked()
    {
        var away = false;
        var skipped = 0;
        var last = 0;
        var queue = Queue();
        var count = queue.Do;
        queue.Do = async (v, c, failed) =>
        {
            if (failed != null) away = true;
            await count(v, c, failed);
        };
        queue.Skip = v =>
        {
            if (!away || v.StartsWith("other")) return false;
            skipped++;
            return true;
        };
        queue.Position = n => last = n;
        await queue.Run(new[] { "a", "broken", "b", "c", "other", "d" }, 1, CancellationToken.None).WaitAsync(Soon);
        Assert.Equal(new[] { "a", "broken: unreadable", "other" }, _done);
        Assert.Equal(3, skipped);
        Assert.Equal(5, last);
        Assert.DoesNotContain("b", _checks);
    }

    [Fact]
    public async Task Stopping_ends_the_wait_for_a_put_off_video()
    {
        RunSlots.Current = new RunSlots(1);
        using var read = await RunSlots.EnterCurrentForAudio("x", CancellationToken.None);
        using var stop = new CancellationTokenSource();
        var run = Queue().Run(new[] { "change1", "a" }, 2, stop.Token);
        await Until(() => _done.Count == 1);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Soon));
        Assert.Equal(new[] { "a" }, _done);
    }
}
