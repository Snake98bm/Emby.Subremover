using System.IO.Compression;
using System.Net;
using System.Text;
using Emby.Subremover.Finder;
using Emby.Subremover.Finder.Core;
using Xunit;

namespace SubToolsFinder.Tests;

/// <summary>Answers requests from a list of (part of the address, reply) and keeps what was asked, with the headers.</summary>
internal sealed class FakeWeb : HttpMessageHandler
{
    public List<(string Url, Dictionary<string, string> Headers)> Requests { get; } = new();
    public Func<HttpRequestMessage, HttpResponseMessage> Answer { get; set; }

    public static HttpResponseMessage Json(string json, int status = 200) =>
        new((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage File(byte[] bytes, int status = 200) =>
        new((HttpStatusCode)status) { Content = new ByteArrayContent(bytes) };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add((request.RequestUri!.AbsoluteUri, request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase)));
        return Task.FromResult(Answer(request));
    }
}

public class ZipSubtitlesTests
{
    /// <summary>One timed line in front, so the text passes the "is it really a subtitle" check; <see cref="Text"/> takes it off.</summary>
    internal const string Cue = "1\n00:00:01,000 --> 00:00:02,000\n";

    internal static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
            foreach (var (name, text) in files)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(text.Contains("-->") ? text : Cue + text);
            }
        return memory.ToArray();
    }

    internal static string Text(byte[] b) { var t = Encoding.UTF8.GetString(b); return t.StartsWith(Cue) ? t.Substring(Cue.Length) : t; }

    [Fact]
    public void A_plain_srt_is_passed_through()
    {
        var srt = Encoding.UTF8.GetBytes("1\r\n00:00:01,000 --> 00:00:02,000\r\nHi\r\n");
        Assert.Same(srt, ZipSubtitles.Pick(srt, null, null, false));
    }

    [Fact]
    public void A_movie_zip_gives_its_biggest_srt_that_isnt_forced()
    {
        var zip = Zip(("Movie.Forced.srt", new string('f', 900)), ("Movie.srt", new string('m', 500)), ("Movie.small.srt", "s"), ("readme.txt", "x"), ("Movie.ass", new string('a', 2000)));
        Assert.Equal(new string('m', 500), Text(ZipSubtitles.Pick(zip, null, null, false)));
    }

    [Fact]
    public void A_season_pack_gives_the_file_named_for_the_episode()
    {
        var zip = Zip(("Show.S02E01.srt", "one"), ("Show.S02E02.720p.srt", "two"), ("Show.2x03.srt", "three"));
        Assert.Equal("two", Text(ZipSubtitles.Pick(zip, 2, 2, true)));
        Assert.Equal("three", Text(ZipSubtitles.Pick(zip, 2, 3, true)));
        var ex = Assert.ThrowsAny<IOException>(() => ZipSubtitles.Pick(zip, 2, 9, true));
        Assert.Contains("S02E09", ex.Message);
    }

    [Fact]
    public void A_single_file_zip_is_taken_for_an_episode_unless_it_names_another_one()
    {
        Assert.Equal("x", Text(ZipSubtitles.Pick(Zip(("Show season 2 episode subtitle.srt", "x")), 2, 4, true)));
        Assert.ThrowsAny<IOException>(() => ZipSubtitles.Pick(Zip(("Show.S02E05.srt", "x")), 2, 4, true));
    }

    [Fact]
    public void Rar_and_zips_without_srt_are_refused()
    {
        Assert.Contains("RAR", Assert.ThrowsAny<IOException>(() => ZipSubtitles.Pick(Encoding.ASCII.GetBytes("Rar!\x1a\x07\x00 rest"), null, null, false)).Message);
        Assert.Contains(".ass", Assert.ThrowsAny<IOException>(() => ZipSubtitles.Pick(Zip(("Movie.ass", "a")), null, null, false)).Message);
        Assert.ThrowsAny<IOException>(() => ZipSubtitles.Pick(Array.Empty<byte>(), null, null, false));
    }

    [Fact]
    public void Mac_resource_files_in_a_zip_are_ignored()
    {
        var zip = Zip(("__MACOSX/._Movie.srt", new string('z', 800)), ("._Movie.srt", new string('z', 900)), ("Movie.srt", "real"));
        Assert.Equal("real", Text(ZipSubtitles.Pick(zip, null, null, false)));
    }
}

public class SubDlSourceTests
{
    private static (SubDlSource Source, FakeWeb Web) Make(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var web = new FakeWeb { Answer = answer };
        return (new SubDlSource("KEY", "SubTools test", new ListLogger(), web, (_, _) => Task.CompletedTask), web);
    }

    private static VideoRef Movie() => new() { Path = "/m/Fight Club (1999).mkv", Name = "Fight Club", Year = 1999, ImdbId = "tt0137523" };

    private static VideoRef Episode() => new()
    {
        Path = "/tv/Show/Season 1/Show - S01E02.mkv", IsEpisode = true, Name = "Second", SeriesName = "Show",
        Season = 1, Episode = 2, SeriesImdbId = "tt1234567", ImdbId = "tt7654321"
    };

    [Fact]
    public async Task Searches_a_movie_by_its_imdb_id_in_SubDLs_language_code()
    {
        var (source, web) = Make(_ => FakeWeb.Json(
            "{\"status\":true,\"results\":[{\"name\":\"Fight Club\",\"year\":1999}],\"subtitles\":[" +
            "{\"release_name\":\"Fight.Club.1999.1080p.BluRay.x264-GRP\",\"url\":\"/subtitle/111-222.zip\",\"hi\":true,\"comment\":\"Runtime 02:19:00\",\"releases\":[\"Fight.Club.1999.1080p.BluRay.x264-GRP\",\"Fight.Club.1999.720p\"]}," +
            "{\"release_name\":\"evil\",\"url\":\"https://elsewhere.example/x.zip\"}]}"));

        var found = await source.Search(Movie(), "eng", TestContext.Current.CancellationToken);

        var url = web.Requests.Single().Url;
        Assert.StartsWith("https://api.subdl.com/api/v1/subtitles?", url);
        Assert.Contains("api_key=KEY", url);
        Assert.Contains("languages=EN", url);
        Assert.Contains("imdb_id=tt0137523", url);
        Assert.Contains("type=movie", url);
        var c = Assert.Single(found);    // the one with an address on another site is left out
        Assert.Equal(Accounts.SubDl, c.Account);
        Assert.Equal("SubDL", c.Provider);
        Assert.Equal("/subtitle/111-222.zip", c.DownloadId);
        Assert.Equal("Fight.Club.1999.1080p.BluRay.x264-GRP", c.ReleaseName);
        Assert.Equal(MatchKind.Ids, c.Match);
        Assert.True(c.HearingImpaired);
        Assert.Contains("Runtime 02:19:00", c.Notes);
        Assert.Contains("Fight.Club.1999.720p", c.Notes);
        Assert.True(c.CountsTowardsLimit);
    }

    [Fact]
    public async Task Searches_an_episode_by_the_shows_id_and_keeps_only_that_episode_and_packs_with_it()
    {
        var (source, web) = Make(_ => FakeWeb.Json(
            "{\"status\":true,\"subtitles\":[" +
            "{\"release_name\":\"Show.S01E02.WEB\",\"url\":\"/subtitle/1-1.zip\",\"season\":1,\"episode\":2}," +
            "{\"release_name\":\"Show.S01E03.WEB\",\"url\":\"/subtitle/1-2.zip\",\"season\":1,\"episode\":3}," +
            "{\"release_name\":\"Show.S01.Complete\",\"url\":\"/subtitle/1-3.zip\",\"season\":1,\"full_season\":true}," +
            "{\"release_name\":\"Show.S01E01-E05\",\"url\":\"/subtitle/1-4.zip\",\"season\":1,\"episode_from\":1,\"episode_end\":5}," +
            "{\"release_name\":\"Show.S01E06-E10\",\"url\":\"/subtitle/1-5.zip\",\"season\":1,\"episode_from\":6,\"episode_end\":10}," +
            "{\"release_name\":\"Show.S02E02\",\"url\":\"/subtitle/1-6.zip\",\"season\":2,\"episode\":2}]}"));

        var found = await source.Search(Episode(), "eng", TestContext.Current.CancellationToken);

        var url = web.Requests.Single().Url;
        Assert.Contains("imdb_id=tt1234567", url);
        Assert.Contains("type=tv", url);
        Assert.Contains("season_number=1", url);
        Assert.Contains("episode_number=2", url);
        Assert.Equal(new[] { "/subtitle/1-1.zip", "/subtitle/1-3.zip", "/subtitle/1-4.zip" }, found.Select(c => c.DownloadId));
    }

    [Fact]
    public async Task Nothing_found_is_an_empty_answer_and_a_refused_key_ends_the_source()
    {
        var (source, _) = Make(_ => FakeWeb.Json("{\"status\":false,\"error\":\"can't find movie or tv\"}"));
        Assert.Empty(await source.Search(Movie(), "eng", TestContext.Current.CancellationToken));

        var (refused, _) = Make(_ => FakeWeb.Json("{\"status\":false,\"error\":\"Invalid API key\"}", 401));
        await Assert.ThrowsAsync<SourceUnavailableException>(() => refused.Search(Movie(), "eng", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_wider_search_only_takes_the_film_of_the_same_title()
    {
        var (source, web) = Make(_ => FakeWeb.Json(
            "{\"status\":true,\"results\":[{\"name\":\"Fight Club Members Only\",\"year\":2006}],\"subtitles\":[{\"release_name\":\"x\",\"url\":\"/subtitle/9-9.zip\"}]}"));
        Assert.Empty(await source.SearchByTitle(Movie(), "eng", TestContext.Current.CancellationToken));
        Assert.Contains("film_name=Fight%20Club", web.Requests.Single().Url);
        Assert.DoesNotContain("imdb_id", web.Requests.Single().Url);
    }

    [Fact]
    public async Task Downloads_the_zip_from_dl_subdl_com_with_the_key_as_SubDL_gives_it_and_takes_the_srt_out()
    {
        var zip = ZipSubtitlesTests.Zip(("Fight.Club.srt", "1\r\n00:00:01,000 --> 00:00:02,000\r\nHi\r\n"));
        var (source, web) = Make(_ => FakeWeb.File(zip));
        var file = await source.Download(Movie(), new Candidate { DownloadId = "/subtitle/111-222.zip" }, TestContext.Current.CancellationToken);

        Assert.Equal("https://dl.subdl.com/subtitle/111-222.zip?api_key=KEY", web.Requests.Single().Url);
        Assert.StartsWith("1\r\n00:00:01,000", Encoding.UTF8.GetString(file.Bytes));
    }

    [Fact]
    public async Task A_refused_download_is_the_days_downloads_used_up()
    {
        var (source, _) = Make(_ => FakeWeb.Json("{\"message\":\"limit\"}", 429));
        await Assert.ThrowsAsync<QuotaUsedUpException>(() => source.Download(Movie(), new Candidate { DownloadId = "/subtitle/1-1.zip" }, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("/subtitle/3197651-3213944.zip", true)]
    [InlineData("/subtitle/3197651/3213944", true)]
    [InlineData("/subtitle/../../etc/passwd", false)]
    [InlineData("https://evil.example/subtitle/1.zip", false)]
    [InlineData("/other/1.zip", false)]
    [InlineData("/subtitle/a b.zip", false)]
    public void Only_a_subtitle_path_on_dl_subdl_com_is_fetched(string url, bool ok) =>
        Assert.Equal(ok, SubDlSource.IsDownloadPath(url));

    [Fact]
    public void SubDLs_new_addresses_with_the_key_are_used_without_it() =>
        Assert.True(SubDlSource.IsDownloadPath(SubDlSource.PathOnly("/subtitle/3197651-3213944.zip?api_key=SECRET")));

    [Fact]
    public void A_RAR_or_a_pack_without_the_episode_is_the_subtitles_fault_not_the_sources()
    {
        Assert.IsType<UnusableDownloadException>(Assert.ThrowsAny<IOException>(() => ZipSubtitles.Pick(Encoding.ASCII.GetBytes("Rar!\x1a\x07\x00 rest"), null, null, false)));
        Assert.IsType<IOException>(Assert.ThrowsAny<IOException>(() => ZipSubtitles.Pick(new byte[0], null, null, false)));
    }

    [Fact]
    public void Language_codes_are_SubDLs_two_letter_ones() =>
        Assert.Equal(new[] { "EN", "FR", "DE" }, new[] { "eng", "fre", "ger" }.Select(SubDlSource.ApiLanguage));
}

public class SubSourceSourceTests
{
    private static (SubSourceSource Source, FakeWeb Web) Make(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var web = new FakeWeb { Answer = answer };
        return (new SubSourceSource("SSKEY", "SubTools test", new ListLogger(), web, (_, _) => Task.CompletedTask), web);
    }

    private static VideoRef Movie() => new() { Path = "/m/Fight Club (1999).mkv", Name = "Fight Club", Year = 1999, ImdbId = "tt0137523" };

    private static VideoRef Episode(int e) => new()
    {
        Path = $"/tv/Show/Season 1/Show - S01E0{e}.mkv", IsEpisode = true, Name = "Ep", SeriesName = "Show", Season = 1, Episode = e, SeriesImdbId = "tt1234567"
    };

    private const string MovieSearch = "{\"success\":true,\"data\":[{\"movieId\":36835,\"title\":\"Fight Club\",\"type\":\"movie\",\"releaseYear\":1999}]}";

    [Fact]
    public async Task Finds_the_title_by_imdb_id_then_lists_its_subtitles_with_the_key_in_a_header()
    {
        var (source, web) = Make(r => r.RequestUri!.AbsolutePath.EndsWith("/movies/search")
            ? FakeWeb.Json(MovieSearch)
            : FakeWeb.Json("{\"success\":true,\"data\":[" +
                           "{\"subtitleId\":501,\"language\":\"english\",\"releaseInfo\":[\"Fight.Club.1999.1080p.BluRay-GRP\"],\"commentary\":\"synced\",\"hearingImpaired\":false,\"foreignParts\":true,\"rating\":{\"good\":9,\"bad\":1,\"total\":10},\"downloads\":1200,\"productionType\":\"translated\"}," +
                           "{\"subtitleId\":502,\"releaseInfo\":[\"Fight.Club.YTS\"],\"productionType\":\"machine translated\"}]," +
                           "\"pagination\":{\"page\":1,\"pages\":1}}"));

        var found = await source.Search(Movie(), "eng", TestContext.Current.CancellationToken);

        Assert.Equal(2, web.Requests.Count);
        Assert.Equal("https://api.subsource.net/api/v1/movies/search?searchType=imdb&imdb=tt0137523&type=movie", web.Requests[0].Url);
        Assert.Equal("https://api.subsource.net/api/v1/subtitles?movieId=36835&language=english", web.Requests[1].Url);
        Assert.All(web.Requests, r => Assert.Equal("SSKEY", r.Headers["X-API-Key"]));
        Assert.All(web.Requests, r => Assert.DoesNotContain("SSKEY", r.Url));

        Assert.Equal(new[] { "501", "502" }, found.Select(c => c.DownloadId));
        var first = found[0];
        Assert.Equal(Accounts.SubSource, first.Account);
        Assert.Equal("Fight.Club.1999.1080p.BluRay-GRP", first.ReleaseName);
        Assert.Equal(MatchKind.Ids, first.Match);
        Assert.True(first.Forced);
        Assert.Equal(9.0, first.Rating);
        Assert.Equal(1200, first.Downloads);
        Assert.False(first.MachineTranslated);
        Assert.True(found[1].MachineTranslated);
    }

    [Fact]
    public async Task Reads_more_pages_up_to_the_limit()
    {
        var (source, web) = Make(r => r.RequestUri!.AbsolutePath.EndsWith("/movies/search")
            ? FakeWeb.Json(MovieSearch)
            : FakeWeb.Json("{\"data\":[{\"subtitleId\":" + (600 + web_page(r)) + ",\"releaseInfo\":[\"x\"]}],\"pagination\":{\"pages\":9}}"));
        var found = await source.Search(Movie(), "eng", TestContext.Current.CancellationToken);
        Assert.Equal(1 + SubSourceSource.MaxPages, web.Requests.Count);
        Assert.Equal(SubSourceSource.MaxPages, found.Count);
        Assert.EndsWith("&page=3", web.Requests.Last().Url);
    }

    private static int web_page(HttpRequestMessage r)
    {
        var q = r.RequestUri!.Query;
        var at = q.IndexOf("page=", StringComparison.Ordinal);
        return at < 0 ? 1 : int.Parse(q[(at + 5)..]);
    }

    [Fact]
    public async Task An_episode_takes_the_seasons_title_once_and_keeps_its_own_episode_and_packs()
    {
        var (source, web) = Make(r => r.RequestUri!.AbsolutePath.EndsWith("/movies/search")
            ? FakeWeb.Json("{\"data\":[{\"movieId\":70,\"season\":2},{\"movieId\":71,\"season\":1}]}")
            : FakeWeb.Json("{\"data\":[" +
                           "{\"subtitleId\":1,\"releaseInfo\":[\"Show.S01E01.WEB\"],\"files\":1}," +
                           "{\"subtitleId\":2,\"releaseInfo\":[\"Show.S01E02.WEB\",\"Show.S01E02.HDTV\"],\"files\":1}," +
                           "{\"subtitleId\":3,\"releaseInfo\":[\"Show.S01.Complete.WEB\"],\"files\":10}," +
                           "{\"subtitleId\":4,\"releaseInfo\":[\"Show.S01E03.WEB\"],\"files\":1}]}"));

        var two = await source.Search(Episode(2), "eng", TestContext.Current.CancellationToken);
        var three = await source.Search(Episode(3), "eng", TestContext.Current.CancellationToken);

        Assert.Equal("https://api.subsource.net/api/v1/movies/search?searchType=imdb&imdb=tt1234567&type=series&season=1", web.Requests[0].Url);
        Assert.Contains("movieId=71", web.Requests[1].Url);
        Assert.Single(web.Requests, r => r.Url.Contains("/movies/search"));     // asked once for the season
        Assert.Equal(new[] { "2", "3" }, two.Select(c => c.DownloadId));
        Assert.Equal("Show.S01E02.WEB", two[0].ReleaseName);
        Assert.Equal(new[] { "3", "4" }, three.Select(c => c.DownloadId));
    }

    [Fact]
    public async Task Without_an_imdb_id_the_title_must_match_by_name_and_year()
    {
        var video = new VideoRef { Path = "/m/Fight Club (1999).mkv", Name = "Fight Club", Year = 1999 };
        var (source, web) = Make(r => r.RequestUri!.AbsolutePath.EndsWith("/movies/search")
            ? FakeWeb.Json("{\"data\":[{\"movieId\":1,\"title\":\"Fight Club Members Only\",\"releaseYear\":2006},{\"movieId\":2,\"title\":\"Fight Club\",\"releaseYear\":1999}]}")
            : FakeWeb.Json("{\"data\":[{\"subtitleId\":9,\"releaseInfo\":[\"Fight.Club.1999\"]}]}"));
        var found = await source.Search(video, "eng", TestContext.Current.CancellationToken);
        Assert.Contains("searchType=text&q=Fight%20Club&year=1999", web.Requests[0].Url);
        Assert.Contains("movieId=2", web.Requests[1].Url);
        Assert.Equal(MatchKind.Name, Assert.Single(found).Match);
    }

    [Fact]
    public async Task Downloads_with_the_key_and_a_429_is_the_allowance_used_up()
    {
        var zip = ZipSubtitlesTests.Zip(("a.srt", "text"));
        var (source, web) = Make(_ => FakeWeb.File(zip));
        var file = await source.Download(Movie(), new Candidate { DownloadId = "501" }, TestContext.Current.CancellationToken);
        Assert.Equal("https://api.subsource.net/api/v1/subtitles/501/download", web.Requests.Single().Url);
        Assert.Equal("SSKEY", web.Requests.Single().Headers["X-API-Key"]);
        Assert.Equal("text", ZipSubtitlesTests.Text(file.Bytes));

        var (limited, _) = Make(_ => FakeWeb.Json("{\"message\":\"Too many\"}", 429));
        await Assert.ThrowsAsync<QuotaUsedUpException>(() => limited.Download(Movie(), new Candidate { DownloadId = "501" }, TestContext.Current.CancellationToken));
        var (refused, _) = Make(_ => FakeWeb.Json("{\"message\":\"bad key\"}", 401));
        await Assert.ThrowsAsync<SourceUnavailableException>(() => refused.Search(Movie(), "eng", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_test_shows_the_limit_headers()
    {
        var (source, _) = Make(_ =>
        {
            var r = FakeWeb.Json(MovieSearch);
            r.Headers.Add("X-RateLimit-Remaining-Day", "7198");
            r.Headers.Add("X-Other", "x");
            return r;
        });
        var text = await source.Test(TestContext.Current.CancellationToken);
        Assert.Contains("works", text);
        Assert.Contains("X-RateLimit-Remaining-Day: 7198", text);
        Assert.DoesNotContain("X-Other", text);
    }

    [Fact]
    public void Languages_are_named_in_words() =>
        Assert.Equal(new[] { "english", "french" }, new[] { "eng", "fre" }.Select(SubSourceSource.ApiLanguage));
}

public class SourceOrderTests
{
    [Theory]
    [InlineData("", "subsource,subdl,own,emby")]
    [InlineData("emby,own", "emby,own,subsource,subdl")]
    [InlineData("SubSource, subdl ,nonsense,subdl", "subsource,subdl,own,emby")]
    public void The_saved_order_is_made_whole(string saved, string expected) =>
        Assert.Equal(expected, string.Join(",", Accounts.Order(saved)));

    [Fact]
    public void Saving_the_page_keeps_a_clean_order()
    {
        var options = new FinderPluginOptions();
        Assert.Null(SettingsLayout.Apply(options, new Dictionary<string, string> { ["SourceOrder"] = "subdl,emby,bogus" }));
        Assert.Equal("subdl,emby,subsource,own", options.SourceOrder);
        Assert.Equal("order", SettingsLayout.Describe("SourceOrder").Kind);
        Assert.Equal(4, SettingsLayout.Describe("SourceOrder").Options.Count);
        // Each number box says what a new install starts with (the provider's own limit where it has one).
        Assert.Equal((20, 50, 300, 1700), (SettingsLayout.Describe("OwnDailyLimit").Default, SettingsLayout.Describe("SubDlDailyLimit").Default,
            SettingsLayout.Describe("SubSourceDailyLimit").Default, SettingsLayout.Describe("SubSourceRequestsPerHour").Default));
        Assert.Null(SettingsLayout.Describe("UseSubDl").Default);
    }

    [Fact]
    public void New_sources_are_off_with_sensible_caps_and_their_keys_are_secret()
    {
        var options = new FinderPluginOptions();
        Assert.False(options.UseSubDl);
        Assert.False(options.UseSubSource);
        Assert.Equal(50, options.SubDlDailyLimit);
        Assert.Equal(300, options.SubSourceDailyLimit);
        Assert.Equal("secret", SettingsLayout.Describe("SubDlApiKey").Kind);
        Assert.Equal("secret", SettingsLayout.Describe("SubSourceApiKey").Kind);
        options.SubDlApiKey = "abc";
        Assert.Equal("", SettingsLayout.Values(options)["SubDlApiKey"]);
        Assert.Contains("SubDlApiKey", SettingsLayout.SavedSecrets(options));
    }

    [Fact]
    public void Each_source_has_its_own_label_and_file_key()
    {
        Assert.Equal("SubDL", Accounts.Label(Accounts.SubDl));
        Assert.Equal("SubSource", Accounts.Label(Accounts.SubSource));
        Assert.Equal("subdl:/subtitle/1-2.zip", SubtitleFileKey.Of(Accounts.SubDl, "SubDL", "/subtitle/1-2.zip", "/subtitle/1-2.zip"));
        Assert.Equal("subsource:501", SubtitleFileKey.Of(Accounts.SubSource, "SubSource", "501", "501"));
    }

    [Fact]
    public void A_cap_of_zero_is_no_cap()
    {
        Assert.Equal(Budget.NoLimit, Budget.ForCap(0, 30));
        Assert.Equal(20, Budget.ForCap(50, 30));
        Assert.Equal(0, Budget.ForCap(50, 80));
    }

    [Fact]
    public void Emby_leaves_out_downloaders_SubTools_has_itself_and_only_counts_OpenSubtitles()
    {
        var emby = new EmbySubtitleSource(null!, new ListLogger(), new[] { "subdl" });
        Assert.True(emby.Skips("SubDL"));
        Assert.True(emby.Skips("Sub DL Downloader"));
        Assert.False(emby.Skips("Open Subtitles"));
        Assert.True(EmbySubtitleSource.IsOpenSubtitles("Open Subtitles"));
        Assert.False(EmbySubtitleSource.IsOpenSubtitles("SubDL"));
    }
}

public class DownloadLimitTests
{
    private static WebReply Reply(int dayLeft) => new WebReply
    {
        Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["X-RateLimit-Remaining-Day"] = dayLeft.ToString(), ["X-RateLimit-Limit-Day"] = "7200"
        }
    };

    [Fact]
    public void SubSource_has_no_downloads_left_once_its_day_of_requests_runs_low()
    {
        Assert.Null(SubSourceSource.DayQuota(Reply(7197)));
        var low = SubSourceSource.DayQuota(Reply(SubSourceSource.KeepRequests - 1))!;
        Assert.Equal(0, low.Remaining);
        Assert.Equal(7200, low.Allowed);
        Assert.Null(SubSourceSource.DayQuota(new WebReply()));
    }

    [Fact]
    public void Old_default_limits_get_the_new_defaults_and_chosen_ones_stay()
    {
        var old = new FinderPluginOptions { OptionsVersion = 1, SubDlDailyLimit = 50, SubSourceDailyLimit = 200, EmbyLeaveUnused = 0 };
        FinderPluginOptions.Upgrade(old);
        Assert.Equal((50, 300, 5, 3), (old.SubDlDailyLimit, old.SubSourceDailyLimit, old.EmbyLeaveUnused, old.OptionsVersion));

        // 1.4.0-beta.2 to 1.4.1 set SubDL to 100: back to the key's 50 now that downloads carry the key.
        var v2 = new FinderPluginOptions { OptionsVersion = 2, SubDlDailyLimit = 100 };
        FinderPluginOptions.Upgrade(v2);
        Assert.Equal((50, 3), (v2.SubDlDailyLimit, v2.OptionsVersion));

        var chosen = new FinderPluginOptions { OptionsVersion = 1, SubDlDailyLimit = 40, SubSourceDailyLimit = 1000, EmbyLeaveUnused = 3 };
        FinderPluginOptions.Upgrade(chosen);
        Assert.Equal((40, 1000, 3), (chosen.SubDlDailyLimit, chosen.SubSourceDailyLimit, chosen.EmbyLeaveUnused));

        var fresh = new FinderPluginOptions();
        Assert.Equal((50, 300, 5, 100), (fresh.SubDlDailyLimit, fresh.SubSourceDailyLimit, fresh.EmbyLeaveUnused, fresh.DownloadsPerRun));
    }
}
