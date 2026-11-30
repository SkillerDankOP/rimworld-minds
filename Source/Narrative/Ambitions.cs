using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using RimWorld;
using UnityEngine;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Compat;
using WaylithMinds.Minds;

namespace WaylithMinds.Narrative;

public class MindAmbition : IExposable
{
    internal const string Active = "active";
    internal const string Fulfilled = "fulfilled";
    internal const string Abandoned = "abandoned";

    public string family;
    public string target;
    public string label;
    public float weight;
    public float start;
    public float goal;
    public float progress;
    public float best;
    public int formed;
    public int lastGain;
    public int measured = -1;
    public int count;
    public string why;
    public string state = Active;
    public int settled = -1;
    public string drive;
    public string skill;

    internal string Id => family + ":" + target;

    internal string Drive => family == Ambitions.Aspiration ? drive : family;

    public void ExposeData()
    {
        Scribe_Values.Look(ref family, "family");
        Scribe_Values.Look(ref target, "target");
        Scribe_Values.Look(ref label, "label");
        Scribe_Values.Look(ref weight, "weight");
        Scribe_Values.Look(ref start, "start");
        Scribe_Values.Look(ref goal, "goal");
        Scribe_Values.Look(ref progress, "progress");
        Scribe_Values.Look(ref best, "best");
        Scribe_Values.Look(ref formed, "formed");
        Scribe_Values.Look(ref lastGain, "lastGain");
        Scribe_Values.Look(ref measured, "measured", -1);
        Scribe_Values.Look(ref count, "count");
        Scribe_Values.Look(ref why, "why");
        Scribe_Values.Look(ref state, "state", Active);
        Scribe_Values.Look(ref settled, "settled", -1);
        Scribe_Values.Look(ref drive, "drive");
        Scribe_Values.Look(ref skill, "skill");
    }
}

internal sealed class AmbitionFamily
{
    internal string Id;
    internal readonly Dictionary<string, float> Sources = new();
    internal readonly List<string> Needs = new();
    internal float RelationOffset = 20f;
    internal readonly List<string> MemoryKinds = new();
    internal readonly List<string> Skills = new();
    internal readonly Dictionary<string, float> Keywords = new();
    internal readonly Dictionary<string, float> Axes = new();
    internal float Levels = 3f;
    internal float MaxLevel = 20f;
    internal float OpinionTarget = 75f;
    internal float FriendOpinion = 40f;
    internal int RitualsTarget = 2;
    internal float Floor;
    internal string Stat = "Impressiveness";
}

internal sealed class AmbitionConfig
{
    internal int Held = 2;
    internal float Temperature = 0.4f;
    internal float MinScore = 0.2f;
    internal int ReviewTicks = GenDate.TicksPerDay / 2;
    internal float StallDays = 8f;
    internal float CooldownDays = 6f;
    internal float GoalWeight = 0.6f;
    internal int GoalHours = 30;
    internal int Importance = 5;
    internal int Kept = 6;
    internal float WantSupport = 0.5f;
    internal int HeldWithAspirations = 1;
    internal float AspirationWeight = 0.8f;
    internal readonly Dictionary<string, AmbitionFamily> Families = new();
    internal readonly Dictionary<string, Dictionary<string, float>> TemperamentConcerns = new();
}

internal static class Ambitions
{
    internal const string FileName = "ambition.json";
    internal const string Source = "ambition";
    internal const string Mastery = "mastery";
    internal const string Comfort = "comfort";
    internal const string Bond = "bond";
    internal const string Guardian = "guardian";
    internal const string Devotion = "devotion";
    internal const string Aspiration = "aspiration";
    private static AmbitionConfig config;
    private static string failure;
    private static readonly char[] Separators = { ' ', ',', '.', ';', ':', '(', ')', '-', '/', '\'', '"', '\n', '\r', '!', '?' };

    internal static string Failure => failure;

    internal static AmbitionConfig Config
    {
        get
        {
            if (config == null && failure == null)
            {
                Load();
            }
            return config;
        }
    }

    private static void Load()
    {
        string path = Path.Combine(MindsMod.RootDir, "Minds", FileName);
        try
        {
            JsonObject root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (root?["personal"] is not JsonObject personal)
            {
                throw new InvalidDataException("no personal section");
            }
            var parsed = new AmbitionConfig
            {
                Held = (int?)personal["held"] ?? 2,
                Temperature = Math.Max(0.05f, (float?)personal["temperature"] ?? 0.4f),
                MinScore = (float?)personal["min_score"] ?? 0.2f,
                ReviewTicks = Math.Max(GenDate.TicksPerHour, (int?)personal["review_ticks"] ?? GenDate.TicksPerDay / 2),
                StallDays = (float?)personal["stall_days"] ?? 8f,
                CooldownDays = (float?)personal["cooldown_days"] ?? 6f,
                GoalWeight = (float?)personal["goal_weight"] ?? 0.6f,
                GoalHours = (int?)personal["goal_hours"] ?? 30,
                Importance = (int?)personal["memory_importance"] ?? 5,
                Kept = (int?)personal["kept"] ?? 6,
                WantSupport = (float?)personal["want_support"] ?? 0.5f,
                HeldWithAspirations = (int?)personal["held_with_aspirations"] ?? 1,
                AspirationWeight = (float?)personal["aspiration_weight"] ?? 0.8f,
            };
            foreach ((string id, JsonNode node) in personal["families"] as JsonObject ?? new JsonObject())
            {
                var family = new AmbitionFamily
                {
                    Id = id,
                    Levels = (float?)node["levels"] ?? 3f,
                    MaxLevel = (float?)node["max_level"] ?? 20f,
                    OpinionTarget = (float?)node["opinion_target"] ?? 75f,
                    FriendOpinion = (float?)node["friend_opinion"] ?? 40f,
                    RitualsTarget = (int?)node["rituals_target"] ?? 2,
                    Floor = (float?)node["floor"] ?? 0f,
                    Stat = (string)node["stat"] ?? "Impressiveness",
                };
                Floats(node["sources"], family.Sources);
                Floats(node["keywords"], family.Keywords);
                Floats(node["axes"], family.Axes);
                family.Needs.AddRange(Strings(node["needs"]));
                family.RelationOffset = (float?)node["relation_offset"] ?? 20f;
                family.MemoryKinds.AddRange(Strings(node["memory_kinds"]));
                family.Skills.AddRange(Strings(node["skills"]));
                parsed.Families[id] = family;
            }
            foreach ((string axis, JsonNode table) in personal["temperament_concerns"] as JsonObject ?? new JsonObject())
            {
                var weights = new Dictionary<string, float>();
                Floats(table, weights);
                parsed.TemperamentConcerns[axis] = weights;
            }
            config = parsed;
        }
        catch (Exception e)
        {
            failure = $"{FileName} personal ambitions did not load, colonists keep no ambitions: {e.Message}";
            Log.Error($"{MindsMod.Tag} {failure}");
        }
    }

    private static void Floats(JsonNode node, Dictionary<string, float> into)
    {
        foreach ((string key, JsonNode value) in node as JsonObject ?? new JsonObject())
        {
            if (value is JsonValue && !key.StartsWith("def"))
            {
                into[key] = (float)value;
            }
        }
    }

    private static IEnumerable<string> Strings(JsonNode node) => (node as JsonArray ?? new JsonArray()).Select(n => (string)n).Where(s => !s.NullOrEmpty());

    internal static IEnumerable<MindAmbition> Held(PawnMind mind) => mind?.ambitions.Where(a => a.state == MindAmbition.Active) ?? Enumerable.Empty<MindAmbition>();

    internal static void Maintain(Pawn pawn, PawnMind mind, int now)
    {
        AmbitionConfig c = Config;
        if (c == null || pawn.Dead || pawn.skills == null || (mind.ambitionTick >= 0 && now - mind.ambitionTick < c.ReviewTicks && now >= mind.ambitionTick))
        {
            return;
        }
        mind.ambitionTick = now;
        bool aspiring = SyncAspirations(pawn, mind, now);
        foreach (MindAmbition ambition in Held(mind).ToList())
        {
            Measure(pawn, mind, ambition, c, now);
        }
        int held = Held(mind).Count(a => a.family != Aspiration);
        int wanted = aspiring ? Math.Min(c.Held, c.HeldWithAspirations) : c.Held;
        if (held < wanted)
        {
            Choose(pawn, mind, c, now, wanted - held);
        }
        Goals(pawn, mind, c, now);
        int keep = Math.Max(c.Kept, c.Held);
        List<MindAmbition> past = mind.ambitions.Where(a => a.state != MindAmbition.Active).OrderBy(a => a.settled).ToList();
        foreach (MindAmbition old in past.Take(Math.Max(0, past.Count - keep)))
        {
            mind.ambitions.Remove(old);
        }
    }

    private static bool SyncAspirations(Pawn pawn, PawnMind mind, int now)
    {
        if (!AspirationAdapter.Any)
        {
            return false;
        }
        List<Aspiration> aspirations = AspirationAdapter.Of(pawn);
        foreach (Aspiration aspiration in aspirations)
        {
            string target = aspiration.Def.defName;
            MindAmbition known = mind.ambitions.FirstOrDefault(a => a.family == Aspiration && a.target == target);
            if (known != null || aspiration.Complete)
            {
                continue;
            }
            var adopted = new MindAmbition
            {
                family = Aspiration,
                target = target,
                label = aspiration.Def.label,
                weight = Config.AspirationWeight,
                start = 0f,
                goal = 1f,
                formed = now,
                lastGain = now,
                why = "aspiration",
                drive = aspiration.Drive,
                skill = aspiration.Skill?.defName,
            };
            mind.ambitions.Add(adopted);
            Tell(pawn, mind, adopted, "Formed", now);
        }
        return aspirations.Count > 0;
    }

    internal static List<(string family, string target, string label, float score, string why)> Candidates(Pawn pawn, AmbitionConfig c)
    {
        var found = new List<(string, string, string, float, string)>();
        foreach (AmbitionFamily family in c.Families.Values)
        {
            switch (family.Id)
            {
                case Mastery:
                    foreach (SkillRecord skill in pawn.skills.skills.Where(s => !s.TotallyDisabled && s.Level < family.MaxLevel))
                    {
                        (float score, string why) = MasteryScore(pawn, skill, family);
                        found.Add((Mastery, skill.def.defName, skill.def.skillLabel, score, why));
                    }
                    break;
                case Guardian:
                {
                    SkillRecord best = family.Skills.Select(s => DefDatabase<SkillDef>.GetNamedSilentFail(s)).Where(s => s != null)
                        .Select(s => pawn.skills.GetSkill(s)).Where(s => !s.TotallyDisabled && s.Level < family.MaxLevel).OrderByDescending(s => s.Level).FirstOrDefault();
                    if (best != null)
                    {
                        (float score, string why) = GuardianScore(pawn, family);
                        found.Add((Guardian, best.def.defName, best.def.skillLabel, score, why));
                    }
                    break;
                }
                case Comfort:
                {
                    (float score, string why) = ComfortScore(pawn, family);
                    found.Add((Comfort, family.Stat, null, score, why));
                    break;
                }
                case Bond:
                    foreach ((Pawn other, float score, string why) in BondScores(pawn, family))
                    {
                        found.Add((Bond, other.thingIDNumber.ToString(), other.LabelShort, score, why));
                    }
                    break;
                case Devotion:
                    if (ModsConfig.IdeologyActive && pawn.Ideo != null)
                    {
                        (float score, string why) = DevotionScore(pawn, family);
                        found.Add((Devotion, pawn.Ideo.id.ToString(), pawn.Ideo.name, score, why));
                    }
                    break;
            }
        }
        return found;
    }

    private static float W(AmbitionFamily family, string key) => family.Sources.TryGetValue(key, out float weight) ? weight : 0f;

    private static (float, string) MasteryScore(Pawn pawn, SkillRecord skill, AmbitionFamily family)
    {
        var parts = new List<(float value, string why)>();
        int passion = (int)skill.passion;
        if (passion >= 2)
        {
            parts.Add((W(family,"passion_major"), "passion"));
        }
        else if (passion == 1)
        {
            parts.Add((W(family,"passion_minor"), "passion"));
        }
        parts.Add((skill.Level * W(family,"level"), "skill"));
        int gains = pawn.story?.AllBackstories?.Sum(b => b.skillGains?.Where(g => g.skill == skill.def).Sum(g => g.amount) ?? 0) ?? 0;
        parts.Add((gains * W(family,"backstory"), "backstory"));
        int traitGains = pawn.story?.traits?.allTraits.Where(t => !t.Suppressed).Sum(t => t.CurrentData.skillGains?.Where(g => g.skill == skill.def).Sum(g => g.amount) ?? 0) ?? 0;
        if (ModsConfig.BiotechActive && pawn.genes != null)
        {
            traitGains += pawn.genes.GenesListForReading.Where(g => g.Active).Sum(g => g.def.aptitudes?.Where(a => a.skill == skill.def).Sum(a => a.level) ?? 0);
        }
        parts.Add((traitGains * W(family,"aptitude"), "nature"));
        List<Pawn> colonists = pawn.MapHeld == null ? new List<Pawn>() : ColonyNeeds.ColonistsOf(pawn.MapHeld);
        if (colonists.Count > 1 && colonists.All(other => other == pawn || other.skills == null || other.skills.GetSkill(skill.def).Level <= skill.Level))
        {
            parts.Add((W(family,"rank_first"), "best"));
        }
        foreach (WorkTypeDef work in WorksFor(pawn, skill.def))
        {
            float values = IdeoValues.WorkFit(pawn, work, crisis: false);
            parts.Add((values * W(family,"precept"), values >= 0f ? "faith" : "faith_against"));
        }
        parts.Add((PsycheAdapter.Ambition(pawn, Mastery + ":" + skill.def.defName) + PsycheAdapter.Ambition(pawn, Mastery), "psyche"));
        return Sum(parts);
    }

    private static (float, string) GuardianScore(Pawn pawn, AmbitionFamily family)
    {
        var parts = new List<(float, string)>();
        PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn.thingIDNumber);
        int now = Find.TickManager.TicksGame;
        int scars = mind?.memories.Count(m => family.MemoryKinds.Contains(m.kind) && now - m.tick < GenDate.TicksPerDay * 15) ?? 0;
        parts.Add((Math.Min(4, scars) * W(family,"memory"), "experience"));
        parts.Add((AxisSum(pawn, family.Axes) * W(family,"axis"), "temperament"));
        parts.Add((PsycheAdapter.Ambition(pawn, Guardian), "psyche"));
        return Sum(parts);
    }

    private static (float, string) ComfortScore(Pawn pawn, AmbitionFamily family)
    {
        var parts = new List<(float, string)>();
        ExpectationDef expectation = pawn.MapHeld == null ? null : ExpectationsUtility.CurrentExpectationFor(pawn);
        parts.Add(((expectation?.order ?? 0) * W(family,"expectation"), "expectation"));
        foreach (string needName in family.Needs)
        {
            NeedDef def = DefDatabase<NeedDef>.GetNamedSilentFail(needName);
            Need need = def == null ? null : pawn.needs?.TryGetNeed(def);
            if (need != null)
            {
                parts.Add(((1f - need.CurLevelPercentage) * W(family,"need_low"), "need"));
            }
        }
        parts.Add((Keywords(pawn, family) * W(family,"keyword"), "nature"));
        parts.Add((PsycheAdapter.Ambition(pawn, Comfort), "psyche"));
        return Sum(parts);
    }

    private static IEnumerable<(Pawn, float, string)> BondScores(Pawn pawn, AmbitionFamily family)
    {
        if (pawn.relations == null || pawn.MapHeld == null)
        {
            yield break;
        }
        float psyche = PsycheAdapter.Ambition(pawn, Bond);
        foreach (Pawn other in ColonyNeeds.ColonistsOf(pawn.MapHeld).Where(o => o != pawn))
        {
            bool related = pawn.relations.DirectRelations.Any(r => r.otherPawn == other && r.def.opinionOffset >= family.RelationOffset)
                || other.relations?.DirectRelations.Any(r => r.otherPawn == pawn && r.def.opinionOffset >= family.RelationOffset) == true;
            int opinion = pawn.relations.OpinionOf(other);
            if (!related && opinion < family.FriendOpinion)
            {
                continue;
            }
            float score = (related ? W(family,"relation") : 0f) + opinion * W(family,"opinion") + psyche;
            yield return (other, score, related ? "relation" : "friend");
        }
    }

    private static (float, string) DevotionScore(Pawn pawn, AmbitionFamily family)
    {
        var parts = new List<(float, string)>
        {
            (Math.Max(0f, pawn.ideo.Certainty - family.Floor) * W(family,"certainty"), "certainty"),
            (pawn.Ideo.GetRole(pawn) != null ? W(family,"role") : 0f, "role"),
            (pawn.Ideo.PreceptsListForReading.OfType<Precept_Ritual>().Count(r => !r.def.isNonIdeoRitual) * W(family,"rituals"), "rituals"),
            (AxisSum(pawn, family.Axes) * W(family,"axis"), "temperament"),
            (PsycheAdapter.Ambition(pawn, Devotion), "psyche"),
        };
        return Sum(parts);
    }

    private static (float, string) Sum(List<(float value, string why)> parts)
    {
        float total = parts.Sum(p => p.value);
        string why = parts.Where(p => p.value > 0f).OrderByDescending(p => p.value).Select(p => p.why).FirstOrDefault();
        return (total, why);
    }

    private static float AxisSum(Pawn pawn, Dictionary<string, float> weights)
    {
        if (weights.Count == 0 || !PostureContract.Loaded)
        {
            return 0f;
        }
        Dictionary<string, float> values = AxisValues(pawn);
        return weights.Sum(w => values.TryGetValue(w.Key, out float v) ? v * w.Value : 0f);
    }

    private static readonly Dictionary<int, (int tick, Dictionary<string, float> values)> axisCache = new();

    internal static Dictionary<string, float> AxisValues(Pawn pawn)
    {
        int now = Find.TickManager?.TicksGame ?? 0;
        if (axisCache.TryGetValue(pawn.thingIDNumber, out var known) && now - known.tick < GenDate.TicksPerHour && now >= known.tick)
        {
            return known.values;
        }
        var values = new Dictionary<string, float>();
        float[] axes = Temperament.Compute(pawn);
        for (int a = 0; a < axes.Length && a < PostureContract.Axes.Length; a++)
        {
            values[PostureContract.Axes[a]] = axes[a];
        }
        float[] social = SocialStyle.Axes(pawn);
        string[] socialNames = SocialStyle.Config?.Axes ?? Array.Empty<string>();
        for (int s = 0; s < social.Length && s < socialNames.Length; s++)
        {
            values[socialNames[s]] = social[s];
        }
        axisCache[pawn.thingIDNumber] = (now, values);
        return values;
    }

    private static float Keywords(Pawn pawn, AmbitionFamily family)
    {
        float sum = 0f;
        foreach (Trait trait in pawn.story?.traits?.allTraits ?? new List<Trait>())
        {
            if (trait.Suppressed)
            {
                continue;
            }
            string text = ReflectionPrompt.TraitDescription(pawn, trait);
            if (text.NullOrEmpty())
            {
                continue;
            }
            var words = new HashSet<string>(text.ToLowerInvariant().Split(Separators, StringSplitOptions.RemoveEmptyEntries));
            sum += family.Keywords.Where(k => words.Contains(k.Key)).Sum(k => k.Value);
        }
        return sum;
    }

    internal static IEnumerable<WorkTypeDef> WorksFor(Pawn pawn, SkillDef skill)
    {
        return DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(w => w.relevantSkills?.Contains(skill) == true && !pawn.WorkTypeIsDisabled(w) && w.visible);
    }

    private static void Choose(Pawn pawn, PawnMind mind, AmbitionConfig c, int now, int slots)
    {
        var held = new HashSet<string>(Held(mind).Select(a => a.Id));
        var families = new HashSet<string>(Held(mind).Select(a => a.family));
        var cooling = new HashSet<string>(mind.ambitions.Where(a => a.state != MindAmbition.Active && now - a.settled < c.CooldownDays * GenDate.TicksPerDay).Select(a => a.Id));
        List<(string family, string target, string label, float score, string why)> pool = Candidates(pawn, c)
            .Where(x => x.score >= c.MinScore && !held.Contains(x.family + ":" + x.target) && !cooling.Contains(x.family + ":" + x.target)).ToList();
        Rand.PushState(Gen.HashCombineInt(pawn.thingIDNumber, now / GenDate.TicksPerDay));
        try
        {
            for (int i = 0; i < slots && pool.Count > 0; i++)
            {
                List<(string family, string target, string label, float score, string why)> open = pool.Where(x => !families.Contains(x.family)).ToList();
                if (open.Count == 0)
                {
                    break;
                }
                float top = open.Max(x => x.score);
                List<float> weights = open.Select(x => Mathf.Exp((x.score - top) / c.Temperature)).ToList();
                float roll = Rand.Value * weights.Sum();
                int pick = 0;
                for (; pick < open.Count - 1 && roll > weights[pick]; pick++)
                {
                    roll -= weights[pick];
                }
                var chosen = open[pick];
                pool.Remove(chosen);
                families.Add(chosen.family);
                Form(pawn, mind, c, chosen.family, chosen.target, chosen.label, chosen.score, chosen.why, now);
            }
        }
        finally
        {
            Rand.PopState();
        }
    }

    private static void Form(Pawn pawn, PawnMind mind, AmbitionConfig c, string family, string target, string label, float score, string why, int now)
    {
        AmbitionFamily def = c.Families[family];
        var ambition = new MindAmbition { family = family, target = target, label = label, weight = Mathf.Clamp(score, 0.2f, 2f), formed = now, lastGain = now, why = why };
        float current = Metric(pawn, ambition, out bool valid);
        if (!valid)
        {
            return;
        }
        ambition.start = current;
        ambition.goal = family switch
        {
            Mastery or Guardian => Math.Min(def.MaxLevel, Mathf.Floor(current) + def.Levels),
            Bond => def.OpinionTarget,
            Devotion => def.RitualsTarget,
            Comfort => NextStage(pawn, def, current),
            _ => current + 1f,
        };
        if (ambition.goal <= ambition.start)
        {
            return;
        }
        if (family == Comfort)
        {
            ambition.label = RoomStage(def.Stat, ambition.goal);
        }
        mind.ambitions.Add(ambition);
        Tell(pawn, mind, ambition, "Formed", now);
    }

    private static float NextStage(Pawn pawn, AmbitionFamily def, float current)
    {
        RoomStatDef stat = DefDatabase<RoomStatDef>.GetNamedSilentFail(def.Stat);
        if (stat?.scoreStages.NullOrEmpty() != false)
        {
            return current;
        }
        int index = Math.Max(stat.GetScoreStageIndex(current), (int)def.Floor - 1);
        return index + 1 < stat.scoreStages.Count ? stat.scoreStages[index + 1].minScore : current;
    }

    private static string RoomStage(string statName, float score)
    {
        RoomStatDef stat = DefDatabase<RoomStatDef>.GetNamedSilentFail(statName);
        return stat?.GetScoreStage(score)?.label ?? statName;
    }

    internal static float Metric(Pawn pawn, MindAmbition ambition, out bool valid)
    {
        valid = true;
        switch (ambition.family)
        {
            case Mastery:
            case Guardian:
            {
                SkillDef skill = DefDatabase<SkillDef>.GetNamedSilentFail(ambition.target);
                SkillRecord record = skill == null ? null : pawn.skills?.GetSkill(skill);
                valid = record != null && !record.TotallyDisabled;
                return valid ? record.Level + Mathf.Clamp01(record.XpProgressPercent) : 0f;
            }
            case Comfort:
            {
                RoomStatDef stat = DefDatabase<RoomStatDef>.GetNamedSilentFail(ambition.target);
                valid = stat != null;
                Room room = pawn.ownership?.OwnedRoom;
                return valid && room != null && !room.PsychologicallyOutdoors ? room.GetStat(stat) : 0f;
            }
            case Bond:
            {
                Pawn other = int.TryParse(ambition.target, out int id) && pawn.MapHeld != null
                    ? ColonyNeeds.ColonistsOf(pawn.MapHeld).FirstOrDefault(p => p.thingIDNumber == id)
                    : null;
                valid = other != null && !other.Dead && pawn.relations != null;
                return valid ? pawn.relations.OpinionOf(other) : 0f;
            }
            case Devotion:
                valid = ModsConfig.IdeologyActive && pawn.Ideo != null && pawn.Ideo.id.ToString() == ambition.target;
                return ambition.count;
            case Aspiration:
            {
                Aspiration listed = AspirationAdapter.Of(pawn).FirstOrDefault(a => a.Def.defName == ambition.target);
                valid = listed.Def != null;
                return valid && listed.Complete ? 1f : 0f;
            }
        }
        valid = false;
        return 0f;
    }

    private static void Measure(Pawn pawn, PawnMind mind, MindAmbition ambition, AmbitionConfig c, int now)
    {
        if (ambition.family == Devotion)
        {
            Rituals(pawn, ambition);
        }
        float current = Metric(pawn, ambition, out bool valid);
        if (!valid)
        {
            Settle(pawn, mind, ambition, MindAmbition.Abandoned, now, quiet: true);
            return;
        }
        ambition.measured = now;
        float span = Math.Max(0.001f, ambition.goal - ambition.start);
        ambition.progress = Mathf.Clamp01((current - ambition.start) / span);
        if (current >= ambition.goal)
        {
            ambition.progress = 1f;
            Settle(pawn, mind, ambition, MindAmbition.Fulfilled, now, quiet: false);
            return;
        }
        if (ambition.progress > ambition.best + 0.001f)
        {
            bool milestone = Mathf.Floor(ambition.progress * 2f) > Mathf.Floor(ambition.best * 2f);
            ambition.best = ambition.progress;
            ambition.lastGain = now;
            if (milestone)
            {
                Tell(pawn, mind, ambition, "Progress", now);
            }
        }
        else if (ambition.family != Aspiration && now - ambition.lastGain > c.StallDays * GenDate.TicksPerDay)
        {
            Settle(pawn, mind, ambition, MindAmbition.Abandoned, now, quiet: false);
        }
    }

    private static void Rituals(Pawn pawn, MindAmbition ambition)
    {
        List<Thought_Memory> memories = pawn.needs?.mood?.thoughts?.memories?.Memories;
        if (memories == null)
        {
            return;
        }
        int now = Find.TickManager.TicksGame;
        foreach (Thought_Memory memory in memories)
        {
            int gained = now - memory.age;
            if (memory.sourcePrecept is Precept_Ritual && gained > ambition.measured && gained >= ambition.formed)
            {
                ambition.count++;
            }
        }
    }

    private static void Settle(Pawn pawn, PawnMind mind, MindAmbition ambition, string state, int now, bool quiet)
    {
        ambition.state = state;
        ambition.settled = now;
        mind.goals.RemoveAll(g => g.source == Source + ":" + ambition.Id);
        if (!quiet)
        {
            Tell(pawn, mind, ambition, state == MindAmbition.Fulfilled ? "Fulfilled" : "Abandoned", now);
        }
    }

    private static void Tell(Pawn pawn, PawnMind mind, MindAmbition ambition, string stage, int now)
    {
        string what = Describe(ambition);
        string text = Voice.Line("Minds_Ambition" + stage, pawn, pawn.LabelShort, what, (ambition.progress * 100f).ToString("0"));
        string why = ("Minds_AmbitionWhy_" + (ambition.why ?? "none")).Translate().Resolve();
        Chronicle.Add(Chronicle.Ambition, pawn, text, why);
        int importance = stage is "Fulfilled" or "Abandoned" ? Settings().Importance : stage == "Formed" ? 3 : 2;
        NarrativeComponent.Remember(pawn, Source, ("Minds_AmbitionMemory" + stage).Translate(what).Resolve(), importance, null);
        if (stage is "Fulfilled" or "Abandoned")
        {
            Speech.Speak(pawn, ("Minds_AmbitionSay" + stage).Translate(what).Resolve());
        }
    }

    private static AmbitionConfig Settings() => Config ?? new AmbitionConfig();

    internal static string Describe(MindAmbition ambition)
    {
        return ("Minds_Ambition_" + ambition.family).Translate(ambition.label ?? ambition.target).Resolve();
    }

    private static void Goals(Pawn pawn, PawnMind mind, AmbitionConfig c, int now)
    {
        mind.goals.RemoveAll(g => g.source != null && g.source.StartsWith(Source + ":") && !Held(mind).Any(a => g.source == Source + ":" + a.Id));
        foreach (MindAmbition ambition in Held(mind))
        {
            if (ambition.Drive is not (Mastery or Guardian))
            {
                continue;
            }
            SkillDef skill = DefDatabase<SkillDef>.GetNamedSilentFail(ambition.family == Aspiration ? ambition.skill ?? "" : ambition.target)
                ?? (ambition.family == Aspiration ? DriveSkill(pawn, ambition.Drive) : null);
            WorkTypeDef work = skill == null ? null : WorksFor(pawn, skill).OrderByDescending(w => w.relevantSkills.Count == 1 ? 1 : 0).ThenByDescending(w => w.naturalPriority).FirstOrDefault();
            if (work == null)
            {
                continue;
            }
            string source = Source + ":" + ambition.Id;
            MindGoal goal = mind.goals.FirstOrDefault(g => g.source == source);
            if (goal == null)
            {
                goal = new MindGoal { kind = "work", target = work.defName, source = source };
                mind.goals.Add(goal);
            }
            goal.target = work.defName;
            goal.weight = c.GoalWeight * ambition.weight;
            goal.expires = now + c.GoalHours * GenDate.TicksPerHour;
        }
    }

    internal static float Support(Pawn pawn, PawnMind mind, IEnumerable<string> families, string role)
    {
        float total = 0f;
        foreach (MindAmbition ambition in Held(mind))
        {
            string drive = ambition.Drive;
            if (drive == null || !families.Contains(drive))
            {
                continue;
            }
            string skill = ambition.family == Aspiration ? ambition.skill ?? DriveSkill(pawn, drive)?.defName : ambition.target;
            if (drive == Mastery && role != null && (skill == null || !RolesFor(skill).Contains(role)))
            {
                continue;
            }
            total += ambition.weight;
        }
        return total;
    }

    private static SkillDef DriveSkill(Pawn pawn, string drive)
    {
        AmbitionConfig c = Settings();
        if (drive == Guardian && c.Families.TryGetValue(Guardian, out AmbitionFamily guard))
        {
            return guard.Skills.Select(s => DefDatabase<SkillDef>.GetNamedSilentFail(s)).Where(s => s != null && pawn.skills?.GetSkill(s).TotallyDisabled == false)
                .OrderByDescending(s => pawn.skills.GetSkill(s).Level).FirstOrDefault();
        }
        return pawn.skills?.skills.Where(s => !s.TotallyDisabled).OrderByDescending(s => (int)s.passion).ThenByDescending(s => s.Level).FirstOrDefault()?.def;
    }

    private static readonly Dictionary<string, HashSet<string>> skillRoles = new();

    internal static HashSet<string> RolesFor(string skillName)
    {
        if (skillRoles.TryGetValue(skillName, out HashSet<string> roles))
        {
            return roles;
        }
        roles = new HashSet<string>();
        SkillDef skill = DefDatabase<SkillDef>.GetNamedSilentFail(skillName);
        if (skill != null)
        {
            foreach (RecipeDef recipe in DefDatabase<RecipeDef>.AllDefsListForReading.Where(r => r.workSkill == skill))
            {
                foreach (ThingDef user in recipe.AllRecipeUsers ?? Enumerable.Empty<ThingDef>())
                {
                    if (user.building?.workTableRoomRole != null)
                    {
                        roles.Add(user.building.workTableRoomRole.defName);
                    }
                }
            }
        }
        skillRoles[skillName] = roles;
        return roles;
    }

    internal static float ConcernBonus(Pawn pawn, string kind)
    {
        AmbitionConfig c = Config;
        if (c == null || c.TemperamentConcerns.Count == 0 || !PostureContract.Loaded)
        {
            return 0f;
        }
        Dictionary<string, float> values = AxisValues(pawn);
        float bonus = 0f;
        foreach ((string axis, Dictionary<string, float> kinds) in c.TemperamentConcerns)
        {
            if (kinds.TryGetValue(kind, out float weight) && values.TryGetValue(axis, out float value))
            {
                bonus += value * weight;
            }
        }
        return bonus;
    }

    internal static string Summary(PawnMind mind)
    {
        List<string> lines = Held(mind).Select(a => a.progress * 100f < 0.5f ? Describe(a) : "Minds_AmbitionSummary".Translate(Describe(a), (a.progress * 100f).ToString("0")).Resolve()).ToList();
        return lines.Count == 0 ? null : string.Join("; ", lines);
    }
}
