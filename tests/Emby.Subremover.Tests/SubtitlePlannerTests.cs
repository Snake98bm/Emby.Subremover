using Emby.Subremover.Core;
using Xunit;
using static Emby.Subremover.Tests.TestData;

namespace Emby.Subremover.Tests;

public class SubtitlePlannerTests
{
    private const string Video = @"D:\Movies\My Movie (2020)\My Movie (2020).mkv";

    private static PlannerSettings Keep(string languages) => new() { KeepLanguages = PlannerSettings.ParseLanguages(languages) };

    private static int[] Indexes(IEnumerable<ProbeStream> streams) => streams.Select(s => s.index).ToArray();

    [Fact]
    public void Keeps_chosen_languages_and_removes_the_rest()
    {
        var probe = Movie(Sub(2, "eng"), Sub(3, "fre"), Sub(4, "spa"), Sub(5, "ger"));

        var plan = SubtitlePlanner.Plan(probe, Keep("eng, spa"), Video);

        Assert.Equal(new[] { 2, 4 }, Indexes(plan.Keep));
        Assert.Equal(new[] { 3, 5 }, Indexes(plan.Remove));
        Assert.True(plan.NeedsRemux);
    }

    [Fact]
    public void Language_match_ignores_case()
    {
        var plan = SubtitlePlanner.Plan(Movie(Sub(2, "ENG")), Keep("eng"), Video);
        Assert.Empty(plan.Remove);
        Assert.False(plan.HasWork);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void Undefined_language_follows_the_KeepUndefined_option(bool keepUndefined, int expectedRemoved)
    {
        var settings = Keep("eng");
        settings.KeepUndefined = keepUndefined;

        var plan = SubtitlePlanner.Plan(Movie(Sub(2, null), Sub(3, "und")), settings, Video);

        Assert.Equal(expectedRemoved * 2, plan.Remove.Count);
    }

    [Fact]
    public void Forced_tracks_in_other_languages_are_kept_only_when_asked()
    {
        var probe = Movie(Sub(2, "eng"), Sub(3, "jpn", forced: true));

        Assert.Equal(new[] { 3 }, Indexes(SubtitlePlanner.Plan(probe, Keep("eng"), Video).Remove));

        var settings = Keep("eng");
        settings.KeepForcedAnyLanguage = true;
        Assert.Empty(SubtitlePlanner.Plan(probe, settings, Video).Remove);
    }

    [Fact]
    public void Hearing_impaired_tracks_can_be_removed_even_in_kept_languages()
    {
        var settings = Keep("eng");
        settings.RemoveHearingImpaired = true;
        var probe = Movie(Sub(2, "eng"), Sub(3, "eng", sdh: true), Sub(4, "eng", title: "English SDH"));

        var plan = SubtitlePlanner.Plan(probe, settings, Video);

        Assert.Equal(new[] { 2 }, Indexes(plan.Keep));
        Assert.Equal(new[] { 3, 4 }, Indexes(plan.Remove));
    }

    [Fact]
    public void Sdh_stays_when_it_is_the_only_track_in_a_kept_language()
    {
        // A common Blu-ray layout: the only English track is SDH, the rest are other languages.
        var settings = Keep("eng");
        settings.RemoveHearingImpaired = true;
        var probe = Movie(Sub(3, "eng", codec: "hdmv_pgs_subtitle", sdh: true), Sub(4, "fre", codec: "hdmv_pgs_subtitle"), Sub(5, "spa", codec: "hdmv_pgs_subtitle"));

        var plan = SubtitlePlanner.Plan(probe, settings, Video);

        Assert.Equal(new[] { 3 }, Indexes(plan.Keep));
        Assert.Equal(new[] { 4, 5 }, Indexes(plan.Remove));
    }

    [Theory]
    [InlineData("English (CC)", true)]
    [InlineData("English [CC]", true)]
    [InlineData("CC", true)]
    [InlineData("English for Deaf", true)]
    [InlineData("English [Stripped]", false)]
    [InlineData("Accented", false)]
    [InlineData("Occitan", false)]
    [InlineData("cc", false)]
    public void Closed_caption_titles_count_as_sdh(string title, bool expected)
    {
        Assert.Equal(expected, Sub(2, "eng", title: title).IsHearingImpaired);
    }

    [Fact]
    public void Closed_captions_go_when_a_regular_track_stays_and_stay_when_they_are_the_only_one()
    {
        var settings = Keep("eng");
        settings.RemoveHearingImpaired = true;

        var withRegular = Movie(Sub(2, "eng", title: "English (CC)"), Sub(3, "eng", title: "English [Stripped]"), Sub(4, "eng", title: "English"));
        var plan = SubtitlePlanner.Plan(withRegular, settings, Video);
        Assert.Equal(new[] { 3, 4 }, Indexes(plan.Keep));
        Assert.Equal(new[] { 2 }, Indexes(plan.Remove));

        var ccOnly = Movie(Sub(3, "eng", title: "English [CC]"), Sub(4, "ita", title: "Italiano"));
        plan = SubtitlePlanner.Plan(ccOnly, settings, Video);
        Assert.Equal(new[] { 3 }, Indexes(plan.Keep));
        Assert.Equal(new[] { 4 }, Indexes(plan.Remove));
    }

    [Fact]
    public void A_kept_commentary_track_doesnt_count_as_a_regular_track()
    {
        // Before the fix, the SDH track was removed here, leaving only the commentary.
        var settings = Keep("eng");
        settings.RemoveHearingImpaired = true;
        settings.OcrPictureSubtitles = true;
        var probe = Movie(
            Sub(2, "eng", codec: "hdmv_pgs_subtitle", title: "English (SDH)"),
            Sub(3, "fre", codec: "hdmv_pgs_subtitle", title: "French"),
            Sub(16, "eng", codec: "hdmv_pgs_subtitle", title: "English (Commentary)"));

        var plan = SubtitlePlanner.Plan(probe, settings, Video);

        Assert.Equal(new[] { 2, 16 }, Indexes(plan.Keep));
        Assert.Equal(new[] { 3 }, Indexes(plan.Remove));
        // Only the SDH track is OCR'd; the commentary stays in the video but gets no text file.
        Assert.Equal(new[] { 2 }, plan.Ocr.Select(j => j.Stream.index));
        Assert.EndsWith("My Movie (2020).pgs.eng.sdh.srt", plan.Ocr[0].OutputPath);
    }

    [Fact]
    public void Forced_or_removed_commentary_tracks_dont_count_as_a_regular_track()
    {
        var settings = Keep("eng");
        settings.RemoveHearingImpaired = true;
        settings.RemoveCommentary = true;
        var probe = Movie(Sub(2, "eng", forced: true), Sub(3, "eng", title: "Commentary"), Sub(4, "eng", sdh: true));

        var plan = SubtitlePlanner.Plan(probe, settings, Video);

        Assert.Equal(new[] { 2, 4 }, Indexes(plan.Keep));
        Assert.Equal(new[] { 3 }, Indexes(plan.Remove));
    }

    [Fact]
    public void Sdh_is_checked_per_language()
    {
        var settings = Keep("eng, spa");
        settings.RemoveHearingImpaired = true;
        var probe = Movie(Sub(2, "eng"), Sub(3, "eng", sdh: true), Sub(4, "spa", sdh: true), Sub(5, "fre", sdh: true));

        var plan = SubtitlePlanner.Plan(probe, settings, Video);

        Assert.Equal(new[] { 2, 4 }, Indexes(plan.Keep));
        Assert.Equal(new[] { 3, 5 }, Indexes(plan.Remove));
    }

    [Fact]
    public void Commentary_tracks_are_removed_only_when_asked()
    {
        var flagged = Sub(5, "eng");
        flagged.disposition["comment"] = 1;
        var probe = Movie(Sub(3, "eng"), Sub(4, "eng", title: "Commentary"), flagged, Sub(6, "eng", title: "Director's commentary"));

        Assert.Empty(SubtitlePlanner.Plan(probe, Keep("eng"), Video).Remove);

        var settings = Keep("eng");
        settings.RemoveCommentary = true;
        var plan = SubtitlePlanner.Plan(probe, settings, Video);

        Assert.Equal(new[] { 3 }, Indexes(plan.Keep));
        Assert.Equal(new[] { 4, 5, 6 }, Indexes(plan.Remove));
        Assert.Equal("#5 eng subrip commentary", flagged.Describe());
        Assert.Equal("#4 eng subrip \"Commentary\"", plan.Remove[0].Describe());
    }

    [Fact]
    public void Non_subtitle_streams_are_never_touched()
    {
        var plan = SubtitlePlanner.Plan(Movie(Sub(2, "fre")), Keep("eng"), Video);
        Assert.Equal(new[] { 2 }, Indexes(plan.Remove));
        Assert.Empty(plan.Keep);
    }

    [Fact]
    public void Extracts_kept_text_subtitles_with_emby_sidecar_names()
    {
        var settings = Keep("eng");
        settings.ExtractTextSubtitles = true;
        var probe = Movie(Sub(2, "eng"), Sub(3, "eng", forced: true), Sub(4, "eng", codec: "hdmv_pgs_subtitle"), Sub(5, "eng", codec: "ass"));

        var plan = SubtitlePlanner.Plan(probe, settings, Video);

        Assert.Equal(new[]
        {
            @"D:\Movies\My Movie (2020)\My Movie (2020).eng.srt",
            @"D:\Movies\My Movie (2020)\My Movie (2020).eng.forced.srt",
            @"D:\Movies\My Movie (2020)\My Movie (2020).eng.ass",
        }.Select(p => p.Replace('\\', Path.DirectorySeparatorChar)), plan.Extract.Select(e => e.OutputPath.Replace('\\', Path.DirectorySeparatorChar)));
        Assert.True(plan.Extract[0].ConvertToSrt);
        Assert.False(plan.Extract[2].ConvertToSrt);
        Assert.Equal(4, plan.Keep.Count);
        Assert.False(plan.NeedsRemux);
    }

    [Fact]
    public void Picture_subtitles_are_never_extracted_or_removed_by_the_extract_option()
    {
        var settings = Keep("eng");
        settings.ExtractTextSubtitles = true;
        settings.RemoveExtractedFromVideo = true;

        var plan = SubtitlePlanner.Plan(Movie(Sub(2, "eng", codec: "hdmv_pgs_subtitle"), Sub(3, "eng")), settings, Video);

        Assert.Equal(new[] { 2 }, Indexes(plan.Keep));
        Assert.Equal(new[] { 3 }, Indexes(plan.Remove));
        Assert.Single(plan.Extract);
    }

    [Fact]
    public void Two_tracks_with_the_same_sidecar_name_get_unique_files()
    {
        var settings = Keep("eng");
        settings.ExtractTextSubtitles = true;

        var plan = SubtitlePlanner.Plan(Movie(Sub(2, "eng"), Sub(3, "eng")), settings, Video);

        Assert.EndsWith("My Movie (2020).eng.srt", plan.Extract[0].OutputPath);
        Assert.EndsWith("My Movie (2020).eng.track3.srt", plan.Extract[1].OutputPath);
    }

    [Fact]
    public void ParseLanguages_accepts_commas_semicolons_and_spaces()
    {
        var langs = PlannerSettings.ParseLanguages(" eng,SPA; fre  ger,,");
        Assert.Equal(new[] { "eng", "fre", "ger", "spa" }, langs.OrderBy(x => x));
    }

    [Fact]
    public void Reads_real_ffprobe_json()
    {
        const string json = """
        {
          "streams": [
            { "index": 0, "codec_name": "hevc", "codec_type": "video", "disposition": { "default": 1, "forced": 0 } },
            { "index": 1, "codec_name": "truehd", "codec_type": "audio", "tags": { "language": "eng" } },
            { "index": 2, "codec_name": "hdmv_pgs_subtitle", "codec_type": "subtitle",
              "disposition": { "default": 0, "forced": 1, "hearing_impaired": 0 }, "tags": { "LANGUAGE": "eng", "title": "Forced" } },
            { "index": 3, "codec_name": "subrip", "codec_type": "subtitle",
              "disposition": { "default": 0, "forced": 0, "hearing_impaired": 1 }, "tags": { "language": "fre" } }
          ],
          "format": { "filename": "x.mkv", "format_name": "matroska,webm", "duration": "7265.123000" }
        }
        """;

        var probe = Parse(json);

        Assert.Equal(1, probe.Count("video"));
        Assert.Equal(2, probe.Count("subtitle"));
        Assert.Equal(7265.123, probe.DurationSeconds!.Value, 3);
        Assert.Equal("eng", probe.streams[2].Language);
        Assert.True(probe.streams[2].IsForced);
        Assert.True(probe.streams[3].IsHearingImpaired);
    }

    private static PlannerSettings KeepWithRegularDefault(string languages)
    {
        var settings = Keep(languages);
        settings.MakeRegularDefault = true;
        return settings;
    }

    [Fact]
    public void Default_flag_moves_from_sdh_to_the_regular_track()
    {
        var probe = Movie(Sub(2, "eng", sdh: true, isDefault: true), Sub(3, "eng"), Sub(4, "fre"));

        var plan = SubtitlePlanner.Plan(probe, KeepWithRegularDefault("eng"), Video);

        Assert.Equal(3, plan.NewDefault.index);
        Assert.Equal(new Dictionary<int, bool> { [2] = false, [3] = true }, plan.DefaultChanges());
    }

    [Fact]
    public void Default_flag_moves_to_the_regular_track_when_the_flagged_sdh_track_is_removed()
    {
        var settings = KeepWithRegularDefault("eng");
        settings.RemoveHearingImpaired = true;
        var probe = Movie(Sub(2, "eng", title: "English (CC)", isDefault: true), Sub(3, "eng"));

        var plan = SubtitlePlanner.Plan(probe, settings, Video);

        Assert.Equal(new[] { 2 }, Indexes(plan.Remove));
        Assert.Equal(new Dictionary<int, bool> { [3] = true }, plan.DefaultChanges());
    }

    [Fact]
    public void Default_flag_moves_from_commentary_and_extra_flags_are_cleared()
    {
        var probe = Movie(Sub(2, "eng", title: "Commentary", isDefault: true), Sub(3, "eng", isDefault: true), Sub(4, "eng", sdh: true, isDefault: true));

        var plan = SubtitlePlanner.Plan(probe, KeepWithRegularDefault("eng"), Video);

        Assert.Equal(new Dictionary<int, bool> { [2] = false, [4] = false }, plan.DefaultChanges());
    }

    [Fact]
    public void A_video_whose_regular_track_is_already_the_default_is_left_alone()
    {
        var probe = Movie(Sub(2, "eng", isDefault: true), Sub(3, "eng", sdh: true));

        var plan = SubtitlePlanner.Plan(probe, KeepWithRegularDefault("eng"), Video);

        Assert.Null(plan.NewDefault);
        Assert.False(plan.HasWork);
    }

    [Theory]
    [InlineData("forced")]   // forced subtitles only show foreign lines; moving the flag would turn on full subtitles
    [InlineData("sdh only")]
    [InlineData("option off")]
    [InlineData("none flagged")]
    public void Default_flag_stays_where_it_is(string situation)
    {
        var probe = situation switch
        {
            "forced" => Movie(Sub(2, "eng", forced: true, isDefault: true), Sub(3, "eng"), Sub(4, "eng", sdh: true)),
            "sdh only" => Movie(Sub(2, "eng", sdh: true, isDefault: true)),
            "none flagged" => Movie(Sub(2, "eng", sdh: true), Sub(3, "eng")),
            _ => Movie(Sub(2, "eng", sdh: true, isDefault: true), Sub(3, "eng")),
        };
        var settings = situation == "option off" ? Keep("eng") : KeepWithRegularDefault("eng");

        var plan = SubtitlePlanner.Plan(probe, settings, Video);

        Assert.Null(plan.NewDefault);
        Assert.False(plan.HasWork);
    }

    [Fact]
    public void Default_flag_moves_to_the_chosen_language()
    {
        var settings = KeepWithRegularDefault("eng, spa");
        settings.DefaultLanguage = "eng";
        var probe = Movie(Sub(2, "spa", isDefault: true), Sub(3, "eng", sdh: true), Sub(4, "eng"));

        var plan = SubtitlePlanner.Plan(probe, settings, Video);

        Assert.Equal(new Dictionary<int, bool> { [2] = false, [4] = true }, plan.DefaultChanges());
    }

    [Fact]
    public void Chosen_language_without_a_regular_track_falls_back_to_the_videos_own_default()
    {
        var settings = KeepWithRegularDefault("eng, spa");
        settings.DefaultLanguage = "eng";
        var probe = Movie(Sub(2, "spa", sdh: true, isDefault: true), Sub(3, "spa"), Sub(4, "eng", forced: true));

        Assert.Equal(3, SubtitlePlanner.Plan(probe, settings, Video).NewDefault.index);
    }

    [Fact]
    public void A_chosen_language_overrides_a_video_without_a_default_or_with_a_forced_one()
    {
        var settings = KeepWithRegularDefault("eng, spa");
        settings.DefaultLanguage = "eng";

        Assert.Equal(new Dictionary<int, bool> { [3] = true }, SubtitlePlanner.Plan(Movie(Sub(2, "spa"), Sub(3, "eng")), settings, Video).DefaultChanges());
        Assert.Equal(new Dictionary<int, bool> { [2] = false, [3] = true },
            SubtitlePlanner.Plan(Movie(Sub(2, "eng", forced: true, isDefault: true), Sub(3, "eng")), settings, Video).DefaultChanges());
        Assert.False(SubtitlePlanner.Plan(Movie(Sub(2, "spa"), Sub(3, "eng", isDefault: true)), settings, Video).HasWork);
    }

    private static PlannerSettings CzechSlovakEnglish()
    {
        var settings = KeepWithRegularDefault("cze, slo, eng");
        settings.DefaultLanguage = "cze";
        settings.DefaultLanguageFallbacks = new List<string> { "slo", "eng" };
        return settings;
    }

    [Fact]
    public void The_chosen_language_wins_over_its_fallbacks()
    {
        var plan = SubtitlePlanner.Plan(Movie(Sub(2, "eng", isDefault: true), Sub(3, "slo"), Sub(4, "cze")), CzechSlovakEnglish(), Video);

        Assert.Equal(new Dictionary<int, bool> { [2] = false, [4] = true }, plan.DefaultChanges());
    }

    [Fact]
    public void Without_the_chosen_language_the_first_fallback_the_video_has_gets_the_default()
    {
        var plan = SubtitlePlanner.Plan(Movie(Sub(2, "eng", isDefault: true), Sub(3, "slo")), CzechSlovakEnglish(), Video);
        Assert.Equal(new Dictionary<int, bool> { [2] = false, [3] = true }, plan.DefaultChanges());

        plan = SubtitlePlanner.Plan(Movie(Sub(2, "ger", isDefault: true), Sub(3, "eng"), Sub(4, "slo", forced: true)), CzechSlovakEnglish(), Video);
        Assert.Equal(3, plan.NewDefault.index);
    }

    [Fact]
    public void With_none_of_the_languages_the_video_decides()
    {
        var settings = CzechSlovakEnglish();
        settings.KeepLanguages = PlannerSettings.ParseLanguages("cze, slo, eng, spa");

        Assert.False(SubtitlePlanner.Plan(Movie(Sub(2, "spa", isDefault: true)), settings, Video).HasWork);
    }

    [Fact]
    public void Fallbacks_also_pick_the_default_subtitle_file()
    {
        var settings = CzechSlovakEnglish();
        settings.MakeRegularDefault = false;
        settings.ExtractTextSubtitles = true;
        settings.MarkDefaultInName = true;

        var plan = SubtitlePlanner.Plan(Movie(Sub(2, "eng", isDefault: true), Sub(3, "slo")), settings, Video);

        Assert.EndsWith(".slo.default.srt", plan.Extract.Single(e => e.Stream.index == 3).OutputPath);
        Assert.DoesNotContain(".default", plan.Extract.Single(e => e.Stream.index == 2).OutputPath);
    }

    [Fact]
    public void Fallbacks_only_change_the_signature_when_set()
    {
        var settings = KeepWithRegularDefault("cze, slo");
        settings.DefaultLanguage = "cze";
        var before = settings.Signature();

        settings.DefaultLanguageFallbacks = new List<string> { "slo" };

        Assert.NotEqual(before, settings.Signature());
        Assert.Equal(before, new PlannerSettings { KeepLanguages = settings.KeepLanguages, MakeRegularDefault = true, DefaultLanguage = "cze" }.Signature());
    }

    [Fact]
    public void Subtitles_with_no_language_are_kept_in_the_video_but_not_extracted()
    {
        var settings = Keep("eng");
        settings.ExtractTextSubtitles = true;
        settings.RemoveExtractedFromVideo = true;
        var probe = Movie(Sub(2, "eng"), Sub(3, "und"), Sub(4, null));
        SubtitleLanguageGuessing.SetGuessedLanguage(probe.streams[4], "eng");

        var plan = SubtitlePlanner.Plan(probe, settings, Video);

        Assert.Equal(new[] { 2, 4 }, plan.Extract.Select(e => e.Stream.index));
        Assert.Equal(new[] { 3 }, Indexes(plan.Keep));
    }

    [Fact]
    public void The_chosen_language_s_sdh_track_gets_the_default_flag_when_it_is_the_only_one()
    {
        var settings = KeepWithRegularDefault("eng, spa");
        settings.DefaultLanguage = "eng";

        var plan = SubtitlePlanner.Plan(Movie(Sub(2, "spa", isDefault: true), Sub(3, "eng", sdh: true)), settings, Video);

        Assert.Equal(new Dictionary<int, bool> { [2] = false, [3] = true }, plan.DefaultChanges());
    }

    [Fact]
    public void A_flag_already_on_a_regular_track_stays_there()
    {
        var plan = SubtitlePlanner.Plan(Movie(Sub(2, "eng", title: "British"), Sub(3, "eng", isDefault: true)), KeepWithRegularDefault("eng"), Video);

        Assert.Null(plan.NewDefault);
    }

    [Fact]
    public void The_default_never_moves_to_a_track_whose_text_is_another_language()
    {
        // A "Canadian" track tagged English that reads as French, and the real English track, flagged default, reading like SDH.
        var probe = Movie(Sub(2, "eng", title: "Canadian"), Sub(3, "eng", isDefault: true));
        probe.streams[2].GuessedLanguage = "fre";
        probe.streams[3].LooksHearingImpaired = true;

        Assert.Null(SubtitlePlanner.Plan(probe, KeepWithRegularDefault("eng"), Video).NewDefault);

        var chosen = KeepWithRegularDefault("eng");
        chosen.DefaultLanguage = "eng";
        Assert.Null(SubtitlePlanner.Plan(probe, chosen, Video).NewDefault);
    }

    [Fact]
    public void A_mislabelled_track_doesnt_get_the_real_sdh_track_removed()
    {
        var settings = Keep("eng");
        settings.RemoveHearingImpaired = true;
        var probe = Movie(Sub(2, "eng"), Sub(3, "eng", sdh: true));
        probe.streams[2].GuessedLanguage = "fre";

        var plan = SubtitlePlanner.Plan(probe, settings, Video);

        Assert.Empty(plan.Remove);
    }
}
