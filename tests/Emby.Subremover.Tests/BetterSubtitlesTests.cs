using Emby.Subremover.Core;
using Xunit;

namespace Emby.Subremover.Tests;

/// <summary>
/// "Have Find subtitles look for a better one": the timing check marks a language with no subtitle in sync, Find
/// subtitles looks for it again, and the Subtitle files tab lists the marked videos.
/// </summary>
public class BetterSubtitlesTests
{
    private const string Video = @"\\nas\Movies\War Dogs (2016)\War Dogs.mkv";

    private static MeasuredSubtitle File(string name, string language, TimingVerdict verdict, TimingAction action, double confidence = 6, string special = null, int cues = 900) =>
        new MeasuredSubtitle
        {
            Path = @"\\nas\Movies\War Dogs (2016)\" + name, Language = language, Special = special, Cues = cues, Action = action,
            Result = new TimingResult { Verdict = verdict, Confidence = confidence }
        };

    private static BuiltInTrackRecord Track(int index, string language, string status, string special = null) =>
        new BuiltInTrackRecord { Index = index, Language = language, Status = status, Special = special, Measured = status };

    [Fact]
    public void A_language_is_marked_only_when_nothing_in_it_is_in_sync_and_a_move_cant_fix_it()
    {
        var drifts = File("War Dogs.eng.srt", "eng", TimingVerdict.Drifts, TimingAction.LeaveAlone);
        Assert.Equal(new[] { "eng" }, BetterSubtitles.OffLanguages(new[] { drifts }, null).Keys);
        Assert.Contains("War Dogs.eng.srt", BetterSubtitles.OffLanguages(new[] { drifts }, null)["eng"][0].Why);

        // Another file of the language is in sync, or was moved into sync: nothing to look for.
        Assert.Empty(BetterSubtitles.OffLanguages(new[] { drifts, File("War Dogs.eng.2.srt", "eng", TimingVerdict.InSync, TimingAction.Keep) }, null));
        Assert.Empty(BetterSubtitles.OffLanguages(new[] { drifts, File("War Dogs.en.srt", "eng", TimingVerdict.Shift, TimingAction.Shift) }, null));
        // A file off by one amount is moved: not marked.
        Assert.Empty(BetterSubtitles.OffLanguages(new[] { File("War Dogs.eng.srt", "eng", TimingVerdict.Shift, TimingAction.Shift) }, null));

        // A clear "no match" counts; one too short or too unclear to tell doesn't.
        Assert.Single(BetterSubtitles.OffLanguages(new[] { File("War Dogs.eng.srt", "eng", TimingVerdict.Unsure, TimingAction.LeaveAlone, confidence: 2) }, null));
        Assert.Empty(BetterSubtitles.OffLanguages(new[] { File("War Dogs.eng.srt", "eng", TimingVerdict.Unsure, TimingAction.LeaveAlone, confidence: 0) }, null));
        Assert.Empty(BetterSubtitles.OffLanguages(new[] { File("War Dogs.eng.srt", "eng", TimingVerdict.Drifts, TimingAction.LeaveAlone, cues: 5) }, null));

        // A file deleted for being way off leaves the language with nothing: marked.
        Assert.Single(BetterSubtitles.OffLanguages(new[] { File("War Dogs.eng.srt", "eng", TimingVerdict.Drifts, TimingAction.Delete) }, null));

        // SDH, forced, commentary and files with no language never mark a video.
        Assert.Empty(BetterSubtitles.OffLanguages(new[] { File("War Dogs.eng.sdh.srt", "eng", TimingVerdict.Drifts, TimingAction.LeaveAlone, special: "SDH") }, null));
        Assert.Empty(BetterSubtitles.OffLanguages(new[] { File("War Dogs.srt", "", TimingVerdict.Drifts, TimingAction.LeaveAlone) }, null));
    }

    [Fact]
    public void Built_in_tracks_count_like_files()
    {
        // The War Dogs case: only a built-in English track, and it drifts.
        var off = BetterSubtitles.OffLanguages(new MeasuredSubtitle[0], new[] { Track(2, "eng", BuiltInStatus.Drifts), Track(3, "spa", BuiltInStatus.Good) });
        Assert.Equal(new[] { "eng" }, off.Keys);
        Assert.Null(off["eng"][0].Path);
        Assert.Contains("built-in track 2", off["eng"][0].Why);

        // A good or corrected built-in track covers a file that drifts, and the other way round.
        var drifts = File("War Dogs.eng.srt", "eng", TimingVerdict.Drifts, TimingAction.LeaveAlone);
        Assert.Empty(BetterSubtitles.OffLanguages(new[] { drifts }, new[] { Track(2, "eng", BuiltInStatus.Good) }));
        Assert.Empty(BetterSubtitles.OffLanguages(new[] { drifts }, new[] { Track(2, "eng", BuiltInStatus.Fixed) }));
        Assert.Empty(BetterSubtitles.OffLanguages(new[] { File("War Dogs.eng.srt", "eng", TimingVerdict.InSync, TimingAction.Keep) }, new[] { Track(2, "eng", BuiltInStatus.NoMatch) }));
        // A picture track can't be measured: it neither marks nor covers.
        Assert.Single(BetterSubtitles.OffLanguages(new[] { drifts }, new[] { Track(4, "eng", BuiltInStatus.Picture) }));
    }

    [Fact]
    public void The_mark_keeps_its_first_time_and_goes_once_a_subtitle_is_in_sync()
    {
        var state = new SubremoverState();
        var drifts = File("War Dogs.eng.srt", "eng", TimingVerdict.Drifts, TimingAction.LeaveAlone);
        var first = new DateTime(2026, 12, 14, 3, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new[] { "eng" }, BetterSubtitles.Note(state, Video, new[] { drifts }, null, first));
        Assert.Equal(new[] { drifts.Path }, state.BetterWanted[Video].OffFiles);

        BetterSubtitles.Note(state, Video, new[] { drifts }, new[] { Track(3, "spa", BuiltInStatus.NoMatch) }, first.AddDays(1));
        Assert.Equal(first, state.BetterWanted[Video].SinceUtc);
        Assert.Equal(new[] { "eng", "spa" }, state.BetterWanted[Video].Languages);

        // Find subtitles saved a matching one next to it: the next check finds it in sync, and the mark goes.
        Assert.Empty(BetterSubtitles.Note(state, Video, new[] { drifts, File("War Dogs.eng.2.srt", "eng", TimingVerdict.InSync, TimingAction.Keep) }, null, first.AddDays(2)));
        Assert.False(state.BetterWanted.ContainsKey(Video));
    }

    [Fact]
    public void Find_subtitles_looks_again_until_a_new_subtitle_of_the_language_is_there()
    {
        var record = new BetterWantedVideo { Languages = { "eng", "spa" }, OffFiles = { @"\\nas\m\x.eng.srt" } };
        var wanted = new[] { "eng" };
        // Only the languages it looks for; the off file itself doesn't stop it.
        Assert.Equal(new[] { "eng" }, BetterSubtitles.StillWanted(record, wanted, new[] { (@"\\nas\m\x.eng.srt", "eng", false) }));
        // A forced file isn't a full subtitle.
        Assert.Equal(new[] { "eng" }, BetterSubtitles.StillWanted(record, wanted, new[] { (@"\\nas\m\x.eng.forced.srt", "eng", true) }));
        // A new one is there (its download): left to the next timing check.
        Assert.Empty(BetterSubtitles.StillWanted(record, wanted, new[] { (@"\\nas\m\x.eng.srt", "eng", false), (@"\\nas\m\x.eng.2.srt", "en", false) }));
        Assert.Empty(BetterSubtitles.StillWanted(null, wanted, null));
    }

    [Fact]
    public void The_list_says_how_far_Find_subtitles_got()
    {
        var since = new DateTime(2026, 12, 14, 11, 0, 0, DateTimeKind.Utc);
        BetterWantedVideo Marked(string language = "eng") => new BetterWantedVideo { Languages = { language }, SinceUtc = since, OffFiles = { "off.srt" }, Why = { "off.srt: drifts" } };
        var marked = new Dictionary<string, BetterWantedVideo>(StringComparer.OrdinalIgnoreCase)
        {
            [@"\\nas\Movies\A\A.mkv"] = Marked(),
            [@"\\nas\Movies\B\B.mkv"] = Marked(),
            [@"\\nas\Movies\C\C.mkv"] = Marked(),
            [@"\\nas\Movies\D\D.mkv"] = Marked("fre")
        };
        var finder = new BetterSubtitlesReport.FinderView { Wanted = new HashSet<string> { "eng" }, GaveUp = p => p.Contains(@"\B\") };
        IEnumerable<(string, string, bool)> Files(string path) => path.Contains(@"\C\") ? new[] { ("new.srt", "eng", false) } : new (string, string, bool)[0];

        var report = BetterSubtitlesReport.Build(marked, true, finder, Files);
        // Path.GetFileName only splits on "\\" on Windows: match on the end of the name.
        string StateOf(string name) => report.Items.Single(i => i.File.EndsWith(name)).State;
        Assert.Equal(4, report.Marked);
        Assert.Equal("busy", StateOf("A.mkv"));
        Assert.Equal("nothing", StateOf("B.mkv"));
        Assert.Equal("new", StateOf("C.mkv"));
        Assert.Equal("off", StateOf("D.mkv"));
        Assert.Contains("Matching", report.Items.Single(i => i.File.EndsWith("D.mkv")).Status);
        Assert.Equal((1, 1, 1), (report.Looking, report.NothingYet, report.NewThere));

        Assert.All(BetterSubtitlesReport.Build(marked, false, finder, Files).Items, i => Assert.Equal("off", i.State));
        Assert.All(BetterSubtitlesReport.Build(marked, true, null, Files).Items, i => Assert.Contains("isn't set up", i.Status));
        Assert.Contains("Test mode", BetterSubtitlesReport.Build(marked, true, new BetterSubtitlesReport.FinderView { Wanted = new HashSet<string> { "eng" }, TestMode = true }, Files)
            .Items.Single(i => i.File.EndsWith("A.mkv")).Status);
    }

    [Fact]
    public void A_video_that_left_the_library_loses_its_mark()
    {
        var state = new SubremoverState();
        state.BetterWanted[@"\\nas\Movies\Gone\Gone.mkv"] = new BetterWantedVideo { Languages = { "eng" } };
        state.BetterWanted[@"\\nas\Movies\Here\Here.mkv"] = new BetterWantedVideo { Languages = { "eng" } };
        var gone = GoneVideos.Forget(state, new[] { @"\\nas\Movies\Here\Here.mkv" }, new[] { @"\\nas\Movies\" }, _ => false, _ => true);
        Assert.Equal(new[] { @"\\nas\Movies\Gone\Gone.mkv" }, gone);
        Assert.Equal(new[] { @"\\nas\Movies\Here\Here.mkv" }, state.BetterWanted.Keys);
    }

    [Fact]
    public void The_setting_sits_with_the_timing_settings_and_the_list_after_the_built_in_one()
    {
        Assert.True(new PluginOptions().FindBetterWhenOff);
        var tab = SettingsLayout.Tabs.Single(t => t.Id == SettingsTabId.SubtitleFiles).Entries.ToList();
        var after = tab.IndexOf((SettingsLayout.Field, nameof(PluginOptions.WayOffUntaggedAudioIsEnglish)));
        Assert.Equal((SettingsLayout.Field, nameof(PluginOptions.FindBetterWhenOff)), tab[after + 1]);
        var builtIn = tab.IndexOf((SettingsLayout.Widget, SettingsLayout.BuiltInTimingWidget));
        Assert.Equal((SettingsLayout.Widget, SettingsLayout.BetterWidget), tab[builtIn + 1]);
    }
}
