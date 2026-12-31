using System;
using System.IO;
using System.Text;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;

namespace Emby.Subremover.Finder
{
    /// <summary>
    /// Reads and writes the settings in "SubFinder.json" in Emby's plugin settings folder. The task shares one cached
    /// copy; the settings page always edits its own copy.
    /// </summary>
    public class OptionsStore
    {
        private readonly IJsonSerializer _json;
        private readonly ILogger _log;
        private readonly object _lock = new object();
        private readonly Emby.Subremover.Core.SettingsFile<FinderPluginOptions> _file;
        private FinderPluginOptions _options;
        private string _said;

        public OptionsStore(string configurationsFolder, string pluginName, IJsonSerializer json, ILogger log)
        {
            FilePath = Path.Combine(configurationsFolder, pluginName + ".json");
            _json = json;
            _log = log;
            _file = new Emby.Subremover.Core.SettingsFile<FinderPluginOptions>(FilePath,
                stream => (FinderPluginOptions)new FinderPluginOptions().DeserializeFromJsonStream(stream, _json),
                (options, stream) => _json.SerializeToStream(options, stream, new JsonSerializerOptions { Indent = true }));
        }

        public string FilePath { get; }

        /// <summary>For a run: never the settings of a new install in place of ones that can't be read just now.</summary>
        public FinderPluginOptions GetForRun()
        {
            lock (_lock)
            {
                var options = Get();
                if (_file.Blocked) throw new IOException(_file.Problem);
                return options;
            }
        }

        /// <summary>What is wrong with the settings file, for the settings page; null when all is well.</summary>
        public string Problem { get { lock (_lock) { Get(); return _file.Problem; } } }

        public FinderPluginOptions Get()
        {
            lock (_lock)
            {
                if (_options != null) return _options;
                var saved = _file.Load();
                if (_file.Problem != null && _file.Problem != _said) _log.Error("SubFinder: {0}", _file.Problem);
                _said = _file.Problem;
                var options = saved ?? new FinderPluginOptions();
                if (saved != null) FinderPluginOptions.Upgrade(options);
                // The file is there but can't be opened: not remembered, so the next call looks again.
                if (!_file.Blocked) _options = options;
                return options;
            }
        }

        public FinderPluginOptions GetCopy()
        {
            lock (_lock)
            {
                var options = Get();
                // An edit of settings that couldn't be read would end up over the real ones.
                if (_file.Blocked) throw new IOException(_file.Problem);
                return Clone(options);
            }
        }

        public void Save(FinderPluginOptions options)
        {
            lock (_lock)
            {
                var clean = Clone(options);
                if (_options == null) Get();
                _file.Save(clean);
                _options = clean;
            }
        }

        private FinderPluginOptions Clone(FinderPluginOptions options)
        {
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(_json.SerializeToString(options))))
            {
                return (FinderPluginOptions)new FinderPluginOptions().DeserializeFromJsonStream(stream, _json);
            }
        }
    }
}
