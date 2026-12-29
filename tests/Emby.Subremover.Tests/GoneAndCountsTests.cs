using Emby.Subremover.Core;
using Emby.Subremover.Finder;
using Emby.Subremover.Finder.Core;
using Xunit;

namespace Emby.Subremover.Tests;

/// <summary>The numbers of <see cref="WorkDone"/> are for the whole plugin: no other test may clean a subtitle meanwhile.</summary>
[CollectionDefinition("Work done", DisableParallelization = true)]
public class WorkDoneCollection { }

/// <summary>1.6.2: videos that left come off the lists, and the boxes above the tabs keep their numbers.</summary>
[Collection("Work done")]
public class GoneAndCountsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("subtools-gone").FullName;

    public void Dispose()
    {
        // Nothing of another test may be counted into this folder.
        WorkDone.Start(null, null);
        WorkItems.Start(null, null, null);
        Directory.Delete(_folder, true);
    }

    private const string Movies = @"\\nas\Movies\";

    [Fact]
    public void Only_a_video_gone_from_Emby_and_from_disk_has_left()
    {
        var videos = new[] { Movies + "Gone.mkv", Movies + "OnDisk.mkv", Movies + "InEmby.mkv", @"\\other\Unknown.mkv" };
        var left = GoneVideos.Find(videos, v => v.EndsWith("InEmby.mkv"), new[] { Movies }, v => v.EndsWith("OnDisk.mkv"), _ => true);
        Assert.Equal(new[] { Movies + "Gone.mkv" }, left);
    }

    [Fact]
    public void A_share_that_drops_out_while_looking_drops_nothing()
    {
        var looks = 0;
        // Up when first asked, away the second time.
        Assert.Empty(GoneVideos.Find(new[] { Movies + "A.mkv" }, _ => false, new[] { Movies }, _ => false, _ => looks++ == 0));
        // Files not seen at first, back a moment later.
        var asked = 0;
        Assert.Empty(GoneVideos.Find(new[] { Movies + "A.mkv" }, _ => false, new[] { Movies }, _ => asked++ > 0, _ => true));
        // Emby can't be asked.
        Assert.Empty(GoneVideos.Find(new[] { Movies + "A.mkv" }, _ => throw new InvalidOperationException(), new[] { Movies }, _ => false, _ => true));
    }

    [Fact]
    public void A_video_deleted_during_a_run_is_told_from_a_share_that_is_away()
    {
        Assert.True(GoneVideos.LeftMeanwhile(Movies + "A.mkv", new[] { Movies }, _ => false, _ => true));
        Assert.False(GoneVideos.LeftMeanwhile(Movies + "A.mkv", new[] { Movies }, _ => false, _ => false));
        Assert.False(GoneVideos.LeftMeanwhile(Movies + "A.mkv", new[] { Movies }, _ => true, _ => true));
    }

    [Fact]
    public void Still_needed_is_there_after_a_restart_and_follows_runs()
    {
        var list = new StillNeededList(_folder);
        Assert.Null(list.Count);
        list.Set("early.mkv", true);            // never counted: nothing to go by
        Assert.Null(list.Count);

        var counted = new DateTime(2026, 12, 24, 11, 0, 0, DateTimeKind.Utc);
        list.Replace(new[] { "a.mkv", "b.mkv", "c.mkv" }, counted);
        list.Set("A.mkv", false);
        list.Set("new.mkv", true);
        list.Set("newer.mkv", true);
        list.Save();

        var later = new StillNeededList(_folder);
        Assert.Equal((4, counted), (later.Count, later.CountedUtc));
        later.Replace(null, counted);           // no libraries ticked any more
        Assert.Null(new StillNeededList(_folder).Count);
    }

    [Fact]
    public void The_note_says_the_number_is_kept_while_a_run_goes()
    {
        var at = DateTime.UtcNow;
        Assert.EndsWith(", updated by this run", FinderModule.StillNeededNote(12, at, new CountSnapshot(), true));
        Assert.Equal("counted after this run", FinderModule.StillNeededNote(null, null, new CountSnapshot(), true));
        Assert.Equal("counting again…", FinderModule.StillNeededNote(12, at, new CountSnapshot { Counting = true }, false));
        Assert.Contains("couldn't count again: off", FinderModule.StillNeededNote(12, at, new CountSnapshot { Problem = "off" }, false));
    }

    [Fact]
    public void Work_done_begins_with_what_the_run_logs_say_and_adds_up()
    {
        var logs = Directory.CreateDirectory(Path.Combine(_folder, "logs")).FullName;
        File.WriteAllText(Path.Combine(logs, "subremover-20261220-030000.txt"),
            "2026-12-20 03:00:00.000 Info  SubRemover: ads in subtitle files: 7 ad lines removed from 3 of 20 subtitle files\r\n" +
            "2026-12-20 03:00:00.000 Info  SubRemover: subtitle timing: 20 subtitle files of 9 videos checked: 4 moved, 0 deleted, 1 left alone (need more than a shift); built-in subtitles of 9 videos: 9 text tracks measured, 5 in sync, 2 off and got a corrected .srt, 1 off but\r\n" +
            "2026-12-20 03:00:00.000 Info  " + new RunTotals { VideosRewritten = 5, TracksRemoved = 31, OcrFiles = 2 }.Describe(false) + "\r\n");
        File.WriteAllText(Path.Combine(logs, "subremover-20261221-030000.txt"),
            "2026-12-21 03:00:00.000 Info  SubRemover: ads in subtitle files (test mode): 3 of 20 subtitle files have ads (9 lines; nothing removed)\n" +
            "2026-12-21 03:00:00.000 Info  " + new RunTotals { VideosRewritten = 100, TracksRemoved = 100 }.Describe(true) + "\n");
        File.WriteAllText(Path.Combine(logs, "subremover-restore-20261221-040000.txt"), "    subtitle tracks removed:    500\n");

        WorkDone.Start(_folder, logs);
        WorkDone.Add(WorkDone.TracksRemoved, 4);
        WorkDone.Add(WorkDone.TracksRemoved, 0);
        var done = WorkDone.Load();
        Assert.Equal((5L, 35L, 2L, 7L, 6L), (done[WorkDone.VideosRewritten], done[WorkDone.TracksRemoved], done[WorkDone.OcrFiles], done[WorkDone.AdLines], done[WorkDone.TimingFixed]));
        Assert.NotNull(done.SinceUtc);

        WorkDone.Start(_folder, logs);          // the next start doesn't count the logs again
        Assert.Equal(35, WorkDone.Load()[WorkDone.TracksRemoved]);
    }

    [Fact]
    public void Each_number_has_the_files_behind_it_and_starts_with_what_is_still_known()
    {
        var since = new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);
        var state = new SubremoverState();
        state.Backups.Add(new BackupEntry { OriginalPath = Movies + "A.en.srt", CreatedUtc = since.AddDays(1), Changes = new List<string>
            { string.Format(SubtitleAdFiles.BackupNote, 3, "s"), string.Format(SubtitleTimingFiles.ShiftNote, "+1.20 s") } });
        state.Backups.Add(new BackupEntry { OriginalPath = Movies + "B.mkv", CreatedUtc = since.AddDays(2), Changes = new List<string> { "Removed 2 subtitles: French, German · default now English" } });
        state.Backups.Add(new BackupEntry { OriginalPath = Movies + "Old.mkv", CreatedUtc = since.AddDays(-2), Changes = new List<string> { "Removed 9 subtitles: French" } });
        state.OcrFiles[Movies + "C.en.pgs.srt"] = new OcrRecord { MadeUtc = since.AddDays(1) };
        var builtIn = new BuiltInVideoRecord { VideoPath = Movies + "D.mkv", CheckedUtc = since.AddDays(3), Tracks =
            { new BuiltInTrackRecord { Status = BuiltInStatus.Fixed, File = Movies + "D.en.srt", Note = "wrote a corrected copy" }, new BuiltInTrackRecord { Status = "other" } } };

        WorkDone.Start(_folder, _folder);
        WorkItems.Start(_folder, since, () => WorkItems.Earlier(state, new[] { builtIn }));
        Assert.Equal((3L, "removed 3 ad lines"), WorkItems.Load(WorkDone.AdLines).Select(i => (i.Count, i.Detail)).Single());
        Assert.Equal((2L, "French, German"), WorkItems.Load(WorkDone.TracksRemoved).Select(i => (i.Count, i.Detail)).Single());
        Assert.Equal(new[] { Movies + "D.en.srt", Movies + "A.en.srt" }, WorkItems.Load(WorkDone.TimingFixed).Select(i => i.Path));

        WorkDone.Add(WorkDone.AdLines, 2, Movies + "E.en.srt", "Visit\tsite.com\r\nnow");
        WorkDone.Add(WorkDone.AdLines, 0, Movies + "F.en.srt", "nothing");
        File.AppendAllText(Path.Combine(_folder, WorkItems.FileName), "6390000");      // cut short as Emby was ended
        WorkItems.Start(_folder, since, () => throw new InvalidOperationException("only the first time"));
        var ads = WorkItems.Load(WorkDone.AdLines);
        Assert.Equal(new[] { Movies + "E.en.srt", Movies + "A.en.srt" }, ads.Select(i => i.Path));
        Assert.Equal("Visit site.com  now", ads[0].Detail);
        Assert.Equal(2, WorkDone.Load()[WorkDone.AdLines]);
    }

    [Fact]
    public void A_count_list_says_what_it_misses_and_searches_all_rows()
    {
        var entries = Enumerable.Range(1, 1200).Select(i => new CountLists.Entry { Path = $"/movies/Movie {i}/Movie {i}.en.srt", Detail = i % 2 == 0 ? "visit site.com" : "rate it", Count = 2 }).ToList();
        var all = CountLists.List(entries, "", "Removed", "When", 2405, "ad line", "ad lines");
        Assert.Equal(CountLists.Most, all.Items.Count);
        Assert.Equal("2,400 ad lines in 1,200 files. 5 more were only counted: earlier versions didn't note which files they were in. " +
                     "The first 1,000 are shown; use the search for the others.", all.Note);
        var one = CountLists.List(entries, " movie 1200.EN ", "Removed", "When", 2400, "ad line", "ad lines");
        Assert.Equal(("Movie 1200.en.srt", "1 of 1,200 rows have \"movie 1200.EN\"."), (Assert.Single(one.Items).File, one.Note));
        Assert.Equal("Nothing yet.", CountLists.List(new List<CountLists.Entry>(), null, "Removed", "When", 0, "ad line", "ad lines").Note);
    }

    [Fact]
    public void The_status_lists_the_file_each_queue_has_in_hand()
    {
        using (NowWorking.Begin(NowWorking.Queue.SubtitleFiles, "Checking subtitle timing of", Movies + "C.mkv"))
        using (NowWorking.Begin(NowWorking.Queue.Videos, "Checking", Movies + "B.mkv"))
        using (NowWorking.Begin(NowWorking.Queue.Find, "Finding a subtitle for", Movies + "A.mkv"))
        {
            NowWorking.VideoStep(Movies + "B.mkv", "Removing subtitles from");
            NowWorking.VideoStep(Movies + "A.mkv", "Rewriting");      // not in the video queue
            var status = RunStatus.Describe(MediaBrowser.Model.Tasks.TaskState.Running, 40, null, null, "Find subtitles 7%", NowWorking.Lines());
            Assert.Equal("Running – 40% done (Find subtitles 7%)\nFinding a subtitle for: A.mkv\nRemoving subtitles from: B.mkv\nChecking subtitle timing of: C.mkv", status.StatusText);
            Assert.Equal("\nFinding a subtitle for: A.mkv", NowWorking.Lines(NowWorking.Queue.Find));
        }
        Assert.Equal("", NowWorking.Lines());
    }
}
