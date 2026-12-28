using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Emby.Subremover.Finder.Core
{
    /// <summary>How a video's turn ended.</summary>
    public enum TurnEnd
    {
        /// <summary>It has what it needs, or there was nothing more to do for it now.</summary>
        Done = 'D',

        /// <summary>A subtitle is on offer, but the source has no downloads left: it can have one from the next day on.</summary>
        Waiting = 'W',

        /// <summary>It's on the Not found list. When it's gone from that list, somebody asked for it to be tried again.</summary>
        NotFound = 'N',

        /// <summary>Skipped after too many failed runs; it may get another go at the end of the run.</summary>
        GivenUp = 'G'
    }

    /// <summary>
    /// Where Find subtitles is in its list, kept in "SubFinder.place.txt": which videos had their turn, and when. A search
    /// that is cut off (Emby restarts, Stop, the most for one run) carries on with the videos that didn't, however long ago
    /// that was. Videos rather than a position, since the list changes between runs. The first line is what was looked for;
    /// with other settings every video gets its turn again. Empty once the whole list was gone through.
    /// </summary>
    public sealed class FindPlace
    {
        public const string FileName = "SubFinder.place.txt";

        /// <summary>
        /// A video that had its turn this lately isn't looked at again when a search carries on. After that it is, behind the
        /// videos that didn't have theirs: there are a new day's downloads by then.
        /// </summary>
        public static readonly TimeSpan Fresh = TimeSpan.FromHours(20);

        private static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(30);

        private readonly string _path;
        private readonly string _lookingFor;
        private readonly Dictionary<string, (DateTime Utc, TurnEnd End)> _turns = new Dictionary<string, (DateTime, TurnEnd)>(StringComparer.OrdinalIgnoreCase);
        private string _secondRoundFrom;
        private DateTime _arrangedUtc;
        private DateTime _savedUtc = DateTime.UtcNow;
        private bool _changed;

        /// <param name="lookingFor">What the search looks for, on one line.</param>
        public FindPlace(string folder, string lookingFor)
        {
            _path = Path.Combine(folder, FileName);
            _lookingFor = (lookingFor ?? "").Replace('\r', ' ').Replace('\n', ' ');
            Load();
        }

        /// <summary>Whether the video had its turn so lately that it isn't looked at again.</summary>
        public bool HadTurn(string video, DateTime nowUtc, out DateTime whenUtc, out TurnEnd end)
        {
            var had = _turns.TryGetValue(video, out var turn);
            whenUtc = turn.Utc;
            end = turn.End;
            return had && IsFresh(turn, nowUtc);
        }

        private static bool IsFresh((DateTime Utc, TurnEnd End) turn, DateTime nowUtc) =>
            turn.Utc <= nowUtc && nowUtc - turn.Utc < Fresh &&
            // The day's downloads start again at midnight UTC.
            (turn.End != TurnEnd.Waiting || turn.Utc >= nowUtc.Date);

        /// <summary>
        /// The list in the order to go through it: first the videos that had their turn lately (they are passed over, so the
        /// progress starts where it stopped), then the ones still waiting for theirs, then the ones whose turn was longer ago.
        /// The next episodes of shows being watched don't wait for the rest. The order within each part stays.
        /// </summary>
        public List<VideoRef> Arrange(IEnumerable<VideoRef> videos, DateTime nowUtc, out int fresh, out int toGo, out int again)
        {
            var parts = videos.ToLookup(v =>
                !_turns.TryGetValue(v.Path, out var turn) ? 1
                : IsFresh(turn, nowUtc) ? 0
                : v.NextUp ? 1 : 2);
            fresh = parts[0].Count();
            toGo = parts[1].Count();
            again = parts[2].Count();
            _arrangedUtc = nowUtc;
            _secondRoundFrom = parts[2].FirstOrDefault()?.Path;
            var list = parts[0].Concat(parts[1]).Concat(parts[2]).ToList();
            if (toGo == 0 && again > 0)
            {
                // Nothing is left from before: the round of the older ones starts right away.
                Reached(_secondRoundFrom);
                toGo = again;
                again = 0;
            }
            return list;
        }

        /// <summary>
        /// The run came to this video. At the first one whose turn was longer ago, the rest has had its turn, so those are
        /// the ones to carry on with if the run is cut off from here on.
        /// </summary>
        public void Reached(string video)
        {
            if (_secondRoundFrom == null || !string.Equals(video, _secondRoundFrom, StringComparison.OrdinalIgnoreCase)) return;
            _secondRoundFrom = null;
            foreach (var old in _turns.Where(t => t.Value.Utc <= _arrangedUtc && !IsFresh(t.Value, _arrangedUtc)).Select(t => t.Key).ToList()) _turns.Remove(old);
            _changed = true;
        }

        public void Mark(string video, TurnEnd end, DateTime nowUtc)
        {
            _turns[video] = (nowUtc, end);
            _changed = true;
            if (DateTime.UtcNow - _savedUtc >= SaveEvery) Save();
        }

        /// <summary>The whole list was gone through: the next search has every one of these videos to look at again.</summary>
        public void Finished(IEnumerable<string> videos)
        {
            foreach (var video in videos) if (_turns.Remove(video)) _changed = true;
        }

        /// <summary>Forgets videos that aren't in the list any more.</summary>
        public void KeepOnly(IEnumerable<string> videos)
        {
            var listed = new HashSet<string>(videos, StringComparer.OrdinalIgnoreCase);
            foreach (var gone in _turns.Keys.Where(k => !listed.Contains(k)).ToList())
            {
                _turns.Remove(gone);
                _changed = true;
            }
        }

        public void Save()
        {
            _savedUtc = DateTime.UtcNow;
            if (!_changed) return;
            try
            {
                if (_turns.Count == 0) File.Delete(_path);
                else
                {
                    var lines = new[] { _lookingFor }.Concat(_turns.Select(t =>
                        (char)t.Value.End + t.Value.Utc.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + t.Key));
                    File.WriteAllLines(_path + ".tmp", lines, new UTF8Encoding(false));
                    if (File.Exists(_path)) File.Replace(_path + ".tmp", _path, null);
                    else File.Move(_path + ".tmp", _path);
                }
                _changed = false;
            }
            catch (Exception)
            {
                // Tried again with the next video; at worst a search that is cut off does some videos twice.
            }
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(_path)) return;
                var lines = File.ReadAllLines(_path, Encoding.UTF8);
                if (lines.Length == 0 || lines[0] != _lookingFor)
                {
                    // Looked for something else then: written over by this search.
                    _changed = true;
                    return;
                }
                foreach (var line in lines.Skip(1))
                {
                    var bar = line.IndexOf('|');
                    if (bar < 2 || bar == line.Length - 1 || !Enum.IsDefined(typeof(TurnEnd), (int)line[0])) continue;
                    if (!long.TryParse(line.Substring(1, bar - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || ticks > DateTime.MaxValue.Ticks) continue;
                    _turns[line.Substring(bar + 1)] = (new DateTime(ticks, DateTimeKind.Utc), (TurnEnd)line[0]);
                }
            }
            catch (Exception)
            {
                // Can't be read: every video gets its turn, as when nothing was kept.
                _turns.Clear();
            }
        }
    }
}
