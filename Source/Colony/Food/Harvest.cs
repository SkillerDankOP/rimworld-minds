using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal static class HarvestDelivery
{
    private const string Retry = "urgent_harvest";
    private const int RestBetweenBatches = 3 * GenDate.TicksPerHour;

    internal static void Watch(ColonyMindComponent state, List<Pawn> colonists, int now)
    {
        Map map = state.map;
        if (colonists.Any(p => Reaping(p.CurJob) || p.jobs?.jobQueue.Any(q => Reaping(q.job)) == true))
        {
            return;
        }
        float stockDays = state.View(now).Food.StockDays;
        if (stockDays >= PlannerWeights.Supply.UrgentFoodDays)
        {
            return;
        }
        WorkTypeDef growing = WorkTypeDefOf.Growing;
        var candidates = PawnPick.Ranked(colonists, growing).Where(p => CanTakeBatch(state, p, growing, now))
            .OrderByDescending(Deliberation.Idle).ToList();
        if (candidates.Count == 0)
        {
            return;
        }
        Func<IntVec3, bool> hostile = SupplyPlanner.HostileGround(map);
        foreach (Pawn pawn in candidates)
        {
            (WorkGiver_GrowerHarvest giver, Plant crop) = NativeTargets(pawn).Where(pair => Safe(pawn, pair.crop, hostile))
                .OrderBy(pair => pair.crop.Position.DistanceToSquared(pawn.Position)).FirstOrDefault();
            if (crop == null || giver.JobOnCell(pawn, crop.Position) is not Job job || job.targetQueueA == null)
            {
                continue;
            }
            job.targetQueueA.RemoveAll(t => t.Thing is not Plant plant || !CultivatedFood(plant) || !Safe(pawn, plant, hostile));
            if (job.targetQueueA.Count == 0)
            {
                continue;
            }
            int count = job.targetQueueA.Count;
            job.workGiverDef = giver.def;
            pawn.jobs.StartJob(job, JobCondition.InterruptOptional, resumeCurJobAfterwards: true,
                tag: JobTag.Misc, preToilReservationsCanFail: true);
            if (pawn.CurJob != job && !pawn.jobs.jobQueue.Any(q => q.job == job))
            {
                continue;
            }
            state.cooldowns.Mark(Retry, now, pawn.thingIDNumber);
            DecisionRecord.Write(pawn, Concerns.Food, "Minds_DoRipeHarvest".Translate(count).Resolve(),
                "Minds_RipeHarvestReason".Translate(ConcernEvaluator.Number(stockDays)).Resolve());
            return;
        }
    }

    internal static bool RecentlyDispatched(Pawn pawn, int now) => ColonyMindComponent.For(pawn.Map) is ColonyMindComponent state
        && !state.cooldowns.Ready(Retry, now, RestBetweenBatches, pawn.thingIDNumber);

    private static bool CanTakeBatch(ColonyMindComponent state, Pawn pawn, WorkTypeDef growing, int now)
    {
        if (!CapabilityPlanner.CanInterrupt(pawn) || pawn.IsCarrying() || HealthAIUtility.ShouldSeekMedicalRest(pawn)
            || pawn.workSettings.GetPriority(growing) == 0
            || !state.cooldowns.Ready(Retry, now, RestBetweenBatches, pawn.thingIDNumber)
            || state.workAssignments.Any(r => r.Active && r.Actor == pawn.thingIDNumber) || CapabilityPlanner.Holds(state, pawn)
            || state.claims.Any(c => c.pawnId == pawn.thingIDNumber && c.until > now)
            || CapacityPlanner.Active(state).Any(e => e.decision.Actor == pawn.thingIDNumber
                || e.attempt.Capacity.WorkLeases.Any(l => l.Pawn == pawn.thingIDNumber)))
        {
            return false;
        }
        Job job = pawn.CurJob;
        WorkTypeDef work = job?.workGiverDef?.workType;
        bool interruptible = job == null || !job.def.forceCompleteBeforeNextJob
            && (job.def.isIdle || work == WorkTypeDefOf.Construction || work == WorkTypeDefOf.Cleaning
                || work == WorkTypeDefOf.Hauling && (job.targetA.Thing is not Thing item || !ColonyNeeds.IsFood(item.def)));
        PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn, false);
        return interruptible && Priorities.Peek(pawn, mind, growing, now)
            && !mind.tasks.Any(t => t.Open(now) && t.restore >= 0 && t.work == work?.defName);
    }

    internal static List<(WorkGiver_GrowerHarvest giver, Plant crop)> NativeTargets(Pawn pawn)
    {
        Map map = pawn.Map;
        var targets = new List<(WorkGiver_GrowerHarvest giver, Plant crop)>();
        foreach (WorkGiver_GrowerHarvest giver in WorkTypeDefOf.Growing.workGiversByPriority
            .Select(d => d.Worker).OfType<WorkGiver_GrowerHarvest>())
        {
            if (giver.ShouldSkip(pawn) || giver.MissingRequiredCapacity(pawn) != null)
            {
                continue;
            }
            foreach (IntVec3 cell in giver.PotentialWorkCellsGlobal(pawn))
            {
                if (cell.GetPlant(map) is Plant crop && CultivatedFood(crop) && !crop.IsForbidden(pawn)
                    && pawn.CanReach(crop, giver.PathEndMode, pawn.NormalMaxDanger()) && giver.HasJobOnCell(pawn, cell))
                {
                    targets.Add((giver, crop));
                }
            }
        }
        return targets;
    }

    private static bool CultivatedFood(Plant plant) => plant.Spawned && plant.def.plant?.harvestedThingDef is ThingDef product
        && ColonyNeeds.IsFood(product) && plant.Position.GetPlantToGrowSettable(plant.Map)?.GetPlantDefToGrow() == plant.def;

    private static bool Reaping(Job job) => job != null && (job.def == JobDefOf.Harvest || job.def == JobDefOf.HarvestDesignated)
        && (job.targetA.Thing is Plant plant && CultivatedFood(plant)
            || job.targetQueueA?.Any(t => t.Thing is Plant queued && CultivatedFood(queued)) == true);

    private static bool Safe(Pawn pawn, Plant plant, Func<IntVec3, bool> hostile)
    {
        Map map = pawn.Map;
        return plant.LifeStage == PlantLifeStage.Mature && plant.CanYieldNow() && !plant.IsBurning() && !plant.IsForbidden(pawn)
            && map.designationManager.DesignationOn(plant, DesignationDefOf.CutPlant) == null
            && !plant.Position.Fogged(map) && !hostile(plant.Position)
            && (!plant.Position.UsesOutdoorTemperature(map) || StoresHaul.Outdoors(pawn, map))
            && pawn.CanReach(plant, PathEndMode.Touch, Danger.Some);
    }
}
