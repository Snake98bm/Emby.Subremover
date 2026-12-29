using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Emby.Subremover.Finder.Core;
using MediaBrowser.Model.Attributes;

namespace Emby.Subremover.Finder
{
    public enum SettingsTabId
    {
        Settings,
        Account,
        Matching,
        Order,
        Successes,
        Errors
    }

    /// <summary>
    /// What the settings page shows on each tab, in order: headings, settings and the page's own parts (the run status,
    /// the lists, the logs). Each setting's label, description, limits and when it shows come from its property in
    /// <see cref="FinderPluginOptions"/>, so they're written once.
    /// </summary>
    internal static class SettingsLayout
    {
        internal const string Heading = "heading";
        internal const string Field = "field";
        internal const string Widget = "widget";

        // The page's own parts, drawn by settings.js.
        internal const string RunNoteWidget = "runNote";
        internal const string AccountWidget = "account";
        internal const string SubDlWidget = "subdlKey";
        internal const string SubSourceWidget = "subsourceKey";
        internal const string QuotaWidget = "quota";
        internal const string SuccessesWidget = "successes";
        internal const string ErrorsWidget = "errors";

        internal sealed class TabLayout
        {
            public SettingsTabId Id;
            public string Name;
            public (string Kind, string Value)[] Entries;
        }

        private static (string, string) H(string text) => (Heading, text);
        private static (string, string) F(string property) => (Field, property);
        private static (string, string) W(string widget) => (Widget, widget);

        internal static readonly TabLayout[] Tabs =
        {
            new TabLayout
            {
                // Runs start on SubTools' Run tab; this is what a run does.
                Id = SettingsTabId.Settings, Name = "Settings", Entries = new[]
                {
                    W(RunNoteWidget),
                    F(nameof(FinderPluginOptions.AutoStart)),
                    H("Advanced"),
                    F(nameof(FinderPluginOptions.SearchesPerRun)),
                    F(nameof(FinderPluginOptions.DownloadsPerRun))
                }
            },
            new TabLayout
            {
                // The id stays "Account" so links and saved tabs keep working; the page says "Accounts".
                Id = SettingsTabId.Account, Name = "Accounts", Entries = new[]
                {
                    H("Order"),
                    F(nameof(FinderPluginOptions.SourceOrder)),
                    H("OpenSubtitles (its own account)"),
                    F(nameof(FinderPluginOptions.UseOwnAccount)),
                    F(nameof(FinderPluginOptions.OwnApiKey)),
                    F(nameof(FinderPluginOptions.OwnUserName)),
                    F(nameof(FinderPluginOptions.OwnPassword)),
                    F(nameof(FinderPluginOptions.OwnDailyLimit)),
                    W(AccountWidget),
                    H("SubDL"),
                    F(nameof(FinderPluginOptions.UseSubDl)),
                    F(nameof(FinderPluginOptions.SubDlApiKey)),
                    F(nameof(FinderPluginOptions.SubDlDailyLimit)),
                    W(SubDlWidget),
                    H("SubSource"),
                    F(nameof(FinderPluginOptions.UseSubSource)),
                    F(nameof(FinderPluginOptions.SubSourceApiKey)),
                    F(nameof(FinderPluginOptions.SubSourceDailyLimit)),
                    F(nameof(FinderPluginOptions.SubSourceRequestsPerMinute)),
                    F(nameof(FinderPluginOptions.SubSourceRequestsPerHour)),
                    W(SubSourceWidget),
                    H("Emby's subtitle downloaders"),
                    F(nameof(FinderPluginOptions.UseEmbyAccount)),
                    H("Archives"),
                    F(nameof(FinderPluginOptions.AllowRarFiles))
                }
            },
            new TabLayout
            {
                Id = SettingsTabId.Matching, Name = "Matching", Entries = new[]
                {
                    H("Which videos"),
                    F(nameof(FinderPluginOptions.WantedLanguages)),
                    F(nameof(FinderPluginOptions.UntaggedCounts)),
                    F(nameof(FinderPluginOptions.PictureSubtitlesCount)),
                    F(nameof(FinderPluginOptions.SkipMismatchedShows)),
                    F(nameof(FinderPluginOptions.ConfirmedShowFolders)),
                    H("Which subtitles"),
                    F(nameof(FinderPluginOptions.HashOnly)),
                    F(nameof(FinderPluginOptions.AllowHearingImpaired)),
                    F(nameof(FinderPluginOptions.AllowMachineTranslated)),
                    F(nameof(FinderPluginOptions.DownloadsPerVideo)),
                    H("Checks on each download"),
                    F(nameof(FinderPluginOptions.CheckTiming)),
                    F(nameof(FinderPluginOptions.TimingToleranceMs)),
                    F(nameof(FinderPluginOptions.UnsureTiming)),
                    F(nameof(FinderPluginOptions.RemoveAds))
                }
            },
            new TabLayout
            {
                Id = SettingsTabId.Order, Name = "Order and quota", Entries = new[]
                {
                    H("Processing order"),
                    F(nameof(FinderPluginOptions.OrderGroup)),
                    F(nameof(FinderPluginOptions.OrderWithin)),
                    F(nameof(FinderPluginOptions.NextUpFirst)),
                    H("Daily quota"),
                    W(QuotaWidget),
                    F(nameof(FinderPluginOptions.EmbyDailyLimit)),
                    F(nameof(FinderPluginOptions.EmbyLeaveUnused)),
                    F(nameof(FinderPluginOptions.MinutesBeforeReset)),
                    F(nameof(FinderPluginOptions.FollowOwnReset))
                }
            },
            new TabLayout
            {
                Id = SettingsTabId.Successes, Name = "Found", Entries = new[]
                {
                    W(SuccessesWidget)
                }
            },
            new TabLayout
            {
                Id = SettingsTabId.Errors, Name = "Not found", Entries = new[]
                {
                    F(nameof(FinderPluginOptions.MaxFailedRuns)),
                    F(nameof(FinderPluginOptions.RetryErrorsWhenDone)),
                    F(nameof(FinderPluginOptions.RetryErrorDownloads)),
                    F(nameof(FinderPluginOptions.RetryNothingDays)),
                    F(nameof(FinderPluginOptions.RetryAfterUpdate)),
                    W(ErrorsWidget)
                }
            }
            // No Logs tab: the run logs are on SubTools' one Logs tab, under "Find subtitles".
        };

        /// <summary>Every setting on the page, in page order.</summary>
        internal static IEnumerable<string> FieldNames =>
            Tabs.SelectMany(t => t.Entries).Where(e => e.Kind == Field).Select(e => e.Value);

        internal static PropertyInfo Property(string name) =>
            typeof(FinderPluginOptions).GetProperty(name, BindingFlags.Public | BindingFlags.Instance);

        internal static bool IsSecret(PropertyInfo p) => p.GetCustomAttribute<SecretAttribute>() != null;

        /// <summary>How the page draws one setting.</summary>
        internal static FinderFieldDto Describe(string name)
        {
            var p = Property(name) ?? throw new ArgumentException("No setting called " + name);
            var dto = new FinderFieldDto
            {
                Name = name,
                Label = p.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName ?? name,
                Description = p.GetCustomAttribute<DescriptionAttribute>()?.Description ?? "",
                Min = p.GetCustomAttribute<MinValueAttribute>()?.MinValue,
                Max = p.GetCustomAttribute<MaxValueAttribute>()?.MaxValue
            };

            var source = p.GetCustomAttribute<SelectItemsSourceAttribute>()?.SourcePropertyName;
            if (p.PropertyType == typeof(bool)) dto.Kind = "bool";
            else if (p.PropertyType == typeof(int))
            {
                dto.Kind = "int";
                dto.Default = (int)p.GetValue(new FinderPluginOptions());
            }
            else if (p.PropertyType.IsEnum)
            {
                dto.Kind = "select";
                // A value's [Description] is its label; otherwise its name in words.
                dto.Options = Enum.GetNames(p.PropertyType).Select(v => new FinderOptionDto
                {
                    Value = v,
                    Name = p.PropertyType.GetField(v)?.GetCustomAttribute<DescriptionAttribute>()?.Description ?? Words(v)
                }).ToList();
            }
            else if (source != null)
            {
                dto.Kind = p.GetCustomAttribute<EditMultilSelectAttribute>() != null ? "multiselect" : "select";
                dto.Source = source;
            }
            else if (name == nameof(FinderPluginOptions.SourceOrder))
            {
                // Drawn as a list with up and down buttons; saved as "own,subdl,subsource,emby".
                dto.Kind = "order";
                dto.Options = Accounts.DefaultOrder.Select(a => new FinderOptionDto { Value = a, Name = SourceName(a) }).ToList();
            }
            else if (IsSecret(p)) dto.Kind = "secret";
            else if (p.GetCustomAttribute<EditMultilineAttribute>() is EditMultilineAttribute lines)
            {
                dto.Kind = "multiline";
                dto.Lines = lines.LineCount;
            }
            else dto.Kind = "text";

            if (p.GetCustomAttribute<VisibleConditionAttribute>() is VisibleConditionAttribute visible)
            {
                dto.VisibleIf = new FinderConditionDto
                {
                    Field = visible.TargetProperty,
                    Is = visible.SimpleCondition?.ToString() ?? visible.ValueCondition?.ToString(),
                    Value = visible.Value?.ToString()
                };
            }
            return dto;
        }

        /// <summary>The name a source has on the Accounts tab.</summary>
        internal static string SourceName(string account)
        {
            switch (account)
            {
                case Accounts.Own: return "OpenSubtitles (its own account)";
                case Accounts.SubDl: return "SubDL";
                case Accounts.SubSource: return "SubSource";
                default: return "Emby's subtitle downloaders";
            }
        }

        /// <summary>"NextToOriginal" → "Next to original".</summary>
        internal static string Words(string name)
        {
            var words = Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();
            return char.ToUpperInvariant(words[0]) + words.Substring(1);
        }

        /// <summary>Every setting's value as text, as the page edits it. A secret is never sent: its box starts empty.</summary>
        internal static Dictionary<string, string> Values(FinderPluginOptions options) =>
            FieldNames.ToDictionary(n => n, n => IsSecret(Property(n)) ? "" : Format(Property(n).GetValue(options)));

        /// <summary>The secrets that have a saved value, so the page can say "saved" without showing it.</summary>
        internal static List<string> SavedSecrets(FinderPluginOptions options) =>
            FieldNames.Where(n => IsSecret(Property(n)) && !string.IsNullOrEmpty(Property(n).GetValue(options) as string)).ToList();

        private static string Format(object value) =>
            value is bool b ? (b ? "true" : "false")
            : value is int i ? i.ToString(CultureInfo.InvariantCulture)
            : value?.ToString() ?? "";

        /// <summary>Puts the page's values into the settings. Names the page doesn't show are ignored.</summary>
        /// <returns>What's wrong with a value, or null.</returns>
        internal static string Apply(FinderPluginOptions options, IDictionary<string, string> values)
        {
            if (values == null) return null;
            var shown = new HashSet<string>(FieldNames);
            foreach (var pair in values)
            {
                if (!shown.Contains(pair.Key)) continue;
                var p = Property(pair.Key);
                var label = p.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName ?? p.Name;
                var text = pair.Value ?? "";
                if (p.PropertyType == typeof(bool))
                {
                    if (!bool.TryParse(text, out var b)) return $"'{label}' must be on or off.";
                    p.SetValue(options, b);
                }
                else if (p.PropertyType == typeof(int))
                {
                    if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return $"'{label}' must be a whole number.";
                    var min = p.GetCustomAttribute<MinValueAttribute>()?.MinValue;
                    var max = p.GetCustomAttribute<MaxValueAttribute>()?.MaxValue;
                    if (n < min || n > max) return $"'{label}' must be between {min} and {max}.";
                    p.SetValue(options, n);
                }
                else if (p.PropertyType.IsEnum)
                {
                    if (!Enum.GetNames(p.PropertyType).Contains(text)) return $"'{label}' has no choice '{text}'.";
                    p.SetValue(options, Enum.Parse(p.PropertyType, text));
                }
                else if (IsSecret(p))
                {
                    // An empty box keeps what's saved; the page can't show it, so it can't send it back either.
                    if (text.Length > 0) p.SetValue(options, text);
                }
                else if (pair.Key == nameof(FinderPluginOptions.SourceOrder))
                    p.SetValue(options, string.Join(",", Accounts.Order(text)));
                else p.SetValue(options, text.Trim());
            }
            return null;
        }

        internal static List<FinderTabDto> Page() => Tabs.Select(t => new FinderTabDto
        {
            Id = t.Id.ToString(),
            Name = t.Name,
            Entries = t.Entries.Select(e => new FinderEntryDto
            {
                Kind = e.Kind,
                Text = e.Kind == Field ? null : e.Value,
                Field = e.Kind == Field ? Describe(e.Value) : null
            }).ToList(),
            Help = SettingsHelp.For(t.Id).Select(h => new FinderHelpDto { Setting = h.Setting, Text = h.Text }).ToList()
        }).ToList();
    }

    public class FinderTabDto
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public List<FinderEntryDto> Entries { get; set; }
        public List<FinderHelpDto> Help { get; set; }
    }

    public class FinderEntryDto
    {
        public string Kind { get; set; }
        public string Text { get; set; }
        public FinderFieldDto Field { get; set; }
    }

    public class FinderFieldDto
    {
        public string Name { get; set; }
        public string Label { get; set; }
        public string Description { get; set; }
        public string Kind { get; set; }
        public int? Min { get; set; }
        public int? Max { get; set; }

        /// <summary>How many lines a box for several lines shows.</summary>
        public int? Lines { get; set; }

        /// <summary>A number setting's value on a new install, shown to the right of its box.</summary>
        public int? Default { get; set; }
        public string Source { get; set; }
        public List<FinderOptionDto> Options { get; set; }
        public FinderConditionDto VisibleIf { get; set; }
    }

    public class FinderConditionDto
    {
        public string Field { get; set; }
        public string Is { get; set; }
        public string Value { get; set; }
    }

    public class FinderOptionDto
    {
        public string Value { get; set; }
        public string Name { get; set; }
    }

    public class FinderHelpDto
    {
        public string Setting { get; set; }
        public string Text { get; set; }
    }
}
