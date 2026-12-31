using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using RimWorld;
using Verse;
using WaylithMinds.Colony;

namespace WaylithMinds.Narrative;

internal sealed class ValueRule
{
    internal string Id;
    internal string Kind;
    internal bool? Related;
    internal int MinImportance;
    internal float[] Shift;
}

internal sealed class HardshipRule
{
    internal string Hediff;
    internal float Severity;
    internal int Importance;
    internal string Memory;
}

internal sealed class ValuesConfig
{
    internal const string FileName = "values.json";
    internal const string Format = "minds-values-v1";
    internal const string Culture = "culture";
    internal const string Upbringing = "upbringing";
    internal const string Experience = "experience";

    internal static ValuesConfig Current { get; private set; }

    internal string[] Axes;
    internal string AxesKey;
    internal float Min;
    internal float Max;
    internal float CultureCap;
    internal float UpbringingCap;
    internal float ExperienceCap;
    internal int ReformTicks;
    internal Dictionary<string, float[]> Memes;
    internal Dictionary<string, float[]> Precepts;
    internal float[] Certainty;
    internal Dictionary<string, float[]> Factions;
    internal Dictionary<string, float[]> TechLevels;
    internal Dictionary<string, float[]> Traits;
    internal Dictionary<string, float[]> SkillGains;
    internal Dictionary<string, float[]> SpawnCategories;
    internal List<ValueRule> Rules;
    internal Dictionary<string, float[]> Concerns;
    internal float ConcernCap;
    internal float NamedAbove;
    internal Dictionary<string, float[]> Ambitions;
    internal float AcceptConcernScale;
    internal float[] AcceptAxes;

    internal static ValuesConfig Load(string root)
    {
        string path = Path.Combine(root, "Minds", FileName);
        Current = Parse(File.ReadAllText(path), path);
        return Current;
    }

    internal static ValuesConfig Parse(string text, string path)
    {
        JsonObject root = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException($"{path} is not a JSON object");
        if ((string)root["format"] != Format)
        {
            throw new InvalidDataException($"{path} is not a {Format} file");
        }
        JsonNode Need(JsonNode group, string key) => group?[key] ?? throw new InvalidDataException($"{path}: missing {key}");
        string[] axes = (Need(root, "axes") as JsonArray ?? throw new InvalidDataException($"{path}: axes is not a list")).Select(n => (string)n).ToArray();
        if (axes.Length == 0 || axes.Distinct().Count() != axes.Length || axes.Any(a => a.NullOrEmpty()))
        {
            throw new InvalidDataException($"{path}: axes must be distinct names");
        }
        float[] Weights(JsonNode node, string where)
        {
            var weights = new float[axes.Length];
            foreach ((string axis, JsonNode value) in node as JsonObject ?? throw new InvalidDataException($"{path}: {where} is not an object"))
            {
                int index = Array.IndexOf(axes, axis);
                if (index < 0)
                {
                    throw new InvalidDataException($"{path}: {where} names axis {axis}, which is not in axes");
                }
                weights[index] = (float)value;
            }
            return weights;
        }
        Dictionary<string, float[]> Table(JsonNode group, string key)
        {
            return (Need(group, key) as JsonObject ?? throw new InvalidDataException($"{path}: {key} is not an object"))
                .ToDictionary(p => p.Key, p => Weights(p.Value, $"{key}.{p.Key}"));
        }
        JsonArray range = Need(root, "range") as JsonArray;
        JsonNode caps = Need(root, "caps");
        JsonNode culture = Need(root, "culture");
        JsonNode upbringing = Need(root, "upbringing");
        var config = new ValuesConfig
        {
            Axes = axes,
            AxesKey = string.Join(",", axes),
            Min = range?.Count == 2 ? (float)range[0] : throw new InvalidDataException($"{path}: range is not [min, max]"),
            Max = (float)range[1],
            CultureCap = (float)Need(caps, Culture),
            UpbringingCap = (float)Need(caps, Upbringing),
            ExperienceCap = (float)Need(caps, Experience),
            ReformTicks = (int)((float)Need(root, "reform_hours") * GenDate.TicksPerHour),
            Memes = Table(culture, "memes"),
            Precepts = Table(culture, "precepts"),
            Certainty = Weights(Need(culture, "certainty"), "certainty"),
            Factions = Table(culture, "factions"),
            TechLevels = Table(culture, "tech_levels"),
            Traits = Table(upbringing, "traits"),
            SkillGains = Table(upbringing, "skill_gains"),
            SpawnCategories = Table(upbringing, "spawn_categories"),
            Rules = new List<ValueRule>(),
            Concerns = Table(root, "concerns"),
            ConcernCap = (float)Need(root, "concern_cap"),
            NamedAbove = (float)Need(root, "named_above"),
            Ambitions = Table(root, "ambitions"),
            AcceptConcernScale = (float)Need(Need(root, "acceptance"), "concern_scale"),
            AcceptAxes = Weights(Need(Need(root, "acceptance"), "axes"), "acceptance.axes"),
        };
        string stray = config.Concerns.Keys.FirstOrDefault(kind => !Colony.Concerns.Kinds.Contains(kind));
        if (stray != null || config.ConcernCap <= 0f || config.NamedAbove < 0f)
        {
            throw new InvalidDataException($"{path}: concerns must name concern kinds{(stray == null ? "" : $" ({stray} is none)")}, concern_cap must be above 0 and named_above 0 or more");
        }
        foreach (JsonNode node in Need(root, Experience) as JsonArray ?? throw new InvalidDataException($"{path}: experience is not a list"))
        {
            var rule = new ValueRule
            {
                Id = (string)Need(node, "id"),
                Kind = (string)Need(node, "kind"),
                Related = (bool?)node["related"],
                MinImportance = (int?)node["min_importance"] ?? 0,
                Shift = Weights(Need(node, "shift"), "experience shift"),
            };
            config.Rules.Add(rule);
        }
        if (config.Min >= config.Max || config.CultureCap <= 0f || config.UpbringingCap <= 0f || config.ExperienceCap <= 0f || config.ReformTicks <= 0
            || config.Rules.Select(r => r.Id).Distinct().Count() != config.Rules.Count)
        {
            throw new InvalidDataException($"{path}: range must run forward, caps and reform_hours must be above 0 and experience rule ids distinct");
        }
        return config;
    }

    internal int Axis(string name) => Array.IndexOf(Axes, name);
}

public class MindValueNote : IExposable
{
    public string source;
    public string label;
    public string axis;
    public float delta;

    public void ExposeData()
    {
        Scribe_Values.Look(ref source, "source");
        Scribe_Values.Look(ref label, "label");
        Scribe_Values.Look(ref axis, "axis");
        Scribe_Values.Look(ref delta, "delta");
    }
}

public class MindValues : IExposable
{
    public string axes;
    public List<float> culture = new();
    public List<float> upbringing = new();
    public List<float> experience = new();
    public List<MindValueNote> notes = new();
    public int formed = -1;
    public int seenSeq;

    public void ExposeData()
    {
        Scribe_Values.Look(ref axes, "axes");
        Scribe_Collections.Look(ref culture, "culture", LookMode.Value);
        Scribe_Collections.Look(ref upbringing, "upbringing", LookMode.Value);
        Scribe_Collections.Look(ref experience, "experience", LookMode.Value);
        Scribe_Collections.Look(ref notes, "notes", LookMode.Deep);
        Scribe_Values.Look(ref formed, "formed", -1);
        Scribe_Values.Look(ref seenSeq, "seenSeq");
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            culture ??= new List<float>();
            upbringing ??= new List<float>();
            experience ??= new List<float>();
            notes ??= new List<MindValueNote>();
            notes.RemoveAll(n => n == null);
        }
    }
}

public class MindShift : IExposable
{
    internal const string Value = "value";
    internal const string Temperament = "temperament";

    public int tick;
    public string what;
    public string axis;
    public float delta;
    public string rule;
    public string memory;

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref what, "what");
        Scribe_Values.Look(ref axis, "axis");
        Scribe_Values.Look(ref delta, "delta");
        Scribe_Values.Look(ref rule, "rule");
        Scribe_Values.Look(ref memory, "memory");
    }
}

internal static class ValueMath
{
    internal static void Add(float[] into, float[] weights, float scale)
    {
        for (int a = 0; a < into.Length && a < weights.Length; a++)
        {
            into[a] += weights[a] * scale;
        }
    }

    internal static void Cap(float[] source, float cap)
    {
        for (int a = 0; a < source.Length; a++)
        {
            source[a] = Math.Clamp(source[a], -cap, cap);
        }
    }

    internal static float[] Total(IReadOnlyList<float> culture, IReadOnlyList<float> upbringing, IReadOnlyList<float> experience, int axes, float min, float max)
    {
        var total = new float[axes];
        for (int a = 0; a < axes; a++)
        {
            float sum = At(culture, a) + At(upbringing, a) + At(experience, a);
            total[a] = Math.Clamp(sum, min, max);
        }
        return total;
    }

    private static float At(IReadOnlyList<float> list, int a) => list != null && a < list.Count ? list[a] : 0f;

    internal static int Experience(float[] experience, IReadOnlyList<MindMemory> memories, int seen, IReadOnlyList<ValueRule> rules, float cap, Func<MindMemory, bool> related,
        List<(ValueRule rule, MindMemory memory, float[] applied)> log)
    {
        int last = seen;
        foreach (MindMemory memory in memories)
        {
            if (memory.seq <= seen)
            {
                continue;
            }
            last = Math.Max(last, memory.seq);
            foreach (ValueRule rule in rules)
            {
                if (rule.Kind != memory.kind || memory.importance < rule.MinImportance || (rule.Related.HasValue && rule.Related.Value != related(memory)))
                {
                    continue;
                }
                var applied = new float[experience.Length];
                for (int a = 0; a < experience.Length && a < rule.Shift.Length; a++)
                {
                    if (rule.Shift[a] == 0f)
                    {
                        continue;
                    }
                    float before = experience[a];
                    float after = before + rule.Shift[a];
                    experience[a] = after > cap ? Math.Min(after, Math.Max(before, cap)) : after < -cap ? Math.Max(after, Math.Min(before, -cap)) : after;
                    applied[a] = experience[a] - before;
                }
                log?.Add((rule, memory, applied));
            }
        }
        return last;
    }

    internal static float Bonus(float[] values, float[] weights, float cap, out int axis)
    {
        axis = -1;
        if (values == null || weights == null)
        {
            return 0f;
        }
        float sum = 0f;
        float strongest = 0f;
        for (int a = 0; a < values.Length && a < weights.Length; a++)
        {
            float part = values[a] * weights[a];
            sum += part;
            if (Math.Abs(part) > Math.Abs(strongest))
            {
                strongest = part;
                axis = a;
            }
        }
        return Math.Clamp(sum, -cap, cap);
    }

    internal static List<string> Order(IReadOnlyDictionary<string, float> utilities, float[] values, IReadOnlyDictionary<string, float[]> weights, float cap)
    {
        return utilities.OrderByDescending(p => p.Value + (weights.TryGetValue(p.Key, out float[] w) ? Bonus(values, w, cap, out _) : 0f))
            .ThenBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key).ToList();
    }

    internal static float Acceptance(float[] values, float[] concernWeights, float concernScale, float[] axisWeights, float cap, out int axis)
    {
        axis = -1;
        float best = 0f;
        float total = 0f;
        if (concernWeights != null)
        {
            best = total = Bonus(values, concernWeights, cap, out axis) * concernScale;
        }
        for (int a = 0; a < values.Length && a < axisWeights.Length; a++)
        {
            float part = values[a] * axisWeights[a];
            total += part;
            if (Math.Abs(part) > Math.Abs(best))
            {
                best = part;
                axis = a;
            }
        }
        return total;
    }
}

internal static class Values
{
    internal const int ShiftsKept = 24;
    internal const string Why = "values";
    internal const string HardshipKind = "hardship";
    internal const string DownedKind = "downed";
    private const float NoteFloor = 0.01f;

    internal static ValuesConfig Config => ValuesConfig.Current;

    internal static float[] Of(Pawn pawn)
    {
        PawnMind mind = pawn == null ? null : NarrativeComponent.Instance?.MindOf(pawn.thingIDNumber);
        return mind == null ? null : Of(pawn, mind);
    }

    internal static float[] Peek(Pawn pawn)
    {
        ValuesConfig config = Config;
        MindValues saved = pawn == null ? null : NarrativeComponent.Instance?.MindOf(pawn.thingIDNumber)?.values;
        return config != null && saved != null && saved.formed >= 0 && saved.axes == config.AxesKey ? Total(saved, config) : null;
    }

    internal static float[] Of(Pawn pawn, PawnMind mind)
    {
        ValuesConfig config = Config;
        if (config == null || mind == null)
        {
            return null;
        }
        if (mind.values.axes != config.AxesKey || mind.values.formed < 0)
        {
            Form(pawn, mind, Find.TickManager.TicksGame);
        }
        return Total(mind.values, config);
    }

    internal static float[] Total(MindValues values, ValuesConfig config)
    {
        return ValueMath.Total(values.culture, values.upbringing, values.experience, config.Axes.Length, config.Min, config.Max);
    }

    internal static void Maintain(Pawn pawn, PawnMind mind, int now)
    {
        ValuesConfig config = Config;
        if (config == null)
        {
            return;
        }
        if (mind.values.axes != config.AxesKey || mind.values.formed < 0 || now - mind.values.formed >= config.ReformTicks || now < mind.values.formed)
        {
            Form(pawn, mind, now);
        }
        Learn(pawn, mind, config, now);
    }

    internal static void Form(Pawn pawn, PawnMind mind, int now)
    {
        ValuesConfig config = Config;
        MindValues values = mind.values;
        int axes = config.Axes.Length;
        if (values.axes != config.AxesKey)
        {
            values.axes = config.AxesKey;
            values.experience = new float[axes].ToList();
            values.seenSeq = 0;
        }
        var notes = new List<MindValueNote>();
        float[] culture = new float[axes];
        float[] upbringing = new float[axes];
        void Note(float[] into, string source, string label, float[] weights, float scale)
        {
            ValueMath.Add(into, weights, scale);
            for (int a = 0; a < axes; a++)
            {
                float delta = weights[a] * scale;
                if (Math.Abs(delta) >= NoteFloor)
                {
                    notes.Add(new MindValueNote { source = source, label = label, axis = config.Axes[a], delta = delta });
                }
            }
        }
        Ideo ideo = pawn.Ideo;
        if (ideo != null)
        {
            foreach (MemeDef meme in ideo.memes)
            {
                if (config.Memes.TryGetValue(meme.defName, out float[] weights))
                {
                    Note(culture, ValuesConfig.Culture, meme.LabelCap, weights, 1f);
                }
            }
            foreach (Precept precept in ideo.PreceptsListForReading)
            {
                if (precept?.def != null && config.Precepts.TryGetValue(precept.def.defName, out float[] weights))
                {
                    Note(culture, ValuesConfig.Culture, precept.def.LabelCap, weights, 1f);
                }
            }
            if (pawn.ideo != null)
            {
                Note(culture, ValuesConfig.Culture, ideo.name, config.Certainty, pawn.ideo.Certainty);
            }
        }
        FactionDef faction = Society.Outsiders.Culture(pawn)?.def;
        if (faction != null)
        {
            if (config.Factions.TryGetValue(faction.defName, out float[] weights))
            {
                Note(culture, ValuesConfig.Culture, faction.LabelCap, weights, 1f);
            }
            if (config.TechLevels.TryGetValue(faction.techLevel.ToString(), out float[] tech))
            {
                Note(culture, ValuesConfig.Culture, faction.techLevel.ToStringHuman(), tech, 1f);
            }
        }
        foreach (Trait trait in pawn.story?.traits?.allTraits ?? new List<Trait>())
        {
            if (!trait.Suppressed && (config.Traits.TryGetValue(trait.def.defName + ":" + trait.Degree.ToString(CultureInfo.InvariantCulture), out float[] weights)
                || config.Traits.TryGetValue(trait.def.defName, out weights)))
            {
                Note(upbringing, ValuesConfig.Upbringing, trait.LabelCap, weights, 1f);
            }
        }
        foreach (BackstoryDef story in pawn.story?.AllBackstories ?? new List<BackstoryDef>())
        {
            foreach (SkillGain gain in story.skillGains ?? new List<SkillGain>())
            {
                if (gain.skill != null && config.SkillGains.TryGetValue(gain.skill.defName, out float[] weights))
                {
                    Note(upbringing, ValuesConfig.Upbringing, story.TitleCapFor(pawn.gender), weights, gain.amount);
                }
            }
            foreach (string category in story.spawnCategories ?? new List<string>())
            {
                if (config.SpawnCategories.TryGetValue(category, out float[] weights))
                {
                    Note(upbringing, ValuesConfig.Upbringing, story.TitleCapFor(pawn.gender), weights, 1f);
                }
            }
        }
        ValueMath.Cap(culture, config.CultureCap);
        ValueMath.Cap(upbringing, config.UpbringingCap);
        values.culture = culture.ToList();
        values.upbringing = upbringing.ToList();
        values.notes = notes;
        while (values.experience.Count < axes)
        {
            values.experience.Add(0f);
        }
        values.formed = now;
    }

    private static void Learn(Pawn pawn, PawnMind mind, ValuesConfig config, int now)
    {
        MindValues values = mind.values;
        if (mind.LastSeq <= values.seenSeq)
        {
            return;
        }
        float[] experience = values.experience.ToArray();
        var log = new List<(ValueRule rule, MindMemory memory, float[] applied)>();
        values.seenSeq = ValueMath.Experience(experience, mind.memories, values.seenSeq, config.Rules, config.ExperienceCap, memory => Related(pawn, memory), log);
        values.experience = experience.ToList();
        foreach ((ValueRule rule, MindMemory memory, float[] applied) in log)
        {
            for (int a = 0; a < applied.Length; a++)
            {
                if (applied[a] != 0f)
                {
                    AddShift(mind, new MindShift { tick = now, what = MindShift.Value, axis = config.Axes[a], delta = applied[a], rule = rule.Id, memory = memory.text });
                }
            }
            string moved = Moved(config.Axes, applied);
            if (moved != null)
            {
                Chronicle.Add(Chronicle.Values, pawn, "Minds_ValueShifted".Translate(pawn.LabelShort, moved).Resolve(), memory.text);
                NarrativeComponent.Count("value_shift:" + rule.Id);
            }
        }
    }

    internal static string Moved(string[] axes, float[] applied)
    {
        IEnumerable<string> parts = applied.Select((delta, a) => (delta, a)).Where(p => p.delta != 0f)
            .Select(p => $"{axes[p.a]} {p.delta.ToString("+0.00;-0.00", CultureInfo.InvariantCulture)}");
        string text = string.Join(", ", parts);
        return text.Length == 0 ? null : text;
    }

    internal static void AddShift(PawnMind mind, MindShift shift)
    {
        mind.shifts.Add(shift);
        if (mind.shifts.Count > ShiftsKept)
        {
            mind.shifts.RemoveRange(0, mind.shifts.Count - ShiftsKept);
        }
    }

    internal static bool Related(Pawn pawn, MindMemory memory)
    {
        return memory.other >= 0 && pawn.relations?.DirectRelations.Any(r => r.otherPawn?.thingIDNumber == memory.other) == true;
    }

    internal static void Sense(Pawn pawn, int now)
    {
        NarrativeConfig narrative = NarrativeConfig.Current;
        Cooldowns cooldowns = ColonyMindComponent.For(pawn.MapHeld)?.cooldowns;
        if (cooldowns == null || pawn.health?.hediffSet == null)
        {
            return;
        }
        foreach (HardshipRule rule in narrative.Hardships)
        {
            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail(rule.Hediff);
            Hediff hediff = def == null ? null : pawn.health.hediffSet.GetFirstHediffOfDef(def);
            string key = HardshipKind + ":" + rule.Hediff;
            if (hediff != null && hediff.Severity >= rule.Severity && cooldowns.Ready(key, now, narrative.SenseRepeatTicks, pawn.thingIDNumber))
            {
                cooldowns.Mark(key, now, pawn.thingIDNumber);
                NarrativeComponent.Remember(pawn, HardshipKind, rule.Memory, rule.Importance, null);
            }
        }
        if (pawn.Downed && !pawn.Dead && cooldowns.Ready(DownedKind, now, narrative.SenseRepeatTicks, pawn.thingIDNumber))
        {
            cooldowns.Mark(DownedKind, now, pawn.thingIDNumber);
            NarrativeComponent.Remember(pawn, DownedKind, narrative.DownedMemory, narrative.DownedImportance, null);
        }
    }

    internal static float ConcernBonus(Pawn pawn, PawnMind mind, string kind, out string axis)
    {
        axis = null;
        ValuesConfig config = Config;
        float[] values = Of(pawn, mind);
        if (values == null || !config.Concerns.TryGetValue(kind, out float[] weights))
        {
            return 0f;
        }
        float bonus = ValueMath.Bonus(values, weights, config.ConcernCap, out int a);
        axis = a >= 0 ? config.Axes[a] : null;
        return bonus;
    }

    internal static string Reason(Pawn pawn, string reason, float bonus, string axis)
    {
        ValuesConfig config = Config;
        if (config == null || axis == null || Math.Abs(bonus) < config.NamedAbove)
        {
            return reason;
        }
        return (bonus > 0f ? "Minds_ValueReason" : "Minds_ValueReasonLow").Translate(reason, pawn.LabelShort, Label(axis), Signed(bonus)).Resolve();
    }

    internal static (float value, string axis) AmbitionPart(Pawn pawn, string family)
    {
        ValuesConfig config = Config;
        float[] values = config == null ? null : Of(pawn);
        if (values == null || !config.Ambitions.TryGetValue(family, out float[] weights))
        {
            return (0f, null);
        }
        float value = ValueMath.Bonus(values, weights, float.MaxValue, out int a);
        return (value, a >= 0 ? config.Axes[a] : null);
    }

    internal static float Acceptance(Pawn asked, string kind, out string why)
    {
        why = null;
        ValuesConfig config = Config;
        float[] values = config == null ? null : Of(asked);
        if (values == null)
        {
            return 0f;
        }
        float[] concern = kind != null && config.Concerns.TryGetValue(kind, out float[] weights) ? weights : null;
        float score = ValueMath.Acceptance(values, concern, config.AcceptConcernScale, config.AcceptAxes, config.ConcernCap, out int a);
        if (a >= 0 && Math.Abs(score) >= config.NamedAbove)
        {
            why = "Minds_ValueAnswer".Translate(Label(config.Axes[a]), Signed(values[a]), Signed(score)).Resolve();
        }
        return score;
    }

    internal static string Label(string axis)
    {
        return ("Minds_ValueAxis_" + axis).TryTranslate(out TaggedString label) ? label.Resolve() : axis.Replace('_', ' ');
    }

    internal static string Signed(float value) => value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);

    internal static List<Dictionary<string, object>> Rows(Pawn pawn, PawnMind mind)
    {
        ValuesConfig config = Config;
        float[] total = Of(pawn, mind);
        if (total == null)
        {
            return new List<Dictionary<string, object>>();
        }
        return config.Axes.Select((axis, a) => new Dictionary<string, object>
        {
            ["axis"] = axis,
            ["value"] = Math.Round(total[a], 3),
            ["culture"] = Math.Round(mind.values.culture[a], 3),
            ["upbringing"] = Math.Round(mind.values.upbringing[a], 3),
            ["experience"] = Math.Round(mind.values.experience[a], 3),
            ["notes"] = mind.values.notes.Where(n => n.axis == axis).Select(n => $"{n.source}: {n.label} {Signed(n.delta)}").ToList(),
            ["shifts"] = mind.shifts.Where(s => s.what == MindShift.Value && s.axis == axis).Select(s => new Dictionary<string, object>
            {
                ["tick"] = s.tick, ["delta"] = Math.Round(s.delta, 3), ["rule"] = s.rule, ["memory"] = s.memory,
            }).ToList(),
        }).ToList();
    }
}
