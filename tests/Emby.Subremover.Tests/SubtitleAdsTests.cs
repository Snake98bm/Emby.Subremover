using System.Text;
using Emby.Subremover.Core;
using MediaBrowser.Model.Logging;
using Xunit;

namespace Emby.Subremover.Tests;

public sealed class SubtitleAdsTests
{
    private static readonly SubtitleAdRules Default = new(SubtitleAdRules.DefaultList);

    private static string Srt(params string[] cues) =>
        string.Concat(cues.Select((c, i) => $"{i + 1}\r\n00:00:{i:00},000 --> 00:00:{i:00},900\r\n{c.Replace("\n", "\r\n")}\r\n\r\n"));

    [Theory]
    [InlineData("Advertise your product or brand here contact www.OpenSubtitles.org today")]
    [InlineData("Support us and become VIP member to remove all ads from www.OpenSubtitles.org")]
    [InlineData("-== [ www.OpenSubtitles.com ] ==-")]
    [InlineData("Sync and corrections by someone www.addic7ed.com")]
    [InlineData("Watch Movies, TV Series and Live Sports Signup Here -> WWW.ADMITME.APP")]
    [InlineData("Downloaded From www.AllSubs.org")]
    [InlineData("Official YIFY movies site: YTS.MX")]
    [InlineData("Please rate this subtitle at www.osdb.link/abc12 Help other users to choose the best subtitles")]
    [InlineData("www.tvsubtitles.net")]
    [InlineData("Team W&G ~seriessub.com~")]
    public void Ads_from_real_files_are_found(string line) => Assert.NotNull(Default.Match(line));

    [Theory]
    [InlineData("Subtitles by someone")]
    [InlineData("== sync, corrected by someone == @someone")]
    [InlineData("- Synced and corrected by Someone -")]
    [InlineData("Resync By M_I_S")]
    [InlineData("Subtitle created by - Someone -")]
    [InlineData("Created and Encoded by -- Someone --")]
    [InlineData("synchro: someone")]
    [InlineData("Encoded by Someone")]
    [InlineData("Translated by Some Group")]
    [InlineData("Ripped by:")]
    [InlineData("Final edit by A.B. Someone")]
    [InlineData("Provided by someone123")]
    [InlineData("- Created by Someone and Resync by Other -")]
    [InlineData("timing and subtitle by someone")]
    public void Credits_are_found_at_the_start_of_a_line(string line) => Assert.Equal("credit", Default.Match(line));

    // A sentence carried over from the line before, or one about something being made: not a credit.
    [Theory]
    [InlineData("created by a big machine,")]
    [InlineData("created by what's called a rope trick.")]
    [InlineData("created by the city council.")]
    [InlineData("ripped apart piece by piece.")]
    [InlineData("created by Someone Famous.")]
    [InlineData("Created by the people who sell flowers and")]
    [InlineData("Encoded by using a secret key.")]
    [InlineData("- created by doing some digging")]
    public void Dialogue_with_credit_words_stays(string line) => Assert.Null(Default.Match(line));

    [Theory]
    [InlineData("He was corrected by his teacher.")]
    [InlineData("Awww. Ewww.")]
    [InlineData("Log on to discovery.com/myshow.")]
    [InlineData("you had free will, and look at what you did with it!")]
    [InlineData("I downloaded it from the server.")]
    [InlineData("That's a lot of bytes.")]
    [InlineData("Open the subtitles menu.")]
    public void Dialogue_stays(string line) => Assert.Null(Default.Match(line));

    [Fact]
    public void Zero_byte_padding_is_left_out_of_the_logged_text()
    {
        var result = SrtAdCleaner.Clean(Srt("Hello there.", "Subtitles by someone\n" + new string('\0', 500)), Default);
        var removed = Assert.Single(result.Removed);
        Assert.Equal("Subtitles by someone", removed.Text);
        Assert.Equal("Subtitles by someone", SrtAdCleaner.ForLog("Subtitles by someone /" + new string('\0', 50)).TrimEnd(' ', '/'));
        Assert.True(SrtAdCleaner.ForLog(new string('x', 1000)).Length <= 160);
    }

    [Fact]
    public void Caption_credits_only_go_with_their_switch()
    {
        const string line = "Captioned by Media Access Group at WGBH access.wgbh.org";
        Assert.Null(Default.Match(line));
        Assert.Equal("captioning credit", new SubtitleAdRules(SubtitleAdRules.DefaultList, true, true).Match(line));
        Assert.Null(new SubtitleAdRules(SubtitleAdRules.DefaultList, true, false).Match("Captioning sponsored by SOME TELEVISION"));
    }

    [Fact]
    public void Credits_switch_off_keeps_them()
    {
        Assert.Null(new SubtitleAdRules("", credits: false).Match("Subtitles by someone"));
    }

    [Theory]
    [InlineData("you")]
    [InlineData("/.*/")]
    [InlineData("/(a+)+/")]
    [InlineData("/[unclosed/")]
    [InlineData("okay")]
    public void Entries_that_would_cut_dialogue_or_hang_are_skipped(string entry)
    {
        var rules = new SubtitleAdRules(entry, credits: false);
        Assert.Single(rules.Problems);
        Assert.Null(rules.Match("Okay, I love you. Thank you."));
    }

    [Fact]
    public void Whole_cue_goes_and_the_rest_are_numbered_again()
    {
        var srt = Srt("Support us and become VIP member\nto remove all ads from www.OpenSubtitles.org", "Hello.", "<i>Synced by someone</i>", "Goodbye.");
        var result = SrtAdCleaner.Clean(srt, Default);

        Assert.Equal(4, result.Cues);
        Assert.Equal(new[] { 1, 3 }, result.Removed.Select(r => r.Number));
        Assert.Equal("1\r\n00:00:01,000 --> 00:00:01,900\r\nHello.\r\n\r\n2\r\n00:00:03,000 --> 00:00:03,900\r\nGoodbye.\r\n\r\n", result.Text);
        Assert.Equal("00:00:00,000", result.Removed[0].Time);
        Assert.Contains("VIP member / to remove all ads", result.Removed[0].Text);
    }

    [Fact]
    public void A_file_without_ads_is_left_exactly_as_it_was()
    {
        var srt = "1\n00:00:01,000 --> 00:00:02,000\nHello.\n\n\n2\n00:00:03,000 --> 00:00:04,000\nBye.";
        var result = SrtAdCleaner.Clean(srt, Default);
        Assert.Empty(result.Removed);
        Assert.Same(srt, result.Text);
    }

    [Fact]
    public void A_blank_line_inside_a_cue_keeps_the_cue_together()
    {
        var srt = "1\n00:00:01,000 --> 00:00:02,000\nHello.\n\nStill talking.\n\n2\n00:00:03,000 --> 00:00:04,000\nwww.tvsubtitles.net\n";
        var result = SrtAdCleaner.Clean(srt, Default);
        Assert.Equal("1\n00:00:01,000 --> 00:00:02,000\nHello.\n\nStill talking.\n", result.Text);
    }

    [Fact]
    public void Non_utf8_files_keep_every_other_byte()
    {
        // Windows-1252 "café" (é = 0xE9) is not valid UTF-8: read as Latin-1 and written back byte for byte.
        var latin = Encoding.Latin1;
        var bytes = latin.GetBytes(Srt("café", "www.tvsubtitles.net"));
        var file = SrtAdCleaner.Decode(bytes);
        var cleaned = SrtAdCleaner.Clean(file.Text, Default);
        var written = SrtAdCleaner.Encode(file, cleaned.Text);
        Assert.Equal(latin.GetBytes(Srt("café")), written);
    }

    [Fact]
    public void Utf8_byte_order_mark_is_kept()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(Srt("naïve", "www.tvsubtitles.net"))).ToArray();
        var file = SrtAdCleaner.Decode(bytes);
        var written = SrtAdCleaner.Encode(file, SrtAdCleaner.Clean(file.Text, Default).Text);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(Srt("naïve"))), written);
    }

    [Fact]
    public void Suggestions_need_two_films_or_shows_and_skip_one_shows_own_plug()
    {
        var suggestions = new SubtitleAdSuggestions();
        void Add(string title, params string[] cues) => suggestions.Add(title, SrtAdCleaner.Clean(Srt(cues), Default), title == "My Show");

        Add("My Movie (2020)", "Visit somesite.blogspot.com for more", "Hello.", "Bye.", "a", "b", "c", "d");
        Add("Other Movie (2021)", "Hello.", "x", "y", "z", "w", "Bye.", "Get more at somesite.blogspot.com");
        Add("My Show", "Log on to channel.com/myshow.", "Hi.");
        Add("My Show", "Log on to channel.com/myshow.", "Hi.");

        var found = suggestions.Waiting(Default);
        var only = Assert.Single(found);
        Assert.Equal("somesite.blogspot.com", only.Entry);
        Assert.Equal(2, only.Titles);
        Assert.Equal(2, only.Times);
    }

    // Two minutes in, so the only edges are the first and last three cues.
    private static List<string> SuggestedIn(int at, params string[] text)
    {
        var cues = Enumerable.Range(0, 40).Select(i => $"Line number {(char)('a' + i % 26)}{i}.").ToList();
        for (var i = 0; i < text.Length; i++) cues[at + i] = text[i];
        var srt = string.Concat(cues.Select((c, i) => $"{i + 1}\r\n00:{2 + i:00}:00,000 --> 00:{2 + i:00}:02,000\r\n{c.Replace("\n", "\r\n")}\r\n\r\n"));
        var suggestions = new SubtitleAdSuggestions();
        suggestions.Add("Some Movie (2020)", SrtAdCleaner.Clean(srt, Default));
        return suggestions.Waiting(Default).Select(s => s.Entry).ToList();
    }

    // Lines from real films that were in one film only.
    [Theory]
    [InlineData("WWW.BALACEANCA.NET", "balaceanca.net")]
    [InlineData("Downloadata de pe www.RegieLive.ro", "regielive.ro")]
    [InlineData("<font color=\"#00ffff\"><b>jmg subs</b></font>", "jmg subs")]
    [InlineData("ned dvd @ 23.976 fps", "ned dvd @ 23.976 fps")]
    [InlineData("23.976", "23.976")]
    [InlineData("Adaptation / Adaptarea: Someone", "Adaptation / Adaptarea: Someone")]
    [InlineData("Subs Sync Checked ..by Someone", "Subs Sync Checked ..by Someone")]
    [InlineData("First line\n© P@rM!NdeR", "© P@rM!NdeR")]
    public void One_film_is_enough_at_the_start_or_end(string line, string entry)
    {
        Assert.Equal(entry, Assert.Single(SuggestedIn(0, line)));
        Assert.Equal(entry, Assert.Single(SuggestedIn(39, line)));
        Assert.Empty(SuggestedIn(20, line));
        Assert.Contains(SrtAdCleaner.Clean(Srt(line, "Hello.", "Bye."), new SubtitleAdRules(entry, false, false)).Removed, r => r.Number == 1);
    }

    [Theory]
    [InlineData("[tense music]")]
    [InlineData("(\"Time in a Bottle\" by Someone playing)")]
    [InlineData("♪ Watch the subs go by ♪")]
    [InlineData("Come on, cousin. You're almost there.")]
    [InlineData("A long time ago in a galaxy far, far away....")]
    [InlineData("Yes.To relieve stress.")]
    [InlineData("What? No. She's not my wife.Me with that?")]
    [InlineData("CAPTIONING MADE POSSIBLE BY WARNER BROS.")]
    [InlineData("CAPTIONED BY THE NATIONAL CAPTIONING INSTITUTE --www.ncicap.org--")]
    public void Real_early_and_late_lines_are_not_suggested(string line)
    {
        Assert.Empty(SuggestedIn(0, line));
        Assert.Empty(SuggestedIn(39, line));
    }

    [Theory]
    [InlineData("I read about this on gunsandammo.com.")]
    [InlineData("For full details contact lunarleisureliving.com.")]
    public void An_address_in_the_middle_is_dialogue(string line) => Assert.Empty(SuggestedIn(20, line));

    [Fact]
    public void An_address_next_to_a_release_word_is_suggested_anywhere() =>
        Assert.Equal("movieddl.me", Assert.Single(SuggestedIn(5, "Subtitle | www.movieddl.me")));

    [Fact]
    public void The_first_20_seconds_count_as_the_start_and_repeats_are_counted()
    {
        var cues = Enumerable.Range(0, 30).Select(i => i is 9 or 15 or 20 ? "Someone subs" : $"Line {i}.").ToArray();
        var suggestions = new SubtitleAdSuggestions();
        suggestions.Add("Some Movie (2020)", SrtAdCleaner.Clean(Srt(cues), Default));
        Assert.Equal(3, Assert.Single(suggestions.Waiting(Default)).Times);
    }

    [Fact]
    public void A_rippers_tag_typed_letter_by_letter_goes_and_lyrics_with_the_same_sign_stay()
    {
        const string tag = "© P@rM!NdeR M@nk ™";
        var typing = Enumerable.Range(1, tag.Length).Select(n => "<font color=orange>" + tag.Substring(0, n)).ToArray();
        var film = Enumerable.Range(0, 200).Select(i => $"Line {i}.").ToArray();
        string Film(params string[][] parts) => Srt(parts.SelectMany(p => p).ToArray());
        var dirty = Film(typing, film, typing, new[] { "<font color=\"#ff0080\">© P</font>@rM!NdeR M@nk ™" }, film, typing);
        var result = SrtAdCleaner.Clean(dirty, Default);
        Assert.False(result.TooMuch);
        Assert.Equal(typing.Length * 3 + 1, result.Removed.Count);
        Assert.Equal(film.Length * 2, result.Kept.Count);
        Assert.Empty(SrtAdCleaner.Clean(dirty, new SubtitleAdRules("", false, false)).Removed);

        var lyrics = Enumerable.Range(0, 20).Select(i => $"© Sing a song number {i} for me").Append("© Sing").ToArray();
        Assert.Empty(SrtAdCleaner.Clean(Film(film, lyrics, film), Default).Removed);
        var chorus = Enumerable.Repeat("© Let it go", 12).ToArray();
        Assert.Empty(SrtAdCleaner.Clean(Film(film, chorus, film), Default).Removed);
    }

    [Theory]
    [InlineData("Exclusive UHD REGRADED BluRay Encoded By SOMEONE", true)]
    [InlineData("ReEncoded By Dr.XJ", true)]
    [InlineData("The message was encoded by the Germans.", false)]
    public void An_encoders_tag_goes_at_the_start_or_end_only(string line, bool ad)
    {
        Assert.Equal(ad ? "credit" : null, Default.Match(line, true, true));
        Assert.Null(Default.Match("We know " + line, false, false));
    }

    [Fact]
    public void Suggestions_count_every_line_and_every_title()
    {
        var suggestions = new SubtitleAdSuggestions();
        for (var i = 1; i <= 60; i++)
            suggestions.Add("Movie " + i, SrtAdCleaner.Clean(Srt("Visit somesite.blogspot.com", "Hello.", "More at somesite.blogspot.com"), Default));
        var only = Assert.Single(suggestions.Waiting(Default));
        Assert.Equal((120, 60, 50), (only.Times, only.Titles, only.TitleNames.Count));
    }

    [Fact]
    public void Suggestions_are_still_there_after_a_restart_without_what_was_added_to_the_list()
    {
        var folder = Directory.CreateTempSubdirectory("srads").FullName;
        try
        {
            SavedAdSuggestions Open() => new(folder, new TestJsonSerializer());
            Assert.Empty(Open().Waiting(Default));
            Open().Replace(new List<SubtitleAdSuggestion> { new() { Entry = "old.com", Titles = 2 } });
            Open().Replace(new List<SubtitleAdSuggestion>
            {
                new() { Entry = "one.blogspot.com", Titles = 3, Times = 7, Example = "Visit one", TitleNames = { "A", "B", "C" } },
                new() { Entry = "two.blogspot.com", Titles = 2, Times = 2 }
            });
            var found = Open().Waiting(Default);
            Assert.Equal(new[] { "one.blogspot.com", "two.blogspot.com" }, found.Select(s => s.Entry));
            Assert.Equal((7, 3, "Visit one", 3), (found[0].Times, found[0].Titles, found[0].Example, found[0].TitleNames.Count));
            Assert.Equal("two.blogspot.com", Assert.Single(Open().Waiting(new SubtitleAdRules("one.blogspot.com", false, false))).Entry);

            File.WriteAllText(Path.Combine(folder, SavedAdSuggestions.FileName), "not json");
            Assert.Empty(Open().Waiting(Default));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(@"\\nas\Shows\My Show\Season 01\My Show - S01E01.en.srt", "My Show")]
    [InlineData(@"\\nas\Movies\My Movie (2020)\My Movie (2020).en.srt", "My Movie (2020)")]
    public void Title_is_the_show_or_the_movie_folder(string path, string title)
    {
        if (Path.DirectorySeparatorChar != '\\') path = path.Replace('\\', '/');
        Assert.Equal(title, SubtitleAdSuggestions.TitleOf(path));
    }

    [Fact]
    public void Files_for_a_video_are_its_own_srt_files_only()
    {
        var dir = Directory.CreateTempSubdirectory("subremover-ads-").FullName;
        try
        {
            foreach (var f in new[] { "My Movie (2020).mkv", "My Movie (2020).en.srt", "My Movie (2020).srt", "My Movie (2020) Extras.srt", "My Movie (2020).en.ass" })
                File.WriteAllText(Path.Combine(dir, f), "x");
            var found = SubtitleAdFiles.FilesFor(Path.Combine(dir, "My Movie (2020).mkv")).Select(Path.GetFileName).OrderBy(n => n).ToList();
            Assert.Equal(new[] { "My Movie (2020).en.srt", "My Movie (2020).srt" }, found);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Cleaning_a_file_backs_it_up_and_records_it_for_restore()
    {
        var dir = Directory.CreateTempSubdirectory("subremover-ads-").FullName;
        try
        {
            var video = Path.Combine(dir, "My Movie (2020).mkv");
            var srt = Path.Combine(dir, "My Movie (2020).en.srt");
            File.WriteAllText(video, "x");
            File.WriteAllText(srt, Srt("Hello.", "www.tvsubtitles.net"));
            var state = new SubremoverState();
            var files = new SubtitleAdFiles(Default, false, BackupMode.NextToOriginal, null, new NullLogger());
            files.Begin(state);

            Assert.True(files.NeedsCheck(srt, state));
            files.Clean(srt, video, state);

            Assert.Equal(Srt("Hello."), File.ReadAllText(srt));
            Assert.Equal(Srt("Hello.", "www.tvsubtitles.net"), File.ReadAllText(srt + BackupPaths.SideBySideSuffix));
            var backup = Assert.Single(state.Backups);
            Assert.Equal(srt, backup.OriginalPath);
            Assert.True(SubtitleAdFiles.IsSubtitleBackup(backup));
            Assert.Equal("Subtitle file: removed 1 ad line", Assert.Single(backup.Changes));
            Assert.False(files.NeedsCheck(srt, state));
            Assert.Equal(1, files.CuesRemoved);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Counting_only_changes_nothing()
    {
        var dir = Directory.CreateTempSubdirectory("subremover-ads-").FullName;
        try
        {
            var video = Path.Combine(dir, "My Movie (2020).mkv");
            var srt = Path.Combine(dir, "My Movie (2020).en.srt");
            File.WriteAllText(srt, Srt("Hello.", "www.tvsubtitles.net"));
            var state = new SubremoverState();
            var files = new SubtitleAdFiles(Default, true, BackupMode.NextToOriginal, null, new NullLogger());
            files.Clean(srt, video, state);
            Assert.Equal(Srt("Hello.", "www.tvsubtitles.net"), File.ReadAllText(srt));
            Assert.Empty(state.Backups);
            Assert.Empty(state.AdChecked);
            Assert.Equal(1, files.FilesWithAds);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Ocr_files_are_left_alone()
    {
        var state = new SubremoverState();
        Assert.True(SubtitleAdFiles.IsOcrFile(@"x\My Movie (2020).pgs.eng.srt", @"x\My Movie (2020).mkv", state));
        Assert.False(SubtitleAdFiles.IsOcrFile(@"x\My Movie (2020).eng.srt", @"x\My Movie (2020).mkv", state));
    }

    [Fact]
    public void Default_list_has_no_problems() => Assert.Empty(Default.Problems);
}
