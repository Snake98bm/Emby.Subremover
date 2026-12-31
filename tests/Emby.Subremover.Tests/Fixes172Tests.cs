using Emby.Subremover.Core;
using Emby.Subremover.Finder;
using Emby.Subremover.Finder.Core;
using Emby.Subremover.ScheduledTasks;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Logging;
using SubToolsFinder.Tests;
using Xunit;
using FileStamp = Emby.Subremover.Core.FileStamp;
using SrtAdCleaner = Emby.Subremover.Core.SrtAdCleaner;
using SubtitleAdRules = Emby.Subremover.Core.SubtitleAdRules;

namespace Emby.Subremover.Tests;

// 1.7.2: originals left behind by a failed swap, settings files that can't be read, backups that may be the only copy.
public sealed class Fixes172Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("subremover-tests-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private string Write(string name, string content = "x")
    {
        var path = Path.Combine(_dir, name.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    // ---- a swap that failed half-way

    [Fact]
    public void An_original_left_under_another_name_is_put_back_and_the_note_goes()
    {
        var bak = Write("A/Movie.mkv.subremover.bak", "original");
        var video = Path.Combine(_dir, "A", "Movie.mkv");
        var state = new SubremoverState();
        Leftovers.NoteMissing(state, video, new ReplaceResult { OriginalAt = bak });

        Assert.Single(Leftovers.PutBackMissing(state));

        Assert.Equal("original", File.ReadAllText(video));
        Assert.False(File.Exists(bak));
        Assert.Empty(state.MissingOriginals);
    }

    [Fact]
    public void A_video_that_is_there_again_is_left_alone()
    {
        var bak = Write("A/Movie.mkv.subremover.bak", "original");
        var video = Write("A/Movie.mkv", "a new copy");
        var state = new SubremoverState();
        state.MissingOriginals.Add(new MissingOriginal { Path = video, From = bak });

        Assert.Empty(Leftovers.PutBackMissing(state));

        Assert.Equal("a new copy", File.ReadAllText(video));
        Assert.True(File.Exists(bak));
        Assert.Empty(state.MissingOriginals);
    }

    [Fact]
    public void While_the_share_is_away_the_note_stays_and_survives_a_restart()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Mount"));   // empty: nothing mounted
        var video = Path.Combine(_dir, "Mount", "Movie.mkv");
        var state = new SubremoverState();
        state.MissingOriginals.Add(new MissingOriginal { Path = video, From = video + ".subremover.bak" });
        Assert.Empty(Leftovers.PutBackMissing(state));

        var store = new StateStore(_dir, new TestJsonSerializer());
        store.Save(state);
        Assert.Equal(video, Assert.Single(store.Load().MissingOriginals).Path);
    }

    // ---- settings files

    private OptionsStore Settings() => new(_dir, "Subremover", new TestJsonSerializer(), new NullLogger());

    [Fact]
    public void A_damaged_settings_file_falls_back_to_the_save_before_it()
    {
        var store = Settings();
        store.Save(new PluginOptions { KeepLanguages = "eng" });
        store.Save(new PluginOptions { KeepLanguages = "eng,spa" });
        store.Save(new PluginOptions { KeepLanguages = "eng,spa,fre" });
        File.WriteAllText(store.FilePath, "{ \"KeepLang");

        var after = Settings();
        Assert.Equal("eng,spa", after.Get().KeepLanguages);
        Assert.Contains("damaged", after.Problem);
        Assert.True(File.Exists(store.FilePath + ".unreadable"));

        // Saving puts it right, and the good copy isn't replaced by the damaged file.
        after.Save(after.GetCopy());
        Assert.Null(after.Problem);
        Assert.Null(Settings().Problem);
        Assert.Contains("eng,spa", File.ReadAllText(store.FilePath + ".previous"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    public void An_empty_settings_file_counts_as_damaged(string content)
    {
        File.WriteAllText(Path.Combine(_dir, "Subremover.json"), content);
        var store = Settings();
        Assert.Equal(new PluginOptions().KeepLanguages, store.Get().KeepLanguages);
        Assert.Contains("damaged", store.Problem);
    }

    [Fact]
    public void A_settings_file_that_cannot_be_opened_is_never_saved_over_nor_used_for_a_run()
    {
        // A folder where the file should be can't be opened as a file, but File.Exists says no; so a locked file instead.
        var file = Write("s.json", "real");
        var locked = true;
        var settings = new SettingsFile<string>(file, s => new StreamReader(s).ReadToEnd(), (t, s) => { using var w = new StreamWriter(s, leaveOpen: true); w.Write(t); }) { WaitMs = 1 };
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Null(settings.Load());
            Assert.True(settings.Blocked);
            Assert.Throws<IOException>(() => settings.Save("defaults"));
        }
        locked = false;
        Thread.Sleep(60);
        Assert.Equal("real", settings.Load());
        Assert.False(settings.Blocked || locked);
    }

    [Fact]
    public void A_first_start_has_no_problem()
    {
        var store = Settings();
        store.Get();
        Assert.Null(store.Problem);
        store.Save(store.GetCopy());
        Assert.Null(store.Problem);
    }

    // ---- backups that may be the only copy

    [Fact]
    public void A_moved_backup_of_a_listed_video_is_marked()
    {
        Write("New/Movie.mkv", "video");
        Write("New/Movie.mkv.subremover.bak", "original");
        Write("Other/Film.mkv", "video");
        Write("Other/Film.mkv.subremover.bak", "left behind");
        var renamed = Write("Renamed/Better Name.mkv.subremover.bak", "renamed original");
        Write("Renamed/Better Name.mkv", "video");
        var entries = new[]
        {
            new BackupEntry { OriginalPath = Path.Combine(_dir, "Old", "Movie.mkv"), BackupPath = Path.Combine(_dir, "Old", "Movie.mkv.subremover.bak") },
            new BackupEntry
            {
                OriginalPath = Path.Combine(_dir, "Renamed", "Name.mkv"), BackupPath = Path.Combine(_dir, "Renamed", "Name.mkv.subremover.bak"),
                StartedFrom = new List<FileStamp> { FileStamp.Of(renamed) }
            }
        };

        var found = BackupCleanup.FindOrphans(new[] { _dir }, entries.Select(e => e.BackupPath), out _, entries: entries);

        Assert.Equal(new[] { "Better Name.mkv.subremover.bak", "Movie.mkv.subremover.bak" },
            found.Where(o => o.MayBeListed).Select(o => Path.GetFileName(o.Path)).OrderBy(n => n));
        Assert.Equal("Film.mkv.subremover.bak", Path.GetFileName(Assert.Single(found, o => !o.MayBeListed).Path));

        var files = new Plugin.CleanupPlan { Orphans = found }.Files();
        Assert.Equal(2, files.Count(f => f.Delete && f.Unticked));
        Assert.Equal(1, files.Count(f => f.Delete && !f.Unticked));
    }

    [Fact]
    public void An_old_backup_whose_video_is_missing_is_listed_but_not_ticked()
    {
        var old = new BackupEntry { OriginalPath = Path.Combine(_dir, "Gone.mkv"), BackupPath = Path.Combine(_dir, "Gone.mkv.subremover.bak"), CreatedUtc = new DateTime(2026, 12, 1) };
        Assert.True(RemoveSubtitlesTask.MayBeOnlyCopy(old));
        Assert.False(RemoveSubtitlesTask.MayBeOnlyCopy(new BackupEntry { OriginalPath = Write("There.mkv"), BackupPath = "x" }));

        var file = Assert.Single(new Plugin.CleanupPlan { Old = { old }, OnlyCopy = { old } }.Files());
        Assert.True(file.Unticked);
        Assert.Contains("only copy", file.Why);
    }

    // ---- Find subtitles

    [Fact]
    public void A_rejected_download_puts_back_only_the_file_it_was_written_over()
    {
        var video = Write("A/Movie.mkv");
        var mine = Write("A/Movie.en.srt", "mine");
        var other = Write("A/Movie.es.srt", "with ads");
        using (var earlier = new EarlierFiles(video, new ListLogger()))
        {
            File.WriteAllText(mine, "the download");
            File.WriteAllText(other, "ads taken out");       // another step, at the same time
            earlier.PutBack(mine);
        }
        Assert.Equal("mine", File.ReadAllText(mine));
        Assert.Equal("ads taken out", File.ReadAllText(other));
    }

    [Fact]
    public void A_failed_download_puts_back_a_file_it_emptied()
    {
        var video = Write("A/Movie.mkv");
        var mine = Write("A/Movie.en.srt", "mine");
        var other = Write("A/Movie.es.srt", "with ads");
        using (new EarlierFiles(video, new ListLogger()))
        {
            File.WriteAllText(mine, "");
            File.WriteAllText(other, "ads taken out");
        }
        Assert.Equal("mine", File.ReadAllText(mine));
        Assert.Equal("ads taken out", File.ReadAllText(other));
    }

    [Fact]
    public void A_library_folder_that_is_away_is_named()
    {
        var there = Write("Movies/A.mkv");
        var movies = Path.Combine(_dir, "Movies") + Path.DirectorySeparatorChar;
        var shows = Path.Combine(_dir, "Shows") + Path.DirectorySeparatorChar;
        Assert.Null(FinderModule.FolderThatIsAway(new[] { there, Path.Combine(movies, "deleted.mkv") }, new[] { movies, shows }));
        Assert.Equal(shows, FinderModule.FolderThatIsAway(new[] { there, Path.Combine(shows, "S01E01.mkv") }, new[] { movies, shows }));
    }

    // ---- small things

    [Fact]
    public void A_credit_between_slashes_is_not_suggested()
    {
        var rules = new SubtitleAdRules("");
        var suggestions = new SubtitleAdSuggestions();
        var srt = "1\n00:00:01,000 --> 00:00:02,000\n/Encoded by Someone/\n\n2\n00:00:03,000 --> 00:00:04,000\nEncoded by Another\n";
        suggestions.Add("Film (2020)", SrtAdCleaner.Clean(srt, rules));
        Assert.DoesNotContain(suggestions.Waiting(rules), s => s.Entry.StartsWith("/"));
    }

    [Fact]
    public void A_big_record_is_looked_through_once()
    {
        var file = Path.Combine(_dir, "big.json");
        File.WriteAllText(file, new string('a', (int)SavedPaths.SpoiledSize) + "\\\\\\\\\\\\\\\\" + "b");
        var asked = 0;
        Assert.False(SavedPaths.ShrinkIfSpoiled(file, _ => { asked++; return false; }));
        Assert.False(SavedPaths.ShrinkIfSpoiled(file, _ => { asked++; return false; }));
        Assert.Equal(1, asked);
    }

    [Theory]
    [InlineData(typeof(GetSubremoverLog))]
    [InlineData(typeof(FinderGetSubFinderLog))]
    public void Logs_need_an_admin(Type request)
    {
        Assert.Empty(request.GetCustomAttributes(typeof(UnauthenticatedAttribute), true));
        Assert.Equal("Admin", Assert.IsType<AuthenticatedAttribute>(Assert.Single(request.GetCustomAttributes(typeof(AuthenticatedAttribute), true))).Roles);
    }
}
