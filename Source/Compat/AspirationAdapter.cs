using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using RimWorld;
using Verse;

namespace WaylithMinds.Compat;

internal sealed class AspirationSource
{
    internal string Package;
    internal string NeedClass;
    internal string List;
    internal string Complete;
    internal readonly Dictionary<string, string> Fields = new();
    internal readonly List<string> SkillFields = new();
    internal readonly Dictionary<string, string> Keywords = new();
    internal Type NeedType;
    internal FieldInfo ListField;
    internal MethodInfo CompleteMethod;
    internal bool Broken;
}

internal readonly record struct Aspiration(Def Def, bool Complete, string Drive, SkillDef Skill);

internal static class AspirationAdapter
{
    private static List<AspirationSource> sources;
    private static readonly char[] Separators = { ' ', ',', '.', ';', ':', '(', ')', '-', '/', '\'', '"', '!', '?', '{', '}' };

    internal static IReadOnlyList<AspirationSource> Sources => sources ??= Load();

    internal static bool Any => Sources.Count > 0;

    private static List<AspirationSource> Load()
    {
        var loaded = new List<AspirationSource>();
        HashSet<string> active;
        try
        {
            active = new HashSet<string>(ModLister.AllInstalledMods.Where(m => m.Active).Select(m => m.PackageId), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return loaded;
        }
        var files = new List<(string, string)> { (Path.Combine(MindsMod.RootDir ?? "", "Minds", "compat.json"), "compat.json") };
        files.AddRange(Extensions.Files("compat.json"));
        foreach ((string path, string owner) in files)
        {
            try
            {
                if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path))?["aspiration_adapters"] is not JsonArray adapters)
                {
                    continue;
                }
                foreach (JsonNode node in adapters)
                {
                    var source = new AspirationSource
                    {
                        Package = (string)node["package"],
                        NeedClass = (string)node["need_class"],
                        List = (string)node["list"],
                        Complete = (string)node["complete"],
                    };
                    if (source.Package.NullOrEmpty() || source.NeedClass.NullOrEmpty() || source.List.NullOrEmpty() || !active.Contains(source.Package))
                    {
                        continue;
                    }
                    foreach ((string field, JsonNode drive) in node["fields"] as JsonObject ?? new JsonObject())
                    {
                        source.Fields[field] = (string)drive;
                    }
                    source.SkillFields.AddRange((node["skill_fields"] as JsonArray ?? new JsonArray()).Select(n => (string)n));
                    foreach ((string word, JsonNode drive) in node["keywords"] as JsonObject ?? new JsonObject())
                    {
                        source.Keywords[word] = (string)drive;
                    }
                    loaded.Add(source);
                    Log.Message($"{MindsMod.Tag} reading {source.Package} aspirations through {source.NeedClass}.{source.List}");
                }
            }
            catch (Exception e)
            {
                Log.Error($"{MindsMod.Tag} {owner} aspiration adapters did not load: {e.Message}");
            }
        }
        return loaded;
    }

    internal static List<Aspiration> Of(Pawn pawn)
    {
        var found = new List<Aspiration>();
        if (pawn?.needs == null || Sources.Count == 0)
        {
            return found;
        }
        foreach (AspirationSource source in Sources)
        {
            if (source.Broken)
            {
                continue;
            }
            try
            {
                source.NeedType ??= GenTypes.GetTypeInAnyAssembly(source.NeedClass);
                if (source.NeedType == null)
                {
                    Break(source, $"type {source.NeedClass} is not loaded");
                    continue;
                }
                Need need = pawn.needs.AllNeeds.FirstOrDefault(n => source.NeedType.IsInstanceOfType(n));
                if (need == null)
                {
                    continue;
                }
                source.ListField ??= source.NeedType.GetField(source.List, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (source.ListField?.GetValue(need) is not IEnumerable list)
                {
                    continue;
                }
                foreach (object item in list)
                {
                    if (item is not Def def)
                    {
                        continue;
                    }
                    source.CompleteMethod ??= source.Complete.NullOrEmpty() ? null : source.NeedType.GetMethod(source.Complete, BindingFlags.Instance | BindingFlags.Public, null, new[] { def.GetType() }, null);
                    bool complete = source.CompleteMethod?.Invoke(need, new object[] { def }) is true;
                    (string drive, SkillDef skill) = Drive(source, def);
                    found.Add(new Aspiration(def, complete, drive, skill));
                }
            }
            catch (Exception e)
            {
                Break(source, e.Message);
            }
        }
        return found;
    }

    private static (string, SkillDef) Drive(AspirationSource source, Def def)
    {
        string drive = null;
        SkillDef skill = null;
        Type type = def.GetType();
        foreach ((string field, string mapped) in source.Fields)
        {
            object value = type.GetField(field, BindingFlags.Instance | BindingFlags.Public)?.GetValue(def);
            if (value == null || value is IList { Count: 0 } || value is int and 0 || value is false)
            {
                continue;
            }
            drive ??= mapped;
            if (source.SkillFields.Contains(field))
            {
                skill ??= value switch
                {
                    SkillDef s => s,
                    IList<SkillDef> list => list.FirstOrDefault(),
                    RecipeDef recipe => recipe.workSkill,
                    _ => null,
                };
            }
        }
        if (drive == null)
        {
            var words = new HashSet<string>($"{def.label} {def.description}".ToLowerInvariant().Split(Separators, StringSplitOptions.RemoveEmptyEntries));
            drive = source.Keywords.FirstOrDefault(k => words.Contains(k.Key)).Value;
        }
        return (drive, skill);
    }

    private static void Break(AspirationSource source, string why)
    {
        source.Broken = true;
        Log.Warning($"{MindsMod.Tag} {source.Package} aspirations are not read: {why}");
    }
}
