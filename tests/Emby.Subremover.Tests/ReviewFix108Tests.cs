using Emby.Subremover.Core;
using Emby.Subremover.ScheduledTasks;
using Xunit;
using static Emby.Subremover.Tests.TestData;

namespace Emby.Subremover.Tests;

// The fixes from the code review of Dec 1 2026 (1.0.8). Row numbers are the review report's.
public sealed class ReviewFix108Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("subremover-tests-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private string Write(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static FileStamp Stamp(string path) => FileStamp.Of(path);

    // ---- Row 1: the original is never gone before the new file is in its place ----

    [Fact]
    public void Without_backups_a_failed_swap_leaves_the_original()
    {
        var movie = Write("Movie.mkv", "original");
        var missing = Path.Combine(_dir, "Movie.mkv.subremover-tmp");   // never written: moving it in fails

        var result = BackupManager.ReplaceVideo(movie, missing, BackupMode.None, null, null);

        Assert.False(result.Success);
        Assert.Contains("original was put back", result.Message);
        Assert.Equal("original", File.ReadAllText(movie));
        Assert.False(File.Exists(movie + Leftovers.OldSuffix));
    }

    [Fact]
    public void Without_backups_a_good_swap_leaves_no_copy_of_the_original()
    {
        var movie = Write("Movie.mkv", "original");
        var temp = Write("Movie.mkv.subremover-tmp", "new");

        var result = BackupManager.ReplaceVideo(movie, temp, BackupMode.None, null, null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("new", File.ReadAllText(movie));
        Assert.Equal(new[] { movie }, Directory.GetFiles(_dir));
    }

    [Fact]
    public void With_a_kept_backup_a_failed_swap_leaves_the_file_and_the_backup()
    {
        var movie = Write("Movie.mkv", "changed once");
        var backup = Write("Movie.mkv.subremover.bak", "original");

        var result = BackupManager.ReplaceVideo(movie, Path.Combine(_dir, "nothing-here"), BackupMode.NextToOriginal, null, backup);

        Assert.False(result.Success);
        Assert.Equal("changed once", File.ReadAllText(movie));
        Assert.Equal("original", File.ReadAllText(backup));
    }

    [Fact]
    public void An_original_set_aside_by_a_crash_is_put_back_and_never_deleted()
    {
        var movie = Path.Combine(_dir, "Movie.mkv");
        var aside = Write("Movie.mkv" + Leftovers.OldSuffix, "original");
        Write("Movie.mkv" + Leftovers.TempSuffix, "half-moved new file");

        var deleted = Leftovers.Clean(movie);

        Assert.Equal("original", File.ReadAllText(movie));
        Assert.False(File.Exists(aside));
        Assert.Single(deleted);
    }

    [Fact]
    public void A_set_aside_copy_next_to_the_finished_video_is_a_leftover()
    {
        var movie = Write("Movie.mkv", "new");
        var aside = Write("Movie.mkv" + Leftovers.OldSuffix, "original");

        Assert.False(Leftovers.PutBackOriginal(movie));
        Assert.Contains(aside, Leftovers.Clean(movie));
        Assert.Equal("new", File.ReadAllText(movie));
    }

    // ---- Row 2: a backup of an earlier file of the same name is not this file's original ----

    [Fact]
    public void A_backup_in_the_way_is_set_aside_and_the_new_copy_gets_its_own()
    {
        var movie = Write("Movie.mkv", "the upgrade");
        var old = Write("Movie.mkv.subremover.bak", "original of the old copy");
        var temp = Write("Movie.mkv.subremover-tmp", "upgrade without subtitles");

        var result = BackupManager.ReplaceVideo(movie, temp, BackupMode.NextToOriginal, null, null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("upgrade without subtitles", File.ReadAllText(movie));
        Assert.Equal("the upgrade", File.ReadAllText(old));
        Assert.Equal(old, result.OlderBackupFrom);
        Assert.Contains(BackupManager.OlderMark, result.OlderBackupTo);
        Assert.Equal("original of the old copy", File.ReadAllText(result.OlderBackupTo));
        Assert.NotNull(result.NewBackup);
    }

    [Fact]
    public void A_backup_in_the_backup_folder_that_is_in_the_way_is_kept_under_another_name()
    {
        var movie = Write("lib/Movie.mkv", "the upgrade");
        var folder = Path.Combine(_dir, "backups");
        var usual = BackupPaths.For(movie, BackupMode.BackupFolder, folder);
        Directory.CreateDirectory(Path.GetDirectoryName(usual)!);
        File.WriteAllText(usual, "original of the old copy");
        var temp = Write("lib/Movie.mkv.subremover-tmp", "new");

        var result = BackupManager.ReplaceVideo(movie, temp, BackupMode.BackupFolder, folder, null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("the upgrade", File.ReadAllText(usual));
        Assert.Equal("original of the old copy", File.ReadAllText(result.OlderBackupTo));
        Assert.Equal("new", File.ReadAllText(movie));

        // And when the swap fails, the copy this call made goes again, the older backup comes back under its name.
        File.WriteAllText(usual, "stale");
        var failed = BackupManager.ReplaceVideo(movie, Path.Combine(_dir, "nothing-here"), BackupMode.BackupFolder, folder, null);
        Assert.False(failed.Success);
        Assert.Equal("new", File.ReadAllText(movie));
        Assert.Equal("stale", File.ReadAllText(usual));
        Assert.Null(failed.OlderBackupTo);
    }

    [Fact]
    public void The_file_SubRemover_wrote_keeps_its_backup_and_a_replaced_file_does_not()
    {
        var movie = Write("Movie.mkv", "rewritten");
        var backup = Write("Movie.mkv.subremover.bak", "original");
        var state = new SubremoverState();
        state.Backups.Add(new BackupEntry { OriginalPath = movie, BackupPath = backup, CreatedUtc = DateTime.UtcNow.AddDays(-9), Result = Stamp(movie) });

        Assert.Same(state.Backups[0], BackupLedger.OriginalOf(state, movie, Stamp(movie), File.Exists, out var replaced));
        Assert.False(replaced);

        // Someone puts a new copy there (another size).
        File.WriteAllText(movie, "a new, longer copy of the movie");
        Assert.Null(BackupLedger.OriginalOf(state, movie, Stamp(movie), File.Exists, out replaced));
        Assert.True(replaced);
    }

    [Fact]
    public void A_backup_from_before_1_0_8_counts_when_the_file_was_written_with_it()
    {
        var made = new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
        var old = new BackupEntry { OriginalPath = "m.mkv", BackupPath = "m.mkv.subremover.bak", CreatedUtc = made };

        Assert.True(BackupLedger.IsOurOutput(old, new FileStamp { Size = 1, LastWriteTicksUtc = made.AddMinutes(-2).Ticks }));
        Assert.False(BackupLedger.IsOurOutput(old, new FileStamp { Size = 1, LastWriteTicksUtc = made.AddDays(3).Ticks }));
        Assert.False(BackupLedger.IsOurOutput(old, new FileStamp { Size = 1, LastWriteTicksUtc = made.AddYears(-2).Ticks }));
    }

    [Fact]
    public void Recording_a_replaced_file_marks_the_old_backup_and_adds_the_new_one()
    {
        var state = new SubremoverState();
        var old = new BackupEntry { OriginalPath = "m.mkv", BackupPath = "m.mkv.subremover.bak", CreatedUtc = DateTime.UtcNow.AddDays(-9), Changes = new List<string> { "Removed 2 subtitles" } };
        state.Backups.Add(old);
        var now = new FileStamp { Size = 5, LastWriteTicksUtc = 7 };
        var result = new ReplaceResult
        {
            Success = true, BackupPath = "m.mkv.subremover.bak",
            OlderBackupFrom = "m.mkv.subremover.bak", OlderBackupTo = "m.mkv.subremover.bak.older-20261201-120000",
            NewBackup = new BackupEntry { OriginalPath = "m.mkv", BackupPath = "m.mkv.subremover.bak", CreatedUtc = DateTime.UtcNow }
        };

        BackupLedger.Record(state, "m.mkv", result, null, true, now, new List<string> { "Removed 1 subtitle" });

        Assert.True(old.Superseded);
        Assert.Equal("m.mkv.subremover.bak.older-20261201-120000", old.BackupPath);
        Assert.Equal(BackupLedger.SupersededNote, old.Changes[0]);
        var fresh = Assert.Single(BackupLedger.For(state, "m.mkv"));
        Assert.Same(now, fresh.Result);
        Assert.Equal(new[] { "Removed 1 subtitle" }, fresh.Changes);
    }

    [Fact]
    public void A_later_rewrite_keeps_the_backup_and_notes_the_new_file()
    {
        var state = new SubremoverState();
        var kept = new BackupEntry { OriginalPath = "m.mkv", BackupPath = "b", CreatedUtc = DateTime.UtcNow, Changes = new List<string> { "a" }, Result = new FileStamp { Size = 1 } };
        state.Backups.Add(kept);
        var now = new FileStamp { Size = 2 };

        BackupLedger.Record(state, "m.mkv", new ReplaceResult { Success = true, BackupPath = "b" }, kept, false, now, new List<string> { "b" });

        Assert.Single(state.Backups);
        Assert.Same(now, kept.Result);
        Assert.Equal(new[] { "a", "b" }, kept.Changes);
        Assert.False(kept.Superseded);
    }

    // ---- Row 3: one backup per video is restored, the true original ----

    [Fact]
    public void Restore_takes_one_backup_per_file()
    {
        var first = new BackupEntry { OriginalPath = "a.mkv", BackupPath = "a.mkv.subremover.bak", CreatedUtc = new DateTime(2026, 1, 1) };
        var later = new BackupEntry { OriginalPath = "a.mkv", BackupPath = "folder/a.mkv", CreatedUtc = new DateTime(2026, 2, 1) };
        var earlierFile = new BackupEntry { OriginalPath = "a.mkv", BackupPath = "a.mkv.subremover.bak.older-1", CreatedUtc = new DateTime(2025, 1, 1), Superseded = true };
        var other = new BackupEntry { OriginalPath = "b.mkv", BackupPath = "b.mkv.subremover.bak", CreatedUtc = new DateTime(2026, 3, 1) };
        var all = new[] { later, first, earlierFile, other };

        // From Scheduled Tasks: the oldest backup of each file; a backup of an earlier file is not touched.
        var chosen = RestoreBackupsTask.Choose(all, null, null, out var left);
        Assert.Equal(new[] { first, other }, chosen);
        Assert.Empty(left);

        // Ticked together with the file's own backup, the earlier file's backup is left.
        chosen = RestoreBackupsTask.Choose(all, new[] { later.BackupPath, earlierFile.BackupPath }, null, out left);
        Assert.Equal(new[] { later }, chosen);
        Assert.Equal(new[] { earlierFile }, left);

        // Ticked on its own, it is restored.
        chosen = RestoreBackupsTask.Choose(all, new[] { earlierFile.BackupPath }, null, out left);
        Assert.Equal(new[] { earlierFile }, chosen);
    }

    [Fact]
    public void A_videos_backups_are_listed_oldest_first_without_an_earlier_files()
    {
        var state = new SubremoverState();
        state.Backups.Add(new BackupEntry { OriginalPath = "a.mkv", BackupPath = "2", CreatedUtc = new DateTime(2026, 2, 1) });
        state.Backups.Add(new BackupEntry { OriginalPath = "A.MKV", BackupPath = "1", CreatedUtc = new DateTime(2026, 1, 1) });
        state.Backups.Add(new BackupEntry { OriginalPath = "a.mkv", BackupPath = "0", CreatedUtc = new DateTime(2025, 1, 1), Superseded = true });

        Assert.Equal(new[] { "1", "2" }, BackupLedger.For(state, "a.mkv").Select(b => b.BackupPath));
    }

    // ---- Row 5: out of reach is not gone ----

    [Fact]
    public void A_missing_file_in_a_folder_with_other_files_is_gone()
    {
        Write("Movies/Film/film.mkv", "x");
        Assert.False(Storage.MayBeOffline(Path.Combine(_dir, "Movies", "Film", "film.mkv.subremover.bak")));
        // Its own folder was deleted, the library is there.
        Assert.False(Storage.MayBeOffline(Path.Combine(_dir, "Movies", "Other Film", "other.mkv.subremover.bak")));
    }

    [Fact]
    public void A_missing_file_under_an_empty_folder_may_be_an_unmounted_share()
    {
        var mountPoint = Directory.CreateDirectory(Path.Combine(_dir, "mnt", "backups")).FullName;
        Assert.True(Storage.MayBeOffline(Path.Combine(mountPoint, "Movies", "Film", "film.mkv")));
    }

    [Fact]
    public void A_file_that_is_there_is_not_offline()
    {
        Assert.False(Storage.MayBeOffline(Write("a.bak", "x")));
    }

    // ---- Row 6: a backup doesn't follow a video on its file name alone ----

    private const string OldMovie = "/mnt/old/Movies/My Movie (2020)/My Movie (2020).mkv";
    private const string NewMovie = "/mnt/new/Movies/My Movie (2020)/My Movie (2020).mkv";

    private static List<MovedVideos.Move> Reconnect(SubremoverState state, FileStamp stampOfNew, params string[] alsoThere)
    {
        var there = new HashSet<string>(new[] { NewMovie }.Concat(alsoThere), StringComparer.OrdinalIgnoreCase);
        return MovedVideos.Reconnect(state, new[] { NewMovie }, there.Contains, p => there.Contains(p) ? stampOfNew : null);
    }

    [Fact]
    public void A_backup_in_the_backup_folder_stays_with_its_video_when_another_of_that_name_turns_up()
    {
        var state = new SubremoverState();
        state.Backups.Add(new BackupEntry { OriginalPath = OldMovie, BackupPath = "/backups/mnt/old/My Movie (2020).mkv", CreatedUtc = DateTime.UtcNow.AddDays(-30), Result = new FileStamp { Size = 1000, LastWriteTicksUtc = 42 } });

        var moves = Reconnect(state, new FileStamp { Size = 2222, LastWriteTicksUtc = 99 });

        Assert.Empty(moves);
        Assert.Equal(OldMovie, state.Backups[0].OriginalPath);
    }

    [Fact]
    public void A_backup_in_the_backup_folder_follows_the_file_SubRemover_wrote()
    {
        var written = new FileStamp { Size = 1000, LastWriteTicksUtc = 42 };
        var state = new SubremoverState();
        state.Backups.Add(new BackupEntry { OriginalPath = OldMovie, BackupPath = "/backups/mnt/old/My Movie (2020).mkv", CreatedUtc = DateTime.UtcNow.AddDays(-30), Result = written });

        var moves = Reconnect(state, new FileStamp { Size = 1000, LastWriteTicksUtc = 42 });

        Assert.Single(moves);
        Assert.Equal(NewMovie, state.Backups[0].OriginalPath);
        Assert.Equal("/backups/mnt/old/My Movie (2020).mkv", state.Backups[0].BackupPath);
    }

    [Fact]
    public void A_backup_next_to_the_video_follows_it_when_the_backup_file_is_there_too()
    {
        var state = new SubremoverState();
        state.Backups.Add(new BackupEntry { OriginalPath = OldMovie, BackupPath = OldMovie + BackupPaths.SideBySideSuffix, CreatedUtc = DateTime.UtcNow.AddDays(-30) });

        Assert.Empty(Reconnect(state, new FileStamp { Size = 5 }));
        Assert.Single(Reconnect(state, new FileStamp { Size = 5 }, NewMovie + BackupPaths.SideBySideSuffix));
        Assert.Equal(NewMovie + BackupPaths.SideBySideSuffix, state.Backups[0].BackupPath);
    }

    // ---- Row 4: the OCR download trusts nothing but what the video itself says ----

    [Fact]
    public void An_offer_is_made_again_from_the_video_and_made_up_ones_are_refused()
    {
        const string video = @"D:\Movies\My Movie (2020)\My Movie (2020).mkv";
        var probe = Movie(Sub(2, "eng", codec: "hdmv_pgs_subtitle"), Sub(3, "eng"));

        var real = OcrOffer.For(probe, video, "en").Single();
        var verified = OcrOffer.Verified(OcrOffer.FromId(real.ToId()), probe);
        Assert.Equal((2, "eng", "eng"), (verified.StreamIndex, verified.Language, verified.TesseractLanguage));

        // A made-up Tesseract language is dropped: the real one is worked out from the searched language.
        var forged = OcrOffer.FromId(new OcrOffer { VideoPath = video, StreamIndex = 2, Language = "eng", TesseractLanguage = "../../../evil" }.ToId());
        Assert.Equal("eng", OcrOffer.Verified(forged, probe).TesseractLanguage);

        // A text track, a track that isn't there, and a language OCR can't read are refused.
        Assert.Null(OcrOffer.Verified(new OcrOffer { VideoPath = video, StreamIndex = 3, Language = "eng" }, probe));
        Assert.Null(OcrOffer.Verified(new OcrOffer { VideoPath = video, StreamIndex = 9, Language = "eng" }, probe));
        Assert.Null(OcrOffer.Verified(new OcrOffer { VideoPath = video, StreamIndex = 2, Language = "../x" }, probe));
    }

    [Theory]
    [InlineData("eng", true)]
    [InlineData("chi_sim", true)]
    [InlineData("deu_frak", true)]
    [InlineData("../eng", false)]
    [InlineData("eng:x=1", false)]
    [InlineData("eng/../../x", false)]
    [InlineData("ENG", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_plain_language_names_reach_a_path_an_address_or_ffmpeg(string name, bool ok)
    {
        Assert.Equal(ok, Tessdata.IsLanguageName(name));
        if (ok) return;
        Assert.Throws<ArgumentException>(() => new Tessdata(_dir).FileFor(name));
        Assert.Throws<ArgumentException>(() => FfmpegArgs.Ocr("in.mkv", 2, name, "out.srt"));
    }

    [Fact]
    public async Task A_bad_language_name_is_refused_before_anything_is_downloaded()
    {
        Assert.Contains("not a Tesseract language", await new Tessdata(_dir).Ensure("../x", CancellationToken.None));
    }

    // ---- Row 8: language files come from a fixed release ----

    [Fact]
    public void Language_files_come_from_the_pinned_release_first()
    {
        Assert.Equal("https://github.com/tesseract-ocr/tessdata_fast/raw/4.1.0/eng.traineddata", Tessdata.UrlFor("eng", false, true));
        Assert.Equal("https://github.com/tesseract-ocr/tessdata_best/raw/4.1.0/eng.traineddata", Tessdata.UrlFor("eng", true, true));
        Assert.EndsWith("/raw/main/eng.traineddata", Tessdata.UrlFor("eng", false, false));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("md5:00ff", false)]
    [InlineData("sha256:00ff", false)]
    [InlineData("sha256:54ec991ac9192c5702438e617c24d913ad389cfc411e774ab597c081a9493c22", true)]
    public void An_update_needs_a_whole_sha256(string digest, bool ok)
    {
        Assert.Equal(ok, UpdateInstaller.HasChecksum(digest));
    }

    // ---- Row 9: two plugins' update checks don't wait for each other ----

    [Fact]
    public void Another_plugins_update_check_is_not_a_running_task()
    {
        Assert.True(RestartRules.IsUpdateCheck("SubFinderCheckForUpdates"));
        Assert.False(RestartRules.IsUpdateCheck("RefreshLibrary"));
        Assert.Equal((false, true), RestartRules.Sort(new[] { "SubFinderCheckForUpdates" }));
        Assert.Equal((true, true), RestartRules.Sort(new[] { "SubFinderCheckForUpdates", "RefreshLibrary" }));

        Assert.Equal(RestartStep.WaitForOtherUpdate, RestartRules.Next(null, true, false));
        Assert.Equal(RestartStep.Restart, RestartRules.Next(null, true, true));
        Assert.Equal(RestartStep.Restart, RestartRules.Next(null, false, false));
        Assert.Equal(RestartStep.Wait, RestartRules.Next("someone is watching", true, true));
    }

    // ---- Rows 10 and 13: the shared hash file ----

    [Fact]
    public void A_look_up_cut_short_by_the_days_limit_is_done_again()
    {
        var store = new OriginalHashStore(_dir, new TestJsonSerializer());
        var today = DateTime.UtcNow;
        store.Add("a.mkv", new OriginalHash { Hash = "1", CheckedUtc = today, Downloaded = { "a.eng.srt" }, Rejected = 1, Unfinished = true });
        store.Add("b.mkv", new OriginalHash { Hash = "2", CheckedUtc = today });

        Assert.False(store.Has("a.mkv"));
        Assert.True(store.Has("b.mkv"));
        Assert.Equal(2, store.DownloadsOn(today));
        Assert.Equal(1, store.UnfinishedToday("a.mkv", today).Rejected);
        Assert.Null(store.UnfinishedToday("a.mkv", today.AddDays(1)));
        Assert.Null(store.UnfinishedToday("b.mkv", today));
    }

    [Fact]
    public void A_damaged_hash_file_is_set_aside_not_written_over()
    {
        var file = Path.Combine(_dir, OriginalHashStore.FileName);
        File.WriteAllText(file, "{ \"a.mkv\": { \"Hash\": \"12\", this is not JSON any more");
        var store = new OriginalHashStore(_dir, new TestJsonSerializer());

        Assert.Throws<IOException>(() => store.DownloadsOn(DateTime.UtcNow));
        store.Add("b.mkv", new OriginalHash { Hash = "2", CheckedUtc = DateTime.UtcNow });

        var aside = Assert.Single(Directory.GetFiles(_dir, OriginalHashStore.FileName + ".damaged-*"));
        Assert.Contains("this is not JSON", File.ReadAllText(aside));
        Assert.True(store.Has("b.mkv"));
    }

    // ---- Row 11: each kind of log has its own 30 places ----

    [Fact]
    public void Restore_logs_take_no_places_among_the_run_logs()
    {
        Assert.True(RunLog.IsOfKind("subremover-20261201-140000.txt", "subremover"));
        Assert.False(RunLog.IsOfKind("subremover-restore-20261201-140000.txt", "subremover"));
        Assert.True(RunLog.IsOfKind("subremover-restore-20261201-140000.txt", "subremover-restore"));

        for (var day = 10; day < 14; day++) Write($"subremover-202611{day}-010000.txt", "run");
        for (var day = 10; day < 14; day++) Write($"subremover-restore-202611{day}-010000.txt", "restore");

        RunLog.DeleteOldFiles(_dir, "subremover", 3, 30, 3, DateTime.UtcNow);

        var names = Directory.GetFiles(_dir).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(7, names.Length);
        Assert.DoesNotContain("subremover-20261110-010000.txt", names);
        Assert.Equal(4, names.Count(n => n!.StartsWith("subremover-restore-")));
    }

    // ---- Row 12: totals are added when a video takes its turn ----

    [Fact]
    public void Tallies_add_up()
    {
        var totals = new RunTotals { LanguagesGuessed = 1, WrongTags = 2 };
        totals.Add(new RunTotals { LanguagesGuessed = 3, SdhSpotted = 4 });
        totals.Add(null);
        Assert.Equal((4, 2, 4), (totals.LanguagesGuessed, totals.WrongTags, totals.SdhSpotted));
    }

    // ---- "Running – N% done" is this run's progress ----

    [Theory]
    [InlineData(40, 4000, 0, 5, 1)]       // passing over videos done earlier: the share of all videos
    [InlineData(160, 4000, 1, 5, 20)]     // one of the five this run may change
    [InlineData(165, 4000, 4, 5, 80)]
    [InlineData(166, 4000, 5, 5, 100)]    // the limit is reached: the run is over
    [InlineData(2000, 4000, 0, 0, 50)]    // no limit: the share of all videos
    [InlineData(3900, 4000, 1, 5, 97.5)]  // nearly through the list: whichever is further
    [InlineData(0, 0, 0, 0, 0)]
    public void Percent_done_is_the_share_of_what_this_run_will_do(int checkedSoFar, int total, int changes, int limit, double expected)
    {
        Assert.Equal(expected, RemoveSubtitlesTask.PercentDone(checkedSoFar, total, changes, limit), 3);
    }

    // ---- Free space is checked before a video is rewritten ----

    private const long GB = 1L << 30;

    [Fact]
    public void A_rewrite_needs_room_for_the_new_file()
    {
        Assert.Null(FreeSpace.Problem(10 * GB, 11 * GB, false, null, false));
        Assert.Contains("next to the video", FreeSpace.Problem(10 * GB, 10 * GB, false, null, false));
        // A small video still wants 200 MB of margin.
        Assert.NotNull(FreeSpace.Problem(50L << 20, 200L << 20, false, null, false));
        Assert.Null(FreeSpace.Problem(50L << 20, 300L << 20, false, null, false));
    }

    [Fact]
    public void A_backup_copy_needs_room_too()
    {
        Assert.Contains("backup folder", FreeSpace.Problem(10 * GB, 50 * GB, true, 5 * GB, false));
        Assert.Null(FreeSpace.Problem(10 * GB, 50 * GB, true, 50 * GB, false));
        // On the same drive or share, one pool pays for both.
        Assert.Contains("the new file and the backup", FreeSpace.Problem(10 * GB, 15 * GB, true, 15 * GB, true));
        Assert.Null(FreeSpace.Problem(10 * GB, 21 * GB, true, 21 * GB, true));
    }

    [Fact]
    public void Free_space_that_cant_be_told_never_blocks_a_video()
    {
        Assert.Null(FreeSpace.Problem(10 * GB, null, false, null, false));
        Assert.Null(FreeSpace.Problem(10 * GB, null, true, null, true));
        Assert.Null(FreeSpace.Available(null));
    }

    [Fact]
    public void Keep_free_stops_a_rewrite_that_would_leave_too_little()
    {
        // 105 GB free, a 10 GB video: room for the file, but it would leave under 100 GB.
        Assert.Contains("kept free where the video is", FreeSpace.Problem(10 * GB, 105 * GB, false, null, false, 100 * GB));
        Assert.Null(FreeSpace.Problem(10 * GB, 120 * GB, false, null, false, 100 * GB));
        // A copied backup on the same share pays twice.
        Assert.NotNull(FreeSpace.Problem(10 * GB, 115 * GB, true, 115 * GB, true, 100 * GB));
        Assert.Null(FreeSpace.Problem(10 * GB, 125 * GB, true, 125 * GB, true, 100 * GB));
        // A backup folder on another drive is held to the same floor.
        Assert.Contains("kept free in the backup folder", FreeSpace.Problem(10 * GB, 500 * GB, true, 105 * GB, false, 100 * GB));
        // 0 = off: only the old room check.
        Assert.Null(FreeSpace.Problem(10 * GB, 15 * GB, false, null, false, 0));
        // Unknown free space never blocks.
        Assert.Null(FreeSpace.Problem(10 * GB, null, false, null, false, 100 * GB));
    }

    [Fact]
    public void Free_space_of_a_real_folder_can_be_read()
    {
        var free = FreeSpace.Available(_dir);
        Assert.True(free > 0);
        Assert.NotNull(FreeSpace.VolumeOf(_dir));
        // A tiny file on a disk with room: no problem.
        Assert.Null(FreeSpace.ProblemFor(Write("small.mkv", "x"), BackupMode.BackupFolder, _dir, false));
    }

    [Fact]
    public void The_status_line_says_when_videos_waited_for_disk_space()
    {
        var status = RunStatus.Describe(null, null, null, new RunSummary { FinishedUtc = DateTime.UtcNow, Changed = 2, NoSpace = 3, LogFile = "x.txt" });
        Assert.Contains("3 left unchanged: not enough free disk space", status.StatusText);
    }
}
