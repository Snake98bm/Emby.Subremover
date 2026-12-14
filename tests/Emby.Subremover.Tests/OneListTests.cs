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

    // ---- the Run tab says when step 1 won't download anything

    [Fact]
    public void Step_one_says_when_it_only_tests_or_is_not_set_up()
    {
        var ready = new FinderPluginOptions { WantedLanguages = "eng", UseEmbyAccount = true, TestMode = false };
        Assert.Null(FinderModule.StepNote(ready));

        // Find subtitles' own Test mode, on by default: also a real run only tests.
        Assert.Contains("Test mode is on", FinderModule.StepNote(new FinderPluginOptions { WantedLanguages = "eng", UseEmbyAccount = true }));
        Assert.Contains("languages", FinderModule.StepNote(new FinderPluginOptions { WantedLanguages = "", UseEmbyAccount = true, TestMode = false }));
        Assert.Contains("no account", FinderModule.StepNote(new FinderPluginOptions { WantedLanguages = "eng", UseEmbyAccount = false, UseOwnAccount = false, TestMode = false }));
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
