using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using RimWorld;
using Verse;
using WaylithMinds.Compat;

namespace WaylithMinds.Narrative;

internal sealed class SocialStyleConfig
{
    internal const string Format = "minds-social-style-v1";
    internal const string ExtensionFormat = "minds-social-extension-v1";
    internal string[] Axes = Array.Empty<string>();
    internal float Min = -1f;
    internal float Max = 1f;
    internal float Threshold;
    internal int RegisterLimit;
    internal float FightDominance;
    internal float FightWarmth;
    internal float FightMin;
    internal float FightMax;
    internal readonly Dictionary<string, float[]> Traits = new();
    internal readonly Dictionary<string, float[]> Genes = new();
    internal readonly Dictionary<string, float[]> States = new();
    internal readonly Dictionary<string, float[]> Stats = new();
    internal readonly Dictionary<string, float[]> Skills = new();
    internal readonly Dictionary<string, float[]> Kinds = new();
    internal readonly Dictionary<string, float[]> Keywords = new();
    internal float DescriptionScale = 0.4f;
    internal readonly Dictionary<string, (string low, string high)> Register = new();
    internal readonly HashSet<string> EncounterJobs = new();

    internal float[] Blank() => new float[Axes.Length];
}

internal static class SocialStyle
{
    private static readonly object loadLock = new();
    private static readonly Dictionary<int, float[]> pawnAxes = new();
    private static SocialStyleConfig config;

    internal static SocialStyleConfig Config => Volatile.Read(ref config) ?? LoadOnce();

    internal static bool Loaded => config != null;

    private static SocialStyleConfig LoadOnce()
    {
        lock (loadLock)
        {
            if (config == null)
            {
                Volatile.Write(ref config, LoadAll());
            }
            return config;
        }
    }

    internal static void Reset()
    {
        lock (loadLock)
        {
            config = null;
            pawnAxes.Clear();
        }
    }

    private static SocialStyleConfig LoadAll()
    {
        SocialStyleConfig parsed = Load(Path.Combine(MindsMod.RootDir, "Minds", "social.json"));
        if (parsed == null)
        {
            return null;
        }
        foreach ((string path, string owner) in Extensions.Files("social.json"))
        {
            Extend(parsed, path, owner);
        }
        return parsed;
    }

    internal static SocialStyleConfig Load(string path)
    {
        var parsed = new SocialStyleConfig();
        JsonObject root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        }
        catch (Exception e)
        {
            Log.Error($"{MindsMod.Tag} social.json did not load, social style stays neutral: {e.Message}");
            return null;
        }
        if (root == null || (string)root["format"] != SocialStyleConfig.Format)
        {
            Log.Error($"{MindsMod.Tag} {path} has no {SocialStyleConfig.Format} format, social style stays neutral");
            return null;
        }
        parsed.Axes = Strings(root["axes"]).ToArray();
        if (parsed.Axes.Length == 0 || parsed.Axes.Distinct().Count() != parsed.Axes.Length)
        {
            Log.Error($"{MindsMod.Tag} {path} needs unique social axes, social style stays neutral");
            return null;
        }
        JsonArray range = root["range"] as JsonArray;
        parsed.Min = range == null ? -1f : (float)range[0];
        parsed.Max = range == null ? 1f : (float)range[1];
        parsed.Threshold = (float?)root["threshold"] ?? 0.25f;
        parsed.RegisterLimit = (int?)root["register_limit"] ?? 3;
        JsonObject fight = root["fight"] as JsonObject;
        parsed.FightDominance = (float?)fight?["dominance"] ?? 0f;
        parsed.FightWarmth = (float?)fight?["warmth"] ?? 0f;
        parsed.FightMin = (float?)fight?["min"] ?? 0.3f;
        parsed.FightMax = (float?)fight?["max"] ?? 2.5f;
        Table(parsed, root, path);
        parsed.DescriptionScale = (float?)root["description_scale"] ?? 0.4f;
        foreach (string key in Strings(root["encounter_jobs"]))
        {
            parsed.EncounterJobs.Add(key);
        }
        if (root["register"] is JsonObject)
        {
            Register(parsed, root["register"], path);
        }
        return parsed;
    }

    internal static void Extend(SocialStyleConfig config, string path, string owner)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        }
        catch (Exception e)
        {
            Log.Error($"{MindsMod.Tag} {owner} social extension {path} did not load: {e.Message}");
            return;
        }
        if (root == null || (string)root["format"] != SocialStyleConfig.ExtensionFormat)
        {
            Log.Error($"{MindsMod.Tag} {owner} {path} has no {SocialStyleConfig.ExtensionFormat} format, its social entries are skipped");
            return;
        }
        string[] grown = Strings(root["axes"]).Where(axis => !config.Axes.Contains(axis)).ToArray();
        if (grown.Length > 0)
        {
            config.Axes = config.Axes.Concat(grown).ToArray();
            Pad(config);
        }
        Table(config, root, owner);
        foreach (string key in Strings(root["encounter_jobs"]))
        {
            config.EncounterJobs.Add(key);
        }
        if (root["register"] is JsonObject)
        {
            Register(config, root["register"], owner);
        }
    }

    private static void Pad(SocialStyleConfig config)
    {
        int size = config.Axes.Length;
        foreach (Dictionary<string, float[]> table in new[] { config.Traits, config.Genes, config.States, config.Stats, config.Skills, config.Kinds, config.Keywords })
        {
            foreach (string key in table.Keys.ToList())
            {
                if (table[key].Length < size)
                {
                    table[key] = table[key].Concat(new float[size - table[key].Length]).ToArray();
                }
            }
        }
    }

    private static void Register(SocialStyleConfig config, JsonNode node, string owner)
    {
        if (node is not JsonObject register)
        {
            return;
        }
        foreach ((string axis, JsonNode bands) in register)
        {
            if (!config.Axes.Contains(axis))
            {
                Log.Error($"{MindsMod.Tag} {owner} registers unknown axis {axis}");
                continue;
            }
            config.Register[axis] = ((string)bands?["low"] ?? "", (string)bands?["high"] ?? "");
        }
    }

    private static void Table(SocialStyleConfig config, JsonObject root, string owner)
    {
        Table(config, root["traits"], config.Traits, "traits", owner);
        Table(config, root["genes"], config.Genes, "genes", owner);
        Table(config, root["mental_states"], config.States, "mental states", owner);
        Table(config, root["stat_offsets"], config.Stats, "stat offsets", owner);
        Table(config, root["skill_gains"], config.Skills, "skill gains", owner);
        Table(config, root["kinds"], config.Kinds, "kinds", owner);
        Table(config, root["description_keywords"], config.Keywords, "description keywords", owner);
    }

    private static void Table(SocialStyleConfig config, JsonNode node, Dictionary<string, float[]> into, string what, string owner)
    {
        if (node is not JsonObject table)
        {
            return;
        }
        foreach ((string key, JsonNode value) in table)
        {
            if (value is not JsonObject weights)
            {
                continue;
            }
            var axes = config.Blank();
            foreach ((string axis, JsonNode weight) in weights)
            {
                int index = Array.IndexOf(config.Axes, axis);
                if (index < 0)
                {
                    Log.Error($"{MindsMod.Tag} {owner} {what} entry {key} names unknown axis {axis}");
                    continue;
                }
                axes[index] = (float)weight;
            }
            into[key] = axes;
        }
    }

    private static IEnumerable<string> Strings(JsonNode node)
    {
        return (node as JsonArray ?? new JsonArray()).Select(n => (string)n).Where(s => !s.NullOrEmpty());
    }

    internal static void Invalidate(Pawn pawn)
    {
        if (pawn != null)
        {
            pawnAxes.Remove(pawn.thingIDNumber);
        }
    }

    internal static void InvalidateAll()
    {
        pawnAxes.Clear();
    }

    internal static float[] Axes(Pawn pawn)
    {
        if (pawn == null)
        {
            return Array.Empty<float>();
        }
        if (pawnAxes.TryGetValue(pawn.thingIDNumber, out float[] known))
        {
            return known;
        }
        SocialStyleConfig current = Config;
        if (current == null)
        {
            return Array.Empty<float>();
        }
        float[] axes = current.Blank();
        foreach (Trait trait in pawn.story?.traits?.allTraits ?? new List<Trait>())
        {
            if (!trait.Suppressed)
            {
                float[] before = (float[])axes.Clone();
                Add(axes, current, current.Traits, trait.def.defName, 1f);
                Add(axes, current, trait.CurrentData.statOffsets, current.Stats, 1f);
                Add(axes, current, trait.CurrentData.statFactors, current.Stats, -1f);
                foreach (SkillGain gain in trait.CurrentData.skillGains ?? new List<SkillGain>())
                {
                    Add(axes, current, current.Skills, gain.skill?.defName, gain.amount);
                }
                if (Same(before, axes))
                {
                    Keywords(axes, current, trait.CurrentData.description);
                }
            }
        }
        if (ModsConfig.BiotechActive && pawn.genes != null)
        {
            foreach (Gene gene in pawn.genes.GenesListForReading.Where(g => g.Active))
            {
                Add(axes, current, current.Genes, gene.def.defName, 1f);
            }
        }
        Add(axes, current, current.States, pawn.MentalStateDef?.defName, 1f);
        if (PsycheAdapter.Any)
        {
            float[] psyche = PsycheAdapter.Social(pawn, current.Axes);
            for (int a = 0; a < axes.Length; a++)
            {
                axes[a] += psyche[a];
            }
        }
        for (int a = 0; a < axes.Length; a++)
        {
            axes[a] = Math.Clamp(axes[a], current.Min, current.Max);
        }
        pawnAxes[pawn.thingIDNumber] = axes;
        return axes;
    }

    private static void Add(float[] axes, SocialStyleConfig config, Dictionary<string, float[]> table, string key, float scale)
    {
        if (key != null && table.TryGetValue(key, out float[] weights))
        {
            for (int a = 0; a < axes.Length; a++)
            {
                axes[a] += weights[a] * scale;
            }
        }
    }

    private static void Add(float[] axes, SocialStyleConfig config, List<StatModifier> list, Dictionary<string, float[]> table, float factorSign)
    {
        foreach (StatModifier modifier in list ?? new List<StatModifier>())
        {
            if (modifier?.stat != null && table.TryGetValue(modifier.stat.defName, out float[] weights))
            {
                float value = factorSign < 0f ? (modifier.value - 1f) * modifier.stat.defaultBaseValue : modifier.value;
                for (int a = 0; a < axes.Length; a++)
                {
                    axes[a] += weights[a] * value;
                }
            }
        }
    }

    private static bool Same(float[] before, float[] after)
    {
        for (int a = 0; a < after.Length; a++)
        {
            if (before[a] != after[a])
            {
                return false;
            }
        }
        return true;
    }

    internal static void Keywords(float[] axes, SocialStyleConfig config, string description)
    {
        if (config.Keywords.Count == 0 || description.NullOrEmpty())
        {
            return;
        }
        var words = new HashSet<string>(description.ToLowerInvariant().Split(Separators, StringSplitOptions.RemoveEmptyEntries));
        foreach ((string word, float[] weights) in config.Keywords)
        {
            if (!words.Contains(word))
            {
                continue;
            }
            for (int a = 0; a < axes.Length; a++)
            {
                axes[a] += weights[a] * config.DescriptionScale;
            }
        }
    }

    private static readonly char[] Separators = { ' ', ',', '.', ';', ':', '(', ')', '-', '/', '\'', '"', '\n', '\r' };

    internal static string Register(Pawn pawn)
    {
        SocialStyleConfig current = Config;
        if (current == null || current.Register.Count == 0 || pawn == null)
        {
            return null;
        }
        float[] axes = Axes(pawn);
        var parts = new List<string>();
        for (int a = 0; a < axes.Length && parts.Count < current.RegisterLimit; a++)
        {
            if (!current.Register.TryGetValue(current.Axes[a], out (string low, string high) band))
            {
                continue;
            }
            string phrase = axes[a] >= current.Threshold ? band.high : axes[a] <= -current.Threshold ? band.low : null;
            if (!phrase.NullOrEmpty())
            {
                parts.Add(phrase);
            }
        }
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    internal static float KindFactor(Pawn pawn, InteractionDef def)
    {
        SocialStyleConfig current = Config;
        if (current == null || def == null || !current.Kinds.TryGetValue(def.defName, out float[] weights))
        {
            return 1f;
        }
        float[] axes = Axes(pawn);
        float sum = 0f;
        for (int a = 0; a < axes.Length; a++)
        {
            sum += axes[a] * weights[a];
        }
        return Math.Clamp(1f + sum, 0.2f, 3f);
    }

    internal static float FightFactor(Pawn pawn)
    {
        SocialStyleConfig current = Config;
        if (current == null)
        {
            return 1f;
        }
        float[] axes = Axes(pawn);
        int dominance = Array.IndexOf(current.Axes, "dominance");
        int warmth = Array.IndexOf(current.Axes, "warmth");
        float sum = (dominance < 0 ? 0f : axes[dominance] * current.FightDominance) + (warmth < 0 ? 0f : axes[warmth] * current.FightWarmth);
        return Math.Clamp(1f + sum, current.FightMin, current.FightMax);
    }

    internal static bool EncounterJob(JobDef def)
    {
        return def != null && Config != null && Config.EncounterJobs.Contains(def.defName);
    }

    internal static bool StateKnown(MentalStateDef def)
    {
        return def != null && Config != null && Config.States.ContainsKey(def.defName);
    }
}
