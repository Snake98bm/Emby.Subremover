using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace Emby.Subremover.Finder.Core
{
    /// <summary>
    /// Is the show Emby matched a folder to the show in that folder? Emby once had "Shows\The Middle" as Malcolm in the
    /// Middle: every search went by Malcolm's IMDb id, and 130 downloads were spent on the wrong show's subtitles. An
    /// episode whose show folder names another show is skipped until the match is fixed in Emby (Identify).
    /// </summary>
    public static class ShowMatch
    {
        private static readonly Regex Brackets = new Regex(@"\([^)]*\)|\[[^\]]*\]|\{[^}]*\}", RegexOptions.CultureInvariant);
        private static readonly Regex TrailingYear = new Regex(@"\s(19|20)\d\d$", RegexOptions.CultureInvariant);

        /// <summary>
        /// Why the folder and Emby's show don't fit, or null. They fit when their names are the same once case,
        /// punctuation, "(2009)"-style tags and a leading "The" are set aside, or when the shorter one (two words or more)
        /// is found whole inside the longer ("Agents of S.H.I.E.L.D." in "Marvel's Agents of S.H.I.E.L.D."). One word
        /// inside a longer name ("Middle" in "Malcolm in the Middle") is not enough.
        /// </summary>
        /// <param name="folderName">The show folder's own name, e.g. "The Middle (2009)".</param>
        /// <param name="embyNames">The show's name in Emby, and its original title if any.</param>
        public static string WhyNot(string folderName, params string[] embyNames)
        {
            var folder = Key(folderName);
            var names = (embyNames ?? new string[0]).Select(Key).Where(n => n.Length > 0).ToList();
            if (folder.Length == 0 || names.Count == 0) return null;
            if (names.Any(n => Fits(folder, n))) return null;
            return $"Emby has the show in folder \"{folderName}\" as \"{embyNames.First(n => !string.IsNullOrWhiteSpace(n))}\", " +
                   "so it may be matched to the wrong show; fix it in Emby (the show's ... menu, Identify)";
        }

        private static bool Fits(string a, string b)
        {
            if (a == b) return true;
            var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
            if (shorter.Split(' ').Length < 2) return false;
            return (" " + longer + " ").Contains(" " + shorter + " ");
        }

        internal static string Key(string name)
        {
            var t = Brackets.Replace(name ?? "", " ").ToLowerInvariant().Replace("&", " and ");
            t = Regex.Replace(t, "['\u2018\u2019`]", "");
            t = Regex.Replace(t, @"[^\p{L}\p{N}]+", " ").Trim();
            t = TrailingYear.Replace(t, "").Trim();
            if (t.EndsWith(" the", StringComparison.Ordinal)) t = t.Substring(0, t.Length - 4);   // "Middle, The"
            return t.StartsWith("the ", StringComparison.Ordinal) ? t.Substring(4) : t;
        }
    }
}
