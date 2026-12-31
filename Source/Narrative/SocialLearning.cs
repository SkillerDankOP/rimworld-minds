using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;

namespace WaylithMinds.Narrative;

public class MindSocialEntry : IExposable
{
    public int other = -1;
    public string name;
    public int count;
    public float mean;
    public int tick;

    public void ExposeData()
    {
        Scribe_Values.Look(ref other, "other", -1);
        Scribe_Values.Look(ref name, "name");
        Scribe_Values.Look(ref count, "count");
        Scribe_Values.Look(ref mean, "mean");
        Scribe_Values.Look(ref tick, "tick");
    }
}

public class MindSocial : IExposable
{
    public List<MindSocialEntry> entries = new();

    internal MindSocialEntry Find(int other)
    {
        return entries.FirstOrDefault(e => e.other == other);
    }

    internal float Value(int other)
    {
        MindSocialEntry found = Find(other);
        return (found?.mean ?? 0f) + SocialLearning.Config.Optimism / (float)Math.Sqrt((found?.count ?? 0) + 1);
    }

    internal void Observe(Pawn other, float score, int now)
    {
        MindSocialEntry found = Find(other.thingIDNumber);
        if (found == null)
        {
            found = new MindSocialEntry { other = other.thingIDNumber };
            entries.Add(found);
        }
        found.name = other.LabelShort;
        found.count++;
        found.mean += (score - found.mean) / found.count;
        found.tick = now;
        int cap = SocialLearning.Config.Entries;
        while (entries.Count > cap)
        {
            entries.Remove(entries.OrderBy(e => e.count).ThenBy(e => e.tick).First());
        }
    }

    internal IEnumerable<MindSocialEntry> Rated(bool likes, int shown)
    {
        float threshold = SocialLearning.Config.Threshold;
        return entries
            .Where(e => e.count >= SocialLearning.Config.MinSamples)
            .Where(e => likes ? e.mean > threshold : e.mean < -threshold)
            .OrderByDescending(e => likes ? e.mean : -e.mean)
            .Take(shown);
    }

    internal List<Dictionary<string, object>> Rows()
    {
        return entries.OrderByDescending(e => e.count).ThenByDescending(e => e.mean).Select(e => new Dictionary<string, object>
        {
            ["id"] = e.other,
            ["name"] = e.name,
            ["count"] = e.count,
            ["mean"] = Math.Round(e.mean, 3),
        }).ToList();
    }

    public void ExposeData()
    {
        Scribe_Collections.Look(ref entries, "entries", LookMode.Deep);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            entries ??= new List<MindSocialEntry>();
            entries.RemoveAll(e => e == null || e.other < 0);
        }
    }
}

internal sealed class SocialConfig
{
    internal float Optimism;
    internal float Temperature;
    internal float Floor;
    internal float FightPenalty;
    internal float Threshold;
    internal int MinSamples;
    internal int Shown;
    internal int Entries;
}

internal static class SocialLearning
{
    private static readonly object loadLock = new();
    private static SocialConfig config;
    private static PawnMind pickMind;
    private static Pawn pickPawn;
    private static float pickMax;
    private static bool pickActive;
    private static readonly Dictionary<(Pawn, InteractionDef), bool> refusals = new();
    private static Pawn fightA;
    private static Pawn fightB;
    private static int fightTick = -1;

    internal static SocialConfig Config => Volatile.Read(ref config) ?? LoadOnce();

    private static SocialConfig LoadOnce()
    {
        lock (loadLock)
        {
            if (config == null)
            {
                Volatile.Write(ref config, Load(Path.Combine(MindsMod.RootDir, "Minds", NarrativeConfig.FileName)));
            }
            return config;
        }
    }

    private static SocialConfig Load(string path)
    {
        JsonObject root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException($"{path} is not a JSON object");
        if ((string)root["format"] != NarrativeConfig.Format || root["social"] is not JsonObject social)
        {
            throw new InvalidDataException($"{path} is not a {NarrativeConfig.Format} file with a social block");
        }
        JsonNode Need(string key)
        {
            return social[key] ?? throw new InvalidDataException($"{path}: social needs {key}");
        }
        var loaded = new SocialConfig
        {
            Optimism = (float)Need("optimism"),
            Temperature = (float)Need("temperature"),
            Floor = (float)Need("floor"),
            FightPenalty = (float)Need("fight_penalty"),
            Threshold = (float)Need("threshold"),
            MinSamples = (int)Need("min_samples"),
            Shown = (int)Need("shown"),
            Entries = (int)Need("entries"),
        };
        if (loaded.Optimism < 0f || loaded.Temperature <= 0f || loaded.Floor <= 0f || loaded.Floor > 1f || loaded.FightPenalty < 0f || loaded.MinSamples < 1 || loaded.Shown < 1 || loaded.Entries < 1)
        {
            throw new InvalidDataException($"{path}: social needs an optimism of 0 or more, a temperature above 0, a floor in (0, 1], a fight penalty of 0 or more and counts of 1 or more");
        }
        return loaded;
    }

    internal static void PreparePick(Pawn pawn)
    {
        ClearPick();
        NarrativeComponent component = NarrativeComponent.Instance;
        if (component == null || pawn?.Map == null || pawn.Faction == null)
        {
            return;
        }
        PawnMind mind = component.MindOf(pawn.thingIDNumber);
        if (mind == null || (mind.social.entries.Count == 0 && mind.beliefs.Count == 0 && !mind.goals.Any(g => g.targetId >= 0)))
        {
            return;
        }
        float max = float.NegativeInfinity;
        foreach (Pawn candidate in pawn.Map.mapPawns.SpawnedPawnsInFaction(pawn.Faction))
        {
            if (candidate == pawn || pawn.HostileTo(candidate) || !pawn.interactions.CanInteractNowWith(candidate) || !SocialInteractionUtility.CanReceiveRandomInteraction(candidate))
            {
                continue;
            }
            max = Math.Max(max, Value(mind, candidate));
        }
        if (float.IsNegativeInfinity(max))
        {
            return;
        }
        pickMind = mind;
        pickPawn = pawn;
        pickMax = max;
        pickActive = true;
    }

    internal static void ClearPick()
    {
        pickActive = false;
        refusals.Clear();
        pickMind = null;
        pickPawn = null;
        pickMax = 0f;
    }

    internal static bool Refuses(Pawn pawn, Pawn recipient, InteractionDef def = null)
    {
        if (!pickActive || pickMind == null || pawn != pickPawn)
        {
            return false;
        }
        var key = (recipient, def);
        if (refusals.TryGetValue(key, out bool refused))
        {
            NarrativeComponent.Count("social_pick_reused");
            return refused;
        }
        refused = RollRefusal(pawn, recipient, def);
        refusals[key] = refused;
        return refused;
    }

    private static bool RollRefusal(Pawn pawn, Pawn recipient, InteractionDef def)
    {
        float value = Value(pickMind, recipient);
        float weight = Math.Max((float)Math.Exp((value - pickMax) / Config.Temperature), Config.Floor);
        if (weight >= 1f || Rand.Chance(weight))
        {
            return KindRefuses(pawn, recipient, def);
        }
        NarrativeComponent.Count(Beliefs.Regard(pickMind, recipient.thingIDNumber, Beliefs.Social, out _) < 0f ? "social_bias_belief" : "social_bias");
        return true;
    }

    internal static float Value(PawnMind mind, Pawn candidate)
    {
        return mind.social.Value(candidate.thingIDNumber) + Beliefs.Regard(mind, candidate.thingIDNumber, Beliefs.Social, out _)
            + InnerLife.Favour(mind, candidate.thingIDNumber, Find.TickManager.TicksGame);
    }

    private static bool KindRefuses(Pawn pawn, Pawn recipient, InteractionDef def)
    {
        float belief = Beliefs.KindFactor(pawn, recipient, def);
        float factor = SocialStyle.KindFactor(pawn, def) * belief;
        if (factor >= 1f || Rand.Chance(factor))
        {
            return false;
        }
        NarrativeComponent.Count(belief < 1f ? "social_kind_belief" : "social_kind_bias");
        return true;
    }

    internal static void FightStarted(Pawn one, Pawn other)
    {
        fightA = one;
        fightB = other;
        fightTick = Find.TickManager.TicksGame;
    }

    internal static void Outcome(Pawn initiator, Pawn recipient, InteractionDef def)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        if (component == null || initiator == null || recipient == null || def == null || initiator == recipient)
        {
            return;
        }
        if (!initiator.RaceProps.Humanlike || !recipient.RaceProps.Humanlike || initiator.Dead || recipient.Dead)
        {
            return;
        }
        int now = Find.TickManager.TicksGame;
        float penalty = FightHere(initiator, recipient, now) ? Config.FightPenalty : 0f;
        Record(component, initiator, recipient, Offset(def.initiatorThought) - penalty, now);
        Record(component, recipient, initiator, Offset(def.recipientThought) - penalty, now);
    }

    private static void Record(NarrativeComponent component, Pawn me, Pawn other, float score, int now)
    {
        PawnMind mind = component.MindOf(me, true);
        if (mind == null)
        {
            return;
        }
        mind.name = me.LabelShort;
        mind.social.Observe(other, score, now);
        NarrativeComponent.Count("social_sample");
    }

    private static bool FightHere(Pawn one, Pawn other, int now)
    {
        return fightTick == now && ((fightA == one && fightB == other) || (fightA == other && fightB == one));
    }

    private static float Offset(ThoughtDef thought)
    {
        ThoughtStage stage = thought?.stages?.FirstOrDefault(s => s != null);
        return stage?.baseOpinionOffset ?? 0f;
    }
}

[HarmonyPatch(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.TryInteractWith))]
internal static class SocialOutcomePatch
{
    private static void Postfix(Pawn ___pawn, Pawn recipient, InteractionDef intDef, bool __result)
    {
        if (!__result)
        {
            return;
        }
        try
        {
            SocialLearning.Outcome(___pawn, recipient, intDef);
        }
        catch (Exception e)
        {
            EventHooks.Fail("social outcome", 0x4d1e21, e);
        }
    }
}

[HarmonyPatch(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.StartSocialFight))]
internal static class SocialFightStartPatch
{
    private static void Postfix(Pawn ___pawn, Pawn otherPawn)
    {
        try
        {
            SocialLearning.FightStarted(___pawn, otherPawn);
        }
        catch (Exception e)
        {
            EventHooks.Fail("social fight", 0x4d1e22, e);
        }
    }
}

[HarmonyPatch(typeof(Pawn_InteractionsTracker), "TryInteractRandomly")]
internal static class SocialPickPatch
{
    private static void Prefix(Pawn ___pawn)
    {
        try
        {
            SocialLearning.PreparePick(___pawn);
        }
        catch (Exception e)
        {
            SocialLearning.ClearPick();
            EventHooks.Fail("social pick", 0x4d1e23, e);
        }
    }

    private static void Finalizer()
    {
        SocialLearning.ClearPick();
    }
}

[HarmonyPatch(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.CanInteractNowWith))]
internal static class SocialBiasPatch
{
    private static void Postfix(Pawn ___pawn, Pawn recipient, InteractionDef interactionDef, ref bool __result)
    {
        if (!__result || recipient == null)
        {
            return;
        }
        try
        {
            if (SocialLearning.Refuses(___pawn, recipient, interactionDef))
            {
                __result = false;
            }
        }
        catch (Exception e)
        {
            EventHooks.Fail("social bias", 0x4d1e24, e);
        }
    }
}
