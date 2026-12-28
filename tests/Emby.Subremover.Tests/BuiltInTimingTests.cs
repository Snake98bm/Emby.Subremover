using System.Security.Cryptography;
using Emby.Subremover.Core;
using MediaBrowser.Model.Logging;
using Xunit;
using static Emby.Subremover.Tests.SubtitleTimingTests;

namespace Emby.Subremover.Tests;

public class BuiltInTimingTests
{
    [Fact]
    public void Ffprobes_flat_list_of_subtitle_tracks_is_read()
    {
        const string flat = "streams.stream.0.index=2\n" +
                            "streams.stream.0.codec_name=\"subrip\"\n" +
                            "streams.stream.0.disposition.default=1\n" +
                            "streams.stream.0.disposition.forced=0\n" +
                            "streams.stream.0.disposition.hearing_impaired=0\n" +
                            "streams.stream.0.tags.language=\"eng\"\n" +
                            "streams.stream.1.index=3\n" +
                            "streams.stream.1.codec_name=\"hdmv_pgs_subtitle\"\n" +
                            "streams.stream.1.tags.language=\"spa\"\n" +
                            "streams.stream.1.tags.title=\"Spanish \\\"SDH\\\"\"\n" +
                            "streams.stream.2.index=4\r\n" +
                            "streams.stream.2.codec_name=\"ass\"\r\n" +
                            "streams.stream.2.disposition.forced=1\r\n";
        var tracks = BuiltInTracks.Parse(flat);
        Assert.Equal(3, tracks.Count);
        Assert.Equal((2, "subrip", "eng", true, true, (string)null), (tracks[0].Index, tracks[0].Codec, tracks[0].Language, tracks[0].Default, tracks[0].IsText, tracks[0].Special));
        Assert.Equal("Spanish \"SDH\"", tracks[1].Title);
        Assert.False(tracks[1].IsText);
        Assert.Equal("SDH", tracks[1].Special);
        Assert.Equal("und", tracks[2].Language);
        Assert.Equal("forced", tracks[2].Special);
        Assert.True(tracks[2].IsText);
    }

    [Fact]
    public void Commentary_in_a_track_title_is_seen()
    {
        Assert.Equal("commentary", SubtitleTimingFiles.SpecialOfTitle("Director's Commentary"));
        Assert.Equal("SDH", SubtitleTimingFiles.SpecialOfTitle("English (SDH)"));
        Assert.Null(SubtitleTimingFiles.SpecialOfTitle("English"));
    }

    [Fact]
    public void The_corrected_copy_takes_a_free_name()
    {
        var video = Path.Combine("lib", "Movie (2016)", "Movie (2016).mkv");
        var track = new BuiltInTrack { Index = 3, Codec = "subrip", Language = "eng", HearingImpaired = true };
        var plain = Path.Combine("lib", "Movie (2016)", "Movie (2016).eng.sdh.srt");
        var second = Path.Combine("lib", "Movie (2016)", "Movie (2016).eng.sdh.track3.srt");
        Assert.Equal(plain, BuiltInTracks.CorrectedPath(video, track, _ => false));
        Assert.Equal(second, BuiltInTracks.CorrectedPath(video, track, p => p == plain));
        Assert.Null(BuiltInTracks.CorrectedPath(video, track, _ => true));
        // Its own earlier copy may be written over.
        Assert.Equal(plain, BuiltInTracks.CorrectedPath(video, track, _ => true, plain));
    }

    [Fact]
    public void The_list_shows_what_needs_a_look()
    {
        var videos = new List<BuiltInVideoRecord>
        {
            new() { VideoPath = "/m/Good.mkv", Tracks = { new BuiltInTrackRecord { Index = 2, Language = "eng", Codec = "subrip", Status = BuiltInStatus.Good } } },
            new() { VideoPath = "/m/Fixed.mkv", Tracks = { new BuiltInTrackRecord { Index = 2, Language = "eng", Codec = "subrip", Status = BuiltInStatus.Fixed, OffMs = 2300, File = "/m/Fixed.eng.srt" } } },
            new() { VideoPath = "/m/Drifts.mkv", Tracks = { new BuiltInTrackRecord { Index = 2, Language = "eng", Codec = "subrip", Status = BuiltInStatus.Drifts } } },
        };
        var problems = BuiltInTimingReport.Build(videos, "problems");
        Assert.Equal((3, 1, 1, 1), (problems.Tracks, problems.Good, problems.Fixed, problems.Off));
        Assert.Equal(new[] { "Drifts.mkv" }, problems.Items.Select(i => i.File));
        Assert.Equal(new[] { "Drifts.mkv", "Fixed.mkv" }, BuiltInTimingReport.Build(videos, "off").Items.Select(i => i.File));
        Assert.Equal(3, BuiltInTimingReport.Build(videos, "all").Items.Count);
        Assert.Equal("Was off by +2.30 s; corrected copy: Fixed.eng.srt", BuiltInTimingReport.Text(videos[1].Tracks[0]));
    }

    [Fact]
    public void The_record_is_saved_and_read_back()
    {
        var dir = Directory.CreateTempSubdirectory("subremover-builtin-").FullName;
        try
        {
            var json = new TestJsonSerializer();
            var stamp = new FileStamp { Size = 10, LastWriteTicksUtc = 20 };
            var store = new BuiltInTimingStore(dir, json);
            store.Put(new BuiltInVideoRecord { VideoPath = "/m/A.mkv", VideoStamp = stamp, Version = BuiltInTimingStore.Version,
                Tracks = { new BuiltInTrackRecord { Index = 2, Status = BuiltInStatus.WouldFix } } });
            store.Save();
            var again = new BuiltInTimingStore(dir, json);
            Assert.Equal(BuiltInStatus.WouldFix, again.Get("/m/A.mkv").Tracks.Single().Status);
            Assert.False(again.NeedsCheck("/m/A.mkv", stamp, fixing: false));
            Assert.True(again.NeedsCheck("/m/A.mkv", stamp, fixing: true));   // found off by a scan run: Fix measures it again
            Assert.True(again.NeedsCheck("/m/A.mkv", new FileStamp { Size = 11, LastWriteTicksUtc = 20 }, fixing: false));
            again.KeepOnly(new[] { "/m/B.mkv" });
            Assert.Empty(again.All());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_track_that_couldnt_be_read_is_tried_again_but_not_for_ever()
    {
        // A share that was away for one run must not leave the track as "couldn't be checked" until the video changes.
        var stamp = new FileStamp { Size = 10, LastWriteTicksUtc = 20 };
        var store = new BuiltInTimingStore(null, null);
        BuiltInVideoRecord Failed(int runs) => new BuiltInVideoRecord
        {
            VideoPath = "/m/A.mkv", VideoStamp = stamp, Version = BuiltInTimingStore.Version, FailedRuns = runs,
            Tracks = { new BuiltInTrackRecord { Index = 2, Status = BuiltInStatus.Failed } }
        };
        store.Put(Failed(1));
        Assert.True(store.NeedsCheck("/m/A.mkv", stamp, fixing: false));
        Assert.True(store.NeedsCheck("/m/A.mkv", stamp, fixing: true));
        store.Put(Failed(BuiltInTimingStore.MaxFailedRuns));
        Assert.False(store.NeedsCheck("/m/A.mkv", stamp, fixing: true));
    }

    [Fact]
    public void A_record_that_cant_be_read_or_saved_is_said()
    {
        var dir = Directory.CreateTempSubdirectory("subremover-builtin-").FullName;
        try
        {
            var json = new TestJsonSerializer();
            File.WriteAllText(Path.Combine(dir, BuiltInTimingStore.FileName), "{ not json");
            var store = new BuiltInTimingStore(dir, json);
            Assert.NotNull(store.LoadProblem);
            Assert.Empty(store.All());

            // Saved over the broken file; nothing to say.
            var said = new List<string>();
            store.Warn = said.Add;
            store.Save();
            Assert.Empty(said);
            Assert.Null(new BuiltInTimingStore(dir, json).LoadProblem);

            // The folder is gone: said once, however often it is saved.
            Directory.Delete(dir, true);
            store.Save();
            store.Save();
            Assert.Single(said);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    // ---- with ffmpeg: a video whose built-in English track is 3.2 s late

    private static async Task<(string Dir, string Video, List<CueTime> Cues, FfmpegRunner Runner)> MakeVideo(CancellationToken ct, long englishLateMs, bool withSpanish = true)
    {
        var folder = FindFfmpegFolder();
        if (folder == null) Assert.Skip("Emby's ffmpeg not found in tools/ffmpeg (or SUBREMOVER_FFMPEG_DIR)");
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        var runner = new FfmpegRunner(() => Path.Combine(folder, "ffmpeg" + exe), () => Path.Combine(folder, "ffprobe" + exe));
        var dir = Directory.CreateTempSubdirectory("subremover-builtin-").FullName;
        var cues = RandomCues(80, 21);
        var wav = Path.Combine(dir, "film.wav");
        WriteFilm(wav, cues);
        var eng = Path.Combine(dir, "eng.srt");
        var spa = Path.Combine(dir, "spa.srt");
        File.WriteAllText(eng, ToSrt(Moved(cues, englishLateMs)));
        File.WriteAllText(spa, ToSrt(cues));
        var video = Path.Combine(dir, "My Movie (2016).mkv");
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", "color=c=black:s=64x48:r=5", "-i", wav, "-i", eng
        };
        if (withSpanish) args.AddRange(new[] { "-i", spa });
        args.AddRange(new[] { "-map", "0:v", "-map", "1:a", "-map", "2:s" });
        if (withSpanish) args.AddRange(new[] { "-map", "3:s" });
        args.AddRange(new[] { "-shortest", "-c:v", "mpeg4", "-c:a", "ac3", "-ar", "48000", "-c:s", "srt", "-metadata:s:s:0", "language=eng" });
        if (withSpanish) args.AddRange(new[] { "-metadata:s:s:1", "language=spa" });
        args.Add(video);
        var made = await runner.RunFfmpeg(args, ct);
        Assert.True(made.Success, made.StdErr);
        File.Delete(wav); File.Delete(eng); File.Delete(spa);
        return (dir, video, cues, runner);
    }

    private static string Hash(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f));
    }

    [Fact]
    public async Task An_off_built_in_track_gets_a_corrected_srt_and_the_video_is_unchanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var (dir, video, cues, runner) = await MakeVideo(ct, 3200);
        try
        {
            var before = Hash(video);
            var state = new SubremoverState();
            var store = new BuiltInTimingStore(null, null);
            var written = new List<string>();

            // Scan run: measures and records, writes nothing.
            var scan = new SubtitleTimingFiles(runner, true, true, false, BackupMode.NextToOriginal, null, new NullLogger()) { BuiltIn = store };
            scan.Begin(state);
            await scan.Check(video, state, false, ct);
            var corrected = Path.Combine(dir, "My Movie (2016).eng.srt");
            Assert.False(File.Exists(corrected));
            var rec = store.Get(video);
            var english = rec.Tracks.Single(t => t.Language == "eng");
            Assert.Equal(BuiltInStatus.WouldFix, english.Status);
            Assert.InRange(english.OffMs, 3140, 3260);
            Assert.Equal(BuiltInStatus.Good, rec.Tracks.Single(t => t.Language == "spa").Status);

            // Fix: measures again (it was only found off) and writes the corrected copy.
            var fix = new SubtitleTimingFiles(runner, false, true, false, BackupMode.NextToOriginal, null, new NullLogger()) { BuiltIn = store, NewFileWritten = written.Add };
            fix.Begin(state);
            await fix.Check(video, state, true, ct);
            Assert.True(File.Exists(corrected));
            var fixedCues = SrtTimes.Read(File.ReadAllText(corrected));
            Assert.All(fixedCues.Zip(cues), p => Assert.InRange(p.First.StartMs - p.Second.StartMs, -60, 60));
            Assert.Equal(BuiltInStatus.Fixed, store.Get(video).Tracks.Single(t => t.Language == "eng").Status);
            Assert.Equal(new[] { video }, written);
            Assert.Equal(1, fix.BuiltInFixed);
            Assert.Equal(before, Hash(video));
            Assert.Empty(Directory.GetFiles(dir, "*" + Leftovers.TempSuffix));

            // Nothing changed since: the next run reads nothing.
            var later = new SubtitleTimingFiles(runner, false, true, false, BackupMode.NextToOriginal, null, new NullLogger()) { BuiltIn = store };
            later.Begin(state);
            await later.Check(video, state, true, ct);
            Assert.Equal(0, later.VideosChecked);
            Assert.Equal(0, later.BuiltInVideos);

            // Start over: measured again; its own corrected copy now makes up for it, and nothing else is written.
            var again = new SubtitleTimingFiles(runner, false, true, false, BackupMode.NextToOriginal, null, new NullLogger()) { BuiltIn = store, RemeasureBuiltIn = true };
            again.Begin(state);
            await again.Check(video, state, false, ct);
            var eng2 = store.Get(video).Tracks.Single(t => t.Language == "eng");
            Assert.Equal(BuiltInStatus.Fixed, eng2.Status);
            Assert.Equal(corrected, eng2.File);
            Assert.Single(Directory.GetFiles(dir, "*.srt"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task No_copy_is_written_when_a_file_in_the_language_is_in_sync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (dir, video, cues, runner) = await MakeVideo(ct, -2500, withSpanish: false);
        try
        {
            var good = Path.Combine(dir, "My Movie (2016).en.srt");
            File.WriteAllText(good, ToSrt(cues));
            var state = new SubremoverState();
            var store = new BuiltInTimingStore(null, null);
            var files = new SubtitleTimingFiles(runner, false, true, false, BackupMode.NextToOriginal, null, new NullLogger()) { BuiltIn = store };
            files.Begin(state);
            await files.Check(video, state, false, ct);
            var english = store.Get(video).Tracks.Single();
            Assert.Equal(BuiltInStatus.Covered, english.Status);
            Assert.InRange(english.OffMs, -2560, -2440);
            Assert.Equal(good, english.File);
            Assert.Single(Directory.GetFiles(dir, "*.srt"));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Emby's ffmpeg, or the test is skipped.</summary>
    internal static FfmpegRunner Runner()
    {
        var folder = FindFfmpegFolder();
        if (folder == null) Assert.Skip("Emby's ffmpeg not found in tools/ffmpeg (or SUBREMOVER_FFMPEG_DIR)");
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        return new FfmpegRunner(() => Path.Combine(folder, "ffmpeg" + exe), () => Path.Combine(folder, "ffprobe" + exe));
    }

    private static PlannerSettings Keep(string languages, bool undefined = true, bool forced = false) =>
        new() { KeepLanguages = PlannerSettings.ParseLanguages(languages), KeepUndefined = undefined, KeepForcedAnyLanguage = forced };

    [Fact]
    public void Only_tracks_in_kept_languages_are_measured()
    {
        Assert.True(BuiltInTracks.IsKept("eng", null, Keep("en")));
        Assert.False(BuiltInTracks.IsKept("kor", null, Keep("eng")));
        Assert.True(BuiltInTracks.IsKept("und", null, Keep("eng")));
        Assert.False(BuiltInTracks.IsKept("und", null, Keep("eng", undefined: false)));
        Assert.False(BuiltInTracks.IsKept("kor", "forced", Keep("eng")));
        Assert.True(BuiltInTracks.IsKept("kor", "forced", Keep("eng", forced: true)));
        // Nothing chosen: every track.
        Assert.True(BuiltInTracks.IsKept("kor", null, Keep("")));
        Assert.True(BuiltInTracks.IsKept("kor", null, null));
    }

    // Tremors, Dec 28 2026: a corrected Korean copy was written although only English is kept.
    [Fact]
    public async Task No_copy_is_written_in_a_language_that_isnt_kept()
    {
        var ct = TestContext.Current.CancellationToken;
        var (dir, video, _, runner) = await MakeVideo(ct, 3200);
        try
        {
            var state = new SubremoverState();
            var store = new BuiltInTimingStore(null, null);
            SubtitleTimingFiles Fix(string keep) => new(runner, false, true, false, BackupMode.NextToOriginal, null, new NullLogger()) { BuiltIn = store, KeepOnly = Keep(keep) };

            // The English track is the one that is off; only Spanish is kept.
            var spanish = Fix("spa");
            spanish.Begin(state);
            await spanish.Check(video, state, true, ct);
            Assert.Empty(Directory.GetFiles(dir, "*.srt"));
            Assert.Equal(BuiltInStatus.NotKept, store.Get(video).Tracks.Single(t => t.Language == "eng").Status);
            Assert.Equal(BuiltInStatus.Good, store.Get(video).Tracks.Single(t => t.Language == "spa").Status);
            Assert.Equal((1, 1, 0), (spanish.BuiltInChecked, spanish.BuiltInNotKept, spanish.BuiltInFixed));
            Assert.Empty(BuiltInTimingReport.Build(store.All(), "problems").Items);

            // Neither language kept: the audio isn't read at all.
            store.Remove(video);
            var neither = Fix("fre");
            neither.Begin(state);
            await neither.Check(video, state, true, ct);
            Assert.Equal((0, 2), (neither.VideosChecked, neither.BuiltInNotKept));

            // English is kept from now on: measured, though the video is the same.
            var english = Fix("eng");
            english.Begin(state);
            await english.Check(video, state, true, ct);
            Assert.True(File.Exists(Path.Combine(dir, "My Movie (2016).eng.srt")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
