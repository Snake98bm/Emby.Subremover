using System.Text;
using Emby.Subremover.Core;
using ShowMatch = Emby.Subremover.Finder.Core.ShowMatch;
using Xunit;

namespace Emby.Subremover.Tests;

/// <summary>The fixes of 1.7.0, one or more tests each.</summary>
public sealed class SubTools170Tests : IDisposable
{
    private static readonly SubtitleAdRules Ads = new(SubtitleAdRules.DefaultList);
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "subtools-170-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    // ---- titles

    [Theory]
    [InlineData("Amelie.2001.1080p.BluRay.x264-GRP", "Amélie", 2001)]
    [InlineData("Star.Wars.The.Phantom.Menace.1999.1080p", "Star Wars: Episode I - The Phantom Menace", 1999)]
    [InlineData("Star.Trek.The.Wrath.of.Khan.1982.Directors.Cut", "Star Trek II: The Wrath of Khan", 1982)]
    [InlineData("T2.Judgment.Day.1991.Remastered", "Terminator 2: Judgment Day", 1991)]
    [InlineData("Oceans.8.2018.1080p", "Ocean's Eight", 2018)]
    [InlineData("Alien3.1992.1080p", "Alien³", 1992)]
    public void The_same_film_under_another_spelling_fits(string release, string title, int year) =>
        Assert.Null(HashMatchTitle.WhyNotMovie(release, title, year));

    [Theory]
    [InlineData("Die.Hard.1988.1080p", "Die Hard 2", 1990)]
    [InlineData("Another.Film.2020.1080p", "Some Movie", 2020)]
    public void Another_film_still_does_not_fit(string release, string title, int year) =>
        Assert.NotNull(HashMatchTitle.WhyNotMovie(release, title, year, matched: true));

    [Fact]
    public void The_original_title_is_tried_too()
    {
        Assert.NotNull(HashMatchTitle.WhyNotMovie("The.Godfather.1972.1080p", "Der Pate", 1972));
        Assert.Null(HashMatchTitle.WhyNotMovie("The.Godfather.1972.1080p", "Der Pate", 1972, 1, "The Godfather"));
    }

    // ---- ad lines

    [Fact]
    public void An_ad_between_lines_without_blank_lines_takes_only_itself_out()
    {
        const string srt = "1\n00:00:01,000 --> 00:00:02,000\nFirst.\n\n2\n00:00:03,000 --> 00:00:04,000\nReal A.\n3\n00:00:05,000 --> 00:00:06,000\n" +
                           "Downloaded from www.opensubtitles.org\n4\n00:00:07,000 --> 00:00:08,000\nReal B.\n\n5\n00:00:09,000 --> 00:00:10,000\nLast.\n";
        var r = SrtAdCleaner.Clean(srt, Ads);
        Assert.Single(r.Removed);
        Assert.Contains("Real A.", r.Text);
        Assert.Contains("Real B.", r.Text);
        Assert.DoesNotContain("opensubtitles", r.Text);
        Assert.Equal(4, SrtTimes.Read(r.Text).Count);
    }

    [Fact]
    public void Line_ends_converted_twice_are_kept_as_they_are()
    {
        var srt = "1\n00:00:01,000 --> 00:00:02,000\nFirst.\n\n2\n00:00:03,000 --> 00:00:04,000\nDownloaded from www.opensubtitles.org\n\n3\n00:00:05,000 --> 00:00:06,000\nLast.\n".Replace("\n", "\r\r\n");
        var r = SrtAdCleaner.Clean(srt, Ads);
        Assert.Single(r.Removed);
        Assert.Equal("1\n00:00:01,000 --> 00:00:02,000\nFirst.\n\n2\n00:00:05,000 --> 00:00:06,000\nLast.\n".Replace("\n", "\r\r\n"), r.Text);
    }

    [Fact]
    public void A_utf8_mark_on_western_text_keeps_every_letter()
    {
        var body = Encoding.Latin1.GetBytes("1\r\n00:00:01,000 --> 00:00:02,000\r\ncafé déjà vu\r\n");
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray();
        var file = SrtAdCleaner.Decode(bytes);
        Assert.Equal(bytes, SrtAdCleaner.Encode(file, file.Text));
    }

    [Fact]
    public void A_line_that_only_sounds_like_a_credit_stays_in_the_middle_of_the_film()
    {
        var srt = new StringBuilder();
        for (var i = 1; i <= 40; i++)
            srt.Append(i).Append("\n00:").Append(i.ToString("00")).Append(":00,000 --> 00:").Append(i.ToString("00")).Append(":02,000\n")
                .Append(i == 20 ? "Write to me at john.smith@example.com." : "Line " + i + ".").Append("\n\n");
        Assert.Empty(SrtAdCleaner.Clean(srt.ToString(), Ads).Removed);
    }

    [Fact]
    public void A_streaming_site_ad_is_found()
    {
        var r = SrtAdCleaner.Clean("1\n00:00:01,000 --> 00:00:02,000\nWatch free HD Movies and TV Shows at\nStreamingSites.com\n\n2\n00:00:03,000 --> 00:00:04,000\nHello.\n", Ads);
        Assert.Single(r.Removed);
        Assert.Contains("Hello.", r.Text);
    }

    [Fact]
    public void Thousands_of_blank_lines_do_not_hold_up_the_reading()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Single(SrtTimes.Read("1\n00:00:01,000 --> 00:00:02,000\nHello\n" + new string('\n', 200_000) + "x\n"));
        Assert.True(watch.ElapsedMilliseconds < 3000);
    }

    // ---- copies of a subtitle

    private static string Film(string word)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 40; i++)
            sb.Append(i + 1).Append("\n00:").Append((i / 6).ToString("00")).Append(':').Append((i % 6 * 10).ToString("00")).Append(",000 --> 00:")
                .Append((i / 6).ToString("00")).Append(':').Append((i % 6 * 10 + 3).ToString("00")).Append(",000\n").Append(word).Append((char)('a' + i % 26)).Append("\n\n");
        return sb.ToString();
    }

    private static List<TimingAction> Decide(string first, string second, string secondText = "line")
    {
        var subs = new[] { (first, "line", 0L), (second, secondText, 2000L) }.Select(f =>
        {
            var s = SubtitleTimingFiles.Describe("/media/" + f.Item1, "/media/Show.S01E01.mkv", Film(f.Item2));
            s.Cues = 40;
            s.Result = new TimingResult
            {
                Verdict = f.Item3 == 0 ? TimingVerdict.InSync : TimingVerdict.Shift, OffsetMs = f.Item3, BestOffsetMs = f.Item3, Confidence = 12,
                PartOffsetsMs = new[] { f.Item3, f.Item3, f.Item3 }
            };
            return s;
        }).ToList();
        SubtitleTimingFiles.Decide(subs, deleteOffDuplicates: true, deleteOtherVersions: false);
        return subs.Select(s => s.Action).ToList();
    }

    [Theory]
    [InlineData("Show.S01E01.chs.srt", "Show.S01E01.cht.srt")]
    [InlineData("Show.S01E01.zh-Hans.srt", "Show.S01E01.zh-Hant.srt")]
    [InlineData("Show.S01E01.pt.srt", "Show.S01E01.pt-BR.srt")]
    [InlineData("Show.S01E01.srt", "Show.S01E01.jp.srt")]
    [InlineData("Show.S01E01.srt", "Show.S01E01.en.srt")]
    public void Another_language_or_writing_is_no_copy(string first, string second) =>
        Assert.Equal(new[] { TimingAction.Keep, TimingAction.Shift }, Decide(first, second));

    [Fact]
    public void An_out_of_sync_copy_goes_only_when_it_has_the_same_lines()
    {
        Assert.Equal(new[] { TimingAction.Keep, TimingAction.Delete }, Decide("Show.S01E01.en.srt", "Show.S01E01.en.2.srt"));
        Assert.Equal(new[] { TimingAction.Keep, TimingAction.Shift }, Decide("Show.S01E01.en.srt", "Show.S01E01.en.2.srt", "autre"));
    }

    // ---- picture subtitles

    [Fact]
    public void A_line_only_the_second_model_read_is_kept_in_its_place()
    {
        const string fast = "1\n00:00:01,000 --> 00:00:03,000\nHello there.\n\n2\n00:00:09,000 --> 00:00:11,000\nSee you tomorrow.\n\n";
        const string best = "1\n00:00:01,000 --> 00:00:03,000\nHello there.\n\n2\n00:00:05,000 --> 00:00:07,000\nWhere are you going?\n\n3\n00:00:09,000 --> 00:00:11,000\nSee you tomorrow.\n\n";
        var both = OcrCleanup.CleanBoth(fast, best, "eng");
        Assert.Equal(3, SrtTimes.Read(both).Count);
        Assert.True(both.IndexOf("Hello", StringComparison.Ordinal) < both.IndexOf("Where are", StringComparison.Ordinal));
        Assert.True(both.IndexOf("Where are", StringComparison.Ordinal) < both.IndexOf("See you", StringComparison.Ordinal));
        Assert.Equal(3, SrtTimes.Read(OcrCleanup.CleanBoth(best, fast, "eng")).Count);
    }

    private static ProbeStream Pgs(int index, string language, string title) => new()
    {
        index = index, codec_type = "subtitle", codec_name = "hdmv_pgs_subtitle",
        tags = new Dictionary<string, string> { ["language"] = language, ["title"] = title }, disposition = new Dictionary<string, int>()
    };

    [Fact]
    public void Two_picture_tracks_of_one_language_get_two_files_and_the_right_model()
    {
        var probe = new ProbeResult { streams = new List<ProbeStream> { new() { index = 0, codec_type = "video", codec_name = "h264" }, Pgs(3, "chi", "Simplified"), Pgs(4, "chi", "Traditional") } };
        const string video = "/media/Film (2020).mkv";
        var first = SubtitlePlanner.OcrFilePath(video, probe.streams[1], probe);
        var second = SubtitlePlanner.OcrFilePath(video, probe.streams[2], probe);
        Assert.NotEqual(first, second);
        Assert.True(SubtitlePlanner.OcrNameIsShared(video, probe.streams[1], probe));
        Assert.Equal(new[] { "chi_sim", "chi_tra" }, OcrOffer.For(probe, video, "zh").Select(o => o.TesseractLanguage));
    }

    [Fact]
    public void An_offer_made_up_for_another_video_is_refused()
    {
        var offer = new OcrOffer { StreamIndex = 3, Language = "eng", TesseractLanguage = "eng", VideoPath = "/media/a|b.mkv" };
        Assert.Equal(offer.VideoPath, OcrOffer.FromId(offer.ToId()).VideoPath);
        var madeUp = Convert.ToBase64String(Encoding.UTF8.GetBytes("2|x|3|eng|eng|False|False|/private/other.mkv")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Throws<ArgumentException>(() => OcrOffer.FromId(madeUp));
        var old = Convert.ToBase64String(Encoding.UTF8.GetBytes("3|eng|eng|False|False|/private/other.mkv")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Throws<ArgumentException>(() => OcrOffer.FromId(old));
    }

    // ---- records

    [Fact]
    public void New_videos_waiting_for_their_run_are_still_there_after_a_restart()
    {
        var file = Path.Combine(_dir, "new-videos.txt");
        var before = new PendingVideos();
        Assert.Equal(0, before.KeepIn(file));
        before.Add("/media/A.mkv");
        before.AddRange(new[] { "/media/B.mkv" });

        var after = new PendingVideos();
        Assert.Equal(2, after.KeepIn(file));
        Assert.Equal(new[] { "/media/A.mkv", "/media/B.mkv" }, after.Take().OrderBy(p => p));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void A_moved_video_keeps_its_original_hash()
    {
        var store = new OriginalHashStore(_dir, new TestJsonSerializer());
        store.Add("/media/Old/Film.mkv", new OriginalHash { Hash = "8e245d9679d31e12" });
        Assert.Equal(1, store.ApplyMoves(new[] { new KeyValuePair<string, string>("/media/Old/Film.mkv", "/media/New/Film.mkv") }));
        var all = new OriginalHashStore(_dir, new TestJsonSerializer()).Load();
        Assert.Equal("8e245d9679d31e12", all["/media/New/Film.mkv"].Hash);
        Assert.False(all.ContainsKey("/media/Old/Film.mkv"));
    }

    [Fact]
    public void Another_plugins_rewrite_without_a_backup_is_known_from_its_list()
    {
        FileStamp Stamp(long n) => new() { Size = n, LastWriteTicksUtc = n * 10 };
        RewriteList.Add(RewriteList.PathIn(_dir, RewriteList.AudioRemoverFile), "/media/Film.mkv", Stamp(1), Stamp(2));
        RewriteList.Add(RewriteList.PathIn(_dir, RewriteList.MediaHealthFile), "/media/Film.mkv", Stamp(2), Stamp(3));
        var others = new OtherPluginRecord(_dir, new TestJsonSerializer());
        Assert.True(others.ChangedInPlace("/media/Film.mkv", Stamp(1), Stamp(3)));
        Assert.True(others.Wrote("/media/Film.mkv", Stamp(3)));
        Assert.False(others.ChangedInPlace("/media/Film.mkv", Stamp(1), Stamp(4)));
        Assert.False(others.Wrote("/media/Film.mkv", Stamp(4)));
    }

    // ---- files

    [Fact]
    public void A_web_optimised_mp4_stays_so()
    {
        static byte[] Box(string type, int size) => new[] { (byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size }.Concat(Encoding.ASCII.GetBytes(type)).Concat(new byte[size - 8]).ToArray();
        var front = Path.Combine(_dir, "front.mp4");
        var end = Path.Combine(_dir, "end.mp4");
        File.WriteAllBytes(front, Box("ftyp", 24).Concat(Box("moov", 40)).Concat(Box("mdat", 100)).ToArray());
        File.WriteAllBytes(end, Box("ftyp", 24).Concat(Box("mdat", 100)).Concat(Box("moov", 40)).ToArray());
        Assert.True(Emby.Subremover.Core.FfmpegArgs.IndexAtFront(front));
        Assert.False(Emby.Subremover.Core.FfmpegArgs.IndexAtFront(end));
    }

    [Fact]
    public void An_mp4_tracks_name_is_read_from_its_handler()
    {
        var s = new ProbeStream { codec_type = "subtitle", tags = new Dictionary<string, string> { ["handler_name"] = "Director's Commentary" }, disposition = new Dictionary<string, int>() };
        Assert.True(s.IsCommentary);
        s.tags["handler_name"] = "SubtitleHandler";
        Assert.False(s.IsCommentary);
        Assert.Equal("", s.KindName);
    }

    [Fact]
    public void A_read_only_backup_can_be_deleted()
    {
        var file = Write("Film.mkv.subremover.bak", "x");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        BackupManager.DeleteFile(file);
        Assert.False(File.Exists(file));
    }

    // ---- show folders

    [Theory]
    [InlineData("Shameless US", "Shameless")]
    [InlineData("Daredevil", "Marvel's Daredevil")]
    [InlineData("SWAT (2017)", "S.W.A.T.")]
    [InlineData("Pokemon", "Pokémon")]
    [InlineData("Andor", "Star Wars: Andor")]
    public void A_show_folder_in_another_spelling_fits(string folder, string emby) => Assert.Null(ShowMatch.WhyNot(folder, emby));

    [Fact]
    public void A_show_folder_the_owner_confirmed_or_that_names_the_shows_id_fits()
    {
        Assert.NotNull(ShowMatch.WhyNot("The Middle", "Malcolm in the Middle"));
        Assert.True(ShowMatch.Confirmed("Star Trek TNG\r\n\\\\nas\\Shows\\Haus des Geldes\\", "Haus des Geldes"));
        Assert.False(ShowMatch.Confirmed("Star Trek TNG", "The Middle"));
        Assert.True(ShowMatch.NamesId("Shameless [tvdbid-161511]", null, null, "161511"));
        Assert.False(ShowMatch.NamesId("Shameless [tvdbid-1615112]", null, null, "161511"));
    }
}
