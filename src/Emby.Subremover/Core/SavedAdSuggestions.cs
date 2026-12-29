using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Model.Serialization;

namespace Emby.Subremover.Core
{
    /// <summary>
    /// The "Suggested text" of the last Find or Remove, kept in "Subremover.ad-suggestions.json" in Emby's plugin settings
    /// folder, so the list is still there after Emby restarts.
    /// </summary>
    public sealed class SavedAdSuggestions
    {
        public const string FileName = "Subremover.ad-suggestions.json";
        private readonly object _lock = new object();
        private readonly string _path;
        private readonly IJsonSerializer _json;
        private List<SubtitleAdSuggestion> _suggestions;

        public SavedAdSuggestions(string folder, IJsonSerializer json)
        {
            _path = Path.Combine(folder, FileName);
            _json = json;
        }

        public void Replace(List<SubtitleAdSuggestion> suggestions)
        {
            lock (_lock)
            {
                _suggestions = suggestions;
                try
                {
                    _json.SerializeToFile(suggestions, _path + ".tmp");
                    if (File.Exists(_path)) File.Replace(_path + ".tmp", _path, null);
                    else File.Move(_path + ".tmp", _path);
                }
                catch (Exception)
                {
                    // Still on the page until Emby restarts, and in the run's log.
                }
            }
        }

        /// <summary>The suggestions the list doesn't cover: what was added to it since they were found isn't suggested again.</summary>
        public List<SubtitleAdSuggestion> Waiting(SubtitleAdRules current)
        {
            lock (_lock)
            {
                if (_suggestions == null) _suggestions = Load();
                return _suggestions.Where(s => current.Match(s.Entry) == null).ToList();
            }
        }

        private List<SubtitleAdSuggestion> Load()
        {
            try
            {
                var saved = File.Exists(_path) ? _json.DeserializeFromFile<List<SubtitleAdSuggestion>>(_path) : null;
                return (saved ?? new List<SubtitleAdSuggestion>()).Where(s => !string.IsNullOrEmpty(s?.Entry)).ToList();
            }
            catch (Exception)
            {
                // Can't be read: the next Find makes the list again.
                return new List<SubtitleAdSuggestion>();
            }
        }
    }
}
