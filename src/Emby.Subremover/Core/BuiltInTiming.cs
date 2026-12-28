using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MediaBrowser.Model.Serialization;

namespace Emby.Subremover.Core
{
    /// <summary>One subtitle track inside a video, as ffprobe lists it.</summary>
    public sealed class BuiltInTrack
    {
        public int Index { get; set; }
        public string Codec { get; set; } = string.Empty;

        /// <summary>"eng", or "und" when the track has none.</summary>
        public string Language { get; set; } = "und";

        public string Title { get; set; } = string.Empty;
        public bool Default { get; set; }
        public bool Forced { get; set; }
        public bool HearingImpaired { get; set; }

        /// <summary>A text track (subrip, ass, mov_text...) whose timing can be read; picture tracks (PGS, DVD) can't.</summary>
        public bool IsText => SubtitlePlanner.IsTextCodec(Codec);

        /// <summary>"SDH", "forced", "commentary"... from the flags and the title, as for files; null for a regular track.</summary>
        public string Special =>
            Forced ? "forced" : HearingImpaired ? "SDH" : SubtitleTimingFiles.SpecialOfTitle(Title);

        /// <summary>"#3 eng subrip (SDH) "English SDH"".</summary>
        public string Describe() =>
            $"#{Index} {Language} {Codec}" + (Special != null ? $" ({Special})" : "") + (Title.Length > 0 ? $" \"{Title}\"" : "");
    }

    public static class BuiltInTracks
    {
        /// <summary>
        /// The tracks in ffprobe's flat output (<see cref="FfmpegArgs.ProbeSubtitles"/>): lines such as
        /// <c>streams.stream.0.index=2</c> and <c>streams.stream.0.tags.language="eng"</c>.
        /// </summary>
        public static List<BuiltInTrack> Parse(string flat)
        {
            var byNumber = new SortedDictionary<int, BuiltInTrack>();
            foreach (var raw in (flat ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                const string prefix = "streams.stream.";
                if (!raw.StartsWith(prefix, StringComparison.Ordinal)) continue;
                var eq = raw.IndexOf('=');
                if (eq < 0) continue;
                var key = raw.Substring(prefix.Length, eq - prefix.Length);
                var value = Unquote(raw.Substring(eq + 1));
                var dot = key.IndexOf('.');
                if (dot < 0 || !int.TryParse(key.Substring(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out var n)) continue;
                if (!byNumber.TryGetValue(n, out var t)) byNumber[n] = t = new BuiltInTrack { Index = -1 };
                switch (key.Substring(dot + 1).ToLowerInvariant())
                {
                    case "index":
                        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index)) t.Index = index;
                        break;
                    case "codec_name": t.Codec = value; break;
                    case "tags.language": t.Language = Languages.Normalize(value); break;
                    case "tags.title": t.Title = value; break;
                    case "disposition.default": t.Default = value == "1"; break;
                    case "disposition.forced": t.Forced = value == "1"; break;
                    case "disposition.hearing_impaired": t.HearingImpaired = value == "1"; break;
                }
            }
            foreach (var t in byNumber.Values.Where(t => string.IsNullOrEmpty(t.Language))) t.Language = "und";
            return byNumber.Values.Where(t => t.Index >= 0).ToList();
        }

        /// <summary>
        /// Whether a track is one the keep settings keep by its language: a kept language, no language when those are
        /// kept, or forced when forced is kept in any language. With no settings or no languages, every track is.
        /// </summary>
        public static bool IsKept(string language, string special, PlannerSettings keep)
        {
            if (keep == null || keep.KeepLanguages.Count == 0) return true;
            var lang = string.IsNullOrEmpty(language) ? "und" : Languages.Normalize(language);
            return keep.KeepLanguages.Contains(lang) || (lang == "und" && keep.KeepUndefined) || (special == "forced" && keep.KeepForcedAnyLanguage);
        }

        // "\"Spanish \\\"SDH\\\"\"" -> Spanish "SDH"
        private static string Unquote(string value)
        {
            if (value.Length < 2 || value[0] != '"' || value[value.Length - 1] != '"') return value;
            var sb = new StringBuilder();
            for (var i = 1; i < value.Length - 1; i++)
            {
                if (value[i] == '\\' && i + 1 < value.Length - 1)
                {
                    i++;
                    sb.Append(value[i] == 'n' ? '\n' : value[i] == 'r' ? '\r' : value[i] == 't' ? '\t' : value[i]);
                }
                else sb.Append(value[i]);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Where the corrected copy of a built-in track goes: "Movie.eng.srt" (".sdh", ".forced" as for extracted files),
        /// or "Movie.eng.track3.srt" when that name is taken. Null when both are taken by files that aren't this track's
        /// own earlier copy (<paramref name="ownEarlier"/>).
        /// </summary>
        public static string CorrectedPath(string videoPath, BuiltInTrack track, Func<string, bool> exists, string ownEarlier = null)
        {
            var dir = Path.GetDirectoryName(videoPath) ?? string.Empty;
            var name = Path.GetFileNameWithoutExtension(videoPath);
            var lang = string.IsNullOrEmpty(track.Language) ? "und" : track.Language;
            var suffix = "." + lang + (track.Special == "SDH" ? ".sdh" : "") + (track.Special == "forced" ? ".forced" : "");
            foreach (var candidate in new[] { Path.Combine(dir, name + suffix + ".srt"), Path.Combine(dir, name + suffix + ".track" + track.Index + ".srt") })
            {
                if (ownEarlier != null && string.Equals(candidate, ownEarlier, StringComparison.OrdinalIgnoreCase)) return candidate;
                if (!exists(candidate)) return candidate;
            }
            return null;
        }
    }

    /// <summary>What the timing check found for one built-in track; <see cref="BuiltInTrackRecord.Status"/> takes these.</summary>
    public static class BuiltInStatus
    {
        /// <summary>In sync with the speech.</summary>
        public const string Good = "good";
        /// <summary>Off by one amount; a corrected .srt was written next to the video.</summary>
        public const string Fixed = "fixed";
        /// <summary>Off by one amount; a file next to the video in the same language is in sync (or was moved to be), so nothing was written.</summary>
        public const string Covered = "covered";
        /// <summary>Off by one amount; a scan run only says what Fix would write.</summary>
        public const string WouldFix = "would-fix";
        /// <summary>Off by different amounts in different parts (another cut or frame rate): a shift can't fix it.</summary>
        public const string Drifts = "drifts";
        /// <summary>No clear match with the speech.</summary>
        public const string NoMatch = "no-match";
        /// <summary>Too few lines to measure (often forced subtitles).</summary>
        public const string TooFew = "too-few";
        /// <summary>A picture track (PGS, DVD): its timing can't be read without OCR.</summary>
        public const string Picture = "picture";
        /// <summary>Off, but left alone: shared .srt names, commentary, or the file name is taken.</summary>
        public const string LeftAlone = "left-alone";
        /// <summary>Its language isn't one of the languages to keep: not measured.</summary>
        public const string NotKept = "not-kept";
        /// <summary>Couldn't be read or written.</summary>
        public const string Failed = "failed";

        /// <summary>Needs a look: off and not fixed, or couldn't be read.</summary>
        public static bool IsProblem(string status) =>
            status == WouldFix || status == Drifts || status == NoMatch || status == LeftAlone || status == Failed;
    }

    public sealed class BuiltInTrackRecord
    {
        public int Index { get; set; }
        public string Codec { get; set; }
        public string Language { get; set; }
        public string Title { get; set; }
        public string Special { get; set; }
        public bool Default { get; set; }
        public int Cues { get; set; }

        /// <summary>One of <see cref="BuiltInStatus"/>.</summary>
        public string Status { get; set; }

        /// <summary>How far the track is off ("off by +2.30 s"); positive: the subtitles come late. 0 when in sync or unknown.</summary>
        public long OffMs { get; set; }

        /// <summary>The measurement in words, as the run log has it.</summary>
        public string Measured { get; set; }

        /// <summary>The corrected .srt written for it, or the file that covers it.</summary>
        public string File { get; set; }

        /// <summary>Why it was left alone or failed.</summary>
        public string Note { get; set; }
    }

    public sealed class BuiltInVideoRecord
    {
        public string VideoPath { get; set; }

        /// <summary>The video as it was measured: a changed video is measured again.</summary>
        public FileStamp VideoStamp { get; set; }

        public DateTime CheckedUtc { get; set; }

        /// <summary><see cref="BuiltInTimingStore.Version"/> it was measured with.</summary>
        public int Version { get; set; }

        public List<BuiltInTrackRecord> Tracks { get; set; } = new List<BuiltInTrackRecord>();

        /// <summary>
        /// Runs in a row in which a track of this video couldn't be read or its corrected copy couldn't be written.
        /// Such a video is tried again in the next runs, up to <see cref="BuiltInTimingStore.MaxFailedRuns"/>.
        /// </summary>
        public int FailedRuns { get; set; }
    }

    public sealed class BuiltInTimingList
    {
        public List<BuiltInVideoRecord> Videos { get; set; } = new List<BuiltInVideoRecord>();
    }

    /// <summary>
    /// The record of every video's built-in subtitle tracks and whether each is in sync, kept in
    /// Subremover.builtin-timing.json next to the plugin's settings. Saved by scan runs too: it only holds measurements.
    /// </summary>
    public sealed class BuiltInTimingStore
    {
        public const string FileName = "Subremover.builtin-timing.json";

        /// <summary>Raise when the measuring changes enough that every video should be measured again.</summary>
        public const int Version = 1;

        /// <summary>
        /// How many runs in a row try a video again whose track couldn't be read or written (a share that was away,
        /// say). After that it is left until the video changes: a track that can't be read stays that way.
        /// </summary>
        public const int MaxFailedRuns = 3;

        /// <summary>Why the record couldn't be read when it was opened; null when it could (or isn't there yet).</summary>
        public string LoadProblem { get; }

        /// <summary>Told when the record can't be saved, once per store.</summary>
        public Action<string> Warn { get; set; }

        private bool _saidSaveProblem;

        private static readonly object FileLock = new object();
        private readonly string _path;
        private readonly IJsonSerializer _json;
        private readonly Dictionary<string, BuiltInVideoRecord> _videos = new Dictionary<string, BuiltInVideoRecord>(StringComparer.OrdinalIgnoreCase);

        /// <param name="configurationsFolder">Null (with <paramref name="json"/> null): kept in memory only, for tests.</param>
        public BuiltInTimingStore(string configurationsFolder, IJsonSerializer json)
        {
            _json = json;
            _path = configurationsFolder == null ? null : Path.Combine(configurationsFolder, FileName);
            if (_path == null || _json == null) return;
            lock (FileLock)
            {
                try
                {
                    if (!System.IO.File.Exists(_path)) return;
                    var list = _json.DeserializeFromFile<BuiltInTimingList>(_path);
                    foreach (var v in list?.Videos ?? new List<BuiltInVideoRecord>())
                        if (!string.IsNullOrEmpty(v?.VideoPath)) _videos[SavedPaths.Mend(v.VideoPath)] = v;
                }
                catch (Exception ex)
                {
                    // Unreadable: every video is measured again and the file written anew. The run's log says so.
                    LoadProblem = ex.Message;
                }
            }
        }

        public BuiltInVideoRecord Get(string videoPath)
        {
            lock (_videos) return _videos.TryGetValue(videoPath, out var v) ? v : null;
        }

        public void Put(BuiltInVideoRecord record)
        {
            lock (_videos) _videos[record.VideoPath] = record;
        }

        public void Remove(string videoPath)
        {
            lock (_videos) _videos.Remove(videoPath);
        }

        public List<BuiltInVideoRecord> All()
        {
            lock (_videos) return _videos.Values.ToList();
        }

        /// <summary>Forgets videos no longer in the libraries (after a whole run).</summary>
        public void KeepOnly(IEnumerable<string> videoPaths)
        {
            var keep = new HashSet<string>(videoPaths, StringComparer.OrdinalIgnoreCase);
            lock (_videos)
                foreach (var gone in _videos.Keys.Where(k => !keep.Contains(k)).ToList()) _videos.Remove(gone);
        }

        /// <summary>
        /// Whether the video's tracks need measuring: never measured, measured by an older version, changed since, or
        /// found off by a scan run and not fixed yet (only for a fixing run).
        /// </summary>
        public bool NeedsCheck(string videoPath, FileStamp stamp, bool fixing)
        {
            var record = Get(videoPath);
            if (record == null || record.Version != Version || record.VideoStamp == null || !record.VideoStamp.Matches(stamp)) return true;
            // Couldn't be read or written last time: often a share that was away. Tried again, but not for ever.
            if (record.FailedRuns < MaxFailedRuns && record.Tracks.Any(t => t.Status == BuiltInStatus.Failed)) return true;
            return fixing && record.Tracks.Any(t => t.Status == BuiltInStatus.WouldFix);
        }

        public void Save()
        {
            if (_path == null || _json == null) return;
            BuiltInTimingList list;
            lock (_videos) list = new BuiltInTimingList { Videos = _videos.Values.OrderBy(v => v.VideoPath, StringComparer.OrdinalIgnoreCase).ToList() };
            lock (FileLock)
            {
                try
                {
                    _json.SerializeToFile(list, _path + ".tmp");
                    if (System.IO.File.Exists(_path)) System.IO.File.Replace(_path + ".tmp", _path, null);
                    else System.IO.File.Move(_path + ".tmp", _path);
                }
                catch (Exception ex)
                {
                    // Only the record: the next run measures again what wasn't saved.
                    try { if (System.IO.File.Exists(_path + ".tmp")) System.IO.File.Delete(_path + ".tmp"); } catch (Exception) { }
                    if (!_saidSaveProblem)
                    {
                        _saidSaveProblem = true;
                        Warn?.Invoke($"the record of built-in subtitle timing ({FileName}) couldn't be saved: {ex.Message}. What this run measured is measured again next time.");
                    }
                }
            }
        }
    }
}

namespace Emby.Subremover.Core
{
    /// <summary>The settings page's list of built-in subtitle tracks: totals, and the videos to show.</summary>
    public sealed class BuiltInTimingReport
    {
        public int Videos { get; set; }
        public int Tracks { get; set; }
        public int Good { get; set; }
        public int Fixed { get; set; }
        public int Covered { get; set; }
        public int WouldFix { get; set; }
        public int Off { get; set; }
        public int Failed { get; set; }
        public int Picture { get; set; }
        public int TooFew { get; set; }
        public int NotKept { get; set; }

        /// <summary>Corrected copies that were written and are no longer there (among <see cref="Fixed"/>).</summary>
        public int CopyGone { get; set; }

        /// <summary>Videos that match the filter, before the cut to <see cref="BuiltInTimingReport.MaxRows"/>.</summary>
        public int Matching { get; set; }

        public List<BuiltInVideoRow> Items { get; set; } = new List<BuiltInVideoRow>();

        public const int MaxRows = 500;

        /// <summary>How many corrected copies one list looks for on disk.</summary>
        public const int MaxLooks = 300;

        /// <param name="show">"problems" (off and not fixed, or failed), "off" (also fixed and covered), "all".</param>
        /// <param name="exists">Whether a file is there; null: not looked at. A corrected copy that is gone needs a look.</param>
        public static BuiltInTimingReport Build(IEnumerable<BuiltInVideoRecord> videos, string show, Func<string, bool> exists = null)
        {
            // Asked once per file, and not for more than the page can show: on a share each look takes a moment.
            var looked = 0;
            bool Gone(BuiltInTrackRecord t)
            {
                if (exists == null || t.Status != BuiltInStatus.Fixed || string.IsNullOrEmpty(t.File) || looked >= MaxLooks) return false;
                looked++;
                try { return !exists(t.File); } catch (Exception) { return false; }
            }

            var report = new BuiltInTimingReport();
            var rows = new List<BuiltInVideoRow>();
            foreach (var v in videos.Where(v => v?.Tracks != null).OrderBy(v => Path.GetFileName(v.VideoPath), StringComparer.OrdinalIgnoreCase))
            {
                report.Videos++;
                foreach (var t in v.Tracks)
                {
                    report.Tracks++;
                    switch (t.Status)
                    {
                        case BuiltInStatus.Good: report.Good++; break;
                        case BuiltInStatus.Fixed: report.Fixed++; break;
                        case BuiltInStatus.Covered: report.Covered++; break;
                        case BuiltInStatus.WouldFix: report.WouldFix++; break;
                        case BuiltInStatus.Picture: report.Picture++; break;
                        case BuiltInStatus.TooFew: report.TooFew++; break;
                        case BuiltInStatus.NotKept: report.NotKept++; break;
                        case BuiltInStatus.Failed: report.Failed++; break;
                        default: report.Off++; break;
                    }
                }
                var gone = new HashSet<BuiltInTrackRecord>(v.Tracks.Where(Gone));
                report.CopyGone += gone.Count;
                bool Shown(BuiltInTrackRecord t) =>
                    show == "all" || BuiltInStatus.IsProblem(t.Status) || gone.Contains(t) ||
                    (show == "off" && (t.Status == BuiltInStatus.Fixed || t.Status == BuiltInStatus.Covered));
                if (!v.Tracks.Any(Shown)) continue;
                rows.Add(new BuiltInVideoRow
                {
                    Path = v.VideoPath,
                    File = Path.GetFileName(v.VideoPath),
                    Folder = Path.GetDirectoryName(v.VideoPath),
                    Checked = v.CheckedUtc.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture),
                    Tracks = v.Tracks.Select(t => new BuiltInTrackRow
                    {
                        Track = Describe(t),
                        Status = t.Status,
                        Problem = BuiltInStatus.IsProblem(t.Status) || gone.Contains(t),
                        Text = gone.Contains(t) ? GoneText(t) : Text(t),
                        Measured = t.Measured
                    }).ToList()
                });
            }
            report.Matching = rows.Count;
            report.Items = rows.Take(MaxRows).ToList();
            return report;
        }

        private static string Describe(BuiltInTrackRecord t) =>
            $"#{t.Index} {t.Language} {t.Codec}" + (t.Special != null ? $" ({t.Special})" : "") +
            (!string.IsNullOrEmpty(t.Title) ? $" \"{t.Title}\"" : "") + (t.Default ? ", default" : "");

        /// <summary>What a track came out as, in a few words for the list.</summary>
        /// <summary>A track whose corrected copy was written and is no longer there.</summary>
        public static string GoneText(BuiltInTrackRecord t) =>
            $"Was off by {SrtTimes.Describe(t.OffMs)}; its corrected copy, {Path.GetFileName(t.File)}, is gone (deleted or renamed). " +
            "It isn't written again by itself. To get it back: Fix timing now with Start over ticked.";

        public static string Text(BuiltInTrackRecord t)
        {
            var off = "off by " + SrtTimes.Describe(t.OffMs);
            var file = string.IsNullOrEmpty(t.File) ? "" : Path.GetFileName(t.File);
            switch (t.Status)
            {
                case BuiltInStatus.Good: return "In sync";
                case BuiltInStatus.Fixed: return $"Was {off}; corrected copy: {file}";
                case BuiltInStatus.Covered: return $"{Capital(off)}; {file} in the same language is in sync, so no copy was written";
                case BuiltInStatus.WouldFix: return $"{Capital(off)}; Fix timing now writes a corrected copy, {file}";
                case BuiltInStatus.Drifts: return "Off by different amounts in different parts (another cut or frame rate): a shift can't fix it";
                case BuiltInStatus.NoMatch: return "No clear match with the speech";
                case BuiltInStatus.TooFew: return "Too few lines to measure";
                case BuiltInStatus.NotKept: return "Not checked: its language isn't one you keep" + (file.Length > 0 ? $" (corrected copy written earlier: {file})" : "");
                case BuiltInStatus.Picture: return "Picture subtitle: its timing can't be read";
                case BuiltInStatus.LeftAlone: return $"{Capital(off)}; {t.Note}";
                case BuiltInStatus.Failed: return "Couldn't check: " + t.Note;
                default: return t.Status ?? "";
            }
        }

        private static string Capital(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
    }

    public sealed class BuiltInVideoRow
    {
        public string Path { get; set; }
        public string File { get; set; }
        public string Folder { get; set; }
        public string Checked { get; set; }
        public List<BuiltInTrackRow> Tracks { get; set; }
    }

    public sealed class BuiltInTrackRow
    {
        public string Track { get; set; }
        public string Status { get; set; }
        public bool Problem { get; set; }
        public string Text { get; set; }
        public string Measured { get; set; }
    }
}
