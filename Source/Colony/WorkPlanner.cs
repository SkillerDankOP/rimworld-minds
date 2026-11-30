using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal static class Priorities
{
    internal static bool Peek(Pawn pawn, PawnMind mind, WorkTypeDef work, int now)
    {
        if (mind == null || pawn.workSettings?.EverWork != true || pawn.WorkTypeIsDisabled(work) || mind.whims.Quits(work.defName, now)) return false;
        int current = pawn.workSettings.GetPriority(work);
        if (mind.ownedWork.TryGetValue(work.defName, out int owned)) return current == owned;
        if (!mind.baselineTaken) return !Find.PlaySettings.useWorkPriorities || ColonyMindComponent.For(pawn.MapHeld)?.manualByMinds == true;
        return mind.workDefaults && mind.workBaseline.TryGetValue(work.defName, out int start) && current == start;
    }

    internal static bool Mine(Pawn pawn, PawnMind mind, WorkTypeDef work, int now)
    {
        if (pawn.workSettings == null || !pawn.workSettings.EverWork || pawn.WorkTypeIsDisabled(work) || mind.whims.Quits(work.defName, now))
        {
            return false;
        }
        Baseline(pawn, mind);
        int current = pawn.workSettings.GetPriority(work);
        if (mind.ownedWork.TryGetValue(work.defName, out int owned))
        {
            return current == owned;
        }
        return mind.workDefaults && mind.workBaseline.TryGetValue(work.defName, out int start) && current == start;
    }

    internal static bool Set(Pawn pawn, PawnMind mind, WorkTypeDef work, int priority, int now, bool adopt = true)
    {
        if (!Mine(pawn, mind, work, now))
        {
            return false;
        }
        EnableManual(pawn.Map);
        int current = pawn.workSettings.GetPriority(work);
        bool changed = current != priority;
        if (changed)
        {
            if (!mind.workOriginal.TryGetValue(work.defName, out int original)) mind.workOriginal[work.defName] = current;
            else if (original == priority) mind.workOriginal.Remove(work.defName);
            pawn.workSettings.SetPriority(work, priority);
        }
        mind.ownedWork[work.defName] = priority;
        if (adopt)
        {
            WorkOpportunities.Adopt(pawn, work, now);
            foreach (MindTask task in mind.tasks.Where(task => task.work == work.defName))
            {
                task.restore = -1;
            }
        }
        return changed;
    }

    internal static void Reclaim(ColonyMindComponent state, bool orphaned, int now)
    {
        var leased = !orphaned ? null : new HashSet<(int, string)>(state.workAssignments.Where(a => a.Active).Select(a => (a.Actor, a.Work))
            .Concat(state.workAssignments.SelectMany(a => a.Allocations ?? new()).Select(l => (l.Pawn, l.Work)))
            .Concat((state.journal?.Decisions ?? new()).SelectMany(d => d.Attempts)
                .Where(a => a.Capacity != null && !ColonyDecisionContract.Current.Terminal(a.State))
                .SelectMany(a => a.Capacity.WorkLeases).Select(l => (l.Pawn, l.Work))));
        IEnumerable<Pawn> pawns = !orphaned ? ColonyNeeds.ColonistsOf(state.map)
            : PawnsFinder.AllMapsWorldAndTemporary_Alive.Where(p => p.Faction == Faction.OfPlayer && (p.MapHeld == state.map || p.MapHeld == null)).ToList();
        foreach (Pawn pawn in pawns.Where(p => p.workSettings?.EverWork == true))
        {
            PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn, false);
            if (mind == null) continue;
            foreach (KeyValuePair<string, int> held in mind.ownedWork.ToList())
            {
                WorkTypeDef work = DefDatabase<WorkTypeDef>.GetNamedSilentFail(held.Key);
                if (work == null || pawn.WorkTypeIsDisabled(work)) continue;
                int current = pawn.workSettings.GetPriority(work);
                bool original = mind.workOriginal.TryGetValue(held.Key, out int before);
                if (current != held.Value || original && before == current)
                {
                    mind.workOriginal.Remove(held.Key);
                    continue;
                }
                if (!orphaned || leased.Contains((pawn.thingIDNumber, held.Key))
                    || mind.tasks.Any(t => t.work == held.Key && t.restore >= 0 && t.Open(now))) continue;
                if (original) Set(pawn, mind, work, before, now, adopt: false);
                else if (!mind.workBaseline.TryGetValue(held.Key, out int start) || start != current) mind.ownedWork.Remove(held.Key);
            }
        }
    }

    private static void Baseline(Pawn pawn, PawnMind mind)
    {
        if (mind.baselineTaken)
        {
            return;
        }
        mind.baselineTaken = true;
        mind.workDefaults = !Find.PlaySettings.useWorkPriorities || ColonyMindComponent.For(pawn.MapHeld ?? Find.AnyPlayerHomeMap)?.manualByMinds == true;
        foreach (WorkTypeDef work in DefDatabase<WorkTypeDef>.AllDefsListForReading)
        {
            mind.workBaseline[work.defName] = pawn.workSettings.GetPriority(work);
        }
    }

    private static void EnableManual(Map map)
    {
        if (Find.PlaySettings.useWorkPriorities)
        {
            return;
        }
        Find.PlaySettings.useWorkPriorities = true;
        ColonyMindComponent state = map == null ? null : ColonyMindComponent.For(map);
        if (state != null)
        {
            state.manualByMinds = true;
        }
        foreach (Pawn pawn in PawnsFinder.AllMapsWorldAndTemporary_Alive)
        {
            if (pawn.Faction == Faction.OfPlayer && pawn.workSettings != null)
            {
                pawn.workSettings.Notify_UseWorkPrioritiesChanged();
            }
        }
    }
}

internal sealed class WorkAllocationWork
{
    public string Work { get; set; }
    public int Backlog { get; set; }
    public int Working { get; set; }
    public float Demand { get; set; }
    public bool Truncated { get; set; }
}

internal sealed class WorkAllocationRow
{
    public int Pawn { get; set; }
    public string Work { get; set; }
    public string Source { get; set; }
    public int Before { get; set; }
    public int Priority { get; set; }
    public float Value { get; set; }
    public float Fit { get; set; }
    public int Load { get; set; }
    public int Backlog { get; set; }
    public float Demand { get; set; }
    public int? Completed { get; set; }
    public int? BacklogAfter { get; set; }
    public float? DemandAfter { get; set; }
    public string Label { get; set; }
}

internal sealed class WorkAllocationPass
{
    public int Tick { get; set; }
    public int Previous { get; set; } = -1;
    public string Trigger { get; set; }
    public int Checks { get; set; }
    public List<WorkAllocationWork> Works { get; set; } = new();
    public List<WorkAllocationRow> Rows { get; set; } = new();
    public List<WorkAllocationRow> Settled { get; set; } = new();
}

internal static class WorkPlanner
{
    private const string Allocated = "allocated";
    private const string Standby = "standby";
    private const string Covered = "covered";
    private const string Emergency = "emergency";
    private static List<(TraitDef trait, int degree, WorkTypeDef work, float delta)> traitWeights;
    private static readonly Dictionary<int, WorkAllocationPass> passes = new();
    private static readonly Dictionary<int, Dictionary<(int pawn, string work), int>> done = new();
    private static readonly Dictionary<int, int> due = new();
    private static readonly Dictionary<int, int> restingSeen = new();
    private static readonly AccessTools.FieldRef<Pawn_WorkSettings, DefMap<WorkTypeDef, int>> PriorityMap =
        AccessTools.FieldRefAccess<Pawn_WorkSettings, DefMap<WorkTypeDef, int>>("priorities");
    private static readonly AccessTools.FieldRef<Pawn_WorkSettings, bool> GiversDirty = AccessTools.FieldRefAccess<Pawn_WorkSettings, bool>("workGiversDirty");

    private static WorkOpportunityLimits Limits => ColonyDecisionContract.Current.WorkOpportunities;

    internal static void Tick(ColonyMindComponent state, int now)
    {
        Map map = state.map;
        if (Gym.CapabilityExecutionProbe.Isolated(map)) return;
        if (!ColonyMindComponent.Enabled || !map.IsPlayerHome)
        {
            ReleaseAll(state, now);
            return;
        }
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        ReleaseDeparted(state, colonists, now);
        int resting = colonists.Where(p => p.Spawned && HealthAIUtility.ShouldSeekMedicalRest(p)).Aggregate(17, (hash, p) => Gen.HashCombineInt(hash, p.thingIDNumber));
        if (state.allocationRun != null) return;
        bool seen = restingSeen.TryGetValue(map.uniqueID, out int before);
        if (seen && before == resting && now < due.GetValueOrDefault(map.uniqueID)) return;
        restingSeen[map.uniqueID] = resting;
        string trigger = !seen ? "first" : before != resting ? "capability_changed" : "interval";
        if (ColonyMindComponent.SliceWork)
        {
            state.allocationRun = Start(state, colonists, now, trigger);
            if (state.allocationRun != null) state.allocationRun.Deadline = state.AllocationDeadline(now);
        }
        else Allocate(state, colonists, now, trigger);
    }

    internal static int Assess(Pawn pawn, ColonyMindComponent state, int now)
    {
        if (!ColonyMindComponent.Enabled || Gym.CapabilityExecutionProbe.Isolated(state.map)) return 0;
        return Allocate(state, ColonyNeeds.ColonistsOf(state.map), now, "assessment").GetValueOrDefault(pawn.thingIDNumber);
    }

    internal static bool Raise(ColonyMindComponent state, Pawn pawn, WorkTypeDef work, int now, string trigger)
    {
        if (work == null || pawn?.workSettings?.EverWork != true || pawn.WorkTypeIsDisabled(work)) return false;
        int before = pawn.workSettings.GetPriority(work);
        if (before == 1) return false;
        Reallocate(state, now, trigger);
        int after = pawn.workSettings.GetPriority(work);
        return after > 0 && (before == 0 || after < before);
    }

    internal static Dictionary<int, int> Reallocate(ColonyMindComponent state, int now, string trigger)
    {
        if (!ColonyMindComponent.Enabled || Gym.CapabilityExecutionProbe.Isolated(state.map) || !state.map.IsPlayerHome) return new Dictionary<int, int>();
        if (passes.TryGetValue(state.map.uniqueID, out WorkAllocationPass last) && last.Tick == now) return new Dictionary<int, int>();
        state.Dirty(ViewDirty.World | ViewDirty.People);
        return Allocate(state, ColonyNeeds.ColonistsOf(state.map), now, trigger);
    }

    internal static bool Survival(WorkTypeDef work)
    {
        return work != null && (IsEmergency(work) || ColonyDecisionContract.Ready && Concerns.SurvivalKinds.Any(kind =>
            ColonyDecisionContract.Current.ConcernOutcomes.Bindings.TryGetValue(kind, out ConcernBinding binding) && binding.Work.Contains(work.defName)));
    }

    internal static bool Deferred(MindGoal goal, Map map)
    {
        return CrisisPlanner.Crisis(map) != null && !(goal.kind == "work" && Survival(DefDatabase<WorkTypeDef>.GetNamedSilentFail(goal.target)));
    }

    internal static void JobEnded(Pawn pawn, Verse.AI.Job job, Verse.AI.JobCondition condition)
    {
        string work = job?.workGiverDef?.workType?.defName;
        if (work == null || condition != Verse.AI.JobCondition.Succeeded || pawn?.Map == null || !done.TryGetValue(pawn.Map.uniqueID, out var counts)) return;
        counts[(pawn.thingIDNumber, work)] = counts.GetValueOrDefault((pawn.thingIDNumber, work)) + 1;
    }

    private static bool IsEmergency(WorkTypeDef work) => work.workGiversByPriority?.Any(giver => giver.emergency) == true;

    internal sealed class AllocationRun
    {
        internal ColonyMindComponent State;
        internal List<Pawn> Colonists;
        internal int Tick;
        internal string Trigger;
        internal Dictionary<Pawn, PawnMind> Minds;
        internal List<Pawn> Pawns;
        internal bool Crisis;
        internal List<WorkTypeDef> Works, Ordered;
        internal Dictionary<WorkTypeDef, float> Demand;
        internal HashSet<Pawn> Resting;
        internal WorkAllocationPass Last;
        internal readonly Dictionary<(Pawn, WorkTypeDef), float> Fit = new();
        internal readonly Dictionary<WorkTypeDef, int> Colony = new(), Working = new();
        internal readonly Dictionary<(Pawn, WorkTypeDef), int> Self = new();
        internal readonly HashSet<(Pawn, WorkTypeDef)> Usable = new();
        internal readonly HashSet<WorkTypeDef> Truncated = new();
        internal int Budget, FitNext, CountNext, Deadline;
        internal List<(WorkTypeDef work, WorkGiverDef def)> Items;
        internal List<Pawn> Suppliers;
        internal int Remaining => Pawns.Count - FitNext + Items.Count - CountNext;
    }

    internal sealed class AllocationPlan
    {
        internal WorkAllocationPass Pass;
        internal List<Pawn> Pawns;
        internal Dictionary<Pawn, WorkAssignment> Rows;
        internal Dictionary<Pawn, Dictionary<WorkTypeDef, (int priority, string source)>> Desired;
        internal Dictionary<(Pawn, WorkTypeDef), (float value, int load)> Value;
        internal Dictionary<Pawn, int> Load;
    }

    internal static readonly SliceBudget AllocationBudget = new();

    private static Dictionary<int, int> Allocate(ColonyMindComponent state, List<Pawn> colonists, int now, string trigger)
    {
        AllocationRun run = Start(state, colonists, now, trigger);
        if (state.allocationRun != null && state.allocationRun != run) state.allocationRun = null;
        if (run == null) return new Dictionary<int, int>();
        while (Step(run))
        {
        }
        return Apply(run, Plan(run, now), now);
    }

    internal static void Continue(ColonyMindComponent state, int now)
    {
        AllocationRun run = state.allocationRun;
        if (run == null) return;
        if (!ColonyMindComponent.Enabled || !state.map.IsPlayerHome)
        {
            state.allocationRun = null;
            return;
        }
        AllocationBudget.Run(run.Remaining, run.Deadline, now, () => Step(run));
        if (run.Remaining > 0) return;
        state.allocationRun = null;
        AllocationBudget.Passes++;
        Apply(run, Plan(run, now), now);
    }

    internal static Dictionary<string, object> Replay(ColonyMindComponent state, int now)
    {
        int id = state.map.uniqueID;
        bool hadDue = due.TryGetValue(id, out int dueBefore);
        try
        {
            List<Pawn> colonists = ColonyNeeds.ColonistsOf(state.map);
            AllocationRun whole = Start(state, colonists, now, "replay");
            if (whole == null) return new Dictionary<string, object> { ["skipped"] = "no_pawns" };
            while (Step(whole))
            {
            }
            List<string> a = Describe(Plan(whole, now));
            AllocationRun sliced = Start(state, colonists, now, "replay");
            var budget = new SliceBudget();
            int ticks = 0;
            while (sliced.Remaining > 0 && ticks < SliceBudget.Window * 4) budget.Run(sliced.Remaining, now + SliceBudget.Window, now + ticks++, () => Step(sliced));
            List<string> b = Describe(Plan(sliced, now));
            int first = Enumerable.Range(0, Math.Min(a.Count, b.Count)).FirstOrDefault(i => a[i] != b[i], -1);
            return new Dictionary<string, object>
            {
                ["identical"] = a.SequenceEqual(b), ["entries"] = a.Count, ["sliced_entries"] = b.Count, ["slice_ticks"] = ticks,
                ["first_difference"] = first < 0 ? null : $"{a[first]} | {b[first]}",
            };
        }
        finally
        {
            if (hadDue) due[id] = dueBefore;
            else due.Remove(id);
        }
    }

    private static List<string> Describe(AllocationPlan plan)
    {
        var lines = plan.Pass.Works.Select(w => $"work {w.Work} backlog {w.Backlog} working {w.Working} demand {w.Demand:R} truncated {w.Truncated}").ToList();
        foreach ((Pawn pawn, Dictionary<WorkTypeDef, (int priority, string source)> desired) in plan.Desired.OrderBy(p => p.Key.thingIDNumber))
        {
            lines.AddRange(desired.Select(d => $"pawn {pawn.thingIDNumber} {d.Key.defName} {d.Value.priority} {d.Value.source} {plan.Value.GetValueOrDefault((pawn, d.Key)).value:R}"));
        }
        return lines;
    }

    internal static AllocationRun Start(ColonyMindComponent state, List<Pawn> colonists, int now, string trigger)
    {
        Bind();
        Map map = state.map;
        due[map.uniqueID] = now + Limits.AllocationTicks;
        NarrativeComponent component = NarrativeComponent.Instance;
        if (component == null) return null;
        var minds = new Dictionary<Pawn, PawnMind>();
        foreach (Pawn pawn in colonists.OrderBy(p => p.thingIDNumber))
        {
            if (pawn.Spawned && !pawn.Downed && !pawn.InMentalState && pawn.workSettings?.EverWork == true && component.MindOf(pawn, true) is PawnMind mind) minds[pawn] = mind;
        }
        List<Pawn> pawns = minds.Keys.ToList();
        if (pawns.Count == 0) return null;
        ConcernInputs inputs = ConcernEvaluator.ColonyInputs(state.View(now).Inputs);
        bool crisis = CrisisPlanner.Crisis(map) != null;
        List<WorkTypeDef> works = DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(w => w.VisibleNow() && !w.workGiversByPriority.NullOrEmpty()).ToList();
        Dictionary<WorkTypeDef, float> demand = works.ToDictionary(w => w, w => Demand(w, inputs));
        var run = new AllocationRun
        {
            State = state, Colonists = colonists, Tick = now, Trigger = trigger, Minds = minds, Pawns = pawns, Crisis = crisis, Works = works, Demand = demand,
            Resting = pawns.Where(HealthAIUtility.ShouldSeekMedicalRest).ToHashSet(), Last = passes.GetValueOrDefault(map.uniqueID), Budget = Limits.AllocationChecks,
            Ordered = works.OrderByDescending(w => demand[w]).ThenByDescending(w => w.naturalPriority).ToList(), Items = new(),
        };
        foreach (WorkTypeDef work in run.Ordered)
        {
            run.Items.Add((work, null));
            run.Items.AddRange(work.workGiversByPriority.Where(d => d.giverClass != null).Select(d => (work, d)));
            run.Items.Add((work, null));
        }
        return run;
    }

    internal static bool Step(AllocationRun run)
    {
        if (run.FitNext < run.Pawns.Count)
        {
            Pawn pawn = run.Pawns[run.FitNext++];
            foreach (WorkTypeDef work in run.Works.Where(w => !pawn.WorkTypeIsDisabled(w))) run.Fit[(pawn, work)] = Fit(pawn, work, run.Crisis);
            return true;
        }
        if (run.CountNext >= run.Items.Count) return false;
        CountItem(run, run.Items[run.CountNext++]);
        return true;
    }

    private static void CountItem(AllocationRun run, (WorkTypeDef work, WorkGiverDef def) item)
    {
        WorkTypeDef work = item.work;
        Dictionary<(Pawn, WorkTypeDef), float> fit = run.Fit;
        Dictionary<WorkTypeDef, int> colony = run.Colony;
        if (item.def == null && !colony.ContainsKey(work))
        {
            run.Working[work] = run.Colonists.Count(p => p.CurJob?.workGiverDef?.workType == work);
            colony[work] = run.Working[work];
            run.Suppliers = run.Pawns.Where(p => fit.ContainsKey((p, work)) && (p.workSettings.GetPriority(work) > 0 || Priorities.Mine(p, run.Minds[p], work, run.Tick))).ToList();
            return;
        }
        if (item.def == null)
        {
            if (run.Truncated.Contains(work) && run.Last?.Works.FirstOrDefault(w => w.Work == work.defName) is WorkAllocationWork previous)
            {
                colony[work] = Math.Max(colony[work], previous.Backlog);
            }
            return;
        }
        WorkGiverDef def = item.def;
        Pawn representative = null;
        foreach (Pawn pawn in run.Suppliers)
        {
            if (Measure(pawn, work, def, out bool own))
            {
                run.Usable.Add((pawn, work));
                if (own) run.Self[(pawn, work)] = run.Self.GetValueOrDefault((pawn, work)) + 1;
                if (!run.Resting.Contains(pawn) && (representative == null || fit[(pawn, work)] > fit[(representative, work)])) representative = pawn;
            }
        }
        if (representative == null || def.Worker is not WorkGiver_Scanner scanner || !(def.scanThings || def.scanCells)) return;
        if (run.Budget <= 0)
        {
            run.Truncated.Add(work);
            return;
        }
        colony[work] += Count(representative, work, scanner, ref run.Budget);
    }

    internal static AllocationPlan Plan(AllocationRun run, int now)
    {
        ColonyMindComponent state = run.State;
        WorkWeights weights = PlannerWeights.Work;
        List<Pawn> pawns = run.Pawns.Where(p => p.Spawned && !p.Dead && !p.Downed && !p.InMentalState).ToList();
        List<WorkTypeDef> works = run.Works;
        Dictionary<Pawn, PawnMind> minds = run.Minds;
        Dictionary<(Pawn, WorkTypeDef), float> fit = run.Fit;
        Dictionary<WorkTypeDef, int> colony = run.Colony, working = run.Working;
        Dictionary<(Pawn, WorkTypeDef), int> self = run.Self;
        HashSet<(Pawn, WorkTypeDef)> usable = run.Usable;
        HashSet<WorkTypeDef> truncated = run.Truncated;
        HashSet<Pawn> resting = run.Resting;
        Dictionary<WorkTypeDef, float> demand = run.Demand;
        WorkAllocationPass last = run.Last;
        int budget = run.Budget;
        string trigger = run.Trigger;
        var rows = pawns.ToDictionary(p => p, p => Row(state, p));
        var allocatable = new HashSet<(Pawn, WorkTypeDef)>();
        var load = pawns.ToDictionary(p => p, _ => 0);
        var cover = works.ToDictionary(w => w, _ => 0f);
        var planned = CapacityPlanner.Active(state).SelectMany(entry => entry.attempt.Capacity.WorkLeases).Select(l => (l.Pawn, l.Work)).ToHashSet();
        foreach (Pawn pawn in pawns)
        {
            foreach (WorkTypeDef work in works.Where(w => fit.ContainsKey((pawn, w))))
            {
                if (rows[pawn] != null && !planned.Contains((pawn.thingIDNumber, work.defName)) && Free(rows[pawn], pawn, minds[pawn], work, now)) allocatable.Add((pawn, work));
                else if (pawn.workSettings.GetPriority(work) == 1 && usable.Contains((pawn, work)) && colony[work] + self.GetValueOrDefault((pawn, work)) > 0)
                {
                    cover[work] += 1f / (1 + load[pawn]);
                    load[pawn]++;
                }
            }
        }
        float Marginal(Pawn pawn, WorkTypeDef work)
        {
            if (!usable.Contains((pawn, work))) return 0f;
            float share = Math.Max(0f, 1f - cover[work] / Math.Max(1, Math.Min(colony[work], pawns.Count)));
            float shared = resting.Contains(pawn) || colony[work] == 0 ? 0f : share;
            float own = self.GetValueOrDefault((pawn, work)) > 0 ? 1f : 0f;
            return demand[work] * fit[(pawn, work)] * Math.Max(shared, own) / (1 + load[pawn]);
        }
        var value = new Dictionary<(Pawn, WorkTypeDef), (float value, int load)>();
        var open = allocatable.Where(key => usable.Contains(key) && !IsEmergency(key.Item2)).ToList();
        while (open.Count > 0)
        {
            (Pawn pawn, WorkTypeDef work) best = default;
            float top = 0f;
            foreach ((Pawn pawn, WorkTypeDef work) key in open)
            {
                float marginal = Marginal(key.pawn, key.work);
                if (marginal > top) (best, top) = (key, marginal);
            }
            if (top <= 0f) break;
            value[best] = (top, load[best.pawn]);
            open.Remove(best);
            if (!resting.Contains(best.pawn) && colony[best.work] > 0) cover[best.work] += 1f / (1 + load[best.pawn]);
            load[best.pawn]++;
        }

        var pass = new WorkAllocationPass { Tick = now, Previous = last?.Tick ?? -1, Trigger = trigger, Checks = Limits.AllocationChecks - budget };
        pass.Works = works.Select(w => new WorkAllocationWork
        {
            Work = w.defName, Backlog = colony[w] + pawns.Sum(p => self.GetValueOrDefault((p, w))), Working = working[w], Demand = demand[w], Truncated = truncated.Contains(w),
        }).ToList();
        var plan = new AllocationPlan { Pass = pass, Pawns = pawns, Rows = rows, Desired = new(), Value = value, Load = load };
        foreach (Pawn pawn in pawns)
        {
            if (rows[pawn] == null) continue;
            var desired = new Dictionary<WorkTypeDef, (int priority, string source)>();
            plan.Desired[pawn] = desired;
            foreach (WorkTypeDef work in works.Where(w => IsEmergency(w) && allocatable.Contains((pawn, w)))) desired[work] = (1, Emergency);
            List<WorkTypeDef> valued = works.Where(w => value.ContainsKey((pawn, w))).OrderByDescending(w => value[(pawn, w)].value).ThenByDescending(w => w.naturalPriority).ToList();
            int tier = 1;
            var members = new List<WorkTypeDef>();
            foreach (WorkTypeDef work in valued)
            {
                float own = value[(pawn, work)].value;
                if (tier < Pawn_WorkSettings.LowestPriority && members.Any(u => value[(pawn, u)].value > own * (1f + weights.TieTolerance) && work.naturalPriority > u.naturalPriority))
                {
                    tier++;
                    members.Clear();
                }
                members.Add(work);
                desired[work] = (tier, Allocated);
            }
            foreach (WorkTypeDef work in works.Where(w => !desired.ContainsKey(w) && allocatable.Contains((pawn, w))))
            {
                desired[work] = (Pawn_WorkSettings.LowestPriority, colony[work] + self.GetValueOrDefault((pawn, work)) > 0 ? Covered : Standby);
            }
        }
        return plan;
    }

    private static Dictionary<int, int> Apply(AllocationRun run, AllocationPlan plan, int now)
    {
        var changes = new Dictionary<int, int>();
        Map map = run.State.map;
        WorkAllocationPass pass = plan.Pass;
        var totals = pass.Works.ToDictionary(w => w.Work, w => w.Backlog);
        Dictionary<(Pawn, WorkTypeDef), float> fit = run.Fit;
        Dictionary<WorkTypeDef, float> demand = run.Demand;
        Dictionary<(Pawn, WorkTypeDef), (float value, int load)> value = plan.Value;
        Dictionary<Pawn, int> load = plan.Load;
        Dictionary<Pawn, WorkAssignment> rows = plan.Rows;
        foreach (Pawn pawn in plan.Pawns)
        {
            PawnMind mind = run.Minds[pawn];
            mind.workAssessed = true;
            if (!plan.Desired.TryGetValue(pawn, out Dictionary<WorkTypeDef, (int priority, string source)> desired)) continue;
            int changed = 0;
            foreach ((WorkTypeDef work, (int priority, string source)) in desired)
            {
                int current = pawn.workSettings.GetPriority(work);
                Lease(rows[pawn], pawn, work, current, priority);
                if (Priorities.Set(pawn, mind, work, priority, now, adopt: false)) changed++;
                bool scored = value.TryGetValue((pawn, work), out (float value, int load) chosen);
                if ((source == Allocated || current != priority) && pass.Rows.Count < Limits.AllocationRows)
                {
                    pass.Rows.Add(new WorkAllocationRow
                    {
                        Pawn = pawn.thingIDNumber, Work = work.defName, Source = source, Before = current, Priority = priority, Value = scored ? chosen.value : 0f,
                        Fit = fit[(pawn, work)], Load = scored ? chosen.load : load[pawn], Backlog = totals[work.defName], Demand = demand[work],
                    });
                }
            }
            if (changed > 0) changes[pawn.thingIDNumber] = changed;
        }
        Settle(map, run.Last, pass);
        Telemetry.RecordWorkAllocation(map.uniqueID, pass, now);
        return changes;
    }

    private static void Settle(Map map, WorkAllocationPass last, WorkAllocationPass pass)
    {
        Dictionary<(int pawn, string work), int> finished = done.GetValueOrDefault(map.uniqueID);
        done[map.uniqueID] = new();
        passes[map.uniqueID] = pass;
        if (last == null || finished == null) return;
        Dictionary<string, WorkAllocationWork> after = pass.Works.ToDictionary(w => w.Work);
        foreach (WorkAllocationRow row in last.Rows.Where(r => r.Source == Allocated))
        {
            if (!after.TryGetValue(row.Work, out WorkAllocationWork next)) continue;
            float change = (next.Backlog - row.Backlog) / (float)Math.Max(1, row.Backlog) + (next.Demand - row.Demand);
            pass.Settled.Add(new WorkAllocationRow
            {
                Pawn = row.Pawn, Work = row.Work, Source = row.Source, Before = row.Before, Priority = row.Priority, Value = row.Value, Fit = row.Fit, Load = row.Load,
                Backlog = row.Backlog, Demand = row.Demand, Completed = finished.GetValueOrDefault((row.Pawn, row.Work)), BacklogAfter = next.Backlog, DemandAfter = next.Demand,
                Label = change < 0f ? "reduced" : change > 0f ? "grew" : "held",
            });
        }
    }

    private static bool Measure(Pawn pawn, WorkTypeDef work, WorkGiverDef def, out bool own)
    {
        own = false;
        bool set = Raise(pawn, work);
        try
        {
            WorkGiver worker = def.Worker;
            if (!WorkOpportunities.Usable(pawn, worker)) return false;
            own = worker.NonScanJob(pawn) != null;
            return true;
        }
        catch (Exception error)
        {
            Log.ErrorOnce($"{MindsMod.Tag} work allocation could not measure {def.defName}: {error}", Gen.HashCombineInt(def.shortHash, 0x7a11));
            return false;
        }
        finally
        {
            Lower(pawn, work, set);
        }
    }

    private static int Count(Pawn pawn, WorkTypeDef work, WorkGiver_Scanner scanner, ref int budget)
    {
        int found = 0;
        bool set = Raise(pawn, work);
        try
        {
            Map map = pawn.Map;
            if (scanner.def.scanThings)
            {
                IEnumerable<Thing> source = scanner.PotentialWorkThingsGlobal(pawn);
                ThingRequest request = scanner.PotentialWorkThingRequest;
                if (source == null && (request.singleDef != null || request.group != ThingRequestGroup.Undefined)) source = map.listerThings.ThingsMatching(request);
                List<Thing> things = (source ?? Enumerable.Empty<Thing>()).Take(Limits.MaxThings)
                    .Where(t => t?.Spawned == true && t.Map == map && !t.IsForbidden(pawn)).OrderBy(t => t.Position.DistanceToSquared(pawn.Position)).ToList();
                foreach (Thing thing in things)
                {
                    if (found >= Limits.MaxTargets || budget <= 0) break;
                    budget--;
                    if (pawn.CanReach(thing, scanner.PathEndMode, scanner.MaxPathDanger(pawn)) && scanner.HasJobOnThing(pawn, thing)) found++;
                }
            }
            if (scanner.def.scanCells)
            {
                List<IntVec3> cells = (scanner.PotentialWorkCellsGlobal(pawn) ?? Enumerable.Empty<IntVec3>()).Take(Limits.MaxCells)
                    .Where(c => c.InBounds(map) && !c.IsForbidden(pawn)).OrderBy(c => c.DistanceToSquared(pawn.Position)).ToList();
                int cellsFound = 0;
                foreach (IntVec3 cell in cells)
                {
                    if (cellsFound >= Limits.MaxTargets || budget <= 0) break;
                    budget--;
                    if (pawn.CanReach(cell, scanner.PathEndMode, scanner.MaxPathDanger(pawn)) && scanner.HasJobOnCell(pawn, cell)) cellsFound++;
                }
                found += cellsFound;
            }
        }
        catch (Exception error)
        {
            Log.ErrorOnce($"{MindsMod.Tag} work allocation could not count {scanner.def.defName}: {error}", Gen.HashCombineInt(scanner.def.shortHash, 0x7a12));
        }
        finally
        {
            Lower(pawn, work, set);
        }
        return found;
    }

    private static bool Raise(Pawn pawn, WorkTypeDef work)
    {
        DefMap<WorkTypeDef, int> map = PriorityMap(pawn.workSettings);
        if (map == null || map[work] != 0) return false;
        map[work] = 1;
        GiversDirty(pawn.workSettings) = true;
        return true;
    }

    private static void Lower(Pawn pawn, WorkTypeDef work, bool raised)
    {
        DefMap<WorkTypeDef, int> map = PriorityMap(pawn.workSettings);
        if (!raised || map == null || map[work] != 1) return;
        map[work] = 0;
        GiversDirty(pawn.workSettings) = true;
    }

    private static float Demand(WorkTypeDef work, ConcernInputs inputs)
    {
        float most = 0f;
        foreach ((string kind, ConcernBinding binding) in ColonyDecisionContract.Current.ConcernOutcomes.Bindings)
        {
            if (binding.Work.Contains(work.defName))
            {
                most = Math.Max(most, Concerns.Demand(kind, inputs, PlannerWeights.Concern, PlannerWeights.Supply, PlannerWeights.Crisis, PlannerWeights.Schedule));
            }
        }
        return PlannerWeights.Work.BaseDemand + most;
    }

    private static float Fit(Pawn pawn, WorkTypeDef work, bool crisis)
    {
        WorkWeights weights = PlannerWeights.Work;
        float level = work.relevantSkills.NullOrEmpty() || pawn.skills == null ? weights.UnskilledLevel : Authority.Skill(pawn, work);
        if (pawn.story?.traits != null)
        {
            foreach ((TraitDef trait, int degree, WorkTypeDef target, float delta) in traitWeights)
            {
                if (target == work && pawn.story.traits.HasTrait(trait, degree)) level += delta;
            }
        }
        level += IdeoValues.WorkFit(pawn, work, crisis);
        float goal = NarrativeComponent.WorkGoalWeight(pawn, work);
        if (goal > 0f && crisis && !Survival(work)) goal = 0f;
        level += weights.NarrativeGoalWeight * goal;
        float capacity = 1f;
        foreach (WorkGiverDef giver in work.workGiversByPriority)
        {
            foreach (PawnCapacityDef needed in giver.requiredCapacities ?? new List<PawnCapacityDef>())
            {
                capacity = Math.Min(capacity, pawn.health.capacities.GetLevel(needed));
            }
        }
        return Math.Max(weights.FitFloor, level / Math.Max(0.01f, weights.SkillScale)) * Math.Max(0f, capacity);
    }

    private static WorkAssignment Row(ColonyMindComponent state, Pawn pawn)
    {
        WorkAssignment row = state.workAssignments.FirstOrDefault(a => a.Actor == pawn.thingIDNumber);
        if (row == null && state.workAssignments.Count < Limits.MaxRecords)
        {
            row = new WorkAssignment { Actor = pawn.thingIDNumber };
            state.workAssignments.Add(row);
        }
        if (row != null && !WorkLeases.Validate(row.Allocations ??= new(), DefDatabase<WorkTypeDef>.DefCount)) row.Allocations.Clear();
        return row;
    }

    private static bool Free(WorkAssignment row, Pawn pawn, PawnMind mind, WorkTypeDef work, int now)
    {
        WorkLease lease = row.Allocations.FirstOrDefault(l => l.Work == work.defName);
        if (!Priorities.Mine(pawn, mind, work, now))
        {
            if (lease != null) row.Allocations.Remove(lease);
            return false;
        }
        if (row.Active && row.Work == work.defName) return false;
        if (mind.tasks.Any(task => task.work == work.defName && task.restore >= 0 && task.Open(now))) return false;
        return lease == null || pawn.workSettings.GetPriority(work) == lease.Set;
    }

    private static void Lease(WorkAssignment row, Pawn pawn, WorkTypeDef work, int current, int priority)
    {
        WorkLease lease = row.Allocations.FirstOrDefault(l => l.Work == work.defName);
        if (lease == null) row.Allocations.Add(new WorkLease { Pawn = pawn.thingIDNumber, Work = work.defName, Before = current, Set = priority });
        else lease.Set = priority;
    }

    private static void ReleaseDeparted(ColonyMindComponent state, List<Pawn> colonists, int now)
    {
        foreach (WorkAssignment row in state.workAssignments.Where(r => r.Allocations?.Count > 0 && !colonists.Any(p => p.thingIDNumber == r.Actor && p.Spawned)))
        {
            foreach (WorkLease lease in row.Allocations) WorkLeases.Release(lease, now);
            row.Allocations.Clear();
        }
    }

    private static void ReleaseAll(ColonyMindComponent state, int now)
    {
        due.Remove(state.map.uniqueID);
        restingSeen.Remove(state.map.uniqueID);
        passes.Remove(state.map.uniqueID);
        foreach (WorkAssignment row in state.workAssignments.Where(r => r.Allocations?.Count > 0))
        {
            foreach (WorkLease lease in row.Allocations) WorkLeases.Release(lease, now);
            row.Allocations.Clear();
        }
    }

    private static void Bind()
    {
        if (traitWeights != null)
        {
            return;
        }
        var bound = new List<(TraitDef, int, WorkTypeDef, float)>();
        foreach ((string key, Dictionary<string, float> works) in PlannerWeights.Work.TraitWork)
        {
            if (!TraitKeys.TryResolve(key, "work.trait_work", out TraitDef traitDef, out int degree))
            {
                continue;
            }
            foreach ((string name, float delta) in works)
            {
                WorkTypeDef workDef = TraitKeys.Work(name, "work.trait_work");
                if (workDef != null)
                {
                    bound.Add((traitDef, degree, workDef, delta));
                }
            }
        }
        traitWeights = bound;
    }
}

internal static class Research
{
    internal const string Food = "food";
    internal const string Heat = "heat";
    internal const string Defense = "defense";
    internal const string Power = "power";
    internal const string Medicine = "medicine";
    internal const string BenchKind = "researchbench";
    internal static readonly string[] Needs = { Food, Heat, Defense, Power, Medicine };

    private static readonly Dictionary<ResearchProjectDef, List<string>> needsOf = new();
    private static List<ThingDef> benches;

    internal static bool Idle => Find.ResearchManager != null && Find.ResearchManager.GetProject() == null;

    internal static List<Building_ResearchBench> Benches(Map map)
    {
        return map.listerBuildings.AllBuildingsColonistOfClass<Building_ResearchBench>().ToList();
    }

    internal static List<ResearchProjectDef> Available(List<Building_ResearchBench> benches)
    {
        return DefDatabase<ResearchProjectDef>.AllDefsListForReading
            .Where(project => project.baseCost > 0f && project.knowledgeCategory == null && project.CanStartNow && benches.Any(b => project.CanBeResearchedAt(b, true)))
            .ToList();
    }

    internal static (ResearchProjectDef project, string need) Choose(List<ResearchProjectDef> available, ConcernInputs c, ColonyNeeds needs)
    {
        Dictionary<string, float> weights = PlannerWeights.Work.ResearchNeeds;
        if (c.ClimateResearch != null && available.Contains(c.ClimateResearch))
        {
            return (c.ClimateResearch, Heat);
        }
        bool heatShort = c.ClimateExposure > 0f;
        ResearchProjectDef best = null;
        string bestNeed = null;
        float bestWeight = float.MinValue;
        foreach (ResearchProjectDef project in available.OrderBy(p => p.CostApparent).ThenBy(p => p.defName))
        {
            string need = NeedsOf(project).Where(n => (n != Food || c.FoodResearch == project) && (n != Heat || heatShort)).OrderByDescending(n => weights.GetValueOrDefault(n)).FirstOrDefault();
            float weight = need == null ? 0f : weights.GetValueOrDefault(need);
            if (weight > bestWeight)
            {
                best = project;
                bestNeed = need;
                bestWeight = weight;
            }
        }
        return (best, bestNeed);
    }

    private static List<string> NeedsOf(ResearchProjectDef project)
    {
        if (needsOf.TryGetValue(project, out List<string> cached))
        {
            return cached;
        }
        var found = new HashSet<string>();
        foreach (ThingDef def in project.UnlockedDefs.OfType<ThingDef>())
        {
            if (def.building?.isMealSource == true || (def.thingClass != null && typeof(Building_PlantGrower).IsAssignableFrom(def.thingClass))
                || (def.plant?.harvestedThingDef != null && ColonyNeeds.IsFood(def.plant.harvestedThingDef)) || (def.IsNutritionGivingIngestible && ColonyNeeds.IsFood(def)))
            {
                found.Add(Food);
            }
            if (def.comps != null && def.comps.Any(comp => (comp is CompProperties_HeatPusher push && push.heatPerSecond != 0f) || (comp is CompProperties_TempControl control && control.energyPerSecond != 0f)))
            {
                found.Add(Heat);
            }
            if (def.building?.IsTurret == true || def.IsWeapon)
            {
                found.Add(Defense);
            }
            if (def.comps != null && def.comps.Any(comp => comp is CompProperties_Battery || (comp is CompProperties_Power power && power.PowerConsumption < 0f)))
            {
                found.Add(Power);
            }
            if (def.IsMedicine)
            {
                found.Add(Medicine);
            }
        }
        cached = found.ToList();
        needsOf[project] = cached;
        return cached;
    }

    internal static bool BenchPending(Map map)
    {
        return map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
            .Any(thing => thing.Faction == Faction.OfPlayer && thing.def.entityDefToBuild is ThingDef def && def.thingClass != null && typeof(Building_ResearchBench).IsAssignableFrom(def.thingClass));
    }

    internal static List<ThingDef> BenchDefs() => benches ??= DefDatabase<ThingDef>.AllDefsListForReading
        .Where(def => def.category == ThingCategory.Building && def.thingClass != null && typeof(Building_ResearchBench).IsAssignableFrom(def.thingClass)
            && def.BuildableByPlayer && def.blueprintDef != null && def.hasInteractionCell
            && def.comps?.Any(comp => comp is CompProperties_Power power && power.PowerConsumption > 0f) != true)
        .OrderBy(def => def.CostStuffCount + (def.CostList?.Sum(cost => cost.count) ?? 0)).ThenBy(def => def.defName).ToList();

    private static bool Affordable(ThingDef def, ColonyNeeds needs, out ThingDef stuff)
    {
        bool Covers(ThingDef material) => (def.CostList ?? new List<ThingDefCountClass>())
            .All(cost => needs.Available(cost.thingDef) >= cost.count + (cost.thingDef == material ? def.CostStuffCount : 0));
        stuff = null;
        if (!def.MadeFromStuff)
        {
            return Covers(null);
        }
        stuff = needs.Items.Keys.Where(material => material.stuffProps?.CanMake(def) == true && needs.Available(material) >= def.CostStuffCount && Covers(material))
            .OrderBy(material => material.BaseMarketValue).ThenBy(material => material.defName).FirstOrDefault();
        return stuff != null;
    }

    internal static BenchPlan Plan(Map map, ColonyNeeds needs, ColonyMindComponent state)
    {
        var rooms = RoomPlanner.BenchRooms(map, state).Concat(state.rooms.Where(room => RoomPlanner.Built(map, room))).Distinct().ToList();
        foreach (ThingDef def in BenchDefs().Where(def => def.IsResearchFinished))
        {
            if (!Affordable(def, needs, out ThingDef stuff))
            {
                continue;
            }
            foreach (PlannedRoom room in SitePlan.RankRooms(map, state, def, rooms))
            {
                CellRect interior = room.rect.ContractedBy(1);
                foreach (IntVec3 cell in interior.Cells.OrderBy(cell => cell.DistanceToSquared(interior.CenterCell)))
                {
                    foreach (Rot4 rot in new[] { Rot4.North, Rot4.East, Rot4.South, Rot4.West })
                    {
                        CellRect rect = GenAdj.OccupiedRect(cell, rot, def.size);
                        IntVec3 spot = ThingUtility.InteractionCellWhenAt(def, cell, rot, map);
                        if (rect.Cells.All(interior.Contains) && interior.Contains(spot) && spot.GetEdifice(map) == null && !BuildPlanner.HasConstruction(map, spot)
                            && rect.Cells.All(c => c.GetEdifice(map) == null && !BuildPlanner.HasConstruction(map, c))
                            && GenConstruct.CanPlaceBlueprintAt(def, cell, rot, map, stuffDef: stuff).Accepted)
                        {
                            return new BenchPlan(def, stuff, cell, rot, room);
                        }
                    }
                }
            }
        }
        return null;
    }

    internal static string PlaceBench(Map map, ColonyNeeds needs, ColonyMindComponent state, int now, int pawnId)
    {
        BenchPlan plan = Plan(map, needs, state);
        return plan != null && BuildPlanner.TryPlace(map, plan.Def, plan.Cell, plan.Rot, plan.Stuff, BenchKind, state, now, pawnId)
            ? ColonyMindComponent.PlanKindLabel(plan.Room.role)
            : null;
    }

    internal sealed record BenchPlan(ThingDef Def, ThingDef Stuff, IntVec3 Cell, Rot4 Rot, PlannedRoom Room);
}
