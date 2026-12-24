using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Emby.Subremover.Core;
using MediaBrowser.Controller.Library;

namespace Emby.Subremover
{
    /// <summary>
    /// For the lists of problems (Errors, Not found): which of their videos were moved or deleted and are no longer in
    /// Emby, so the lists drop them when they are opened, not only after the next whole run. A slow share never holds the
    /// page up: with no answer within a few seconds nothing is dropped.
    /// </summary>
    internal sealed class GoneFromEmby
    {
        internal const string Why = "moved or deleted, and no longer in Emby";
        private static readonly TimeSpan Keep = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

        private readonly ILibraryManager _libraryManager;
        private readonly object _lock = new object();
        private HashSet<string> _gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private DateTime _lookedUtc;
        private Task<List<string>> _look;

        internal GoneFromEmby(ILibraryManager libraryManager)
        {
            _libraryManager = libraryManager;
        }

        /// <summary>The videos of this list that left; looked at again at most once a minute.</summary>
        internal ISet<string> Among(IEnumerable<string> videos)
        {
            var list = videos.ToList();
            lock (_lock)
            {
                if (list.Count == 0 || DateTime.UtcNow - _lookedUtc < Keep) return _gone;
                // A look that is still waiting for the share is waited for again, not started twice.
                if (_look == null) _look = Task.Run(() => Look(list));
                try
                {
                    if (!_look.Wait(Wait))
                    {
                        _gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        _lookedUtc = DateTime.UtcNow;
                        return _gone;
                    }
                    _gone = new HashSet<string>(_look.Result, StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception)
                {
                    _gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }
                _look = null;
                _lookedUtc = DateTime.UtcNow;
                return _gone;
            }
        }

        private List<string> Look(List<string> videos) =>
            GoneVideos.Find(videos, v => _libraryManager.FindByPath(v, false) != null, Folders(_libraryManager), File.Exists, GoneVideos.FolderIsUp);

        /// <summary>Every library's folders, ticked or not, each ending in a separator.</summary>
        internal static List<string> Folders(ILibraryManager libraryManager) =>
            libraryManager.GetVirtualFolders().SelectMany(f => f.Locations ?? Array.Empty<string>()).Where(l => !string.IsNullOrEmpty(l))
                .Select(l => l.EndsWith("/") || l.EndsWith("\\") ? l : l + (l.Contains("/") ? "/" : "\\")).ToList();
    }
}
