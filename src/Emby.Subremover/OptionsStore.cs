using System;
using System.IO;
using System.Text;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;

namespace Emby.Subremover
{
    /// <summary>
    /// Reads and writes the settings in the same "&lt;plugin name&gt;.json" file Emby's built-in settings page used,
    /// so settings saved by earlier versions carry over.
    /// </summary>
    /// <remarks>
    /// The tasks share one cached copy; the settings page always edits its own copy. Anything an older version saved
    /// for its page (lists, log text, help) isn't a setting any more and is dropped on the next save.
    /// </remarks>
    public class OptionsStore
    {
        private readonly IJsonSerializer _json;
        private readonly ILogger _log;
        private readonly object _lock = new object();
        private PluginOptions _options;

        public OptionsStore(string configurationsFolder, string pluginName, IJsonSerializer json, ILogger log)
        {
            FilePath = Path.Combine(configurationsFolder, pluginName + ".json");
            _json = json;
            _log = log;
        }

        public string FilePath { get; }

        public PluginOptions Get()
        {
            lock (_lock)
            {
                if (_options != null) return _options;
                _options = new PluginOptions();
                try
                {
                    if (File.Exists(FilePath))
                    {
                        using (var stream = File.OpenRead(FilePath))
                        {
                            _options = (PluginOptions)new PluginOptions().DeserializeFromJsonStream(stream, _json);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _log.ErrorException("SubRemover: could not read settings from {0}, using defaults", ex, FilePath);
                }
                Upgrade(_options);
                return _options;
            }
        }

        public PluginOptions GetCopy()
        {
            lock (_lock)
            {
                return Clone(Get());
            }
        }

        public void Save(PluginOptions options)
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

        /// <summary>Settings saved by an older SubRemover keep doing what they did.</summary>
        internal static void Upgrade(PluginOptions options)
        {
            if (options.OptionsVersion < 1)
            {
                // Before 1.0.0, guessing that changed tracks also fixed wrong language tags (unknown ones lost their tag).
                if (options.GuessLanguages && !options.GuessForFilesOnly) options.WrongLanguageTags = WrongLanguageTags.FixTheTag;
                options.OptionsVersion = 1;
            }
            if (options.OptionsVersion < 2)
            {
                // New in 1.0.0 and on by default; an "off" saved before this came from the first alphas' default.
                options.DownloadHashMatchedSubtitles = true;
                options.OptionsVersion = 2;
            }
            if (options.OptionsVersion < 3)
            {
                // 1.3.0-beta.10: step 2 has a Test mode of its own. Until now "Test mode for steps 2 to 5" covered it too,
                // so it starts as that one was.
                options.RemoveTracksTestMode = options.DryRun;
                options.OptionsVersion = 3;
            }
        }

        private PluginOptions Clone(PluginOptions options)
        {
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(_json.SerializeToString(options))))
            {
                return (PluginOptions)new PluginOptions().DeserializeFromJsonStream(stream, _json);
            }
        }
    }
}
