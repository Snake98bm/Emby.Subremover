using Emby.Subremover.Core;
using Emby.Subremover.Finder;
using Xunit;
using FileStamp = Emby.Subremover.Core.FileStamp;

namespace Emby.Subremover.Tests;

/// <summary>
/// One list for every step of a run (libraries, path filter, days to keep logs), and the small things from the code
/// review of 1.2 and 1.3 that go with it.
/// </summary>
public class OneListTests
{
    // ---- Find subtitles' own lists are folded into SubTools', once

    [Fact]
    public void A_server_that_only_used_SubFinder_keeps_its_libraries()
    {
        var tools = new PluginOptions();
        var finder = new FinderPluginOptions { Libraries = "12, 13", OnlyPathContains = "My Show" };
        var note = SharedLists.MergeOnce(tools, finder);
        Assert.Equal("12,13", tools.Libraries);
        Assert.Equal("My Show", tools.OnlyPathContains);
        Assert.True(tools.FinderListsMerged);
        Assert.Contains("Run tab", note);

        // Only once: a list cleared later doesn't come back.
        tools.Libraries = "";
        Assert.Null(SharedLists.MergeOnce(tools, finder));
        Assert.Equal("", tools.Libraries);
    }

    [Fact]
    public void Where_both_tools_had_a_list_SubTools_list_stays()
    {
        var tools = new PluginOptions { Libraries = "12,14", OnlyPathContains = "" };
        var note = SharedLists.MergeOnce(tools, new FinderPluginOptions { Libraries = "12", OnlyPathContains = "Movies" });
        Assert.Equal("12,14", tools.Libraries);
        Assert.Equal("", tools.OnlyPathContains);
        Assert.Contains("Check that list", note);   // the lists differed: said in the log

        // The same list on both sides, or none in SubFinder: nothing to tell.
        Assert.Equal("", SharedLists.MergeOnce(new PluginOptions { Libraries = "13,12" }, new FinderPluginOptions { Libraries = "12, 13" }));
        Assert.Equal("", SharedLists.MergeOnce(new PluginOptions { Libraries = "12" }, new FinderPluginOptions()));
    }

    [Fact]
    public void Find_subtitles_reads_SubTools_libraries_path_filter_and_log_days()
    {
        var finder = SharedLists.Apply(new FinderPluginOptions { Libraries = "99", OnlyPathContains = "old", KeepLogDays = 5 },
            new PluginOptions { Libraries = "12", OnlyPathContains = "My Show", KeepLogDays = 45 });
        Assert.Equal(("12", "My Show", 45), (finder.Libraries, finder.OnlyPathContains, finder.KeepLogDays));
    }

    [Fact]
    public void The_three_settings_are_no_longer_on_the_Find_subtitles_page()
    {
        var names = Emby.Subremover.Finder.SettingsLayout.FieldNames;
        Assert.DoesNotContain(nameof(FinderPluginOptions.Libraries), names);
        Assert.DoesNotContain(nameof(FinderPluginOptions.OnlyPathContains), names);
        Assert.DoesNotContain(nameof(FinderPluginOptions.KeepLogDays), names);
        // ...so a save from that page can't write over what SubTools holds.
        Assert.Contains(nameof(PluginOptions.Libraries), Emby.Subremover.SettingsLayout.FieldNames);
    }

    // ---- the Run tab says when step 1 isn't set up

    [Fact]
    public void Step_one_says_when_it_is_not_set_up()
    {
        var ready = new FinderPluginOptions { WantedLanguages = "eng", UseEmbyAccount = true, TestMode = false };
        Assert.Null(FinderModule.StepNote(ready));

        // Its Test mode is a tick box on the Run tab, shown on the step's own line: no warning for it.
        Assert.Null(FinderModule.StepNote(new FinderPluginOptions { WantedLanguages = "eng", UseEmbyAccount = true }));
        Assert.Contains("languages", FinderModule.StepNote(new FinderPluginOptions { WantedLanguages = "", UseEmbyAccount = true, TestMode = false }));
        Assert.Contains("no account", FinderModule.StepNote(new FinderPluginOptions { WantedLanguages = "eng", UseEmbyAccount = false, UseOwnAccount = false, TestMode = false }));
    }

    // ---- two Test modes on the Run tab, each for its own steps

    [Fact]
    public void Find_subtitles_test_mode_is_a_run_tab_setting_carried_over_once()
    {
        // SubFinder's own Test mode was off: it stays off after the update.
        var tools = new PluginOptions();
        Assert.True(tools.FindTestMode);
        SharedLists.MergeOnce(tools, new FinderPluginOptions { TestMode = false });
        Assert.False(tools.FindTestMode);

        // Carried over once only: what the Run tab says later isn't written over by the old file.
        tools.FindTestMode = true;
        Assert.Null(SharedLists.MergeOnce(tools, new FinderPluginOptions { TestMode = false }));
        Assert.True(tools.FindTestMode);

        // Find subtitles goes by the Run tab's box, whatever its own file holds.
        Assert.True(SharedLists.Apply(new FinderPluginOptions { TestMode = false }, tools).TestMode);
        tools.FindTestMode = false;
        Assert.False(SharedLists.Apply(new FinderPluginOptions { TestMode = true }, tools).TestMode);

        // Gone from the Find subtitles tab; on the Run tab under its own heading, in the steps' order.
        Assert.DoesNotContain(nameof(FinderPluginOptions.TestMode), Emby.Subremover.Finder.SettingsLayout.FieldNames);
        var run = Emby.Subremover.SettingsLayout.Tabs.Single(t => t.Id == Emby.Subremover.SettingsTabId.Run).Entries.ToList();
        var heading = run.IndexOf((Emby.Subremover.SettingsLayout.Heading, Emby.Subremover.SettingsLayout.TestModeHeading));
        Assert.True(heading > 0);
        Assert.Equal(new[] { nameof(PluginOptions.FindTestMode), nameof(PluginOptions.DryRun), nameof(PluginOptions.SubtitleFilesInTestMode) },
            run.Skip(heading + 1).Take(3).Select(e => e.Item2));
    }

    [Fact]
    public void Each_test_mode_covers_only_its_own_steps()
    {
        StepMode[] Modes(PluginOptions o) => Emby.Subremover.SettingsLayout.Steps.Select(s => StepModes.For(o, s)).ToArray();
        PluginOptions All(bool find, bool rest, bool files = false) => new PluginOptions
        {
            RunFindSubtitles = true, RunRemoveTracks = true, OcrPictureSubtitles = true, RemoveSubtitleAds = true, FixSubtitleTiming = true,
            FindTestMode = find, DryRun = rest, SubtitleFilesInTestMode = files
        };
        const StepMode T = StepMode.Test, R = StepMode.Real, Off = StepMode.Off;

        Assert.Equal(new[] { T, T, T, T, T }, Modes(All(true, true)));
        Assert.Equal(new[] { R, R, R, R, R }, Modes(All(false, false)));
        // Neither touches the other's steps.
        Assert.Equal(new[] { R, T, T, T, T }, Modes(All(false, true)));
        Assert.Equal(new[] { T, R, R, R, R }, Modes(All(true, false)));
        // The exception: the two subtitle file steps work for real, videos still only test.
        Assert.Equal(new[] { T, T, T, R, R }, Modes(All(true, true, files: true)));
        // It means nothing while the Test mode for steps 2 to 5 is off.
        Assert.Equal(new[] { T, R, R, R, R }, Modes(All(true, false, files: true)));

        var some = All(false, true);
        some.OcrPictureSubtitles = false;
        Assert.Equal(new[] { R, T, Off, T, T }, Modes(some));
        Assert.Equal("Steps TEST ONLY, nothing changed: 2 (remove tracks), 4 (ads in subtitle files), 5 (subtitle file timing); " +
                     "for real: 1 (find subtitles); off: 3 (OCR).", StepModes.Describe(some));
        Assert.False(StepModes.AllTest(some));
        Assert.True(StepModes.AllTest(All(true, true)));
        Assert.False(StepModes.AllTest(All(true, true, files: true)));

        // The names of the two boxes say which steps they cover, by the steps' numbers on the Run tab.
        Assert.Equal(0, System.Array.IndexOf(Emby.Subremover.SettingsLayout.Steps, nameof(PluginOptions.RunFindSubtitles)));
        Assert.StartsWith("Test mode for step 1 ", Emby.Subremover.SettingsLayout.Describe(nameof(PluginOptions.FindTestMode)).Label);
        Assert.StartsWith("Test mode for steps 2 to 5 ", Emby.Subremover.SettingsLayout.Describe(nameof(PluginOptions.DryRun)).Label);
        Assert.Equal(5, Emby.Subremover.SettingsLayout.Steps.Length);
        Assert.Equal(new[] { nameof(PluginOptions.RemoveSubtitleAds), nameof(PluginOptions.FixSubtitleTiming) }, Emby.Subremover.SettingsLayout.Steps.Skip(3));
    }

    // ---- records of videos that left the library

    [Fact]
    public void Records_of_videos_that_left_the_library_are_dropped_after_a_whole_run()
    {
        var movies = Path.Combine("lib", "Movies") + Path.DirectorySeparatorChar;
        var shows = Path.Combine("lib", "Shows") + Path.DirectorySeparatorChar;
        string M(string name) => movies + name;
        var state = new SubremoverState();
        foreach (var v in new[] { M("Here.mkv"), M("Gone.mkv"), M("Filtered.mkv"), shows + "Unticked.mkv" }) state.Processed[v] = new FileStamp();
        state.OcrWaiting[M("Gone.mkv")] = new OcrWaitingVideo();
        state.Failures[M("GoneToo.mkv")] = new FailedVideo();

        var onDisk = new HashSet<string> { M("Here.mkv"), M("Filtered.mkv") };
        var gone = GoneVideos.Forget(state, new[] { M("Here.mkv") }, new[] { movies }, onDisk.Contains, _ => true);

        Assert.Equal(new[] { M("Gone.mkv"), M("GoneToo.mkv") }, gone.OrderBy(g => g));
        // Still on disk (the path filter left it out), or in a library that isn't ticked now: kept.
        Assert.Equal(new[] { M("Filtered.mkv"), M("Here.mkv"), shows + "Unticked.mkv" }, state.Processed.Keys.OrderBy(k => k));
        Assert.Empty(state.OcrWaiting);
        Assert.Empty(state.Failures);
    }

    [Fact]
    public void Nothing_is_dropped_while_the_share_is_away()
    {
        var movies = Path.Combine("lib", "Movies") + Path.DirectorySeparatorChar;
        var state = new SubremoverState();
        state.Processed[movies + "A.mkv"] = new FileStamp();
        state.Processed[movies + "B.mkv"] = new FileStamp();

        // Emby lists nothing and no file can be seen: that is an outage, not 2 deleted videos.
        Assert.Empty(GoneVideos.Forget(state, Array.Empty<string>(), new[] { movies }, _ => false, _ => false));
        Assert.Equal(2, state.Processed.Count);
        // A folder that can't even be asked about counts as away too.
        Assert.Empty(GoneVideos.Forget(state, Array.Empty<string>(), new[] { movies }, _ => false, _ => throw new IOException("network path not found")));
        Assert.Equal(2, state.Processed.Count);
    }

    // ---- a corrected copy of a built-in track that someone deleted

    [Fact]
    public void A_corrected_copy_that_is_gone_needs_a_look()
    {
        var video = new BuiltInVideoRecord
        {
            VideoPath = Path.Combine("m", "Fixed.mkv"), Version = BuiltInTimingStore.Version,
            Tracks = { new BuiltInTrackRecord { Index = 2, Language = "eng", Status = BuiltInStatus.Fixed, OffMs = 2300, File = Path.Combine("m", "Fixed.eng.srt") } }
        };

        // There: not a problem. Not looked at (no way to ask): as before.
        Assert.Empty(BuiltInTimingReport.Build(new[] { video }, "problems", _ => true).Items);
        Assert.Empty(BuiltInTimingReport.Build(new[] { video }, "problems").Items);

        var report = BuiltInTimingReport.Build(new[] { video }, "problems", _ => false);
        Assert.Equal((1, 1), (report.Fixed, report.CopyGone));
        var track = Assert.Single(Assert.Single(report.Items).Tracks);
        Assert.True(track.Problem);
        Assert.Contains("Fixed.eng.srt, is gone", track.Text);
        Assert.Contains("Start over", track.Text);
    }
}
