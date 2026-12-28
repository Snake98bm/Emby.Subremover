using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Emby.Subremover.Core;
using Xunit;

namespace Emby.Subremover.Tests;

/// <summary>ffmpeg is stopped when it hangs, not when it only reads slowly.</summary>
public class StallTests
{
    private static string Srt(int cues) => string.Concat(Enumerable.Range(0, cues).Select(i =>
        $"{i + 1}\n{Clock(i * 4 + 1)} --> {Clock(i * 4 + 3)}\nA line of ordinary dialogue, number {i}\n\n"));

    private static string Clock(int seconds) => TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss") + ",000";

    [Fact]
    public void Reads_of_a_process_are_counted()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) Assert.Skip("Only Windows and Linux count a program's reads");
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(file, new byte[3_000_000]);
            using var me = Process.GetCurrentProcess();
            var before = ProcessReads.Bytes(me);
            File.ReadAllBytes(file);
            Assert.True(ProcessReads.Bytes(me) - before >= 3_000_000);
        }
        finally { File.Delete(file); }
    }

    // Ghostbusters II, Dec 24 2026: the subtitle file stays at 0 bytes until ffmpeg has read the whole video.
    [Fact]
    public async Task A_slow_read_that_has_written_nothing_yet_is_not_stopped()
    {
        var runner = BuiltInTimingTests.Runner();
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("subremover-stall-").FullName;
        try
        {
            var srt = Path.Combine(dir, "in.srt");
            var video = Path.Combine(dir, "film.mkv");
            var output = Path.Combine(dir, "out.srt");
            File.WriteAllText(srt, Srt(500));
            // Noise, so there is enough to read all the way through.
            var made = await runner.RunFfmpeg(new List<string> { "-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i",
                "anoisesrc=d=2000:r=8000", "-i", srt, "-map", "0:a", "-map", "1:s", "-c:a", "pcm_s16le", "-c:s", "srt", video }, ct);
            Assert.True(made.Success, made.StdErr);

            var args = FfmpegArgs.Extract(video, 1, output, true).ToList();
            args.InsertRange(args.IndexOf("-i"), new[] { "-readrate", "200" });
            var clock = Stopwatch.StartNew();
            var result = await runner.RunFfmpeg(args, ct, null, output, TimeSpan.FromSeconds(4));
            Assert.True(result.Success, result.StdErr);
            Assert.True(clock.Elapsed > TimeSpan.FromSeconds(6), $"read in {clock.Elapsed}, too fast to show anything");
            Assert.Equal(500, SrtTimes.Read(File.ReadAllText(output)).Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_read_that_hangs_is_stopped()
    {
        var runner = BuiltInTimingTests.Runner();
        // A server that takes the connection and never sends anything, like a share that stopped answering.
        var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        try
        {
            var output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".srt");
            var input = "tcp://127.0.0.1:" + ((IPEndPoint)server.LocalEndpoint).Port;
            var run = runner.RunFfmpeg(FfmpegArgs.Extract(input, 0, output, true), TestContext.Current.CancellationToken, null, output, TimeSpan.FromSeconds(3));
            Assert.Same(run, await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)));
            var result = await run;
            Assert.False(result.Success);
            Assert.Contains("nothing was read or written", result.StdErr);
        }
        finally { server.Stop(); }
    }
}
