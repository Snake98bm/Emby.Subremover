using Emby.Subremover.Finder.Core;
using Xunit;

namespace SubToolsFinder.Tests;

public class RequestPacerTests
{
    private static readonly DateTime Start = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Waits_out_a_full_minute_and_sits_out_a_full_hour()
    {
        var now = Start;
        var waited = TimeSpan.Zero;
        var pacer = new RequestPacer("SubSource", 3, 5, () => now, (t, _) => { waited += t; now += t; return Task.CompletedTask; });
        var ct = TestContext.Current.CancellationToken;

        for (var i = 0; i < 3; i++) { await pacer.Take(ct); now += TimeSpan.FromSeconds(1); }
        Assert.Equal(TimeSpan.Zero, waited);
        await pacer.Take(ct);                                   // 4th in the minute: waits until the 1st is a minute old
        Assert.InRange(waited.TotalSeconds, 56, 58);

        await pacer.Take(ct);                                   // 5th in the hour
        var busy = await Assert.ThrowsAsync<SourceBusyException>(() => pacer.Take(ct));
        Assert.Equal(Start + TimeSpan.FromHours(1), busy.UntilUtc);
        Assert.Contains("5 requests set for an hour", busy.Message);
    }

    [Fact]
    public void No_numbers_no_pacer() => Assert.Null(RequestPacer.For("SubDL", 0, 0));

    [Fact]
    public void SubSource_defaults_stay_under_its_limits()
    {
        var o = new Emby.Subremover.Finder.FinderPluginOptions();
        Assert.Equal((55, 1700), (o.SubSourceRequestsPerMinute, o.SubSourceRequestsPerHour));
        Assert.Equal((0, 0, 0, 0, 0, 0), (o.OwnRequestsPerMinute, o.OwnRequestsPerHour, o.SubDlRequestsPerMinute, o.SubDlRequestsPerHour, o.EmbyRequestsPerMinute, o.EmbyRequestsPerHour));
    }
}
