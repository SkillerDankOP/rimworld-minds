using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal static class StoresHaul
{
    internal static float HaulDemand(Map map)
    {
        StoresConfig config = StoresConfig.Current;
        if (config == null || map == null) return 0f;
        if (!ColonyNeeds.ColonistsOf(map).All(p => Outdoors(p, map))) return 0f;
        StoreSurvey survey = StoreSurveys.Of(map, Find.TickManager.TicksGame);
        float backlog = CrisisPlanner.Crisis(map) == null ? survey.Waiting / (float)config.Haul.CountScale : 0f;
        return config.Haul.Demand * Math.Min(1f, survey.WaitingLoss / config.Haul.LossScale + backlog);
    }

    internal static bool Outdoors(Pawn pawn, Map map) => pawn.SafeTemperatureRange().Includes(map.mapTemperature.OutdoorTemp)
        && pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Heatstroke) == null && pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Hypothermia) == null;

    internal static void Pass(ColonyMindComponent state, List<Pawn> colonists, int now)
    {
        Map map = state.map;
        StoresConfig config = StoresConfig.Current;
        StoreSurvey survey = StoreSurveys.Of(map, now);
        Func<IntVec3, bool> held = SupplyPlanner.HostileGround(map);
        List<Thing> claimed = survey.ForbiddenGoods.Where(t => t.Spawned && t.IsForbidden(Faction.OfPlayer) && !held(t.Position) && !t.Position.Fogged(map)).ToList();
        claimed.RemoveAll(t => !SupplyPlanner.TryReclaim(t));
        var queued = new List<Thing>();
        float lossQueued = 0f;
        var busy = new HashSet<Pawn>();
        foreach ((Thing thing, float loss) in survey.WaitingGoods.Where(w => w.loss >= config.Haul.PromptLoss && w.thing.Spawned && !w.thing.IsForbidden(Faction.OfPlayer)
            && state.cooldowns.Ready(Cooldowns.StoresHaul, now, config.Haul.RetryTicks, w.thing.thingIDNumber)).OrderByDescending(w => w.loss).ThenBy(w => w.thing.thingIDNumber))
        {
            if (queued.Count >= config.Haul.Prompts) break;
            Pawn hauler = PawnPick.Ranked(colonists, WorkTypeDefOf.Hauling, thing.Position).FirstOrDefault(p => !busy.Contains(p) && p.Spawned && p.Awake() && Outdoors(p, map) && p.jobs.jobQueue.Count == 0
                && p.CurJob?.def != JobDefOf.HaulToCell && p.CanReserveAndReach(thing, PathEndMode.ClosestTouch, Danger.Some));
            if (hauler == null) break;
            Job job = HaulAIUtility.HaulToStorageJob(hauler, thing, false);
            if (job == null) continue;
            hauler.jobs.jobQueue.EnqueueLast(job, JobTag.Misc);
            state.cooldowns.Mark(Cooldowns.StoresHaul, now, thing.thingIDNumber);
            busy.Add(hauler);
            queued.Add(thing);
            lossQueued += loss;
        }
        if (claimed.Count == 0 && queued.Count == 0) return;
        Pawn actor = busy.FirstOrDefault() ?? PawnPick.Best(colonists, WorkTypeDefOf.Hauling, BuildPlanner.Anchor(map));
        if (actor == null) return;
        StoresLedger.Fire(map, "haul", queued.Count);
        StoresLedger.Fire(map, "claim", claimed.Count);
        if (queued.Count > 0)
            DecisionRecord.Write(actor, "stores", "Minds_DoStoresHaul".Translate(queued.Count, lossQueued.ToString("0.0"), queued[0].LabelShort).Resolve(),
                "Minds_StoresHaulWhy".Translate(survey.Waiting, survey.WaitingLoss.ToString("0.0")).Resolve());
        if (claimed.Count > 0)
            DecisionRecord.Write(actor, "stores", "Minds_DoClaim".Translate(claimed.Count).Resolve(), "Minds_StoresClaimWhy".Translate(claimed[0].LabelShort).Resolve());
    }
}
