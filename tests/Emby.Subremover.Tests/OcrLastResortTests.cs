using Emby.Subremover.Core;
using Emby.Subremover.Finder;
using Emby.Subremover.Finder.Core;
using MediaBrowser.Model.Tasks;
using Xunit;
using static Emby.Subremover.Tests.TestData;
using FailedFind = Emby.Subremover.Finder.Core.FailedVideo;
using FileStamp = Emby.Subremover.Core.FileStamp;
using FindSummary = Emby.Subremover.Finder.Core.RunSummary;

namespace Emby.Subremover.Tests;

/// <summary>
/// 1.3.0: one run does everything in order, and OCR is the last resort: a picture subtitle is only read by OCR when no
/// text subtitle file is there and Find subtitles has had its turn without finding one.
/// </summary>
public class OcrLastResortTests
{
    // Built for the machine the tests run on: the folder listing is matched by file name.
    private static readonly string Video = Path.Combine("Movies", "My Movie (2020)", "My Movie (2020).mkv");
    private const string Pgs = "hdmv_pgs_subtitle";

    private static PlannerSettings Ocr(string languages = "eng") => new()
    {
        KeepLanguages = PlannerSettings.ParseLanguages(languages),
        OcrPictureSubtitles = true,
        OcrLastResort = true
    };

    private static FindFirstInfo Find(string wanted = "eng", bool gaveUp = false, bool inScope = true) => new()
    {
        Wanted = new HashSet<string>(wanted.Split(','), StringComparer.OrdinalIgnoreCase),
        InScope = _ => inScope,
        GaveUp = _ => gaveUp
    };

    private static readonly string[] NoFiles = { "My Movie (2020).mkv", "My Movie (2020).nfo", "poster.jpg" };

    // ---- which picture tracks are held

    [Fact]
    public void A_video_find_subtitles_still_has_to_look_at_waits()
    {
        var holds = OcrLastResort.Holds(Video, Movie(Sub(2, "eng", codec: Pgs)), NoFiles, Find());
        Assert.Equal(OcrHold.WaitingForFind, holds["eng"]);
    }

    [Fact]
    public void Once_find_subtitles_gave_up_nothing_is_held()
    {
        Assert.Empty(OcrLastResort.Holds(Video, Movie(Sub(2, "eng", codec: Pgs)), NoFiles, Find(gaveUp: true)));
    }

    [Fact]
    public void Nothing_waits_when_find_subtitles_is_not_in_use_or_does_not_look_at_the_video()
    {
        var probe = Movie(Sub(2, "eng", codec: Pgs));
        Assert.Empty(OcrLastResort.Holds(Video, probe, NoFiles, null));
        Assert.Empty(OcrLastResort.Holds(Video, probe, NoFiles, Find(inScope: false)));
        // Find subtitles only looks for movies and episodes: a trailer or home video never waits.
        Assert.Empty(OcrLastResort.Holds(Video, probe, NoFiles, Find(), isMovieOrEpisode: false));
        // "A picture subtitle counts too": Find subtitles takes the picture track as having one, so it never looks.
        var counts = Find();
        counts.PictureCounts = true;
        Assert.Empty(OcrLastResort.Holds(Video, probe, NoFiles, counts));
    }

    [Fact]
    public void Only_the_languages_find_subtitles_looks_for_wait()
    {
        var holds = OcrLastResort.Holds(Video, Movie(Sub(2, "eng", codec: Pgs), Sub(3, "ger", codec: Pgs)), NoFiles, Find("eng"));
        Assert.Equal(new[] { "eng" }, holds.Keys);
    }

    [Fact]
    public void A_text_subtitle_file_in_the_language_means_no_ocr_with_or_without_find_subtitles()
    {
        var probe = Movie(Sub(2, "eng", codec: Pgs));
        var files = NoFiles.Append("My Movie (2020).en.srt").ToArray();
        Assert.Equal(OcrHold.TextFileThere, OcrLastResort.Holds(Video, probe, files, null)["eng"]);
        Assert.Equal(OcrHold.TextFileThere, OcrLastResort.Holds(Video, probe, files, Find())["eng"]);
        Assert.Equal(OcrHold.TextFileThere, OcrLastResort.Holds(Video, probe, files, Find(gaveUp: true))["eng"]);
    }

    [Theory]
    [InlineData("My Movie (2020).pgs.eng.srt")]      // an OCR file from an earlier run is no "real" subtitle
    [InlineData("My Movie (2020).eng.forced.srt")]   // only the foreign lines
    [InlineData("My Movie (2020).ger.srt")]          // another language
    [InlineData("My Movie (2020) - Extras.eng.srt")] // another video's
    [InlineData("My Movie (2020).eng.sup")]          // pictures
    public void Files_that_are_no_full_text_subtitle_in_the_language_do_not_count(string file)
    {
        var holds = OcrLastResort.Holds(Video, Movie(Sub(2, "eng", codec: Pgs)), NoFiles.Append(file).ToArray(), null);
        Assert.Empty(holds);
    }

    [Fact]
    public void A_vobsub_pair_is_pictures_but_a_lone_sub_file_is_text()
    {
        var probe = Movie(Sub(2, "eng", codec: Pgs));
        Assert.Empty(OcrLastResort.Holds(Video, probe, new[] { "My Movie (2020).eng.sub", "My Movie (2020).eng.idx" }, null));
        Assert.Single(OcrLastResort.Holds(Video, probe, new[] { "My Movie (2020).eng.sub" }, null));
    }

    [Fact]
    public void An_ocr_file_that_is_there_already_is_what_find_subtitles_sees_so_nothing_waits()
    {
        // Find subtitles takes the OCR file as the video's subtitle and doesn't look: waiting would never end.
        var holds = OcrLastResort.Holds(Video, Movie(Sub(2, "eng", codec: Pgs)), new[] { "My Movie (2020).pgs.eng.srt" }, Find());
        Assert.Empty(holds);
    }

    [Fact]
    public void A_text_track_in_the_video_is_what_find_subtitles_sees_too()
    {
        // German pictures, English text inside: Find subtitles (English) has nothing to look for, German isn't wanted.
        var holds = OcrLastResort.Holds(Video, Movie(Sub(2, "eng"), Sub(3, "ger", codec: Pgs)), NoFiles, Find("eng"));
        Assert.Empty(holds);
    }

    [Fact]
    public void Forced_picture_tracks_alone_hold_nothing()
    {
        Assert.Empty(OcrLastResort.Holds(Video, Movie(Sub(2, "eng", codec: Pgs, forced: true)), NoFiles, Find()));
    }

    // ---- the plan

    [Fact]
    public void A_held_track_gets_no_ocr_job_and_is_no_work()
    {
        var probe = Movie(Sub(2, "eng", codec: Pgs));
        var plan = SubtitlePlanner.Plan(probe, Ocr(), Video, ocrHolds: OcrLastResort.Holds(Video, probe, NoFiles, Find()));

        Assert.Empty(plan.Ocr);
        Assert.False(plan.HasWork);
        Assert.Equal(OcrHold.WaitingForFind, Assert.Single(plan.OcrHeld).Why);
        Assert.Equal(new[] { "eng" }, plan.OcrWaitingLanguages());
        Assert.Contains("Find subtitles looks first", MediaProcessor.DescribeHeld(Video, plan));
    }

    [Fact]
    public void The_forced_track_is_still_read_while_the_full_one_waits()
    {
        var probe = Movie(Sub(2, "eng", codec: Pgs), Sub(3, "eng", codec: Pgs, forced: true));
        var plan = SubtitlePlanner.Plan(probe, Ocr(), Video, ocrHolds: OcrLastResort.Holds(Video, probe, NoFiles, Find()));

        Assert.Equal(3, Assert.Single(plan.Ocr).Stream.index);
        Assert.Equal(2, Assert.Single(plan.OcrHeld).Stream.index);
        Assert.Contains("ocr later", MediaProcessor.DescribePlan(Video, plan, false));
    }

    [Fact]
    public void A_held_track_never_gets_the_default_file_name()
    {
        var probe = Movie(Sub(2, "eng", codec: Pgs), Sub(3, "ger", codec: Pgs));
        var settings = Ocr("eng,ger");
        settings.MarkDefaultInName = true;
        settings.DefaultLanguage = "eng";
        var plan = SubtitlePlanner.Plan(probe, settings, Video, ocrHolds: OcrLastResort.Holds(Video, probe, NoFiles, Find("eng")));

        // German is read now; ".default" goes to it rather than to a file that isn't made.
        Assert.EndsWith(".pgs.ger.default.srt", Assert.Single(plan.Ocr).OutputPath);
    }

    [Fact]
    public void With_the_option_off_holds_are_ignored_and_the_signature_is_the_old_one()
    {
        var probe = Movie(Sub(2, "eng", codec: Pgs));
        var settings = Ocr();
        settings.OcrLastResort = false;
        Assert.Single(SubtitlePlanner.Plan(probe, settings, Video, ocrHolds: OcrLastResort.Holds(Video, probe, NoFiles, Find())).Ocr);

        // Turning it on checks every video again (once); a server without OCR isn't touched by it.
        Assert.NotEqual(settings.Signature(), Ocr().Signature());
        Assert.DoesNotContain("OcrLast", settings.Signature());
        var noOcr = Ocr();
        noOcr.OcrPictureSubtitles = false;
        Assert.DoesNotContain("OcrLast", noOcr.Signature());
    }

    [Fact]
    public void The_settings_turn_it_on_only_with_ocr()
    {
        Assert.True(new PluginOptions().OcrLastResort);
        Assert.False(MediaProcessor.SettingsFrom(new PluginOptions()).OcrLastResort);
        Assert.True(MediaProcessor.SettingsFrom(new PluginOptions { OcrPictureSubtitles = true }).OcrLastResort);
        Assert.False(MediaProcessor.SettingsFrom(new PluginOptions { OcrPictureSubtitles = true, OcrLastResort = false }).OcrLastResort);
    }

    // ---- a waiting video is looked at again without reading it

    [Fact]
    public void A_waiting_video_keeps_waiting_until_find_subtitles_is_done_with_it()
    {
        Assert.Equal(OcrWait.StillWaiting, OcrLastResort.Recheck(Video, new[] { "eng" }, NoFiles, Find()));
        Assert.Equal(OcrWait.Release, OcrLastResort.Recheck(Video, new[] { "eng" }, NoFiles, Find(gaveUp: true)));
        Assert.Equal(OcrWait.Found, OcrLastResort.Recheck(Video, new[] { "eng" }, NoFiles.Append("My Movie (2020).eng.srt").ToArray(), Find()));
    }

    [Fact]
    public void A_waiting_video_is_released_when_find_subtitles_no_longer_looks()
    {
        var waiting = new[] { "eng" };
        Assert.Equal(OcrWait.Release, OcrLastResort.Recheck(Video, waiting, NoFiles, null));
        Assert.Equal(OcrWait.Release, OcrLastResort.Recheck(Video, waiting, NoFiles, Find(inScope: false)));
        // Its language was unticked on the Matching tab.
        Assert.Equal(OcrWait.Release, OcrLastResort.Recheck(Video, waiting, NoFiles, Find("ger")));
        // A subtitle file with no language now counts for every language, so Find subtitles stops looking.
        Assert.Equal(OcrWait.Release, OcrLastResort.Recheck(Video, waiting, NoFiles.Append("My Movie (2020).srt").ToArray(), Find()));
    }

    [Fact]
    public void With_two_languages_waiting_one_found_and_one_given_up_releases_the_video()
    {
        var files = NoFiles.Append("My Movie (2020).eng.srt").ToArray();
        Assert.Equal(OcrWait.StillWaiting, OcrLastResort.Recheck(Video, new[] { "eng", "ger" }, files, Find("eng,ger")));
        Assert.Equal(OcrWait.Release, OcrLastResort.Recheck(Video, new[] { "eng", "ger" }, files, Find("eng,ger", gaveUp: true)));
    }

    [Fact]
    public void A_video_find_subtitles_passed_over_in_a_whole_run_stops_waiting()
    {
        // Find subtitles went through its whole list after this video began to wait and said nothing about it (it takes
        // the video as having a subtitle, say): it will never answer, so OCR goes ahead rather than wait for ever.
        var since = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
        var probe = Movie(Sub(2, "eng", codec: Pgs));
        var find = Find();

        find.FullPassStartedUtc = since.AddHours(-1);   // the run before it began to wait doesn't count
        Assert.Equal(OcrWait.StillWaiting, OcrLastResort.Recheck(Video, new[] { "eng" }, NoFiles, find, since));
        Assert.Single(OcrLastResort.Holds(Video, probe, NoFiles, find, waitingSinceUtc: since));

        find.FullPassStartedUtc = since.AddHours(3);
        Assert.Equal(OcrWait.Release, OcrLastResort.Recheck(Video, new[] { "eng" }, NoFiles, find, since));
        // ...and planning it again doesn't put it straight back on the waiting list.
        Assert.Empty(OcrLastResort.Holds(Video, probe, NoFiles, find, waitingSinceUtc: since));
        // A video seen for the first time waits for its own turn, whatever ran before.
        Assert.Single(OcrLastResort.Holds(Video, probe, NoFiles, find));
    }

    [Fact]
    public void A_video_find_subtitles_is_still_trying_waits_until_it_gives_up()
    {
        // One download failed the checks in the whole run; the next run tries another. OCR now would make a text file
        // that ends the search, so the video waits for the answer.
        var since = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
        var probe = Movie(Sub(2, "eng", codec: Pgs));
        var find = Find();
        find.FullPassStartedUtc = since.AddHours(3);
        find.Trying = _ => true;
        Assert.Equal(OcrWait.StillWaiting, OcrLastResort.Recheck(Video, new[] { "eng" }, NoFiles, find, since));
        Assert.Single(OcrLastResort.Holds(Video, probe, NoFiles, find, waitingSinceUtc: since));

        find.GaveUp = _ => true;
        Assert.Equal(OcrWait.Release, OcrLastResort.Recheck(Video, new[] { "eng" }, NoFiles, find, since));

        // What counts as "still trying": a download that failed the checks, not a note that cost nothing or "nothing found".
        var state = new FinderStateFile();
        Assert.False(FindFirst.Trying(state, Video));
        state.Failures[Video] = new FailedFind { Kind = FailureKinds.Checks, Count = 1 };
        Assert.True(FindFirst.Trying(state, Video));
        state.Failures[Video] = new FailedFind { Kind = FailureKinds.Save, Count = 0 };
        Assert.False(FindFirst.Trying(state, Video));
        state.Failures[Video] = new FailedFind { Kind = FailureKinds.Nothing, Count = 1 };
        Assert.False(FindFirst.Trying(state, Video));
    }

    [Fact]
    public void The_waiting_list_survives_a_test_run_and_is_dropped_when_every_video_is_checked_again()
    {
        var state = new SubremoverState { SettingsSignature = "a" };
        state.OcrWaiting[Video] = new OcrWaitingVideo { Languages = { "eng" }, SinceUtc = DateTime.UtcNow };

        var preview = state.PreviewFor("a", recheckEverything: false);
        Assert.Equal(new[] { "eng" }, preview.OcrWaiting[Video].Languages);
        preview.OcrWaiting.Clear();
        Assert.Single(state.OcrWaiting);

        // New settings: every video is planned again, which finds the waiting ones anew.
        state.Processed[Video] = new FileStamp();
        Assert.True(state.ApplySettingsSignature("b"));
        Assert.Empty(state.OcrWaiting);
    }

    [Fact]
    public void A_moved_video_keeps_waiting_at_its_new_path()
    {
        var movedTo = Path.Combine("Movies", "My Movie", "My Movie (2020).mkv");
        var stamp = new FileStamp { Size = 5, LastWriteTicksUtc = 7 };
        var state = new SubremoverState();
        state.Processed[Video] = stamp;
        state.OcrWaiting[Video] = new OcrWaitingVideo { Languages = { "eng" }, SinceUtc = DateTime.UtcNow };

        MovedVideos.Reconnect(state, new[] { movedTo }, _ => false, _ => stamp);

        Assert.Equal(new[] { movedTo }, state.OcrWaiting.Keys);
    }

    // ---- when Find subtitles counts as in use, and when it has given up

    private static FinderPluginOptions Finder(bool autoStart = true, bool testMode = false) => new()
    {
        Libraries = "12", WantedLanguages = "eng", UseEmbyAccount = true, AutoStart = autoStart, TestMode = testMode
    };

    [Fact]
    public void Find_subtitles_is_in_use_when_it_is_set_up_and_something_runs_it()
    {
        var now = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(FindFirst.InUse(Finder(), null, stepOn: false, libraryFolders: 1, now));
        Assert.True(FindFirst.InUse(Finder(autoStart: false), null, stepOn: true, 1, now));
        // Neither the run's step nor the daily start: only if it was run by hand in the past week.
        Assert.False(FindFirst.InUse(Finder(autoStart: false), null, false, 1, now));
        Assert.True(FindFirst.InUse(Finder(autoStart: false), new FindSummary { FinishedUtc = now.AddDays(-2) }, false, 1, now));
        Assert.False(FindFirst.InUse(Finder(autoStart: false), new FindSummary { FinishedUtc = now.AddDays(-9) }, false, 1, now));
        Assert.False(FindFirst.InUse(Finder(autoStart: false), new FindSummary { FinishedUtc = now.AddDays(-2), TestMode = true }, false, 1, now));
    }

    [Fact]
    public void Find_subtitles_is_not_in_use_in_test_mode_or_when_it_is_not_set_up()
    {
        var now = DateTime.UtcNow;
        // A test run downloads nothing: videos would wait for ever.
        Assert.False(FindFirst.InUse(Finder(testMode: true), null, true, 1, now));
        Assert.False(FindFirst.InUse(Finder(), null, true, libraryFolders: 0, now));
        var noLanguages = Finder();
        noLanguages.WantedLanguages = "";
        Assert.False(FindFirst.InUse(noLanguages, null, true, 1, now));
        var noAccount = Finder();
        noAccount.UseEmbyAccount = false;
        Assert.False(FindFirst.InUse(noAccount, null, true, 1, now));
    }

    [Fact]
    public void Find_subtitles_gave_up_when_nothing_was_on_offer_or_its_downloads_kept_failing()
    {
        var now = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
        var state = new FinderStateFile();
        Assert.False(FindFirst.GaveUp(state, Video, 2, 30, now));

        state.Failures[Video] = new FailedFind { Kind = FailureKinds.Nothing, Count = 1, LastUtc = now.AddDays(-3) };
        Assert.True(FindFirst.GaveUp(state, Video, 2, 30, now));

        // Its downloads failed the checks once: Find subtitles tries again next run, so OCR still waits.
        state.Failures[Video] = new FailedFind { Kind = FailureKinds.Checks, Count = 1, LastUtc = now };
        Assert.False(FindFirst.GaveUp(state, Video, 2, 30, now));
        state.Failures[Video].Count = 2;
        Assert.True(FindFirst.GaveUp(state, Video, 2, 30, now));
        // "Never stop" (0): OCR steps in after two failed runs rather than wait for ever.
        Assert.True(FindFirst.GaveUp(state, Video, 0, 30, now));
    }

    // ---- one run: the steps and their switches

    [Fact]
    public void With_removing_off_no_video_is_rewritten_but_extract_and_ocr_still_work()
    {
        var options = new PluginOptions
        {
            RunRemoveTracks = false, KeepLanguages = "eng", RemoveHearingImpaired = true, RemoveCommentary = true, MakeRegularDefault = true,
            ExtractTextSubtitles = true, RemoveExtractedFromVideo = true, OcrPictureSubtitles = true, OcrLastResort = false,
            GuessLanguages = true, WrongLanguageTags = WrongLanguageTags.FixTheTag
        };
        var settings = MediaProcessor.SettingsFrom(options);
        Assert.True(settings.LeaveVideoAlone);
        Assert.True(settings.GuessForFilesOnly);
        Assert.False(settings.FixWrongTags);

        var plan = SubtitlePlanner.Plan(Movie(
            Sub(2, "eng", isDefault: false), Sub(3, "eng", sdh: true, isDefault: true), Sub(4, "fre"),
            Sub(5, "eng", codec: Pgs, forced: true), Sub(6, "fre", codec: Pgs)), settings, Video);

        Assert.False(plan.NeedsRemux);
        Assert.Empty(plan.Remove);
        Assert.Equal(5, plan.Keep.Count);
        // Only what would have stayed gets a file: English text and the English forced pictures, not French or SDH.
        Assert.Equal(new[] { 2 }, plan.Extract.Select(e => e.Stream.index));
        Assert.Equal(new[] { 5 }, plan.Ocr.Select(o => o.Stream.index));
    }

    [Fact]
    public void Turning_removing_off_or_on_checks_every_video_again()
    {
        var on = MediaProcessor.SettingsFrom(new PluginOptions());
        var off = MediaProcessor.SettingsFrom(new PluginOptions { RunRemoveTracks = false });
        Assert.False(on.LeaveVideoAlone);
        Assert.NotEqual(on.Signature(), off.Signature());
        Assert.DoesNotContain("NoRemove", on.Signature());
    }

    [Fact]
    public void Both_new_steps_are_on_by_default()
    {
        var options = new PluginOptions();
        Assert.True(options.RunFindSubtitles);
        Assert.True(options.RunRemoveTracks);
        Assert.Equal(SettingsLayout.Steps, SettingsLayout.Tabs[0].Entries.Where(e => e.Kind == SettingsLayout.Step).Select(e => e.Value));
        Assert.All(SettingsLayout.Steps, s => Assert.Equal(typeof(bool), SettingsLayout.Property(s).PropertyType));
    }

    [Fact]
    public void The_status_says_which_step_is_running_and_what_find_subtitles_did()
    {
        var finished = new DateTime(2026, 12, 14, 21, 0, 0, DateTimeKind.Utc);
        Assert.Equal("Running – 4% done (finding subtitles)", RunStatus.Describe(TaskState.Running, 4.2, null, null, "finding subtitles").StatusText);
        Assert.Equal("Running – 40% done", RunStatus.Describe(TaskState.Running, 40, null, null).StatusText);

        var run = new Core.RunSummary { FinishedUtc = finished, Changed = 2, LogFile = "subremover-1.txt", Find = "3 subtitles kept, 1 rejected." };
        var text = RunStatus.Describe(TaskState.Idle, null, null, run).StatusText;
        Assert.Contains("2 changed", text);
        Assert.Contains("Find subtitles: 3 subtitles kept, 1 rejected. Log: subremover-1.txt", text);

        // No libraries ticked for the other steps: the run only found subtitles, which is no failure.
        var findOnly = RunStatus.Describe(TaskState.Idle, null, null, new Core.RunSummary { FinishedUtc = finished, FindOnly = true, Find = "0 subtitles kept." });
        Assert.Contains("only found subtitles", findOnly.StatusText);
        Assert.DoesNotContain("changed", findOnly.StatusText);
    }

    [Fact]
    public void The_daily_start_stays_quiet_while_subtools_runs_find_subtitles_every_day()
    {
        var now = new DateTime(2026, 12, 14, 23, 0, 0, DateTimeKind.Utc);
        Assert.False(RunSchedule.StepKeepsGoing(now, null));
        Assert.True(RunSchedule.StepKeepsGoing(now, now.AddHours(-13)));
        Assert.True(RunSchedule.StepKeepsGoing(now, now.AddHours(-25)));
        // No SubTools run found subtitles for more than a day: the daily start takes over again.
        Assert.False(RunSchedule.StepKeepsGoing(now, now.AddHours(-27)));
    }
}
