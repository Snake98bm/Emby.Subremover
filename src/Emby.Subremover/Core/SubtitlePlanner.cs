using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Emby.Subremover.Core
{
    public class PlannerSettings
    {
        public ISet<string> KeepLanguages { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool KeepUndefined { get; set; } = true;
        public bool KeepForcedAnyLanguage { get; set; }
        public bool RemoveHearingImpaired { get; set; }

        /// <summary>With <see cref="RemoveHearingImpaired"/>: remove SDH even where no regular track in its language stays.</summary>
        public bool RemoveHearingImpairedAlways { get; set; }

        public bool RemoveCommentary { get; set; }
        public bool ExtractTextSubtitles { get; set; }
        public bool RemoveExtractedFromVideo { get; set; }
        public bool OcrPictureSubtitles { get; set; }
        public bool OcrReplaceExisting { get; set; }

        /// <summary>
        /// "Redo if made by an older OCR": the OCR version and model, e.g. "1/Both"; empty when off. Part of the signature,
        /// so a newer OCR version (or a better model) makes every video get checked again.
        /// </summary>
        public string OcrRedoOlder { get; set; } = "";
        public bool MakeRegularDefault { get; set; }
        public bool MarkDefaultInName { get; set; }

        /// <summary>Language whose regular subtitle gets the default, when it's kept. Null: the video's own default decides.</summary>
        public string DefaultLanguage { get; set; }

        /// <summary>
        /// With <see cref="DefaultLanguage"/>: languages tried in order when a video has no subtitle in it (e.g. Czech, then
        /// Slovak, then English). The first one the video has a subtitle in gets the default.
        /// </summary>
        public IList<string> DefaultLanguageFallbacks { get; set; } = new List<string>();

        /// <summary>Only part of the signature: the guessing itself happens before planning, on the probe.</summary>
        public bool GuessLanguages { get; set; }
        public bool GuessForFilesOnly { get; set; }
        public bool FixWrongTags { get; set; }
        public bool RemoveUnknownWrongTags { get; set; }
        public bool CheckEveryTextSubtitle { get; set; }
        public bool PreferExistingFiles { get; set; }

        /// <summary>
        /// "OCR is the last resort": no OCR for a language that has a real text subtitle file, or that Find subtitles
        /// still has to look for.
        /// </summary>
        public bool OcrLastResort { get; set; }

        /// <summary>
        /// "Remove unwanted subtitle tracks from videos" is off: no video is rewritten. Tracks that would go stay (and
        /// still get no file or OCR); the kept ones can still be extracted and read by OCR.
        /// </summary>
        public bool LeaveVideoAlone { get; set; }

        public static ISet<string> ParseLanguages(string csv) =>
            new HashSet<string>(
                (csv ?? string.Empty).Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(Languages.Normalize),
                StringComparer.OrdinalIgnoreCase);

        /// <summary>Changes whenever a setting that affects the plan changes, so already-checked videos get checked again.</summary>
        public string Signature() => string.Join("|",
            string.Join(",", KeepLanguages.OrderBy(l => l, StringComparer.OrdinalIgnoreCase)),
            KeepUndefined, KeepForcedAnyLanguage, RemoveHearingImpaired, RemoveCommentary, ExtractTextSubtitles, RemoveExtractedFromVideo, OcrPictureSubtitles, OcrReplaceExisting, OcrRedoOlder, MakeRegularDefault, MarkDefaultInName, DefaultLanguage, GuessLanguages, GuessForFilesOnly, PreferExistingFiles,
            FixWrongTags, RemoveUnknownWrongTags, CheckEveryTextSubtitle)
            // Only added when on, so turning it off (or upgrading) doesn't make every video get checked again.
            + (RemoveHearingImpaired && RemoveHearingImpairedAlways ? "|SdhAlways" : "")
            + (OcrPictureSubtitles && OcrLastResort ? "|OcrLast" : "")
            + (LeaveVideoAlone ? "|NoRemove" : "")
            + (DefaultLanguage != null && DefaultLanguageFallbacks != null && DefaultLanguageFallbacks.Count > 0
                ? "|Fallback=" + string.Join(",", DefaultLanguageFallbacks) : "");
    }

    public class ExtractJob
    {
        public ProbeStream Stream { get; set; }
        public string OutputPath { get; set; }
        public bool ConvertToSrt { get; set; }
    }

    public class OcrJob
    {
        public ProbeStream Stream { get; set; }
        public string OutputPath { get; set; }
        public string TesseractLanguage { get; set; }

        /// <summary>Set from the settings when the job runs; not part of the plan, so changing it doesn't redo videos.</summary>
        public OcrModels Models { get; set; }

        /// <summary>Redoing a file Emby saved from its subtitle search (not one of our "Movie.pgs.eng.srt" files).</summary>
        public SearchOcrRecord SearchRecord { get; set; }
    }

    public class SubtitlePlan
    {
        public List<ProbeStream> Keep { get; } = new List<ProbeStream>();
        public List<ProbeStream> Remove { get; } = new List<ProbeStream>();
        public List<ExtractJob> Extract { get; } = new List<ExtractJob>();
        public List<OcrJob> Ocr { get; } = new List<OcrJob>();

        /// <summary>
        /// Picture tracks that would be read by OCR but aren't in this run ("OCR is the last resort"), and why. Not
        /// work: a video with nothing else to do is done until Find subtitles has had its turn.
        /// </summary>
        public List<(ProbeStream Stream, OcrHold Why)> OcrHeld { get; } = new List<(ProbeStream Stream, OcrHold Why)>();

        /// <summary>The languages whose OCR waits for Find subtitles.</summary>
        public List<string> OcrWaitingLanguages() =>
            OcrHeld.Where(h => h.Why == OcrHold.WaitingForFind).Select(h => h.Stream.Language).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>Kept track that gets the "default" flag; every other kept subtitle loses it. Null leaves the flags alone.</summary>
        public ProbeStream NewDefault { get; set; }

        /// <summary>False for containers that can't store a subtitle language (MPEG-TS, AVI).</summary>
        public bool CanWriteLanguages { get; set; } = true;

        /// <summary>Languages left to a subtitle file that was already there (language -> file name).</summary>
        public IDictionary<string, string> LeftToExistingFiles { get; set; } = new Dictionary<string, string>();

        /// <summary>Kept tracks whose "default" flag comes off so Emby turns the existing file on instead (when NewDefault is null).</summary>
        public List<ProbeStream> ClearDefault { get; } = new List<ProbeStream>();

        /// <summary>Tracks whose default flag should have come off but can't (MP4/MOV keep one subtitle on); for the log.</summary>
        public List<ProbeStream> DefaultStaysOn { get; } = new List<ProbeStream>();

        public bool NeedsRemux => Remove.Count > 0 || NewDefault != null || ClearDefault.Count > 0 || LanguageChanges().Count > 0;

        /// <summary>Guessed languages to write into kept tracks, by input stream index.</summary>
        public IDictionary<int, string> LanguageChanges() =>
            CanWriteLanguages
                ? Keep.Where(s => s.LanguageGuessed).ToDictionary(s => s.index, s => s.Language)
                : new Dictionary<int, string>();
        public bool HasWork => NeedsRemux || Extract.Count > 0 || Ocr.Count > 0;

        /// <summary>Default flags to change, by input stream index: true sets it, false clears it.</summary>
        public IDictionary<int, bool> DefaultChanges()
        {
            var changes = new Dictionary<int, bool>();
            if (NewDefault == null)
            {
                foreach (var s in ClearDefault) changes[s.index] = false;
                return changes;
            }
            foreach (var s in Keep)
            {
                var isDefault = s.Disposition("default");
                if (s == NewDefault && !isDefault) changes[s.index] = true;
                else if (s != NewDefault && isDefault) changes[s.index] = false;
            }
            return changes;
        }
    }

    public static class SubtitlePlanner
    {
        private static readonly HashSet<string> TextCodecs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "subrip", "srt", "ass", "ssa", "webvtt", "mov_text", "text", "microdvd", "subviewer", "subviewer1",
            "realtext", "sami", "stl", "jacosub", "mpl2", "pjs", "vplayer", "ttml"
        };

        private static readonly HashSet<string> AssCodecs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ass", "ssa" };

        // Marker put in OCR'd file names so it's obvious the text came from a picture track.
        private static readonly Dictionary<string, string> PictureCodecMarkers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "hdmv_pgs_subtitle", "pgs" },
            { "dvd_subtitle", "dvd" },
            { "dvb_subtitle", "dvb" },
            { "xsub", "xsub" },
        };

        public static bool IsTextCodec(string codec) => codec != null && TextCodecs.Contains(codec);

        public static bool IsPictureCodec(string codec) => codec != null && PictureCodecMarkers.ContainsKey(codec);

        /// <summary>The OCR file of a picture track, as a run would name it ("Movie.pgs.eng.srt").</summary>
        internal static string OcrFilePath(string videoPath, ProbeStream s, ProbeResult probe = null)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // The names of the picture tracks before it are taken, as in a run: the second one of a language gets ".track4".
            foreach (var other in probe?.streams ?? new List<ProbeStream>())
            {
                if (other.index == s.index) break;
                if (other.IsSubtitle && IsPictureCodec(other.codec_name) && !other.IsCommentary)
                    SidecarPath(videoPath, other, used, "." + PictureCodecMarkers[other.codec_name], ".srt");
            }
            return SidecarPath(videoPath, s, used, "." + PictureCodecMarkers[s.codec_name], ".srt");
        }

        /// <summary>
        /// Another picture track of the video would get the same OCR file name on its own: a run that left one of them out
        /// may have given that name to either, so an existing file doesn't say which track it was read from.
        /// </summary>
        internal static bool OcrNameIsShared(string videoPath, ProbeStream s, ProbeResult probe) =>
            (probe?.streams ?? new List<ProbeStream>()).Any(o => o.index != s.index && o.IsSubtitle && IsPictureCodec(o.codec_name)
                && string.Equals(OcrFilePath(videoPath, o), OcrFilePath(videoPath, s), StringComparison.OrdinalIgnoreCase));

        /// <param name="existingFiles">Subtitle files already next to the video that SubRemover didn't make (language -> file name).</param>
        /// <param name="ocrFileIsCurrent">With "Redo if made by an older OCR": whether an existing OCR file was made by today's OCR.</param>
        /// <param name="ocrHolds">"OCR is the last resort": the languages whose full picture tracks get no OCR now (see <see cref="OcrLastResort"/>).</param>
        public static SubtitlePlan Plan(ProbeResult probe, PlannerSettings settings, string videoPath, IDictionary<string, string> existingFiles = null,
            Func<string, bool> ocrFileIsCurrent = null, IDictionary<string, OcrHold> ocrHolds = null)
        {
            var plan = new SubtitlePlan { CanWriteLanguages = FfmpegArgs.CanSetSubtitleFlags(videoPath) };
            var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var subtitles = probe.streams.Where(x => x.IsSubtitle).ToList();

            // "Prefer subtitle files that are already there": a language with such a file gets no file of ours and no default.
            if (settings.PreferExistingFiles && existingFiles != null)
            {
                foreach (var kv in existingFiles.Where(kv => settings.KeepLanguages.Contains(kv.Key))) plan.LeftToExistingFiles[kv.Key] = kv.Value;
            }
            bool LeftToFile(ProbeStream s) => plan.LeftToExistingFiles.ContainsKey(EffectiveLanguage(s));
            // A forced track is never held: it only has the foreign lines, and no downloaded subtitle replaces it.
            bool Held(ProbeStream s) => settings.OcrLastResort && ocrHolds != null && !s.IsForced && ocrHolds.ContainsKey(s.Language);

            // Languages that keep a regular (not SDH, forced-only or commentary) track. SDH is only removed where one of
            // these stays, so a video whose only English track is SDH doesn't lose its English subtitles.
            // A track whose text reads as another language than its tag doesn't count for its tag: a French track tagged
            // English must not get the only real English (SDH) track removed.
            var regularLanguages = new HashSet<string>(
                subtitles.Where(x => IsRegular(x) && KeptByLanguage(x, settings)).Select(EffectiveLanguage),
                StringComparer.OrdinalIgnoreCase);

            var keptText = subtitles.Where(x => IsTextCodec(x.codec_name) && ShouldKeep(x, settings, regularLanguages)).ToList();

            var defaultLanguage = ChosenDefaultLanguage(subtitles, settings, regularLanguages, plan.LeftToExistingFiles);

            // One sidecar per video can be named ".default" so Emby turns it on: a track that gets one, in the chosen language,
            // else in the language the video flags as default, else the first in the video. Within that language a regular
            // track wins; SDH gets it when it's the only one.
            // No ".default" at all when the language the default should go to is left to an existing file: that file is the one to turn on.
            var defaultTarget = defaultLanguage ?? subtitles.Where(f => f.Disposition("default")).Select(EffectiveLanguage).FirstOrDefault();
            ProbeStream defaultSidecar = null;
            if (settings.MarkDefaultInName && (defaultTarget == null || !plan.LeftToExistingFiles.ContainsKey(defaultTarget)))
            {
                var candidates = subtitles.Where(x => CanBeDefault(x) && !LeftToFile(x) && FileLanguage(x, settings) != null && ShouldKeep(x, settings, regularLanguages)
                                                      && ((WillOcr(x, settings, keptText) && !Held(x)) || (settings.ExtractTextSubtitles && IsTextCodec(x.codec_name))))
                    .ToList();
                defaultSidecar = Best(candidates.Where(x => SameLanguage(FileLanguage(x, settings), defaultLanguage)))
                                 ?? Best(candidates.Where(x => subtitles.Any(f => f.Disposition("default") && SameLanguage(f.Language, FileLanguage(x, settings)))))
                                 ?? Best(candidates);
            }

            foreach (var s in subtitles)
            {
                if (!ShouldKeep(s, settings, regularLanguages))
                {
                    if (settings.LeaveVideoAlone) plan.Keep.Add(s);
                    else plan.Remove.Add(s);
                    continue;
                }

                if (WillOcr(s, settings, keptText) && !LeftToFile(s) && Held(s))
                {
                    plan.OcrHeld.Add((s, ocrHolds[s.Language]));
                }
                else if (WillOcr(s, settings, keptText) && !LeftToFile(s))
                {
                    var output = SidecarPath(videoPath, s, usedPaths, "." + PictureCodecMarkers[s.codec_name], ".srt", s == defaultSidecar);
                    var redoOlder = !string.IsNullOrEmpty(settings.OcrRedoOlder) && ocrFileIsCurrent != null && !ocrFileIsCurrent(output);
                    if (settings.OcrReplaceExisting || redoOlder || !File.Exists(output))
                    {
                        plan.Ocr.Add(new OcrJob { Stream = s, OutputPath = output, TesseractLanguage = Languages.TesseractCode(s.Language, s.KindName + " " + s.Tag("language")) });
                    }
                }

                // A track without a language stays in the video: as a file it would only show up as "Unknown".
                var fileLanguage = FileLanguage(s, settings);
                if (settings.ExtractTextSubtitles && IsTextCodec(s.codec_name) && fileLanguage != null && !LeftToFile(s))
                {
                    var isAss = AssCodecs.Contains(s.codec_name);
                    plan.Extract.Add(new ExtractJob
                    {
                        Stream = s,
                        OutputPath = SidecarPath(videoPath, s, usedPaths, "", isAss ? ".ass" : ".srt", s == defaultSidecar, fileLanguage),
                        ConvertToSrt = !isAss
                    });

                    // A track that only has a guess for its file stays in the video as it is.
                    if (settings.RemoveExtractedFromVideo && !settings.LeaveVideoAlone && s.Language != "und" && (s.GuessedLanguage == null || s.LanguageGuessed))
                    {
                        plan.Remove.Add(s);
                        continue;
                    }
                }

                plan.Keep.Add(s);
            }

            var canFlag = FfmpegArgs.CanSetSubtitleFlags(videoPath);
            if (settings.MakeRegularDefault && canFlag && !settings.LeaveVideoAlone)
                plan.NewDefault = RegularDefault(subtitles, plan.Keep.Where(x => !LeftToFile(x)).ToList(), defaultLanguage);

            // Emby prefers an embedded track flagged default over a file, so in a language left to an existing file the
            // embedded flags come off. The tracks themselves stay, as a fallback if that file turns out wrong. This goes by
            // the track's own language: a guess only noted for files ("never change tracks") doesn't change the video.
            if (canFlag && plan.NewDefault == null && !settings.LeaveVideoAlone)
                plan.ClearDefault.AddRange(plan.Keep.Where(x => plan.LeftToExistingFiles.ContainsKey(x.Language) && x.Disposition("default")));

            // MP4/MOV turn the first subtitle back on when none is default, so clearing the last one would fail the check
            // after every rewrite. The flag stays; the unwanted tracks still go.
            if (plan.ClearDefault.Count > 0 && FfmpegArgs.KeepsOneSubtitleOn(videoPath)
                && !plan.Keep.Any(x => x.Disposition("default") && !plan.ClearDefault.Contains(x)))
            {
                plan.DefaultStaysOn.AddRange(plan.ClearDefault);
                plan.ClearDefault.Clear();
            }
            return plan;
        }

        // The language whose subtitle gets the default in this video: the chosen one, else the first fallback the video has a
        // kept subtitle in that can be the default (not forced-only or commentary), by the language its text reads as or
        // its file would be named after, or a subtitle file left to it ("Prefer subtitle files that are already there").
        // None of them there: the chosen one, which leaves it to the video as before. Null: Automatic.
        private static string ChosenDefaultLanguage(IList<ProbeStream> subtitles, PlannerSettings settings, ISet<string> regularLanguages,
            IDictionary<string, string> leftToExistingFiles)
        {
            if (settings.DefaultLanguage == null) return null;
            var order = new[] { settings.DefaultLanguage }.Concat(settings.DefaultLanguageFallbacks ?? new List<string>());
            foreach (var language in order)
            {
                if (leftToExistingFiles.ContainsKey(language)) return language;
                if (subtitles.Any(x => CanBeDefault(x) && ShouldKeep(x, settings, regularLanguages)
                                       && (SameLanguage(EffectiveLanguage(x), language) || SameLanguage(FileLanguage(x, settings), language))))
                    return language;
            }
            return settings.DefaultLanguage;
        }

        // Commentary isn't OCR'd: the text file would show up in Emby as just another subtitle in that language. Neither is
        // a picture track with a kept text track in its language (a forced one for forced pictures): that text can be
        // extracted instead, and the OCR copy would be a worse duplicate that Emby turns on because it's a separate file.
        private static bool WillOcr(ProbeStream s, PlannerSettings settings, IList<ProbeStream> keptText) =>
            settings.OcrPictureSubtitles && IsPictureCodec(s.codec_name) && !s.IsCommentary
            && Languages.TesseractCode(s.Language) != null
            && !keptText.Any(t => !t.IsCommentary && t.IsForced == s.IsForced
                                  && string.Equals(FileLanguage(t, settings) ?? t.Language, s.Language, StringComparison.OrdinalIgnoreCase));

        // The language a track's file is named after. A guess that was only noted for files ("guess only for files": the
        // track kept "und" or a tag its text contradicts) names it when it's a language you keep, else the track gets no
        // file. Otherwise the track's own language; none for "und".
        private static string FileLanguage(ProbeStream s, PlannerSettings settings)
        {
            if (s.GuessedLanguage != null && !s.LanguageGuessed)
                return settings.KeepLanguages.Contains(s.GuessedLanguage) ? s.GuessedLanguage : null;
            return s.Language != "und" ? s.Language : null;
        }

        // The language a track really is as far as SubRemover can tell: what its text reads as when that was checked, else
        // its tag. Differs from the tag only for "guess only for files", where the tag itself is left alone.
        private static string EffectiveLanguage(ProbeStream s) => s.GuessedLanguage ?? s.Language;

        private static bool IsRegular(ProbeStream s) => !s.IsHearingImpaired && !s.LooksHearingImpaired && !s.IsForced && !s.IsCommentary;

        // Forced subtitles only show foreign-language lines and commentary isn't the film's dialogue, so neither is a default.
        private static bool CanBeDefault(ProbeStream s) => !s.IsForced && !s.IsCommentary;

        // A regular track before SDH, then track order.
        private static ProbeStream Best(IEnumerable<ProbeStream> tracks) =>
            tracks.OrderBy(x => IsRegular(x) ? 0 : 1).FirstOrDefault();

        private static bool SameLanguage(string a, string b) => b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // Emby turns on the subtitle track the file flags as default. A chosen language overrides the video: its regular
        // track (or its SDH track when that's the only one) becomes the only default, whatever the video flagged (or
        // didn't). Otherwise, or when the video has nothing in that language, the video decides: a flag on an SDH, CC or
        // commentary track moves to the regular track in the same language, a forced default stays (forced subtitles only
        // show foreign-language lines), a flag already on a kept regular track stays there, and a video without a default
        // keeps its subtitles off. Languages are the ones the text reads as, so a French track tagged English never
        // becomes the English default.
        private static ProbeStream RegularDefault(IList<ProbeStream> subtitles, IList<ProbeStream> kept, string defaultLanguage)
        {
            var regular = Best(kept.Where(x => CanBeDefault(x) && SameLanguage(EffectiveLanguage(x), defaultLanguage)));
            if (regular == null)
            {
                var flagged = subtitles.FirstOrDefault(x => x.Disposition("default"));
                if (flagged == null || flagged.IsForced) return null;

                regular = kept.Contains(flagged) && IsRegular(flagged)
                    ? flagged
                    : kept.FirstOrDefault(x => IsRegular(x) && SameLanguage(EffectiveLanguage(x), EffectiveLanguage(flagged)));
                if (regular == null) return null;
            }

            var keptFlagged = kept.Where(x => x.Disposition("default")).ToList();
            return keptFlagged.Count == 1 && keptFlagged[0] == regular ? null : regular;
        }

        private static bool ShouldKeep(ProbeStream s, PlannerSettings settings, ISet<string> regularLanguages)
        {
            if (settings.RemoveHearingImpaired && s.IsHearingImpaired && (settings.RemoveHearingImpairedAlways || regularLanguages.Contains(s.Language))) return false;
            return KeptByLanguage(s, settings);
        }

        /// <summary>
        /// Whether a track may stay, by its tag or its guessed language. A track that goes either way doesn't need an SDH
        /// check: whether it's SDH changes nothing.
        /// </summary>
        internal static bool MightKeep(ProbeStream s, PlannerSettings settings) =>
            KeptByLanguage(s, settings) || (s.GuessedLanguage != null && settings.KeepLanguages.Contains(s.GuessedLanguage));

        private static bool KeptByLanguage(ProbeStream s, PlannerSettings settings)
        {
            if (s.RemoveAsWrongTag) return false;
            if (settings.RemoveCommentary && s.IsCommentary) return false;
            if (settings.KeepLanguages.Contains(s.Language)) return true;
            if (s.Language == "und" && settings.KeepUndefined) return true;
            if (s.IsForced && settings.KeepForcedAnyLanguage) return true;
            return false;
        }

        // Emby picks up sidecars named "<video name>[.marker].<lang>[.sdh][.forced][.default].<ext>". A track that only
        // reads like SDH gets ".sdh" too.
        internal static string SidecarPath(string videoPath, ProbeStream s, ISet<string> usedPaths, string marker, string ext, bool markDefault = false,
            string language = null)
        {
            var dir = Path.GetDirectoryName(videoPath) ?? string.Empty;
            var name = Path.GetFileNameWithoutExtension(videoPath);
            var suffix = marker + "." + (language ?? s.Language) + (s.IsHearingImpaired || s.LooksHearingImpaired ? ".sdh" : "") + (s.IsForced ? ".forced" : "");
            var wanted = suffix + (markDefault ? ".default" : "");

            // A file written earlier with or without ".default" is this track's file, so turning the option on or off
            // doesn't leave a second copy next to it.
            var path = Path.Combine(dir, name + wanted + ext);
            var otherName = Path.Combine(dir, name + suffix + (markDefault ? "" : ".default") + ext);
            if (!File.Exists(path) && File.Exists(otherName)) path = otherName;

            if (!usedPaths.Add(path))
            {
                path = Path.Combine(dir, name + wanted + ".track" + s.index + ext);
                usedPaths.Add(path);
            }
            // second guard: a subtitle file is only ever written next to its video
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(dir.Length > 0 ? dir : "."),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("subtitle file name would leave the video's folder: " + Path.GetFileName(videoPath));
            return path;
        }
    }
}
