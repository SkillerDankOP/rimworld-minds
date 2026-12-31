using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class ExecutionLimits
{
    public int QueryIntervalTicks { get; set; }
    public int RetryTicks { get; set; }
    public int MaxDispatches { get; set; }
    public float MinimumGain { get; set; }
    public int BaseActionTicks { get; set; }
    public int EffortScaleTicks { get; set; }
    public int MaxMonitorRecords { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => QueryIntervalTicks > 0 && RetryTicks > 0 && MaxDispatches > 0 && BaseActionTicks > 0
        && EffortScaleTicks > 0 && MaxMonitorRecords > 0 && float.IsFinite(MinimumGain) && MinimumGain > 0f;
}

internal sealed class CapabilityExecution
{
    public string Goal { get; set; }
    public CapabilityProposal Proposal { get; set; }
    public string Phase { get; set; }
    public string Bill { get; set; }
    public int? Blueprint { get; set; }
    public int? Product { get; set; }
    public int? Installed { get; set; }
    public int Job { get; set; } = -1;
    public int Dispatches { get; set; }
    public int LastDispatch { get; set; }
    public int? ProducedTick { get; set; }
    public int? UsedTick { get; set; }
    public float Baseline { get; set; }
    public float RestAtUse { get; set; }
    public List<int> Resources { get; set; } = new();
    public Dictionary<string, float> BaselineObservation { get; set; }
    public string Direction { get; set; }
    public string Definition { get; set; }
    public Dictionary<string, float> BaselineRates { get; set; }
    public bool HadInterruption { get; set; }
    public int Vetoes { get; set; }
}

internal sealed class NeedObservation
{
    public int Actor { get; set; }
    public string Goal { get; set; }
    public int Tick { get; set; }
    public int NextQuery { get; set; }
    public int? NeedSince { get; set; }
    public double UnmetTicks { get; set; }
    public float Severity { get; set; }
    public float Demand { get; set; }
    public int? ActionableSince { get; set; }
    public int Opportunities { get; set; }
    public int BlockedQueries { get; set; }
    public bool Truncated { get; set; }
    public bool Present { get; set; }
    public float Current { get; set; }
    public float Rate { get; set; }
    public float? Lower { get; set; }
    public float? Upper { get; set; }
    public float ProjectedDeficit { get; set; }
    public string Definition { get; set; }
    public int Epoch { get; set; }
    public bool HasSample { get; set; }
    public float? TicksToLimit { get; set; }
}

internal static class CapabilityPlanner
{
    internal const string Cold = "cold_protection";
    internal const string Thermal = "thermal_comfort";
    internal const string Rest = "rest_support";
    private const string InstallKind = "install";
    private static ExecutionLimits Limits => ColonyDecisionContract.Current.Execution;
    private const int VetoLimit = 2;
    internal static string[] Goals => ObjectiveModel.PawnObjectives.Select(o => o.Id).Append(Cold).ToArray();

    internal static Dictionary<string, float> Observe(Pawn pawn)
    {
        return ObjectiveModel.Observe(pawn);
    }

    internal static float BedEffect(Pawn pawn, StatDef stat = null)
    {
        Building_Bed bed = pawn.ownership?.OwnedBed;
        return bed?.Spawned == true && UsableBed(pawn, bed) ? bed.GetStatValue(stat ?? StatDefOf.BedRestEffectiveness) : 0f;
    }

    internal static bool UsableBed(Pawn pawn, Building_Bed bed)
    {
        return bed.Spawned && bed.Faction == pawn.Faction && !bed.Medical && !bed.ForPrisoners
            && !bed.IsBurning() && RestUtility.CanUseBedEver(pawn, bed.def)
            && (bed.OwnersForReading.Contains(pawn) || bed.OwnersForReading.Count == 0)
            && RestUtility.IsValidBedFor(bed, pawn, pawn, true);
    }

    internal static float Severity(Pawn pawn, string goal)
    {
        ObjectiveSpec spec = ObjectiveModel.Find(goal);
        return spec == null ? 0f : ObjectiveModel.State(spec, Observe(pawn)).Demand;
    }

    internal static bool Holds(ColonyMindComponent state, Pawn pawn) => Active(state).Any(x => x.decision.Actor == pawn.thingIDNumber);

    internal static List<(ColonyDecision decision, DecisionAttempt attempt)> Active(ColonyMindComponent state)
    {
        int now = Find.TickManager.TicksGame;
        if (state.activeTick == now && state.activeCache != null)
        {
            return state.activeCache;
        }
        return Scan(state);
    }

    internal static List<(ColonyDecision decision, DecisionAttempt attempt)> Scan(ColonyMindComponent state)
    {
        return (state.journal?.Decisions ?? new List<ColonyDecision>()).SelectMany(d => d.Attempts.Where(a => a.Execution != null
            && !ColonyDecisionContract.Current.Terminal(a.State)).Select(a => (d, a))).ToList();
    }

    [ThreadStatic] private static Dictionary<int, Thing> thingIndex;
    [ThreadStatic] private static Map thingIndexMap;
    [ThreadStatic] private static bool thingIndexScoped;

    private static void ScopeThings(Map map, bool on)
    {
        thingIndexScoped = on;
        thingIndex = null;
        thingIndexMap = map;
    }

    private static Dictionary<int, Thing> ThingIndex(Map map)
    {
        List<Thing> mapThings = map.listerThings.AllThings;
        var index = new Dictionary<int, Thing>(mapThings.Count);
        foreach (Thing thing in mapThings)
        {
            index.TryAdd(thing.thingIDNumber, thing);
            if (thing is MinifiedThing packed && packed.InnerThing != null) index.TryAdd(packed.InnerThing.thingIDNumber, packed.InnerThing);
        }
        foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
        {
            foreach (Thing thing in (pawn.inventory?.innerContainer ?? Enumerable.Empty<Thing>())
                .Concat(pawn.apparel?.WornApparel ?? Enumerable.Empty<Thing>()).Concat(pawn.equipment?.AllEquipmentListForReading ?? Enumerable.Empty<Thing>())
                .Concat(new[] { pawn.carryTracker?.CarriedThing }))
            {
                if (thing != null) index.TryAdd(thing.thingIDNumber, thing);
            }
        }
        return index;
    }

    internal static Thing FindThing(Map map, int? id)
    {
        if (!id.HasValue) return null;
        if (thingIndexScoped && map == thingIndexMap)
        {
            thingIndex ??= ThingIndex(map);
            return thingIndex.TryGetValue(id.Value, out Thing indexed) ? indexed : null;
        }
        foreach (Thing thing in map.listerThings.AllThings)
        {
            if (thing.thingIDNumber == id) return thing;
            if (thing is MinifiedThing packed && packed.InnerThing?.thingIDNumber == id) return packed.InnerThing;
        }
        foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
        {
            foreach (Thing thing in (pawn.inventory?.innerContainer ?? Enumerable.Empty<Thing>())
                .Concat(pawn.apparel?.WornApparel ?? Enumerable.Empty<Thing>()).Concat(pawn.equipment?.AllEquipmentListForReading ?? Enumerable.Empty<Thing>())
                .Concat(new[] { pawn.carryTracker?.CarriedThing }))
            {
                if (thing?.thingIDNumber == id) return thing;
            }
        }
        return null;
    }

    internal static void Tick(ColonyMindComponent state, int now)
    {
        state.activeCache = Scan(state);
        state.activeTick = now;
        foreach (var entry in state.activeCache.ToList())
        {
            try { Track(state, entry.decision, entry.attempt, now); }
            catch (Exception error)
            {
                Finish(state, entry.decision, entry.attempt, "failed", "execution_exception", now);
                Log.ErrorOnce($"{MindsMod.Tag} capability tracking failed: {error}", Gen.HashCombineInt(entry.decision.Actor, 0x731c));
            }
        }
        if (!state.map.IsPlayerHome) return;
        if (PlannerWeights.Ready) Readiness.Calibrate(state, now);
        var living = ColonyNeeds.ColonistsOf(state.map).Where(p => p.Spawned).OrderBy(p => p.thingIDNumber).ToList();
        var livingIds = living.Select(p => p.thingIDNumber).ToHashSet();
        foreach (Pawn pawn in living)
        {
            Dictionary<string, float> observed = Observe(pawn);
            foreach (ObjectiveSpec spec in ObjectiveModel.PawnObjectives)
            {
                string goal = spec.Id;
                NeedObservation sample = state.needObservations.FirstOrDefault(o => o.Actor == pawn.thingIDNumber && o.Goal == goal);
                if (sample == null)
                {
                    if (state.needObservations.Count >= Limits.MaxMonitorRecords)
                    {
                        NeedObservation old = state.needObservations.Where(o => !livingIds.Contains(o.Actor) || ObjectiveModel.Find(o.Goal) == null).OrderBy(o => o.Tick).FirstOrDefault();
                        state.needObservationDropped++;
                        if (old == null) continue;
                        Telemetry.RecordCapabilityNeed(state.map.uniqueID, old, null, now);
                        state.needObservations.Remove(old);
                    }
                    sample = new NeedObservation { Actor = pawn.thingIDNumber, Goal = goal, Tick = now };
                    state.needObservations.Add(sample);
                }
                if (!observed.TryGetValue(spec.Value, out float current)) continue;
                bool same = sample.Definition == spec.Fingerprint;
                float rate = same && sample.HasSample && now > sample.Tick ? (current - sample.Current) / (now - sample.Tick) : 0f;
                if (!float.IsFinite(rate)) rate = 0f;
                if (sample.Definition != null && !same)
                {
                    Telemetry.RecordCapabilityNeed(state.map.uniqueID, sample, observed, now);
                    sample.Epoch++;
                    sample.UnmetTicks = 0;
                    sample.NeedSince = null;
                }
                sample.Definition = spec.Fingerprint;
                sample.HasSample = true;
                ObjectiveState objective = ObjectiveModel.State(spec, observed, rate);
                ObjectiveState physical = ObjectiveModel.State(spec, observed, physical: true);
                if (!float.IsFinite(objective.Current) || !float.IsFinite(physical.Current)) continue;
                float severity = Math.Clamp(physical.Deficit, 0f, 1f);
                sample.Demand = objective.Demand;
                sample.Current = current;
                sample.Rate = rate;
                sample.Lower = float.IsFinite(objective.Lower) ? objective.Lower : null;
                sample.Upper = float.IsFinite(objective.Upper) ? objective.Upper : null;
                sample.ProjectedDeficit = objective.ProjectedDeficit;
                float delay = rate > 0f ? (objective.Upper - current) / rate : rate < 0f ? (objective.Lower - current) / rate : float.PositiveInfinity;
                sample.TicksToLimit = float.IsFinite(delay) ? Math.Max(0f, delay) : null;
                sample.UnmetTicks += Math.Max(0, now - sample.Tick) * (sample.Severity + severity) / 2d;
                sample.Tick = now;
                sample.Present = true;
                sample.Severity = severity;
                sample.NeedSince = severity > 0f ? sample.NeedSince ?? now : null;
                if (now % Limits.QueryIntervalTicks == 0) Telemetry.RecordCapabilityNeed(state.map.uniqueID, sample, Observe(pawn), now);
            }
        }
        foreach (NeedObservation absent in state.needObservations.Where(o => !livingIds.Contains(o.Actor) || ObjectiveModel.Find(o.Goal) == null))
        { absent.Present = false; absent.Demand = 0f; }
        if (!ColonyMindComponent.Enabled) { state.Skip("capability", "planner_disabled", now); return; }
        if (state.selectRun != null) { state.Skip("capability", "selection_in_progress", now); return; }
        string blocked = null;
        Pawn next = null;
        foreach (Pawn pawn in living.Where(p => Authority.Able(p) && !Holds(state, p))
            .Where(p => state.needObservations.Any(o => o.Actor == p.thingIDNumber && o.Demand > 0f))
            .OrderByDescending(p => state.needObservations.Where(o => o.Actor == p.thingIDNumber && o.Demand > 0f)
                .Max(o => o.Demand + Math.Max(0, now - o.NextQuery) / (float)Limits.QueryIntervalTicks))
            .ThenBy(p => p.thingIDNumber))
        {
            string why = InterruptBlocker(pawn);
            if (why != null) { blocked ??= why; continue; }
            if (!state.needObservations.Any(o => o.Actor == pawn.thingIDNumber && o.Demand > 0f && o.NextQuery <= now)) { blocked ??= "query_cadence"; continue; }
            next = pawn;
            break;
        }
        if (next == null) { state.Skip("capability", blocked ?? "no_demand", now); return; }
        try
        {
            state.selectRun = new SelectRun { Pawn = next, Tick = now, Deadline = state.SelectDeadline(now) };
        }
        catch (Exception error)
        {
            foreach (NeedObservation sample in state.needObservations.Where(o => o.Actor == next.thingIDNumber)) sample.NextQuery = now + Limits.RetryTicks;
            Log.ErrorOnce($"{MindsMod.Tag} capability selection failed: {error}", Gen.HashCombineInt(next.thingIDNumber, 0x731d));
        }
    }

    internal static bool CanInterrupt(Pawn pawn) => InterruptBlocker(pawn) == null;

    internal static string InterruptBlocker(Pawn pawn)
    {
        if (!Authority.Able(pawn)) return "no_authority";
        if (pawn.Drafted) return "actor_drafted";
        if (pawn.jobs == null) return "no_job_tracker";
        if (pawn.Awake() == false) return "actor_asleep";
        if (pawn.CurJob?.playerForced == true) return "player_forced_job";
        if (pawn.jobs.jobQueue.Count > 0) return "job_queue";
        if (pawn.CurJobDef?.casualInterruptible == false || pawn.CurJobDef?.playerInterruptible == false || pawn.CurJob?.bill != null) return "job_not_interruptible";
        string threat = ThreatGate.Blocker(pawn);
        if (threat != null) return threat;
        if (pawn.needs?.food?.CurCategory >= HungerCategory.UrgentlyHungry) return "urgently_hungry";
        if (pawn.needs?.rest?.CurCategory == RestCategory.Exhausted) return "exhausted";
        return null;
    }

    internal sealed class SelectRun
    {
        internal Pawn Pawn;
        internal int Tick, Deadline;
        internal Dictionary<string, float> Observed, Rates;
        internal CapabilitySet Set;
        internal List<CapabilityProposal> Options;
        internal int Next;
        internal readonly List<(CapabilityProposal proposal, string goal, float score, string blocker, OutcomeForecast forecast)> Candidates = new();
        internal bool Done => Options != null && Next >= Options.Count;
    }

    internal static readonly SliceBudget SelectBudget = new();

    private static void Select(ColonyMindComponent state, Pawn pawn, int now)
    {
        SelectRun run = BeginSelect(state, pawn, now);
        EvaluateSelect(state, run, int.MaxValue);
        FinishSelect(state, run);
    }

    internal static Dictionary<string, object> Replay(ColonyMindComponent state, int now)
    {
        Pawn pawn = ColonyNeeds.ColonistsOf(state.map).Where(p => p.Spawned).OrderBy(p => p.thingIDNumber).FirstOrDefault();
        if (pawn == null) return new Dictionary<string, object> { ["skipped"] = "no_pawns" };
        SelectRun linear = BeginSelect(state, pawn, now);
        while (StepSelect(state, linear))
        {
        }
        SelectRun whole = BeginSelect(state, pawn, now);
        EvaluateSelect(state, whole, int.MaxValue);
        SelectRun sliced = BeginSelect(state, pawn, now);
        var budget = new SliceBudget();
        int ticks = 0;
        ScopeThings(state.map, true);
        try
        {
            while (!sliced.Done && ticks < SliceBudget.Window * 4)
            {
                ScopeThings(state.map, true);
                budget.Run(sliced.Options.Count - sliced.Next, now + SliceBudget.Window, now + ticks++, () => StepSelect(state, sliced));
            }
        }
        finally
        {
            ScopeThings(null, false);
        }
        List<string> Describe(SelectRun run) => Ordered(run).Select(c => $"{c.proposal.Action} {c.proposal.Product} {c.proposal.Target} {c.goal} {c.score:R} {c.blocker}").ToList();
        List<string> a = Describe(whole), b = Describe(sliced);
        int first = Enumerable.Range(0, Math.Min(a.Count, b.Count)).FirstOrDefault(i => a[i] != b[i], -1);
        return new Dictionary<string, object>
        {
            ["identical"] = a.SequenceEqual(b), ["reference_identical"] = Describe(linear).SequenceEqual(a), ["pawn"] = pawn.LabelShort, ["candidates"] = a.Count, ["sliced_candidates"] = b.Count, ["slice_ticks"] = ticks,
            ["first_difference"] = first < 0 ? null : $"{a[first]} | {b[first]}",
        };
    }

    internal static Dictionary<string, object> ReplayDiscovery(ColonyMindComponent state)
    {
        var differ = new List<string>();
        int pawns = 0, proposals = 0;
        foreach (Pawn pawn in ColonyNeeds.ColonistsOf(state.map).Where(p => p.Spawned && !p.Downed).OrderBy(p => p.thingIDNumber))
        {
            Dictionary<string, float> observed = Observe(pawn);
            List<ThingDef> extra = Readiness.Demanded(pawn, observed) ? Readiness.Products(pawn) : null;
            string exact;
            CapabilityDiscovery.ExactRecipes = true;
            try { exact = JsonSerializer.Serialize(CapabilityDiscovery.QueryEffects(pawn, ObjectiveModel.Stats, extra: extra)); }
            finally { CapabilityDiscovery.ExactRecipes = false; }
            CapabilitySet fast = CapabilityDiscovery.QueryEffects(pawn, ObjectiveModel.Stats, extra: extra);
            pawns++;
            proposals += fast.Proposals.Count;
            if (JsonSerializer.Serialize(fast) != exact) differ.Add(pawn.LabelShort);
        }
        return new Dictionary<string, object> { ["identical"] = differ.Count == 0, ["pawns"] = pawns, ["proposals"] = proposals, ["differ"] = differ };
    }

    internal static SelectRun BeginSelect(ColonyMindComponent state, Pawn pawn, int now)
    {
        Dictionary<string, float> observed = Observe(pawn);
        Dictionary<string, float> rates = state.needObservations.Where(o => o.Actor == pawn.thingIDNumber)
            .ToDictionary(o => o.Goal, o => o.Rate);
        CapabilitySet set = CapabilityDiscovery.QueryEffects(pawn, ObjectiveModel.Stats,
            extra: Readiness.Demanded(pawn, observed) ? Readiness.Products(pawn) : null);
        foreach (CapabilityProposal proposal in set.Proposals.Where(p => Readiness.Models(DefDatabase<ThingDef>.GetNamedSilentFail(p.Product))))
        {
            proposal.EffectBasis = Readiness.Basis;
            proposal.Requirements.RemoveAll(r => r.Kind == "effect_unmeasured");
        }
        var options = set.Proposals.Concat(AdditionalOptions(pawn, observed)).ToList();
        return new SelectRun { Pawn = pawn, Tick = now, Observed = observed, Rates = rates, Set = set, Options = options };
    }

    internal static void EvaluateSelect(ColonyMindComponent state, SelectRun run, int items)
    {
        ScopeThings(state.map, true);
        try
        {
            for (int done = 0; done < items && !run.Done; done++) StepSelect(state, run);
        }
        finally
        {
            ScopeThings(null, false);
        }
    }

    private static bool StepSelect(ColonyMindComponent state, SelectRun run)
    {
        if (run.Done) return false;
        EvaluateOne(state, run.Pawn, run.Options[run.Next], run.Observed, run.Rates, run.Candidates);
        run.Next++;
        return true;
    }

    internal static void Continue(ColonyMindComponent state, int now)
    {
        SelectRun run = state.selectRun;
        if (run == null) return;
        try
        {
            if (run.Pawn.Dead || !run.Pawn.Spawned || run.Pawn.Map != state.map)
            {
                state.selectRun = null;
                state.Skip("capability", "slice_actor_gone", now);
                return;
            }
            if (run.Options == null)
            {
                SelectRun begun = BeginSelect(state, run.Pawn, now);
                begun.Tick = run.Tick;
                begun.Deadline = run.Deadline;
                state.selectRun = run = begun;
                return;
            }
            ScopeThings(state.map, true);
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                thingIndex = ThingIndex(state.map);
                SelectBudget.Overhead(clock.Elapsed.TotalMilliseconds);
                SelectBudget.Run(run.Options.Count - run.Next, run.Deadline, now, () => StepSelect(state, run));
            }
            finally
            {
                ScopeThings(null, false);
            }
            if (!run.Done) return;
            state.selectRun = null;
            SelectBudget.Passes++;
            run.Tick = now;
            FinishSelect(state, run);
        }
        catch (Exception error)
        {
            state.selectRun = null;
            foreach (NeedObservation sample in state.needObservations.Where(o => o.Actor == run.Pawn.thingIDNumber)) sample.NextQuery = now + Limits.RetryTicks;
            Log.ErrorOnce($"{MindsMod.Tag} capability selection failed: {error}", Gen.HashCombineInt(run.Pawn.thingIDNumber, 0x731d));
        }
    }

    private static void EvaluateOne(ColonyMindComponent state, Pawn pawn, CapabilityProposal proposal, Dictionary<string, float> observed, Dictionary<string, float> rates,
        List<(CapabilityProposal proposal, string goal, float score, string blocker, OutcomeForecast forecast)> candidates)
    {
        {
            string blocker = Usability(pawn, proposal);
            Dictionary<string, float> after = ObjectiveModel.Project(pawn, proposal, observed);
            float gain = ObjectiveModel.Improvement(observed, after, rates);
            string goal = ObjectiveModel.PawnObjectives.OrderByDescending(spec =>
                ObjectiveModel.State(spec, observed, rates.GetValueOrDefault(spec.Id)).ProjectedDeficit
                - ObjectiveModel.State(spec, after, rates.GetValueOrDefault(spec.Id)).ProjectedDeficit).First().Id;
            blocker ??= proposal.Availability != "ready" ? proposal.Availability
                : !float.IsFinite(gain) ? "would_worsen_another_need"
                : gain < Limits.MinimumGain && !proposal.IsUnmeasured ? "insufficient_gain"
                : Claimed(state, proposal) ? "committed_resource" : null;
            Thing target = FindThing(state.map, proposal.Target);
            IntVec3 cell = proposal.Cell == null ? target?.PositionHeld ?? pawn.Position : new(proposal.Cell[0], 0, proposal.Cell[1]);
            float distance = pawn.Position.DistanceTo(cell);
            float ticks = Limits.BaseActionTicks + distance * 60f / Math.Max(0.1f, pawn.GetStatValue(StatDefOf.MoveSpeed)) + (proposal.EffortTicks ?? 0f);
            float materialShare = proposal.Ingredients.Sum(i => (float)i.Count / Math.Max(1, FindThing(state.map, i.Thing)?.stackCount ?? i.Count));
            float score = float.IsFinite(gain) && gain > 0f ? gain / (1f + ticks / Limits.EffortScaleTicks + materialShare)
                : proposal.IsUnmeasured ? Limits.MinimumGain / (1f + ticks / Limits.EffortScaleTicks + materialShare) : 0f;
            var context = OutcomeLearning.Context(pawn);
            context["distance"] = distance;
            context["effort"] = proposal.EffortTicks ?? 0;
            context["deficit"] = ObjectiveModel.State(ObjectiveModel.Find(goal), observed).Deficit;
            context["demand"] = ObjectiveModel.State(ObjectiveModel.Find(goal), observed, rates.GetValueOrDefault(goal)).Demand;
            if (proposal.Recipe != null && DefDatabase<RecipeDef>.GetNamedSilentFail(proposal.Recipe)?.workSkill is SkillDef skill)
                context["skill"] = pawn.skills?.GetSkill(skill)?.Level ?? 0;
            OutcomeForecast forecast = blocker == null ? OutcomeLearning.Forecast(proposal.Action, context, gain, ticks, materialShare) : null;
            candidates.Add((proposal, goal, score, blocker, forecast));
        }
    }

    internal static List<(CapabilityProposal proposal, string goal, float score, string blocker, OutcomeForecast forecast)> Ordered(SelectRun run)
    {
        return run.Candidates.OrderByDescending(c => c.blocker == null)
            .ThenBy(c => c.proposal.Availability == "ready" ? 0 : c.proposal.Availability == "future" ? 1 : 2).ThenByDescending(c => c.score)
            .ThenBy(c => c.proposal.Product, StringComparer.Ordinal).ThenBy(c => c.proposal.Target).ToList();
    }

    internal static void FinishSelect(ColonyMindComponent state, SelectRun run)
    {
        Pawn pawn = run.Pawn;
        int now = run.Tick;
        Dictionary<string, float> observed = run.Observed, rates = run.Rates;
        CapabilitySet set = run.Set;
        var candidates = run.Candidates;
        foreach (NeedObservation sample in state.needObservations.Where(o => o.Actor == pawn.thingIDNumber))
        {
            if (sample.Demand > 0f) sample.NextQuery = now + Limits.QueryIntervalTicks;
            sample.Truncated = set.Truncated;
            bool opportunity = candidates.Any(c => c.goal == sample.Goal && c.blocker == null);
            sample.Opportunities += opportunity ? 1 : 0;
            sample.BlockedQueries += opportunity ? 0 : 1;
            sample.ActionableSince = opportunity ? sample.ActionableSince ?? now : null;
        }
        var ordered = Ordered(run);
        state.journal ??= new DecisionJournal();
        var alternatives = ordered.Take(ColonyDecisionContract.Current.MaxCandidates - 1).Select((c, i) => new DecisionCandidate
        {
            Action = "capability/" + i, Authority = pawn.thingIDNumber, Utility = c.score, Threshold = 0f,
            Reason = c.goal, Blocker = c.blocker, Feasibility = c.proposal.Availability, Capability = c.proposal,
            Forecast = c.forecast,
        }).ToList();
        alternatives.Add(new DecisionCandidate { Action = "wait", Authority = pawn.thingIDNumber, Reason = "no_beneficial_feasible_option", Feasibility = "ready" });
        ColonyDecision decision = state.journal.Begin(pawn.thingIDNumber, now, observed, alternatives);
        if (decision == null) return;
        decision.Scope = "capability";
        decision.Policy = "outcome-" + OutcomeLearning.Mode + "-v1";
        DecisionCandidate selected = OutcomeLearning.Choose(alternatives);
        if (selected != null)
        {
            DecisionAttempt attempt = state.journal.Plan(decision, selected.Action, now);
            state.activeTick = -1;
            attempt.SelectionProbability = selected.ChoiceProbability;
            attempt.Execution = new CapabilityExecution
            {
                Goal = selected.Reason, Proposal = selected.Capability, Phase = selected.Capability.Action,
                BaselineObservation = observed,
                BaselineRates = new(rates),
                Direction = ObjectiveModel.Direction(ObjectiveModel.Find(selected.Reason), observed, rates.GetValueOrDefault(selected.Reason)),
                Definition = ObjectiveModel.Find(selected.Reason).Fingerprint,
                Resources = ResourceIds(selected.Capability).Distinct().ToList(),
            };
            if (!Dispatch(state, pawn, attempt, now)) Finish(state, decision, attempt, "blocked", "dispatch_revalidation", now);
            else
            {
                state.journal.Advance(attempt, "issued", now, "native_job_issued");
                string product = ProductLabel(selected.Capability);
                string action = selected.Capability.Action == "stock" && Readiness.Weapon(DefDatabase<ThingDef>.GetNamedSilentFail(selected.Capability.Product))
                    ? "equip" : selected.Capability.Action;
                string phrase = ("Minds_Capability_" + action).Translate(product).Resolve().StripTags();
                string reason = "Minds_CapabilityObjective".Translate(ObjectiveModel.Find(selected.Reason)?.Label ?? selected.Reason.Replace('_', ' ')).Resolve();
                PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn, true);
                bool repeat = mind?.decisions.LastOrDefault() is MindDecision last && last.text == phrase && now - last.tick < GenDate.TicksPerDay;
                if (!repeat)
                {
                    DecisionRecord.Write(pawn, selected.Reason, phrase, reason);
                }
                else
                {
                    NarrativeComponent.Count("repeat_decision:" + selected.Capability.Action);
                    state.decisionsBy[pawn.thingIDNumber] = state.decisionsBy.GetValueOrDefault(pawn.thingIDNumber) + 1;
                }
            }
            state.activeCache = Scan(state);
        }
        ColonyDecisions.Emit(state, decision, now);
    }

    private static string Usability(Pawn pawn, CapabilityProposal p)
    {
        if (p.Action == "relocate") return p.Cell == null ? "no_destination" : null;
        if (p.Action == MoodCauses.SatisfyNeed) return MoodCauses.NeedOf(p.Product) == null ? "unknown_need" : null;
        ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(p.Product);
        Thing target = FindThing(pawn.Map, p.Target);
        if (Readiness.Weapon(def)) return Readiness.Blocker(pawn, def, target, p.Action);
        if (def?.apparel != null)
        {
            if (pawn.apparel == null || p.Action is not ("stock" or "recipe" or "remove_apparel")) return "unsupported_action";
            if (p.Action == "remove_apparel")
                return target is Apparel worn && worn.Wearer == pawn && pawn.outfits?.forcedHandler.IsForced(worn) != true ? null : "forced_or_not_worn";
            if (pawn.outfits?.CurrentApparelPolicy?.filter.Allows(def) == false) return "apparel_policy";
            if (ObjectiveModel.Conflicts(pawn, def).Any(a => pawn.outfits?.forcedHandler.IsForced(a) == true)) return "forced_apparel";
            if (target is Apparel apparel && (apparel.Wearer != null || apparel.IsBurning())) return "unavailable_apparel";
            return null;
        }
        if (def?.IsBed == true && RestUtility.CanUseBedEver(pawn, def))
            return target is Building_Bed bed && !UsableBed(pawn, bed) ? "bed_unusable" : null;
        return "unsupported_use";
    }

    private static IEnumerable<CapabilityProposal> AdditionalOptions(Pawn pawn, Dictionary<string, float> observed)
    {
        foreach (Apparel apparel in pawn.apparel?.WornApparel ?? Enumerable.Empty<Apparel>())
        {
            var removal = new CapabilityProposal { Actor = pawn.thingIDNumber, Action = "remove_apparel", Product = apparel.def.defName, Target = apparel.thingIDNumber };
            foreach (EffectMapping effect in ColonyDecisionContract.Current.EffectMappings.Where(e => e.Kind == "apparel"))
            {
                StatDef stat = DefDatabase<StatDef>.GetNamedSilentFail(effect.Stat);
                if (stat != null) removal.Effects[effect.Stat] = -apparel.GetStatValue(stat);
            }
            yield return removal;
        }
        foreach (CapabilityProposal remedy in MoodOptions(pawn, observed)) yield return remedy;
        ObjectiveSpec thermal = ObjectiveModel.Find(Thermal);
        if (thermal != null && ObjectiveModel.State(thermal, observed).Deficit <= 0f) yield break;
        int checks = 0;
        foreach (IntVec3 cell in GenRadial.RadialCellsAround(pawn.Position, ColonyDecisionContract.Current.Discovery.PlacementRadiusCells, true))
        {
            if (++checks > ColonyDecisionContract.Current.Discovery.MaxPlacementChecks) yield break;
            if (!cell.InBounds(pawn.Map) || !cell.Standable(pawn.Map) || cell.IsForbidden(pawn) || cell.Fogged(pawn.Map)
                || !pawn.CanReach(cell, PathEndMode.OnCell, Danger.Some) || !pawn.CanReserve(cell)) continue;
            var effect = new Dictionary<string, float>();
            foreach (ObservationBinding binding in ColonyDecisionContract.Current.Observations.Where(b => b.Source == "temperature"))
                effect[binding.Metric] = cell.GetTemperature(pawn.Map);
            if (effect.All(e => observed.GetValueOrDefault(e.Key) == e.Value)) continue;
            yield return new CapabilityProposal
            {
                Actor = pawn.thingIDNumber, Product = pawn.def.defName, Action = "relocate", CountBasis = "location",
                Cell = new[] { cell.x, cell.z }, ObservationEffects = effect,
            };
        }
    }

    private static IEnumerable<CapabilityProposal> MoodOptions(Pawn pawn, Dictionary<string, float> observed)
    {
        if (!ColonyDecisionContract.Current.Objectives.Any(spec => spec.Value == "mood" && ObjectiveModel.State(spec, observed).Demand > 0f)) yield break;
        foreach (MoodRemedy remedy in MoodCauses.Remedies(pawn)) yield return MoodProposal(pawn, remedy);
    }

    private static CapabilityProposal MoodProposal(Pawn pawn, MoodRemedy remedy)
    {
        var proposal = new CapabilityProposal { Actor = pawn.thingIDNumber, Action = MoodCauses.SatisfyNeed, Product = remedy.Key, CountBasis = "need", EffectBasis = "thought_worker_probe" };
        foreach (EffectMapping effect in ColonyDecisionContract.Current.EffectMappings.Where(e => e.Kind == "need")) proposal.Effects[effect.Stat] = remedy.Relief;
        foreach (ThoughtDef cause in remedy.Causes) proposal.Effects["thought:" + cause.defName] = 1f;
        return proposal;
    }

    private static string ProductLabel(CapabilityProposal p) => p.Action == MoodCauses.SatisfyNeed
        ? MoodCauses.Label(p.Product)
        : DefDatabase<ThingDef>.GetNamed(p.Product).label;

    private static IEnumerable<int> ResourceIds(CapabilityProposal p)
    {
        if (p.Target.HasValue) yield return p.Target.Value;
        foreach (MaterialBinding ingredient in p.Ingredients) yield return ingredient.Thing;
    }

    private static bool Claimed(ColonyMindComponent state, CapabilityProposal p) => Active(state)
        .Any(e => e.attempt.Execution.Resources.Intersect(ResourceIds(p)).Any()
            || (p.Cell != null && e.attempt.Execution.Proposal.Cell?.SequenceEqual(p.Cell) == true))
        || ResourceIds(p).Any(id => CapacityPlanner.Active(state).Any(e => e.attempt.Capacity.Resources.Contains(id)));

    private static bool SameBinding(CapabilityProposal a, CapabilityProposal b) => a.Actor == b.Actor && a.Action == b.Action
        && a.Target == b.Target && a.Product == b.Product && a.Recipe == b.Recipe && a.Stuff == b.Stuff
        && a.Rotation == b.Rotation && (a.Cell == null ? b.Cell == null : b.Cell != null && a.Cell.SequenceEqual(b.Cell))
        && a.Ingredients.Select(i => (i.Thing, i.Count)).OrderBy(i => i.Thing).SequenceEqual(b.Ingredients.Select(i => (i.Thing, i.Count)).OrderBy(i => i.Thing));

    private static bool Dispatch(ColonyMindComponent state, Pawn pawn, DecisionAttempt attempt, int now)
    {
        CapabilityExecution run = attempt.Execution;
        CapabilityProposal p = run.Proposal;
        if (!CanInterrupt(pawn) || run.Dispatches >= Limits.MaxDispatches) return false;
        Dictionary<string, float> observedNow = Observe(pawn);
        Dictionary<string, float> ratesNow = state.needObservations.Where(o => o.Actor == pawn.thingIDNumber).ToDictionary(o => o.Goal, o => o.Rate);
        Job job;
        Job then = null;
        JobTag tag = JobTag.Misc;
        Thing target = FindThing(state.map, run.Product ?? p.Target);
        if (run.Phase == "recipe")
        {
            CapabilityProposal fresh = CapabilityDiscovery.Query(pawn, DefDatabase<ThingDef>.GetNamed(p.Product)).Proposals
                .FirstOrDefault(q => q.Availability == "ready" && SameBinding(p, q));
            if (fresh == null || target is not IBillGiver giver) return false;
            RecipeDef recipe = DefDatabase<RecipeDef>.GetNamed(p.Recipe);
            Bill_Production bill = BillService.Counted(giver, recipe, 1, made =>
            {
                made.SetPawnRestriction(pawn);
                made.ingredientFilter.SetDisallowAll();
                foreach (MaterialBinding binding in p.Ingredients) made.ingredientFilter.SetAllow(DefDatabase<ThingDef>.GetNamed(binding.Def), true);
            });
            if (bill == null) return false;
            run.Bill = bill.GetUniqueLoadID();
            UnfinishedThing unfinished = bill is Bill_ProductionWithUft uftBill ? Unfinished(pawn, uftBill) : null;
            Job haulOff;
            if (unfinished != null)
            {
                job = JobMaker.MakeJob(JobDefOf.DoBill, (Thing)giver);
                job.bill = bill;
                job.targetQueueB = new List<LocalTargetInfo> { unfinished };
                job.countQueue = new List<int> { 1 };
                job.haulMode = HaulMode.ToCellNonStorage;
                haulOff = WorkGiverUtility.HaulStuffOffBillGiverJob(pawn, giver, unfinished);
            }
            else
            {
                var materials = p.Ingredients.Select(i => new ThingCount(FindThing(state.map, i.Thing), i.Count)).ToList();
                job = WorkGiver_DoBill.TryStartNewDoBillJob(pawn, bill, giver, materials, out haulOff, dontCreateJobIfHaulOffRequired: false);
            }
            if (job == null) { giver.BillStack.Delete(bill); run.Bill = null; return false; }
            if (haulOff != null)
            {
                then = job;
                job = haulOff;
            }
        }
        else if (run.Phase == "install")
        {
            if (target is not MinifiedThing packed || CapabilityDiscovery.Access(pawn, packed) != null) return false;
            CapabilityProposal fresh = CapabilityDiscovery.Query(pawn, packed.InnerThing.def).Proposals
                .FirstOrDefault(q => q.Availability == "ready" && q.Target == packed.thingIDNumber && q.Action == "install");
            if (fresh?.Cell == null) return false;
            if (p.Cell != null && !SameBinding(p, fresh)) return false;
            foreach (StatDef stat in ObjectiveModel.Stats) fresh.Effects[stat.defName] = packed.InnerThing.GetStatValue(stat);
            if (!Worthwhile(observedNow, fresh, pawn, ratesNow)) return false;
            run.Installed = packed.InnerThing.thingIDNumber;
            IntVec3 cell = new(fresh.Cell[0], 0, fresh.Cell[1]);
            Rot4 rotation = new(fresh.Rotation.Value);
            Blueprint_Install blueprint = BuildService.Install(state, packed, cell, rotation, InstallKind, pawn.thingIDNumber, now);
            if (blueprint == null) return false;
            run.Blueprint = blueprint.thingIDNumber;
            run.Resources.Add(blueprint.thingIDNumber);
            WorkGiver_Scanner worker = DefDatabase<WorkGiverDef>.AllDefsListForReading
                .Where(w => w.giverClass == typeof(WorkGiver_ConstructDeliverResourcesToBlueprints) && w.workType == WorkTypeDefOf.Construction)
                .Select(w => w.Worker).OfType<WorkGiver_Scanner>().FirstOrDefault();
            job = worker?.JobOnThing(pawn, blueprint);
            if (job == null) { blueprint.Destroy(); run.Blueprint = null; return false; }
        }
        else if (p.Action == MoodCauses.SatisfyNeed)
        {
            MoodRemedy remedy = MoodCauses.Remedies(pawn).FirstOrDefault(r => r.Key == p.Product);
            if (remedy == null) return false;
            CapabilityProposal fresh = MoodProposal(pawn, remedy);
            if (!Worthwhile(observedNow, fresh, pawn, ratesNow) || !MoodCauses.Commit(pawn, remedy)) return false;
            run.Proposal.Effects = fresh.Effects;
            run.RestAtUse = observedNow.GetValueOrDefault(ObjectiveModel.Find(run.Goal)?.SuccessMetric ?? "mood");
            job = remedy.Job;
            tag = remedy.Tag;
        }
        else if (p.Action == "relocate")
        {
            IntVec3 cell = new(p.Cell[0], 0, p.Cell[1]);
            if (!cell.InBounds(state.map) || cell.IsForbidden(pawn) || !pawn.CanReserveAndReach(cell, PathEndMode.OnCell, Danger.Some)) return false;
            p.ObservationEffects = ColonyDecisionContract.Current.Observations.Where(b => b.Source == "temperature")
                .ToDictionary(b => b.Metric, b => cell.GetTemperature(state.map));
            var observed = Observe(pawn);
            if (!Worthwhile(observed, p, pawn, ratesNow)) return false;
            job = JobMaker.MakeJob(JobDefOf.Goto, cell);
        }
        else if (p.Action == "remove_apparel")
        {
            if (target is not Apparel removed || Usability(pawn, p) != null || ClimatePreparedness.Undresses(pawn, null, removed, Find.TickManager.TicksGame)) return false;
            foreach (StatDef stat in ObjectiveModel.Stats) p.Effects[stat.defName] = -removed.GetStatValue(stat);
            if (!Worthwhile(observedNow, p, pawn, ratesNow)) return false;
            run.Product = removed.thingIDNumber;
            job = JobMaker.MakeJob(JobDefOf.RemoveApparel, removed);
        }
        else if (target is ThingWithComps weapon && Readiness.Weapon(weapon.def))
        {
            var current = new CapabilityProposal { Action = "stock", Product = weapon.def.defName, Target = weapon.thingIDNumber, EffectBasis = Readiness.Basis };
            if (CapabilityDiscovery.Access(pawn, weapon) != null || Usability(pawn, current) != null
                || !Worthwhile(Observe(pawn), current, pawn, ratesNow)) return false;
            run.Product = weapon.thingIDNumber;
            job = JobMaker.MakeJob(JobDefOf.Equip, weapon);
        }
        else if (target is Apparel apparel)
        {
            var current = new CapabilityProposal { Action = "stock", Product = apparel.def.defName, Target = apparel.thingIDNumber };
            foreach (StatDef stat in ObjectiveModel.Stats) current.Effects[stat.defName] = apparel.GetStatValue(stat);
            var observed = Observe(pawn);
            if (CapabilityDiscovery.Access(pawn, apparel) != null || Usability(pawn, current) != null
                || ClimatePreparedness.Undresses(pawn, apparel.def, null, Find.TickManager.TicksGame) || !Worthwhile(observed, current, pawn, ratesNow)) return false;
            run.Product = apparel.thingIDNumber;
            job = JobMaker.MakeJob(JobDefOf.Wear, apparel);
        }
        else
        {
            if (target is not Building_Bed bed || !UsableBed(pawn, bed)) return false;
            var current = new CapabilityProposal { Action = "use", Product = bed.def.defName, Target = bed.thingIDNumber };
            foreach (StatDef stat in ObjectiveModel.Stats) current.Effects[stat.defName] = bed.GetStatValue(stat);
            if (!float.IsFinite(ObjectiveModel.Improvement(observedNow, ObjectiveModel.Project(pawn, current, observedNow), ratesNow))) return false;
            run.Product = bed.thingIDNumber;
            if (!bed.OwnersForReading.Contains(pawn)) pawn.ownership.ClaimBedIfNonMedical(bed);
            if (pawn.needs.rest.CurLevel >= (ObjectiveModel.Find(run.Goal)?.PhysicalLower ?? Need_Rest.ThreshTired)) return true;
            run.RestAtUse = pawn.needs.rest.CurLevel;
            job = JobMaker.MakeJob(JobDefOf.LayDown, bed);
        }
        run.Dispatches++;
        run.LastDispatch = now;
        run.Job = job.loadID;
        bool issued = pawn.jobs.TryTakeOrderedJob(job, tag, requestQueueing: false);
        job.playerForced = false;
        if (issued && then != null) pawn.jobs.jobQueue.EnqueueFirst(then, tag);
        if (!issued) Cleanup(state, run);
        state.Dirty(ViewDirty.World);
        return issued;
    }

    private static UnfinishedThing Unfinished(Pawn pawn, Bill_ProductionWithUft bill)
    {
        return bill.recipe.unfinishedThingDef == null ? null : pawn.Map.listerThings.ThingsOfDef(bill.recipe.unfinishedThingDef).OfType<UnfinishedThing>()
            .Where(t => t.Recipe == bill.recipe && t.Creator == pawn && !t.IsForbidden(pawn) && t.ingredients.TrueForAll(x => bill.IsFixedOrAllowedIngredient(x.def))
                && pawn.CanReserveAndReach(t, PathEndMode.Touch, Danger.Deadly))
            .OrderBy(t => t.Position.DistanceToSquared(pawn.Position)).FirstOrDefault();
    }

    private static bool Worthwhile(Dictionary<string, float> observed, CapabilityProposal proposal, Pawn pawn, Dictionary<string, float> rates)
    {
        float gain = ObjectiveModel.Improvement(observed, ObjectiveModel.Project(pawn, proposal, observed), rates);
        return float.IsFinite(gain) && (gain >= Limits.MinimumGain || (proposal.IsUnmeasured && gain >= 0f));
    }

    private static void Track(ColonyMindComponent state, ColonyDecision decision, DecisionAttempt attempt, int now)
    {
        CapabilityExecution run = attempt.Execution;
        Pawn pawn = state.map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == decision.Actor);
        if (!ColonyMindComponent.Enabled || !Authority.Able(pawn) || pawn.Drafted)
        { Finish(state, decision, attempt, "cancelled", "actor_or_planner_unavailable", now); return; }
        if (now >= attempt.Deadline) { Finish(state, decision, attempt, "expired", "benefit_unobserved", now); return; }
        ObjectiveSpec objective = ObjectiveModel.Find(run.Goal);
        if (objective == null || run.BaselineObservation == null || run.Definition != objective.Fingerprint)
        { Finish(state, decision, attempt, "cancelled", "objective_model_changed", now); return; }
        bool ownJob = pawn.CurJob?.loadID == run.Job || (run.Bill != null && pawn.CurJob?.bill?.GetUniqueLoadID() == run.Bill);
        if (ownJob) run.Job = pawn.CurJob.loadID;
        if (run.Phase == "recipe" && run.Bill != null && FindThing(state.map, run.Proposal.Target) is IBillGiver giver)
        {
            Bill_Production bill = giver.BillStack.Bills.OfType<Bill_Production>().FirstOrDefault(b => b.GetUniqueLoadID() == run.Bill);
            if (bill != null && !ManagedBill(bill, run))
            { Finish(state, decision, attempt, "cancelled", "bill_edited", now); return; }
        }
        if (ownJob && !CanInterruptForTracking(pawn))
        { Finish(state, decision, attempt, "cancelled", "higher_priority_need_or_threat", now); return; }
        if (ownJob && attempt.State == "issued") state.journal.Advance(attempt, "running", now, "native_job_running");
        if (run.Proposal.Action == MoodCauses.SatisfyNeed)
        {
            if (!ownJob && attempt.State == "running") run.UsedTick ??= now;
            if (run.UsedTick.HasValue)
            {
                string settled = Improvement(pawn, run, objective, now);
                if (settled != null) Finish(state, decision, attempt, "succeeded", settled, now);
                else if (now - run.UsedTick.Value >= Limits.RetryTicks) Finish(state, decision, attempt, "failed", "measured_mood_unchanged", now);
                return;
            }
            if (ownJob) { ColonyDecisions.Emit(state, decision, now); return; }
            if (now - run.LastDispatch >= Limits.RetryTicks) Finish(state, decision, attempt, "failed", "need_job_not_started", now);
            return;
        }
        bool bedUse = pawn.CurrentBed()?.thingIDNumber == run.Product && pawn.CurJobDef == JobDefOf.LayDown;
        bool used = run.Proposal.Action == "relocate" ? run.UsedTick.HasValue || pawn.Position == new IntVec3(run.Proposal.Cell[0], 0, run.Proposal.Cell[1])
            : run.Proposal.Action == "remove_apparel" ? !pawn.apparel.WornApparel.Any(a => a.thingIDNumber == run.Product)
            : pawn.apparel.WornApparel.Any(a => a.thingIDNumber == run.Product) || bedUse
                || run.Product.HasValue && pawn.equipment?.Primary?.thingIDNumber == run.Product;
        if (used)
        {
            string reason = Improvement(pawn, run, objective, now);
            if (reason != null) { Finish(state, decision, attempt, "succeeded", reason, now); return; }
        }
        if (run.Phase == "recipe" && run.ProducedTick.HasValue)
        {
            CleanupBill(state, run);
            Thing product = FindThing(state.map, run.Product);
            if (product == null) { Finish(state, decision, attempt, "failed", "produced_target_lost", now); return; }
            run.Phase = product is MinifiedThing ? "install" : "consume";
            run.Resources = new() { product.thingIDNumber };
            run.Dispatches = 0;
            run.Job = -1;
            run.LastDispatch = now - Limits.RetryTicks;
        }
        if (run.Phase == "install" && FindThing(state.map, run.Installed) is Building_Bed installed && installed.Spawned)
        {
            run.Product = installed.thingIDNumber;
            run.Resources = new() { installed.thingIDNumber };
            run.Phase = "consume";
            run.Dispatches = 0;
            run.Job = -1;
            run.LastDispatch = now - Limits.RetryTicks;
        }
        if (pawn.CurrentBed()?.thingIDNumber == run.Product && pawn.CurJobDef == JobDefOf.LayDown)
        {
            if (!run.UsedTick.HasValue) { run.UsedTick = now; run.RestAtUse = pawn.needs.rest.CurLevel; }
            ColonyDecisions.Emit(state, decision, now);
            return;
        }
        if (run.Phase == "consume" && run.Proposal.Action == "recipe" && FindThing(state.map, run.Product) is var made
            && made is not (Apparel or Building_Bed) && !Readiness.Weapon(made?.def))
        {
            string reason = Improvement(pawn, run, objective, now);
            if (reason != null) { Finish(state, decision, attempt, "succeeded", reason, now); return; }
            return;
        }
        if (ownJob) { ColonyDecisions.Emit(state, decision, now); return; }
        if (run.Phase == "install" && run.Job < 0)
        {
            if (!Dispatch(state, pawn, attempt, now)) Finish(state, decision, attempt, "blocked", "installation_revalidation", now);
            return;
        }
        if (run.Phase == "recipe" || run.Phase == "install")
        {
            if (pawn.CurJob?.playerForced == true)
            { Finish(state, decision, attempt, "cancelled", "player_interruption", now); return; }
            if (now - run.LastDispatch < Limits.RetryTicks) return;
            if (!Resume(state, pawn, attempt, now)) Finish(state, decision, attempt, "failed", run.Phase == "recipe" ? "production_interrupted" : "installation_interrupted", now);
            return;
        }
        Thing target = FindThing(state.map, run.Product ?? run.Proposal.Target);
        if (pawn.CurJob == null && run.Job >= 0)
        {
            run.Vetoes++;
            run.Job = -1;
            if (run.Vetoes >= VetoLimit) { Finish(state, decision, attempt, "failed", "foreign_veto", now); return; }
        }
        if (run.Proposal.Action != "relocate" && (target == null || target.Destroyed)) { Finish(state, decision, attempt, "failed", "target_lost", now); return; }
        if (now - run.LastDispatch < Limits.RetryTicks) return;
        if (!CanInterrupt(pawn)) { Finish(state, decision, attempt, "cancelled", "higher_priority_or_player_job", now); return; }
        if (!Dispatch(state, pawn, attempt, now)) Finish(state, decision, attempt, "blocked", "use_revalidation", now);
    }

    private static string Improvement(Pawn pawn, CapabilityExecution run, ObjectiveSpec objective, int now)
    {
        Dictionary<string, float> observed = Observe(pawn);
        if (objective.SuccessMetric != null)
        {
            if (!run.UsedTick.HasValue) { run.UsedTick = now; run.RestAtUse = observed.GetValueOrDefault(objective.SuccessMetric); return null; }
            return observed.GetValueOrDefault(objective.SuccessMetric) > run.RestAtUse + objective.SuccessIncrease ? "bound_use_and_measured_recovery" : null;
        }
        ObjectiveState before = ObjectiveModel.State(objective, run.BaselineObservation);
        ObjectiveState after = ObjectiveModel.State(objective, observed);
        if (Math.Max(before.Deficit, before.ProjectedDeficit) - Math.Max(after.Deficit, after.ProjectedDeficit) >= Limits.MinimumGain)
        {
            run.UsedTick = now;
            return "bound_action_and_objective_improved";
        }
        if (ObjectiveModel.Margin(objective, observed, run.Direction) - ObjectiveModel.Margin(objective, run.BaselineObservation, run.Direction) >= Limits.MinimumGain)
        {
            run.UsedTick = now;
            return "bound_action_and_margin_improved";
        }
        return null;
    }

    private static bool Resume(ColonyMindComponent state, Pawn pawn, DecisionAttempt attempt, int now)
    {
        CapabilityExecution run = attempt.Execution;
        run.HadInterruption = true;
        if (!CanInterrupt(pawn) || run.Dispatches >= Limits.MaxDispatches) return false;
        Job job = null;
        if (run.Phase == "recipe")
        {
            Thing table = FindThing(state.map, run.Proposal.Target);
            if (table is not IBillGiver giver) return false;
            Bill_Production bill = giver.BillStack.Bills.OfType<Bill_Production>().FirstOrDefault(b => b.GetUniqueLoadID() == run.Bill);
            if (bill == null || !ManagedBill(bill, run)) return false;
            foreach (WorkGiverDef def in CapabilityIndex.WorkGivers.Where(w => w.fixedBillGiverDefs?.Contains(table.def) == true
                && !pawn.WorkTypeIsDisabled(w.workType)))
            {
                job = ((WorkGiver_DoBill)def.Worker).JobOnThing(pawn, table);
                if (job?.bill == bill) break;
                job = null;
            }
        }
        else if (FindThing(state.map, run.Blueprint) is Blueprint_Install blueprint)
        {
            foreach (WorkGiverDef def in DefDatabase<WorkGiverDef>.AllDefsListForReading.Where(w => w.giverClass == typeof(WorkGiver_ConstructDeliverResourcesToBlueprints)
                && w.workType == WorkTypeDefOf.Construction))
            {
                job = ((WorkGiver_Scanner)def.Worker).JobOnThing(pawn, blueprint);
                if (job != null) break;
            }
        }
        if (job == null) return false;
        run.Dispatches++;
        run.LastDispatch = now;
        run.Job = job.loadID;
        bool issued = pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc, requestQueueing: false);
        job.playerForced = false;
        return issued;
    }

    private static void Finish(ColonyMindComponent state, ColonyDecision decision, DecisionAttempt attempt, string terminal, string reason, int now)
    {
        Pawn pawn = state.map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == decision.Actor);
        if (state.journal.Advance(attempt, terminal, now, reason, pawn == null ? null : Observe(pawn), terminal == "succeeded" ? reason : null))
        {
            attempt.Outcome = OutcomeLearning.Settle(decision, attempt, pawn, now);
            if (terminal != "succeeded" && pawn?.CurJob?.loadID == attempt.Execution.Job) pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
            Cleanup(state, attempt.Execution);
            NeedObservation sample = state.needObservations.FirstOrDefault(o => o.Actor == decision.Actor && o.Goal == attempt.Execution.Goal);
            if (sample != null) sample.NextQuery = now + Limits.RetryTicks;
            ColonyDecisions.Emit(state, decision, now);
        }
    }

    private static bool CanInterruptForTracking(Pawn pawn)
    {
        return !(pawn.needs?.food?.CurCategory >= HungerCategory.UrgentlyHungry) && ThreatGate.Blocker(pawn) == null;
    }

    private static void CleanupBill(ColonyMindComponent state, CapabilityExecution run)
    {
        foreach (IBillGiver giver in state.map.listerBuildings.allBuildingsColonist.OfType<IBillGiver>())
        {
            Bill bill = giver.BillStack?.Bills.FirstOrDefault(b => b.GetUniqueLoadID() == run.Bill);
            if (bill is Bill_Production production && ManagedBill(production, run)) giver.BillStack.Delete(bill);
        }
        run.Bill = null;
    }

    private static bool ManagedBill(Bill_Production bill, CapabilityExecution run)
    {
        return bill.PawnRestriction?.thingIDNumber == run.Proposal.Actor && bill.recipe.defName == run.Proposal.Recipe
            && bill.repeatMode == BillRepeatModeDefOf.RepeatCount && bill.repeatCount is 0 or 1 && !bill.suspended
            && bill.ingredientFilter.AllowedThingDefs.Select(d => d.defName).OrderBy(d => d, StringComparer.Ordinal)
                .SequenceEqual(run.Proposal.Ingredients.Select(i => i.Def).Distinct().OrderBy(d => d, StringComparer.Ordinal));
    }

    private static void Cleanup(ColonyMindComponent state, CapabilityExecution run)
    {
        CleanupBill(state, run);
        if (FindThing(state.map, run.Blueprint) is Blueprint_Install blueprint && !blueprint.Destroyed) blueprint.Destroy();
        run.Resources.Clear();
        state.Dirty(ViewDirty.World);
    }

    internal static void ProductMade(Pawn worker, Bill bill, Thing product)
    {
        ColonyMindComponent state = ColonyMindComponent.For(worker?.Map);
        if (state == null || bill == null) return;
        var active = Active(state).FirstOrDefault(e => e.decision.Actor == worker.thingIDNumber && e.attempt.Execution.Bill == bill.GetUniqueLoadID());
        if (active.attempt == null) return;
        CapabilityExecution run = active.attempt.Execution;
        Thing inner = product is MinifiedThing packed ? packed.InnerThing : product;
        if (inner.def.defName != run.Proposal.Product || inner.Stuff?.defName != run.Proposal.Stuff) return;
        run.Product = product.thingIDNumber;
        run.ProducedTick = Find.TickManager.TicksGame;
        ColonyDecisions.Emit(state, active.decision, Find.TickManager.TicksGame);
    }

    internal static void JobEnded(Pawn pawn, Job job, JobCondition condition)
    {
        if (!ColonyDecisionContract.Ready || condition != JobCondition.Succeeded) return;
        ColonyMindComponent state = ColonyMindComponent.For(pawn?.Map);
        if (state == null || job == null) return;
        var entry = Active(state).FirstOrDefault(e => e.decision.Actor == pawn.thingIDNumber && e.attempt.Execution.Job == job.loadID);
        CapabilityExecution run = entry.attempt?.Execution;
        if (run?.Proposal.Action != "relocate" || run.Proposal.Cell == null) return;
        if (pawn.Position == new IntVec3(run.Proposal.Cell[0], 0, run.Proposal.Cell[1]))
        {
            run.UsedTick = Find.TickManager.TicksGame;
            ColonyDecisions.Emit(state, entry.decision, Find.TickManager.TicksGame);
        }
    }
}

[HarmonyPatch(typeof(GenRecipe), nameof(GenRecipe.MakeRecipeProducts))]
internal static class CapabilityProductObservation
{
    private static void Postfix(Pawn worker, ref IEnumerable<Thing> __result)
    {
        Bill bill = worker?.CurJob?.bill;
        if (bill != null && ColonyMindComponent.For(worker.Map)?.journal != null) __result = Observe(__result, worker, bill);
    }

    private static IEnumerable<Thing> Observe(IEnumerable<Thing> products, Pawn worker, Bill bill)
    {
        foreach (Thing product in products)
        {
            CapabilityPlanner.ProductMade(worker, bill, product);
            yield return product;
        }
    }
}
