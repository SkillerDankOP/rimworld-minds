using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI.Group;
using WaylithMinds.Narrative;

namespace WaylithMinds.Society;

internal static class VisitMath
{
    internal static float Stay(float verdict, VisitorWeights w) => Groups.Clamp((float)Math.Exp(w.StayScale * verdict), w.StayMin, w.StayMax);

    internal static float Gift(float verdict, VisitorWeights w) => Groups.Clamp((float)Math.Exp(w.GiftScale * verdict), w.GiftMin, w.GiftMax);

    internal static int Goodwill(float verdict, VisitorWeights w) => Math.Clamp((int)Math.Round(w.GoodwillPerPoint * verdict, MidpointRounding.AwayFromZero), w.GoodwillMin, w.GoodwillMax);

    internal static float Price(float verdict, VisitorWeights w) => Groups.Clamp(w.PricePerPoint * verdict, w.PriceMin, w.PriceMax);
}

internal static class Visitors
{
    internal const string VisitKind = "visit";
    private static readonly AccessTools.FieldRef<Trigger_TicksPassed, int> Duration = AccessTools.FieldRefAccess<Trigger_TicksPassed, int>("duration");

    internal static VisitorWeights Weights => SocietyConfig.Current?.Visitors;

    internal static bool Visiting(Pawn pawn, out Faction host)
    {
        host = pawn.MapHeld?.ParentFaction;
        return host != null && pawn.Faction != null && pawn.Faction != host && !pawn.IsPrisoner && !pawn.IsSlave && !pawn.HostileTo(host);
    }

    internal static bool Hosted(Lord lord) => lord?.faction != null && lord.Map?.ParentFaction is { } host && lord.faction != host && !lord.faction.HostileTo(host)
        && lord.LordJob is LordJob_VisitColony or LordJob_TradeWithColony;

    internal static void Sense(Pawn pawn, PawnMind mind, int now)
    {
        VisitorWeights w = Weights;
        if (w == null || !pawn.Spawned || !Visiting(pawn, out Faction host))
        {
            return;
        }
        string colony = host.Name;
        if (pawn.needs?.food is { } food && food.CurCategory >= HungerCategory.Hungry)
        {
            Felt(pawn, mind, VisitorWeights.Hungry, colony, null, w);
        }
        if (pawn.needs?.mood is { } mood && mood.CurLevel >= w.Senses[VisitorWeights.Welcome].Threshold)
        {
            Felt(pawn, mind, VisitorWeights.Welcome, colony, null, w);
        }
        float beauty = BeautyUtility.AverageBeautyPerceptible(pawn.Position, pawn.Map);
        if (beauty <= w.Senses[VisitorWeights.Squalor].Threshold)
        {
            Felt(pawn, mind, VisitorWeights.Squalor, colony, null, w);
        }
        else if (beauty >= w.Senses[VisitorWeights.Pleasant].Threshold)
        {
            Felt(pawn, mind, VisitorWeights.Pleasant, colony, null, w);
        }
        VisitSense cruelty = w.Senses[VisitorWeights.Cruelty];
        Pawn wretched = pawn.Map.mapPawns.PrisonersOfColonySpawned.Concat(pawn.Map.mapPawns.SlavesOfColonySpawned)
            .Where(c => c.Position.InHorDistOf(pawn.Position, cruelty.Radius))
            .FirstOrDefault(c => c.health.summaryHealth.SummaryHealthPercent <= cruelty.Threshold || c.needs?.food?.CurCategory == HungerCategory.Starving);
        if (wretched != null && host == Faction.OfPlayer)
        {
            Felt(pawn, mind, VisitorWeights.Cruelty, colony, wretched, w);
        }
    }

    private static void Felt(Pawn pawn, PawnMind mind, string sense, string colony, Pawn other, VisitorWeights w)
    {
        string kind = VisitorWeights.KindPrefix + sense;
        int since = Math.Max(0, mind.arrived);
        if (mind.memories.Any(m => m.kind == kind && m.tick >= since))
        {
            return;
        }
        VisitSense felt = w.Senses[sense];
        string text = felt.Memory.Replace("{colony}", colony).Replace("{captive}", other?.LabelShort ?? "");
        NarrativeComponent.Remember(pawn, kind, text, felt.Importance, other);
        NarrativeComponent.Count("visit_sense:" + sense);
    }

    internal static float Verdict(Lord lord, out MindBelief strongest)
    {
        strongest = null;
        VisitorWeights w = Weights;
        Faction host = lord.Map?.ParentFaction;
        NarrativeComponent component = NarrativeComponent.Instance;
        if (w == null || host == null || component == null)
        {
            return 0f;
        }
        float sum = 0f;
        int count = 0;
        float best = 0f;
        foreach (Pawn pawn in lord.ownedPawns)
        {
            PawnMind mind = Groups.Member(pawn) ? component.MindOf(pawn.thingIDNumber) : null;
            if (mind == null)
            {
                continue;
            }
            sum += Regard.Of(mind, host, w.Verdict, out MindBelief belief);
            count++;
            if (belief != null && Mathf.Abs(belief.confidence * w.Verdict[belief.word]) > Mathf.Abs(best))
            {
                best = belief.confidence * w.Verdict[belief.word];
                strongest = belief;
            }
        }
        return count == 0 ? 0f : sum / count;
    }

    internal static string Why(float verdict, MindBelief strongest)
    {
        string signed = Values.Signed(verdict);
        return strongest == null ? "Minds_VisitVerdictNone".Translate(signed).Resolve()
            : "Minds_VisitVerdict".Translate(signed, strongest.word, strongest.confidence.ToString("0.00", CultureInfo.InvariantCulture), strongest.source ?? "").Resolve();
    }

    internal static Trigger_TicksPassed StayTrigger(Lord lord)
    {
        foreach (Transition transition in lord.Graph?.transitions ?? new List<Transition>())
        {
            if (transition.preActions.Any(a => a is TransitionAction_CheckGiveGift))
            {
                return transition.triggers.OfType<Trigger_TicksPassed>().FirstOrDefault();
            }
        }
        return null;
    }

    internal static void Stay(Lord lord, SocietyComponent state)
    {
        VisitorWeights w = Weights;
        Trigger_TicksPassed trigger = w == null ? null : StayTrigger(lord);
        if (trigger == null)
        {
            return;
        }
        GroupVisit visit = state.VisitOf(lord);
        ref int duration = ref Duration(trigger);
        if (duration != visit.set)
        {
            visit.baseTicks = duration;
        }
        float verdict = Verdict(lord, out MindBelief strongest);
        visit.verdict = verdict;
        visit.set = Mathf.RoundToInt(visit.baseTicks * VisitMath.Stay(verdict, w));
        duration = visit.set;
        visit.why = Why(verdict, strongest);
    }

    internal static bool Leaving(Transition trans)
    {
        Lord lord = trans.target?.lord;
        VisitorWeights w = Weights;
        SocietyComponent state = SocietyComponent.Instance;
        if (w == null || state == null || !Hosted(lord))
        {
            return false;
        }
        float verdict = Verdict(lord, out MindBelief strongest);
        string why = Why(verdict, strongest);
        Faction host = lord.Map.ParentFaction;
        float chance = Mathf.Clamp01(VisitorGiftForPlayerUtility.ChanceToLeaveGift(lord.faction, trans.Map) * VisitMath.Gift(verdict, w));
        bool gift = DebugSettings.instantVisitorsGift || (lord.numPawnsLostViolently == 0 && Rand.Chance(chance));
        if (gift)
        {
            VisitorGiftForPlayerUtility.GiveRandomGift(lord.ownedPawns, lord.faction);
        }
        int goodwill = VisitMath.Goodwill(verdict, w);
        int before = lord.faction.GoodwillWith(host);
        if (goodwill != 0)
        {
            lord.faction.TryAffectGoodwillWith(host, goodwill);
        }
        GroupVisit visit = state.VisitOf(lord);
        visit.left = Find.TickManager.TicksGame;
        visit.verdict = verdict;
        visit.goodwill = lord.faction.GoodwillWith(host) - before;
        visit.gift = gift;
        visit.why = why;
        state.Left(visit);
        Pawn leader = Groups.Leader(lord);
        Record.Write(leader, VisitKind, "Minds_DoVisitLeft".Translate(host.Name, Values.Signed(verdict), visit.goodwill.ToString("+0;-0;0", CultureInfo.InvariantCulture),
            (chance * 100f).ToString("0", CultureInfo.InvariantCulture), gift ? "Minds_VisitGift".Translate().Resolve() : "Minds_VisitNoGift".Translate().Resolve()).Resolve(), why, true);
        NarrativeComponent.Count("visit_left:" + (verdict > 0f ? "pleased" : verdict < 0f ? "displeased" : "neutral"));
        return true;
    }

    internal static void SendHome(Lord lord)
    {
        Trigger_TicksPassed trigger = StayTrigger(lord) ?? throw new InvalidOperationException($"lord {lord.loadID} has no stay to end");
        Duration(trigger) = 0;
    }

    internal static Dictionary<string, object> Report(Lord lord)
    {
        Trigger_TicksPassed trigger = StayTrigger(lord);
        GroupVisit visit = SocietyComponent.Instance?.VisitOf(lord);
        float verdict = Verdict(lord, out MindBelief strongest);
        return new Dictionary<string, object>
        {
            ["lord"] = lord.loadID,
            ["faction"] = lord.faction?.Name,
            ["job"] = lord.LordJob?.GetType().Name,
            ["leader"] = Groups.Leader(lord)?.thingIDNumber,
            ["members"] = lord.ownedPawns.Select(p => p.thingIDNumber).ToList(),
            ["verdict"] = Math.Round(verdict, 3),
            ["why"] = Why(verdict, strongest),
            ["stay_base"] = visit?.baseTicks,
            ["stay_set"] = trigger == null ? null : Duration(trigger),
            ["stay_left"] = trigger?.TicksLeft,
            ["greeting"] = visit?.greetingTick >= 0 ? new Dictionary<string, object>
            {
                ["tick"] = visit.greetingTick, ["host"] = visit.greetingHost, ["guest"] = visit.greetingGuest,
                ["interaction"] = visit.greetingInteraction, ["proactive"] = visit.greetingProactive,
            } : null,
            ["trade"] = visit?.tradeTick >= 0 ? new Dictionary<string, object>
            {
                ["tick"] = visit.tradeTick, ["actor"] = visit.tradeActor, ["sold_corn"] = visit.tradeSold,
                ["bought"] = visit.tradeBought, ["product"] = visit.tradeProduct, ["change"] = visit.tradeChange,
            } : null,
            ["price_offset"] = Math.Round(Weights == null ? 0f : VisitMath.Price(verdict, Weights), 4),
        };
    }

    internal static float PriceOffset(Pawn trader)
    {
        VisitorWeights w = Weights;
        Lord lord = trader?.GetLord();
        if (w == null || lord == null || !Hosted(lord))
        {
            return 0f;
        }
        return VisitMath.Price(Verdict(lord, out _), w);
    }
}

[HarmonyPatch(typeof(TransitionAction_CheckGiveGift), nameof(TransitionAction_CheckGiveGift.DoAction))]
internal static class VisitorLeavingPatch
{
    private static bool Prefix(Transition trans)
    {
        try
        {
            return !Visitors.Leaving(trans);
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} visitor leaving hook failed, the game's own gift roll runs: {e}", 0x50c201);
            return true;
        }
    }
}

[HarmonyPatch(typeof(Pawn), nameof(Pawn.TradePriceImprovementOffsetForPlayer), MethodType.Getter)]
internal static class TraderPricePatch
{
    private static void Postfix(Pawn __instance, ref float __result)
    {
        try
        {
            __result += Visitors.PriceOffset(__instance);
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} trader price hook failed: {e}", 0x50c202);
        }
    }
}
