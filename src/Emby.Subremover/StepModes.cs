using System.Collections.Generic;
using System.Linq;

namespace Emby.Subremover
{
    /// <summary>What a step of the run does as the settings stand.</summary>
    internal enum StepMode
    {
        /// <summary>Not ticked: the run skips it.</summary>
        Off,
        /// <summary>Only says in the log what it would do.</summary>
        Test,
        /// <summary>Downloads or changes files.</summary>
        Real
    }

    /// <summary>
    /// Which steps of a run only test. There are three Test modes, and none affects another's steps: "Test mode for
    /// step 1" covers finding subtitles, "Test mode for step 2" covers rewriting videos (and extracting their text tracks),
    /// "Test mode for steps 3 to 5" covers OCR and subtitle files, and its exception lets the two subtitle file steps
    /// (4 and 5) work for real. The Run tab shows the same per step
    /// (stepMode in settings.js).
    /// </summary>
    internal static class StepModes
    {
        /// <summary>Short names of the steps, in the run's order, for the log.</summary>
        internal static readonly IReadOnlyDictionary<string, string> ShortNames = new Dictionary<string, string>
        {
            [nameof(PluginOptions.RunFindSubtitles)] = "find subtitles",
            [nameof(PluginOptions.RunRemoveTracks)] = "remove tracks",
            [nameof(PluginOptions.OcrPictureSubtitles)] = "OCR",
            [nameof(PluginOptions.RemoveSubtitleAds)] = "ads in subtitle files",
            [nameof(PluginOptions.FixSubtitleTiming)] = "subtitle file timing"
        };

        internal static StepMode For(PluginOptions options, string step)
        {
            switch (step)
            {
                case nameof(PluginOptions.RunFindSubtitles):
                    return !options.RunFindSubtitles ? StepMode.Off : options.FindTestMode ? StepMode.Test : StepMode.Real;
                case nameof(PluginOptions.RunRemoveTracks):
                    return !options.RunRemoveTracks ? StepMode.Off : options.TracksTestOnly ? StepMode.Test : StepMode.Real;
                case nameof(PluginOptions.OcrPictureSubtitles):
                    return !options.OcrPictureSubtitles ? StepMode.Off : options.OcrTestOnly ? StepMode.Test : StepMode.Real;
                case nameof(PluginOptions.RemoveSubtitleAds):
                    return !options.RemoveSubtitleAds ? StepMode.Off : options.ChangesSubtitleFiles ? StepMode.Real : StepMode.Test;
                case nameof(PluginOptions.FixSubtitleTiming):
                    return !options.FixSubtitleTiming ? StepMode.Off : options.ChangesSubtitleFiles ? StepMode.Real : StepMode.Test;
                default:
                    return StepMode.Off;
            }
        }

        /// <summary>One line for the start of a run's log: which steps only test, which work for real, which are off.</summary>
        internal static string Describe(PluginOptions options)
        {
            var steps = SettingsLayout.Steps.Select((name, i) => (Mode: For(options, name), Text: $"{i + 1} ({ShortNames[name]})")).ToList();
            string List(StepMode mode) => string.Join(", ", steps.Where(s => s.Mode == mode).Select(s => s.Text));
            var parts = new List<string>();
            var test = List(StepMode.Test);
            var real = List(StepMode.Real);
            var off = List(StepMode.Off);
            if (test.Length > 0) parts.Add("TEST ONLY, nothing changed: " + test);
            if (real.Length > 0) parts.Add("for real: " + real);
            if (off.Length > 0) parts.Add("off: " + off);
            return "Steps " + string.Join("; ", parts) + ".";
        }

        /// <summary>Whether every step that is on only tests: such a run changes nothing at all.</summary>
        internal static bool AllTest(PluginOptions options)
        {
            var modes = SettingsLayout.Steps.Select(s => For(options, s)).Where(m => m != StepMode.Off).ToList();
            return modes.Count > 0 && modes.All(m => m == StepMode.Test);
        }
    }
}
