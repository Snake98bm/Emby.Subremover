using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Emby.Subremover.Core
{
    /// <summary>
    /// Another copy of the plugin, or the old SubFinder, in Emby's plugins folder. Two copies of SubTools (the old
    /// Emby.Subremover.dll next to Emby.SubTools.dll, say, after a manual install) would both run and rewrite the same
    /// videos, so SubTools then does nothing until the extra file is removed, and both pages say which file it is.
    /// </summary>
    internal static class DuplicatePlugins
    {
        internal sealed class Found
        {
            /// <summary>Other copies of SubTools (or SubRemover): these block every run.</summary>
            public List<string> Copies { get; } = new List<string>();

            /// <summary>SubFinder, which is part of SubTools now: only to be removed.</summary>
            public List<string> SubFinder { get; } = new List<string>();

            public bool Blocks => Copies.Count > 0;

            /// <summary>The banner text for the top of both pages; null when nothing is found.</summary>
            public string Banner()
            {
                if (Copies.Count == 0 && SubFinder.Count == 0) return null;
                var parts = new List<string>();
                if (Copies.Count > 0)
                    parts.Add("BLOCKED: another copy of SubTools (or the old SubRemover) is in Emby's plugins folder, so nothing runs until it is gone. " +
                              "Stop Emby, delete " + string.Join(" and ", Copies) + ", then start Emby again.");
                if (SubFinder.Count > 0)
                    parts.Add("The old SubFinder plugin is still installed; SubTools does its job now. Uninstall it under Plugins, or stop Emby and delete " +
                              string.Join(" and ", SubFinder) + ".");
                return string.Join("\n", parts);
            }
        }

        /// <param name="pluginsFolder">Emby's plugins folder.</param>
        /// <param name="running">The DLL this SubTools was loaded from.</param>
        /// <param name="assemblyNameOf">Reads a DLL's assembly name (null when it isn't one).</param>
        internal static Found Find(string pluginsFolder, string running, Func<string, string> assemblyNameOf)
        {
            var found = new Found();
            if (string.IsNullOrEmpty(pluginsFolder) || !Directory.Exists(pluginsFolder)) return found;
            IEnumerable<string> dlls;
            try { dlls = Directory.GetFiles(pluginsFolder, "*.dll", SearchOption.TopDirectoryOnly); }
            catch (Exception) { return found; }
            foreach (var dll in dlls)
            {
                if (!string.IsNullOrEmpty(running) && string.Equals(Path.GetFullPath(dll), Path.GetFullPath(running), StringComparison.OrdinalIgnoreCase)) continue;
                string name;
                try { name = assemblyNameOf(dll); }
                catch (Exception) { continue; }
                if (string.Equals(name, Updater.AssemblyName, StringComparison.Ordinal)) found.Copies.Add(dll);
                else if (string.Equals(name, "Emby.SubFinder", StringComparison.Ordinal)) found.SubFinder.Add(dll);
            }
            return found;
        }

        internal static string AssemblyNameOf(string file)
        {
            try { return System.Reflection.AssemblyName.GetAssemblyName(file).Name; }
            catch (Exception) { return null; }
        }
    }
}
