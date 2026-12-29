using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Emby.Subremover.Finder.Core
{
    /// <summary>
    /// The videos that still need a subtitle, as last counted, kept in "SubFinder.still-needed.txt" so the number is there
    /// at once after a restart. Runs bring it up to date as they go: a video comes off when its subtitle is saved and goes
    /// on when a run finds it has none. The first line is when it was counted; each line after it is a video.
    /// </summary>
    public sealed class StillNeededList
    {
        public const string FileName = "SubFinder.still-needed.txt";
        private readonly string _path;
        private readonly object _lock = new object();
        private HashSet<string> _videos;
        private DateTime? _countedUtc;
        private bool _loaded;
        private bool _changed;

        public StillNeededList(string folder)
        {
            _path = Path.Combine(folder, FileName);
        }

        /// <summary>How many videos, or null when they were never counted (or no libraries are chosen).</summary>
        public int? Count { get { lock (_lock) { Load(); return _videos?.Count; } } }

        /// <summary>The videos, by path; null when they were never counted.</summary>
        public List<string> Videos()
        {
            lock (_lock) { Load(); return _videos?.OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToList(); }
        }

        public DateTime? CountedUtc { get { lock (_lock) { Load(); return _countedUtc; } } }

        /// <param name="videos">A whole new count; null when there is nothing to count.</param>
        public void Replace(IEnumerable<string> videos, DateTime utc)
        {
            lock (_lock)
            {
                _loaded = true;
                _videos = videos == null ? null : new HashSet<string>(videos, StringComparer.OrdinalIgnoreCase);
                _countedUtc = videos == null ? (DateTime?)null : utc;
                _changed = true;
                Save();
            }
        }

        /// <summary>What a run saw of one video. Without a whole count to go by nothing is noted. Kept by <see cref="Save"/>.</summary>
        public void Set(string video, bool needsOne)
        {
            lock (_lock)
            {
                Load();
                if (_videos == null) return;
                if (needsOne ? _videos.Add(video) : _videos.Remove(video)) _changed = true;
            }
        }

        public void Save()
        {
            lock (_lock)
            {
                if (!_changed) return;
                try
                {
                    if (_videos == null) File.Delete(_path);
                    else
                    {
                        var lines = new[] { (_countedUtc ?? DateTime.UtcNow).Ticks.ToString(CultureInfo.InvariantCulture) }.Concat(_videos);
                        File.WriteAllLines(_path + ".tmp", lines, new UTF8Encoding(false));
                        if (File.Exists(_path)) File.Replace(_path + ".tmp", _path, null);
                        else File.Move(_path + ".tmp", _path);
                    }
                    _changed = false;
                }
                catch (Exception)
                {
                    // Still right until Emby restarts; counted again then.
                }
            }
        }

        private void Load()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (!File.Exists(_path)) return;
                var lines = File.ReadAllLines(_path, Encoding.UTF8);
                if (lines.Length == 0 || !long.TryParse(lines[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks)) return;
                _countedUtc = new DateTime(ticks, DateTimeKind.Utc);
                _videos = new HashSet<string>(lines.Skip(1).Where(l => l.Length > 0), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                _videos = null;
                _countedUtc = null;
            }
        }
    }
}
