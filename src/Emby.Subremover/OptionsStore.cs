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
        private readonly Emby.Subremover.Core.SettingsFile<PluginOptions> _file;
        private PluginOptions _options;
        private string _said;

        public OptionsStore(string configurationsFolder, string pluginName, IJsonSerializer json, ILogger log)
        {
            FilePath = Path.Combine(configurationsFolder, pluginName + ".json");
            _json = json;
            _log = log;
            _file = new Emby.Subremover.Core.SettingsFile<PluginOptions>(FilePath,
                stream => (PluginOptions)new PluginOptions().DeserializeFromJsonStream(stream, _json),
                (options, stream) => _json.SerializeToStream(options, stream, new JsonSerializerOptions { Indent = true }));
        }

        public string FilePath { get; }

        /// <summary>For a run: never the settings of a new install in place of ones that can't be read just now.</summary>
        public PluginOptions GetForRun()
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

        public PluginOptions Get()
        {
            lock (_lock)
            {
                if (_options != null) return _options;
                var saved = _file.Load();
                if (_file.Problem != null && _file.Problem != _said) _log.Error("SubRemover: {0}", _file.Problem);
                _said = _file.Problem;
                var options = saved ?? new PluginOptions();
                Upgrade(options, saved != null);
                // The file is there but can't be opened: not remembered, so the next call looks again.
                if (!_file.Blocked) _options = options;
                return options;
            }
        }

        public PluginOptions GetCopy()
        {
            lock (_lock)
            {
                var options = Get();
                // An edit of settings that couldn't be read would end up over the real ones.
                if (_file.Blocked) throw new IOException(_file.Problem);
                return Clone(options);
            }
        }

        public void Save(PluginOptions options)
        {
            lock (_lock)
            {
                var clean = Clone(options);
                if (_options == null) Get();
                _file.Save(clean);
                _options = clean;
            }
        }

        /// <summary>Settings saved by an older SubRemover keep doing what they did.</summary>
        /// <param name="savedBefore">The settings were read from a file: an older SubRemover or SubTools ran on this
        /// server. False for a new install.</param>
        internal static void Upgrade(PluginOptions options, bool savedBefore = false)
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
            if (options.OptionsVersion < 4)
            {
                // 1.3.0: a run's step 1 finds subtitles, which needs an OpenSubtitles account set up first. A server that
                // ran SubRemover before 1.3 (it never folded Find subtitles' lists in) gets it off until it is ticked on
                // the Run tab; a new install and the 1.3 betas keep it as it is.
                if (savedBefore && !options.FinderListsMerged) options.RunFindSubtitles = false;
                options.OptionsVersion = 4;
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
