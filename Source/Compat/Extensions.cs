using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Verse;

namespace WaylithMinds.Compat;

internal static class Extensions
{
    internal const string Dir = "Minds";

    internal static List<(string path, string owner)> Files(string fileName)
    {
        var found = new List<(string, string)>();
        try
        {
            foreach (ModMetaData mod in ModLister.AllInstalledMods
                .Where(mod => mod.Active && !string.Equals(mod.PackageId, MindsMod.Harmony.Id, StringComparison.OrdinalIgnoreCase))
                .OrderBy(mod => mod.PackageId, StringComparer.OrdinalIgnoreCase))
            {
                string path = Path.Combine(mod.RootDir.FullName, Dir, fileName);
                if (File.Exists(path))
                {
                    found.Add((path, mod.PackageId));
                }
            }
        }
        catch (Exception e)
        {
            Log.Warning($"{MindsMod.Tag} other mods' {fileName} files were not read: {e.Message}");
        }
        return found;
    }
}
