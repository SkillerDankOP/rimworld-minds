using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class WorkOpportunityLimits
{
    public int ScanIntervalTicks { get; set; }
    public int LeaseTicks { get; set; }
    public int MaxGivers { get; set; }
    public int MaxThings { get; set; }
    public int MaxTargets { get; set; }
    public int MaxCells { get; set; }
    public int MaxRecords { get; set; }
    public int AllocationTicks { get; set; }
    public int AllocationChecks { get; set; }
    public int AllocationRows { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => ScanIntervalTicks > 0 && LeaseTicks > 0 && MaxGivers > 0 && MaxThings > 0 && MaxTargets > 0 && MaxCells > 0 && MaxRecords > 0
        && AllocationTicks > 0 && AllocationChecks > 0 && AllocationRows > 0;
}

internal sealed class WorkAssignment
{
    public int Actor { get; set; }
    public int Cursor { get; set; }
    public int NextScan { get; set; }
    public bool Active { get; set; }
    public string Work { get; set; }
    public string Giver { get; set; }
    public string Phase { get; set; } = "probing";
    public int Before { get; set; }
    public int Set { get; set; }
    public int Issued { get; set; }
    public int Until { get; set; }
    public int Job { get; set; } = -1;
    public int? Target { get; set; }
    public int Completed { get; set; }
    public int Interrupted { get; set; }
    public string LastResult { get; set; }
    public int LastEndedJob { get; set; } = -1;
    public string LastGiver { get; set; }
    public int? LastTarget { get; set; }
    public string Reason { get; set; }
    public bool Truncated { get; set; }
    public Dictionary<string, int> Offsets { get; set; } = new();
    public OutcomeForecast Forecast { get; set; }
    public OutcomeLabel Outcome { get; set; }
    public List<WorkLease> Allocations { get; set; } = new();
}

internal static class WorkOpportunities
{
    private static WorkOpportunityLimits Limits => ColonyDecisionContract.Current.WorkOpportunities;
    private static readonly Func<JobGiver_Work, Pawn, WorkGiver, bool> CanUse = AccessTools.MethodDelegate<Func<JobGiver_Work, Pawn, WorkGiver, bool>>(
        AccessTools.Method(typeof(JobGiver_Work), "PawnCanUseWorkGiver"));
    private static readonly JobGiver_Work Native = new();

    internal static bool Usable(Pawn pawn, WorkGiver giver) => CanUse(Native, pawn, giver);
    private static List<WorkGiverDef> givers;
    private static int giverCount;

    internal static void Tick(ColonyMindComponent state, int now)
    {
        Priorities.Reclaim(state, state.workOrphaned, now);
        state.workOrphaned = false;
        foreach (WorkAssignment assignment in state.workAssignments.Where(a => a.Active).ToList())
        {
            Pawn pawn = state.map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == assignment.Actor)
                ?? PawnsFinder.AllMapsWorldAndTemporary_Alive.FirstOrDefault(p => p.thingIDNumber == assignment.Actor);
            WorkTypeDef work = DefDatabase<WorkTypeDef>.GetNamedSilentFail(assignment.Work);
            PawnMind mind = pawn == null ? null : NarrativeComponent.Instance?.MindOf(pawn, true);
            if (pawn?.workSettings?.EverWork != true || mind == null || work == null)
            { assignment.Active = false; assignment.Phase = "cancelled"; assignment.Reason = "actor_or_work_unavailable"; Emit(state, assignment, now); continue; }
            if (pawn.workSettings.GetPriority(work) != assignment.Set || !Priorities.Mine(pawn, mind, work, now))
            { Release(state, pawn, mind, assignment, now, "priority_overridden", restore: false); continue; }
            if (!ColonyMindComponent.Enabled || !Authority.Able(pawn) || pawn.Drafted || now >= assignment.Until)
                Release(state, pawn, mind, assignment, now, now >= assignment.Until ? "lease_finished" : "actor_or_planner_unavailable");
            else if (Deliberation.Idle(pawn) && assignment.Completed + assignment.Interrupted > 0)
                Release(state, pawn, mind, assignment, now, "idle_after_work");
        }
        WorkPlanner.Tick(state, now);
        if (!ColonyMindComponent.Enabled) { state.Skip("work", "planner_disabled", now); return; }
        if (!state.map.IsPlayerHome) return;
        Economy.Production.Tick(state, now);
        Economy.Growth.Sample(state.map);
        Economy.Growth.Tick(state, now);
        var candidates = new List<Pawn>();
        string blocked = null;
        foreach (Pawn pawn in ColonyNeeds.ColonistsOf(state.map))
        {
            if (!Deliberation.Idle(pawn)) { blocked ??= "not_idle"; continue; }
            string why = CapabilityPlanner.InterruptBlocker(pawn);
            if (why != null) { blocked ??= why; continue; }
            if (CapabilityPlanner.Holds(state, pawn)) { blocked ??= "capability_plan_in_flight"; continue; }
            if (pawn.timetable != null && pawn.timetable.CurrentAssignment != TimeAssignmentDefOf.Work
                && pawn.timetable.CurrentAssignment != TimeAssignmentDefOf.Anything) { blocked ??= "timetable_not_work"; continue; }
            candidates.Add(pawn);
        }
        if (candidates.Count == 0) { state.Skip("work", blocked ?? "no_colonists", now); return; }
        state.workAssignments.RemoveAll(a => !a.Active && PawnsFinder.AllMapsWorldAndTemporary_Alive.All(p => p.thingIDNumber != a.Actor));
        foreach (Pawn pawn in candidates)
        {
            WorkAssignment row = state.workAssignments.FirstOrDefault(a => a.Actor == pawn.thingIDNumber);
            if (row == null)
            {
                if (state.workAssignments.Count >= Limits.MaxRecords) continue;
                state.workAssignments.Add(new WorkAssignment { Actor = pawn.thingIDNumber });
            }
        }
        WorkAssignment next = state.workAssignments.Where(a => !a.Active && a.NextScan <= now && candidates.Any(p => p.thingIDNumber == a.Actor))
            .OrderBy(a => a.NextScan).ThenBy(a => a.Actor).FirstOrDefault();
        if (next == null) return;
        Pawn actor = candidates.First(p => p.thingIDNumber == next.Actor);
        PawnMind actorMind = NarrativeComponent.Instance?.MindOf(actor, true);
        next.NextScan = now + Limits.ScanIntervalTicks;
        if (actorMind != null) Probe(state, actor, actorMind, next, now);
    }

    private static void Probe(ColonyMindComponent state, Pawn pawn, PawnMind mind, WorkAssignment row, int now)
    {
        if (givers == null || giverCount != DefDatabase<WorkGiverDef>.AllDefsListForReading.Count)
        {
            givers = DefDatabase<WorkGiverDef>.AllDefsListForReading.Where(d => d.workType != null && d.giverClass != null)
                .OrderByDescending(d => d.workType.naturalPriority).ThenByDescending(d => d.priorityInType).ThenBy(d => d.defName, StringComparer.Ordinal).ToList();
            giverCount = DefDatabase<WorkGiverDef>.AllDefsListForReading.Count;
        }
        row.Truncated = false;
        int checks = Math.Min(givers.Count, Limits.MaxGivers);
        for (int i = 0; i < checks; i++)
        {
            WorkGiverDef def = givers[row.Cursor++ % givers.Count];
            row.Cursor %= givers.Count;
            if (!Priorities.Mine(pawn, mind, def.workType, now) || !def.workType.VisibleNow()
                || mind.tasks.Any(t => t.work == def.workType.defName && t.restore >= 0 && t.Open(now))) continue;
            try
            {
                WorkGiver worker = def.Worker;
                int probeBefore = pawn.workSettings.GetPriority(def.workType);
                Job job = null;
                if (probeBefore == 0) pawn.workSettings.SetPriority(def.workType, 1);
                int probeSet = pawn.workSettings.GetPriority(def.workType);
                try { if (CanUse(Native, pawn, worker)) job = FindJob(pawn, worker, row); }
                finally
                {
                    if (probeBefore == 0 && pawn.workSettings.GetPriority(def.workType) == probeSet) pawn.workSettings.SetPriority(def.workType, 0);
                }
                if (job == null || !Productive(job)) continue;
                var context = OutcomeLearning.Context(pawn);
                IntVec3 destination = job.targetA.IsValid ? job.targetA.Cell : pawn.Position;
                float distance = destination.InBounds(pawn.Map) ? pawn.Position.DistanceTo(destination) : 0;
                context["distance"] = distance;
                row.Forecast = OutcomeLearning.Forecast("native_work", context, 0,
                    ColonyDecisionContract.Current.Execution.BaseActionTicks + distance * 60f / Math.Max(0.1f, pawn.GetStatValue(StatDefOf.MoveSpeed)), 0);
                row.Outcome = null;
                int before = pawn.workSettings.GetPriority(def.workType);
                if (before != 1 && !Priorities.Set(pawn, mind, def.workType, 1, now, adopt: false)) continue;
                row.Work = def.workType.defName;
                row.Giver = def.defName;
                row.Before = before;
                row.Set = 1;
                row.Issued = now;
                row.Until = now + Limits.LeaseTicks;
                row.Job = job.loadID;
                row.Target = job.targetA.HasThing ? job.targetA.Thing.thingIDNumber : null;
                row.Completed = row.Interrupted = 0;
                row.LastEndedJob = -1;
                row.LastResult = row.LastGiver = null;
                row.LastTarget = null;
                row.Active = true;
                row.Phase = "issued";
                row.Reason = "idle_with_runnable_work";
                job.workGiverDef = def;
                bool accepted = pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc, requestQueueing: false);
                job.playerForced = false;
                if (!accepted) { Release(state, pawn, mind, row, now, "native_job_rejected"); return; }
                row.Phase = "working";
                DecisionRecord.Write(pawn, Concerns.Idle, "Minds_DoAvailableWork".Translate(def.workType.gerundLabel).Resolve(), "Minds_AvailableWorkReason".Translate().Resolve());
                Emit(state, row, now);
                return;
            }
            catch (Exception error)
            {
                if (row.Active) Release(state, pawn, mind, row, now, "work_giver_exception");
                Log.ErrorOnce($"{MindsMod.Tag} work opportunity {def.defName} failed: {error}", Gen.HashCombineInt(def.shortHash, 0x7110));
            }
        }
        row.Truncated |= checks < givers.Count;
        row.Phase = "probing";
        row.Reason = row.Truncated ? "search_incomplete" : "no_runnable_work";
        Emit(state, row, now);
    }

    private static bool Productive(Job job)
    {
        return job.def != JobDefOf.LayDown && job.def != JobDefOf.Wait
            && job.def != JobDefOf.Wait_Wander && job.def != JobDefOf.GotoWander;
    }

    private static Job FindJob(Pawn pawn, WorkGiver worker, WorkAssignment row)
    {
        Job job = worker.NonScanJob(pawn);
        if (job != null) return job;
        if (worker is not WorkGiver_Scanner scanner) return null;
        if (worker.def.scanThings)
        {
            IEnumerable<Thing> source = scanner.PotentialWorkThingsGlobal(pawn);
            if (source == null && (scanner.PotentialWorkThingRequest.singleDef != null || scanner.PotentialWorkThingRequest.group != ThingRequestGroup.Undefined))
                source = pawn.Map.listerThings.ThingsMatching(scanner.PotentialWorkThingRequest);
            source ??= Enumerable.Empty<Thing>();
            List<Thing> pool = Window(source, row, worker.def.defName + "/things", Limits.MaxThings)
                .Where(t => t?.Spawned == true && t.Map == pawn.Map && !t.IsForbidden(pawn)).ToList();
            foreach (Thing target in pool.Take(Limits.MaxThings).OrderBy(t => t.Position.DistanceToSquared(pawn.Position)).Take(Limits.MaxTargets))
            {
                if (!pawn.CanReach(target, scanner.PathEndMode, scanner.MaxPathDanger(pawn))) continue;
                if (!scanner.HasJobOnThing(pawn, target)) continue;
                job = scanner.JobOnThing(pawn, target);
                if (job != null) return job;
            }
        }
        if (worker.def.scanCells)
        {
            List<IntVec3> cells = Window((scanner.PotentialWorkCellsGlobal(pawn) ?? Enumerable.Empty<IntVec3>()).ToList(), row, worker.def.defName + "/cells", Limits.MaxCells).ToList();
            foreach (IntVec3 cell in cells.Take(Limits.MaxCells).OrderBy(c => c.DistanceToSquared(pawn.Position)))
            {
                if (!cell.InBounds(pawn.Map) || cell.IsForbidden(pawn) || !pawn.CanReach(cell, scanner.PathEndMode, scanner.MaxPathDanger(pawn))) continue;
                if (!scanner.HasJobOnCell(pawn, cell)) continue;
                job = scanner.JobOnCell(pawn, cell);
                if (job != null) return job;
            }
        }
        return null;
    }

    private static IEnumerable<T> Window<T>(IEnumerable<T> source, WorkAssignment row, string key, int limit)
    {
        if (source is IList<T> list)
        {
            int count = Math.Min(limit, list.Count);
            if (count == 0) yield break;
            int start = row.Offsets.GetValueOrDefault(key) % list.Count;
            if (!row.Offsets.ContainsKey(key) && row.Offsets.Count >= Limits.MaxGivers * 2) row.Offsets.Remove(row.Offsets.Keys.First());
            row.Offsets[key] = (start + count) % list.Count;
            row.Truncated |= count < list.Count;
            for (int i = 0; i < count; i++) yield return list[(start + i) % list.Count];
        }
        else
        {
            int count = 0;
            foreach (T value in source)
            {
                if (count++ >= limit) { row.Truncated = true; yield break; }
                yield return value;
            }
        }
    }

    private static void Release(ColonyMindComponent state, Pawn pawn, PawnMind mind, WorkAssignment row, int now, string reason, bool restore = true)
    {
        WorkTypeDef work = DefDatabase<WorkTypeDef>.GetNamedSilentFail(row.Work);
        if (restore && work != null && pawn.workSettings.GetPriority(work) == row.Set) Priorities.Set(pawn, mind, work, row.Before, now, adopt: false);
        row.Active = false;
        row.Outcome ??= new OutcomeLabel { Settled = true, Status = "censored", Reason = reason };
        row.Phase = "released";
        row.Reason = reason;
        row.NextScan = now + Limits.ScanIntervalTicks;
        Emit(state, row, now);
    }

    internal static void JobEnded(Pawn pawn, Job job, JobCondition condition)
    {
        ColonyMindComponent state = ColonyMindComponent.For(pawn?.Map);
        if (state == null || job?.workGiverDef?.workType == null) return;
        WorkAssignment row = state.workAssignments.FirstOrDefault(a => a.Active && a.Actor == pawn.thingIDNumber && a.Work == job.workGiverDef.workType.defName);
        if (row == null) return;
        if (row.LastEndedJob == job.loadID) return;
        row.LastEndedJob = job.loadID;
        row.LastGiver = job.workGiverDef.defName;
        row.LastTarget = job.targetA.HasThing ? job.targetA.Thing.thingIDNumber : null;
        row.LastResult = condition.ToString();
        if (condition == JobCondition.Succeeded) row.Completed++;
        else row.Interrupted++;
        if (job.loadID == row.Job && row.Outcome == null)
        {
            bool complete = condition == JobCondition.Succeeded;
            row.Outcome = new OutcomeLabel { Settled = true, Status = complete ? "observed" : "censored", Reason = condition.ToString(),
                Ticks = complete ? Math.Max(1, Find.TickManager.TicksGame - row.Issued) : null,
                Failure = complete ? 0 : null };
        }
        Emit(state, row, Find.TickManager.TicksGame);
    }

    internal static void Adopt(Pawn pawn, WorkTypeDef work, int now)
    {
        ColonyMindComponent state = ColonyMindComponent.For(pawn.Map);
        WorkAssignment row = state?.workAssignments.FirstOrDefault(a => a.Active && a.Actor == pawn.thingIDNumber && a.Work == work.defName);
        if (row == null) return;
        row.Active = false;
        row.Phase = "adopted";
        row.Reason = "pawn_adopted_priority";
        Emit(state, row, now);
    }

    internal static void CensorTarget(ColonyMindComponent state, Thing target, string reason)
    {
        foreach (WorkAssignment row in state.workAssignments.Where(a => a.Active && a.Outcome == null))
        {
            Pawn pawn = state.map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == row.Actor);
            Job job = pawn?.CurJob;
            if (job != null && job.loadID == row.Job && (job.targetA.Thing == target || job.targetB.Thing == target))
                row.Outcome = new() { Settled = true, Status = "censored", Reason = reason };
        }
    }

    private static void Emit(ColonyMindComponent state, WorkAssignment row, int now) => Telemetry.RecordWorkOpportunity(state.map.uniqueID, row, now);
}

[HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.EndCurrentJob))]
internal static class WorkCompletionObservation
{
    private static void Prefix(Pawn ___pawn, JobCondition condition)
    {
        if (!ColonyDecisionContract.Ready) return;
        try
        {
            WorkOpportunities.JobEnded(___pawn, ___pawn?.CurJob, condition);
            WorkPlanner.JobEnded(___pawn, ___pawn?.CurJob, condition);
            CapabilityPlanner.JobEnded(___pawn, ___pawn?.CurJob, condition);
            CapacityPlanner.JobEnded(___pawn, ___pawn?.CurJob, condition);
        }
        catch (Exception error)
        { Log.ErrorOnce($"{MindsMod.Tag} job completion observation failed: {error}", 0x71ac); }
    }
}
