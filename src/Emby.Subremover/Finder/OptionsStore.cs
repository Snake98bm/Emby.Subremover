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
        private FinderPluginOptions _options;

        public OptionsStore(string configurationsFolder, string pluginName, IJsonSerializer json, ILogger log)
        {
            FilePath = Path.Combine(configurationsFolder, pluginName + ".json");
            _json = json;
            _log = log;
        }

        public string FilePath { get; }

        public FinderPluginOptions Get()
        {
            lock (_lock)
            {
                if (_options != null) return _options;
                _options = new FinderPluginOptions();
                try
                {
                    if (File.Exists(FilePath))
                    {
                        using (var stream = File.OpenRead(FilePath))
                        {
                            _options = (FinderPluginOptions)new FinderPluginOptions().DeserializeFromJsonStream(stream, _json);
                        }
                        FinderPluginOptions.Upgrade(_options);
                    }
                }
                catch (Exception ex)
                {
                    _log.ErrorException("SubFinder: could not read settings from {0}, using defaults", ex, FilePath);
                }
                return _options;
            }
        }

        public FinderPluginOptions GetCopy()
        {
            lock (_lock)
            {
                return Clone(Get());
            }
        }

        public void Save(FinderPluginOptions options)
        {
            lock (_lock)
            {
                var clean = Clone(options);
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                using (var stream = new FileStream(FilePath, FileMode.Create, FileAccess.Write))
                {
                    _json.SerializeToStream(clean, stream, new JsonSerializerOptions { Indent = true });
                }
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
