using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Verse;

namespace WaylithMinds.Compat;

internal sealed class PsycheFacet
{
    internal string Key;
    internal readonly Dictionary<string, float> Temperament = new();
    internal readonly Dictionary<string, float> Social = new();
    internal readonly Dictionary<string, float> Ambition = new();
}

internal sealed class PsycheSource
{
    internal string Package;
    internal string Comp;
    internal string[] Path = Array.Empty<string>();
    internal string Getter;
    internal float Min = -1f;
    internal float Max = 1f;
    internal readonly List<PsycheFacet> Facets = new();
    internal Type CompType;
    internal MethodInfo Method;
    internal bool Broken;
}

internal static class PsycheAdapter
{
    private static List<PsycheSource> sources;
    private static readonly Dictionary<int, (int tick, Dictionary<string, float> values)> cache = new();

    internal static IReadOnlyList<PsycheSource> Sources => sources ??= Load();

    internal static bool Any => Sources.Count > 0;

    internal static void Reset()
    {
        sources = null;
        cache.Clear();
    }

    private static List<PsycheSource> Load()
    {
        var loaded = new List<PsycheSource>();
        string own = System.IO.Path.Combine(MindsMod.RootDir ?? "", "Minds", "compat.json");
        var files = new List<(string, string)> { (own, "compat.json") };
        files.AddRange(Extensions.Files("compat.json"));
        HashSet<string> active;
        try
        {
            active = new HashSet<string>(ModLister.AllInstalledMods.Where(m => m.Active).Select(m => m.PackageId), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return loaded;
        }
        foreach ((string path, string owner) in files)
        {
            try
            {
                if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path))?["adapters"] is not JsonArray adapters)
                {
                    continue;
                }
                foreach (JsonNode node in adapters)
                {
                    var source = new PsycheSource
                    {
                        Package = (string)node["package"],
                        Comp = (string)node["comp"],
                        Path = (node["path"] as JsonArray ?? new JsonArray()).Select(n => (string)n).ToArray(),
                        Getter = (string)node["getter"],
                    };
                    if (node["range"] is JsonArray range && range.Count == 2)
                    {
                        source.Min = (float)range[0];
                        source.Max = (float)range[1];
                    }
                    if (source.Package.NullOrEmpty() || source.Comp.NullOrEmpty() || source.Getter.NullOrEmpty() || !active.Contains(source.Package))
                    {
                        continue;
                    }
                    foreach ((string key, JsonNode facet) in node["facets"] as JsonObject ?? new JsonObject())
                    {
                        var parsed = new PsycheFacet { Key = key };
                        Floats(facet?["temperament"], parsed.Temperament);
                        Floats(facet?["social"], parsed.Social);
                        Floats(facet?["ambition"], parsed.Ambition);
                        source.Facets.Add(parsed);
                    }
                    loaded.Add(source);
                }
            }
            catch (Exception e)
            {
                Log.Error($"{MindsMod.Tag} {owner} psyche adapters did not load: {e.Message}");
            }
        }
        foreach (PsycheSource source in loaded)
        {
            Log.Message($"{MindsMod.Tag} reading {source.Package} personality through {source.Comp}.{string.Join(".", source.Path)}.{source.Getter} for {source.Facets.Count} facets");
        }
        return loaded;
    }

    private static void Floats(JsonNode node, Dictionary<string, float> into)
    {
        foreach ((string key, JsonNode value) in node as JsonObject ?? new JsonObject())
        {
            into[key] = (float)value;
        }
    }

    private static Dictionary<string, float> Values(Pawn pawn)
    {
        var values = new Dictionary<string, float>();
        if (pawn == null || Sources.Count == 0)
        {
            return values;
        }
        int now = Find.TickManager?.TicksGame ?? 0;
        if (cache.TryGetValue(pawn.thingIDNumber, out var known) && now - known.tick < RimWorld.GenDate.TicksPerHour && now >= known.tick)
        {
            return known.values;
        }
        foreach (PsycheSource source in Sources)
        {
            Read(pawn, source, values);
        }
        cache[pawn.thingIDNumber] = (now, values);
        return values;
    }

    private static void Read(Pawn pawn, PsycheSource source, Dictionary<string, float> values)
    {
        if (source.Broken)
        {
            return;
        }
        try
        {
            source.CompType ??= GenTypes.GetTypeInAnyAssembly(source.Comp);
            if (source.CompType == null)
            {
                Break(source, $"type {source.Comp} is not loaded");
                return;
            }
            object target = pawn.AllComps?.FirstOrDefault(comp => source.CompType.IsInstanceOfType(comp));
            foreach (string member in source.Path)
            {
                if (target == null)
                {
                    return;
                }
                Type type = target.GetType();
                PropertyInfo property = type.GetProperty(member, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                target = property != null ? property.GetValue(target) : type.GetField(member, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(target);
            }
            if (target == null)
            {
                return;
            }
            source.Method ??= target.GetType().GetMethod(source.Getter, BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null);
            if (source.Method == null || source.Method.ReturnType != typeof(float))
            {
                Break(source, $"{target.GetType().FullName}.{source.Getter}(string) returning float was not found");
                return;
            }
            foreach (PsycheFacet facet in source.Facets)
            {
                float raw;
                try
                {
                    raw = (float)source.Method.Invoke(target, new object[] { facet.Key });
                }
                catch (TargetInvocationException)
                {
                    continue;
                }
                float span = source.Max - source.Min;
                values[facet.Key] = span <= 0f ? 0f : Math.Clamp((raw - source.Min) / span * 2f - 1f, -1f, 1f);
            }
        }
        catch (Exception e)
        {
            Break(source, e.Message);
        }
    }

    private static void Break(PsycheSource source, string why)
    {
        source.Broken = true;
        Log.Warning($"{MindsMod.Tag} {source.Package} personality is not read: {why}");
    }

    private static float[] Project(Pawn pawn, string[] axes, Func<PsycheFacet, Dictionary<string, float>> table)
    {
        var result = new float[axes.Length];
        if (Sources.Count == 0)
        {
            return result;
        }
        Dictionary<string, float> values = Values(pawn);
        foreach (PsycheSource source in Sources)
        {
            foreach (PsycheFacet facet in source.Facets)
            {
                if (!values.TryGetValue(facet.Key, out float value))
                {
                    continue;
                }
                foreach ((string axis, float weight) in table(facet))
                {
                    int index = Array.IndexOf(axes, axis);
                    if (index >= 0)
                    {
                        result[index] += value * weight;
                    }
                }
            }
        }
        return result;
    }

    internal static float[] Temperament(Pawn pawn, string[] axes) => Project(pawn, axes, f => f.Temperament);

    internal static float[] Social(Pawn pawn, string[] axes) => Project(pawn, axes, f => f.Social);

    internal static float Ambition(Pawn pawn, string key)
    {
        if (Sources.Count == 0)
        {
            return 0f;
        }
        Dictionary<string, float> values = Values(pawn);
        float sum = 0f;
        foreach (PsycheSource source in Sources)
        {
            foreach (PsycheFacet facet in source.Facets)
            {
                if (values.TryGetValue(facet.Key, out float value) && facet.Ambition.TryGetValue(key, out float weight))
                {
                    sum += value * weight;
                }
            }
        }
        return sum;
    }

    internal static Dictionary<string, float> Report(Pawn pawn) => Values(pawn);
}
