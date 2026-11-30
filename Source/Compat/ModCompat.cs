using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Verse;

namespace WaylithMinds.Compat;

internal sealed class CompatEntry
{
    internal string Id;
    internal string Class;
    internal string Status;
    internal string Note;
    internal bool Active;
}

[StaticConstructorOnStartup]
internal static class ModCompat
{
    private const string Format = "minds-compat-v1";
    private const string ExtensionFormat = "minds-compat-extension-v1";
    private static readonly List<CompatEntry> listed = new();
    private static readonly Dictionary<string, CompatEntry> byId = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<CompatEntry> active = new();
    private static readonly HashSet<string> statuses = new(StringComparer.Ordinal) { "overlap", "watch", "cleared", "unchecked", Refusal.Status };

    internal static IReadOnlyList<CompatEntry> Listed => listed;
    internal static IReadOnlyList<CompatEntry> Active => active;
    internal static bool Loaded { get; private set; }

    static ModCompat()
    {
        Load();
    }

    internal static string Status(string packageId)
    {
        return packageId != null && byId.TryGetValue(packageId, out CompatEntry entry) ? entry.Status : null;
    }

    internal static bool IsActive(string packageId)
    {
        return packageId != null && byId.TryGetValue(packageId, out CompatEntry entry) && entry.Active;
    }

    internal static void EnsureLoaded()
    {
        if (!Loaded)
        {
            Load();
        }
    }

    private static void Read(string path, string owner, string format, bool replaces)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;
        string found = root.GetProperty("format").GetString();
        if (found != format)
        {
            throw new InvalidDataException($"{path}: format {found}, expected {format}");
        }
        foreach (JsonProperty property in root.GetProperty("mods").EnumerateObject())
        {
            JsonElement value = property.Value;
            var entry = new CompatEntry
            {
                Id = property.Name,
                Class = value.GetProperty("class").GetString(),
                Status = value.GetProperty("status").GetString(),
                Note = value.GetProperty("note").GetString(),
            };
            if (!statuses.Contains(entry.Status))
            {
                throw new InvalidDataException($"{path}: {entry.Id} has status {entry.Status}, expected overlap, watch, cleared, unchecked or refuse");
            }
            if (byId.TryGetValue(entry.Id, out CompatEntry known))
            {
                if (!replaces)
                {
                    throw new InvalidDataException($"{path}: {entry.Id} is listed twice, package ids match case-insensitively");
                }
                listed[listed.IndexOf(known)] = entry;
                byId[entry.Id] = entry;
                continue;
            }
            byId.Add(entry.Id, entry);
            listed.Add(entry);
        }
    }

    private static void Load()
    {
        listed.Clear();
        byId.Clear();
        active.Clear();
        Loaded = false;
        Dictionary<string, ModMetaData> mods = ModLister.AllInstalledMods.Where(mod => mod.Active)
            .GroupBy(mod => mod.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        ModMetaData self = mods.Values.FirstOrDefault(mod => string.Equals(mod.PackageId, MindsMod.Harmony.Id, StringComparison.OrdinalIgnoreCase));
        if (self == null)
        {
            Log.Error($"{MindsMod.Tag} the compat registry cannot find its own mod folder in the active list");
            return;
        }
        string path = Path.Combine(self.RootDir.FullName, "Minds", "compat.json");
        try
        {
            Read(path, path, Format, false);
        }
        catch (Exception e)
        {
            listed.Clear();
            byId.Clear();
            Log.Error($"{MindsMod.Tag} compat.json did not load, no overlap notice is possible: {e}");
            return;
        }
        foreach ((string extra, string owner) in Extensions.Files("compat.json"))
        {
            try
            {
                Read(extra, owner, ExtensionFormat, true);
            }
            catch (Exception e)
            {
                Log.Error($"{MindsMod.Tag} {owner} compat extension {extra} did not load, its entries are skipped: {e}");
            }
        }
        foreach (CompatEntry entry in listed)
        {
            entry.Active = mods.ContainsKey(entry.Id);
            if (entry.Active)
            {
                active.Add(entry);
            }
        }
        foreach (CompatEntry entry in active.Where(entry => entry.Status == "overlap"))
        {
            Log.Warning($"{MindsMod.Tag} {mods[entry.Id].Name} ({entry.Id}) is a known overlap: {entry.Note}");
        }
        Loaded = true;
    }
}
