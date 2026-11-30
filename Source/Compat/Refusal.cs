using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Verse;

namespace WaylithMinds.Compat;

internal static class Refusal
{
    internal const string Status = "refuse";
    private static readonly List<string> hits = new();

    internal static bool Blocked => hits.Count > 0;
    internal static IReadOnlyList<string> Hits => hits;
    internal static string Named => string.Join(", ", hits);

    internal static List<string> Ids(string registryPath)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(registryPath));
        return doc.RootElement.GetProperty("mods").EnumerateObject()
            .Where(entry => entry.Value.TryGetProperty("status", out JsonElement status) && status.GetString() == Status)
            .Select(entry => entry.Name).ToList();
    }

    private static List<string> Ids(string rootDir, string fileName)
    {
        var ids = new List<string>();
        string path = Path.Combine(rootDir, "Minds", fileName);
        if (File.Exists(path))
        {
            ids.AddRange(Ids(path));
        }
        foreach ((string extra, _) in Extensions.Files(fileName))
        {
            try
            {
                ids.AddRange(Ids(extra));
            }
            catch (Exception e)
            {
                Log.Error($"{MindsMod.Tag} compat extension {extra} did not load, its refusals are skipped: {e}");
            }
        }
        return ids;
    }

    internal static string Normalize(string packageId)
    {
        return packageId == null ? "" : new string(packageId.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    }

    internal static bool Matches(string activeId, string refusedId)
    {
        string refused = Normalize(refusedId);
        return refused.Length > 0 && Normalize(activeId).StartsWith(refused, StringComparison.Ordinal);
    }

    internal static List<string> Overlaps(IEnumerable<string> activeIds, IEnumerable<string> refusedIds)
    {
        List<string> refused = refusedIds.ToList();
        return activeIds.Where(id => id != null && refused.Any(refusedId => Matches(id, refusedId))).ToList();
    }

    internal static bool Evaluate(string rootDir, IEnumerable<string> activeIds)
    {
        hits.Clear();
        if (rootDir == null)
        {
            return false;
        }
        try
        {
            hits.AddRange(Overlaps(activeIds, Ids(rootDir, "compat.json")));
        }
        catch (Exception e)
        {
            Log.Error($"{MindsMod.Tag} compat.json did not load, no refusal is possible: {e}");
            return false;
        }
        return hits.Count > 0;
    }
}
