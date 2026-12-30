using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Subremover.Core;
using MediaBrowser.Model.Logging;
using Xunit;

namespace Emby.Subremover.Tests;

/// <summary>1.7.1: a run waits for a media share that went away, looking every five minutes. The clock is a pretend one.</summary>
public class ShareRetryTests : IDisposable
{
    private readonly string _movies = Directory.CreateTempSubdirectory("shareretry").FullName + Path.DirectorySeparatorChar;
    private readonly string _local = Directory.CreateTempSubdirectory("shareretry").FullName + Path.DirectorySeparatorChar;
    private readonly List<string> _said = new();
    private readonly List<TimeSpan> _waits = new();
    private readonly DateTime _start = new(2026, 12, 30, 11, 12, 0, DateTimeKind.Utc);
    private DateTime _now;
    private Func<TimeSpan, bool> _downAt = _ => false;

    public ShareRetryTests() => _now = _start;

    public void Dispose()
    {
        Directory.Delete(_movies, true);
        Directory.Delete(_local, true);
    }

    // The files on the share are there exactly while it is up, as on a real one.
    private void Sync()
    {
        foreach (var name in new[] { "a.mkv", "b.mkv", "c.mkv" })
            if (_downAt(_now - _start)) File.Delete(_movies + name);
            else File.WriteAllText(_movies + name, "x");
        File.WriteAllText(_local + "d.mkv", "x");
    }

    private ShareWatch Watch(bool waits = true)
    {
        Sync();
        return new ShareWatch(new[] { _movies, _local }, _said.Add, f => f != _movies || !_downAt(_now - _start), waits, () => _now, (time, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            _waits.Add(time);
            _now += time;
            Sync();
            return Task.CompletedTask;
        });
    }

    private static Task<bool> Back(ShareWatch watch, params string[] paths) => watch.WaitUntilBack(paths, NowWorking.Queue.Videos, CancellationToken.None);

    [Fact]
    public async Task Looks_every_five_minutes_until_the_share_is_back()
    {
        _downAt = t => t < TimeSpan.FromMinutes(12);
        var watch = Watch();
        Assert.False(watch.CanReach(_movies + "a.mkv"));
        Assert.True(await Back(watch, _movies + "a.mkv"));
        Assert.Equal(new[] { 5.0, 5, 5 }, _waits.Select(w => w.TotalMinutes));
        Assert.Null(watch.Problem);
        Assert.True(watch.CanReach(_movies + "a.mkv"));
        Assert.Equal(2, _said.Count);
        Assert.Contains("every 5 minutes", _said[0]);
        Assert.Contains("can be reached again", _said[1]);
    }

    [Fact]
    public async Task Gives_up_after_twelve_hours()
    {
        _downAt = _ => true;
        var watch = Watch();
        Assert.False(watch.CanReach(_movies + "a.mkv"));
        Assert.False(await Back(watch, _movies + "a.mkv"));
        Assert.Equal(ShareWatch.GiveUpAfter, _now - _start);
        Assert.NotNull(watch.Problem);
        // Another queue that comes to it later doesn't wait all over again.
        Assert.False(await Back(watch, _movies + "b.mkv"));
        Assert.Equal(ShareWatch.GiveUpAfter, _now - _start);
    }

    [Fact]
    public async Task A_share_that_only_looks_up_is_not_waited_for_without_end()
    {
        var watch = Watch();
        var error = new IOException("The network path was not found.");
        var rounds = 0;
        while (true)
        {
            for (var i = 0; i < ShareWatch.UnreachableInARow; i++) watch.FailedByShare(_movies + i + ".mkv", error);
            if (!await Back(watch, _movies + "a.mkv")) break;
            Assert.True(++rounds < 1000);
            _now += TimeSpan.FromMinutes(1);
        }
    }

    [Fact]
    public async Task A_second_outage_gets_its_own_twelve_hours()
    {
        _downAt = t => t < TimeSpan.FromHours(11) || (t > TimeSpan.FromHours(12) && t < TimeSpan.FromHours(20));
        var watch = Watch();
        Assert.False(watch.CanReach(_movies + "a.mkv"));
        Assert.True(await Back(watch, _movies + "a.mkv"));
        Assert.True(watch.CanReach(_movies + "a.mkv"));
        _now = _start + TimeSpan.FromHours(13);
        Sync();
        Assert.False(watch.CanReach(_movies + "a.mkv"));
        Assert.True(await Back(watch, _movies + "a.mkv"));
    }

    [Fact]
    public void Subtitle_files_of_the_share_come_last_and_other_drives_go_on()
    {
        _downAt = t => t < TimeSpan.FromMinutes(7);
        var watch = Watch();
        var left = 0;
        var got = watch.Reachable(new[] { _movies + "a.mkv", _local + "d.mkv", _movies + "b.mkv" }, CancellationToken.None, () => left++).ToList();
        Assert.Equal(new[] { _local + "d.mkv", _movies + "a.mkv", _movies + "b.mkv" }, got);
        Assert.Equal(0, left);

        _downAt = _ => true;
        Sync();
        got = watch.Reachable(new[] { _movies + "a.mkv", _local + "d.mkv", _movies + "b.mkv" }, CancellationToken.None, () => left++).ToList();
        Assert.Equal(new[] { _local + "d.mkv" }, got);
        Assert.Equal(2, left);
    }

    [Fact]
    public async Task A_video_checked_just_before_the_share_went_away_is_not_taken_for_a_new_copy()
    {
        // Seen in a try-out: the few videos checked ahead were left for the next run as "replaced by a new copy".
        var path = _local + "e.mkv";
        File.WriteAllText(path, "x");
        var processor = new MediaProcessor(null, null, null, null, null, new NullLogger(), null);
        MediaProcessor.Checked Ahead() => new() { Path = path, Plan = new SubtitlePlan(), Stamp = new FileStamp { Size = 1, LastWriteTicksUtc = 5 } };
        var state = new SubremoverState();
        Assert.Equal(Outcome.NothingToDo, await processor.Change(Ahead(), new PluginOptions(), state, null, CancellationToken.None));
        File.Delete(path);
        Assert.Equal(Outcome.Failed, await processor.Change(Ahead(), new PluginOptions(), state, null, CancellationToken.None));
        Assert.Null(state.InProgress);
    }

    [Fact]
    public async Task Stop_ends_the_wait()
    {
        _downAt = _ => true;
        var watch = Watch();
        using var stop = new CancellationTokenSource();
        Assert.False(watch.CanReach(_movies + "a.mkv"));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watch.WaitUntilBack(new[] { _movies + "a.mkv" }, NowWorking.Queue.Videos, stop.Token));
        Assert.Empty(watch.Reachable(new[] { _movies + "a.mkv" }, stop.Token));
    }

    [Fact]
    public async Task A_task_that_does_not_wait_stops_as_before()
    {
        _downAt = _ => true;
        var watch = Watch(waits: false);
        Assert.False(watch.CanReach(_movies + "a.mkv"));
        Assert.False(await Back(watch, _movies + "a.mkv"));
        Assert.Empty(_waits);
        Assert.Contains("left for the next run", Assert.Single(_said));
    }

    [Fact]
    public void A_folder_that_is_gone_for_good_is_not_waited_for()
    {
        Assert.Equal(new[] { "b" }, ShareWatch.WorthWaitingFor(new[] { "a", "b" }, f => f == "b"));
        Assert.Equal(new[] { "a", "b" }, ShareWatch.WorthWaitingFor(new[] { "a", "b" }, _ => false));
    }
}
