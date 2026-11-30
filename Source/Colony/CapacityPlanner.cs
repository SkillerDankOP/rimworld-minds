using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal static class CapacityPlanner
{
    internal static readonly ICapacityDomain[] Domains = { new StorageCapacity(), new ProductionCapacity(), new Acquisition(), new InstallCapacity() };
    private static CapacityContract Limits => CapacityContract.Current;

    internal static IEnumerable<(ColonyDecision decision, DecisionAttempt attempt)> Active(ColonyMindComponent state) =>
        (state.journal?.Decisions ?? new()).SelectMany(d => d.Attempts.Where(a => a.Capacity != null
            && !ColonyDecisionContract.Current.Terminal(a.State)).Select(a => (d, a)));

    internal static bool ResourceClaimed(ColonyMindComponent state, int id, CapacityExecution except = null, float outbid = 0f) =>
        CapabilityPlanner.Active(state).Any(e => e.attempt.Execution.Resources.Contains(id))
        || Active(state).Any(e => e.attempt.Capacity != except && e.attempt.Capacity.Resources.Contains(id) && (outbid <= 0f || Utility(e.attempt.Capacity) >= outbid));

    internal static void Tick(ColonyMindComponent state, int now)
    {
        try { TickCore(state, now); }
        catch (Exception error)
        {
            state.capacityState.NextScan = now + (Limits?.RetryTicks ?? GenTicks.TickRareInterval);
            Log.ErrorOnce($"{MindsMod.Tag} capacity planning failed: {error}", 0x61a02);
        }
    }

    private static void TickCore(ColonyMindComponent state, int now)
    {
        if (Limits == null) { state.Skip("capacity", "contract_missing", now); return; }
        foreach (var entry in Active(state).ToList())
        {
            try { Track(state, entry.decision, entry.attempt, now); }
            catch (Exception error)
            {
                Finish(state, entry.decision, entry.attempt, "failed", "capacity_execution_exception", now);
                Log.ErrorOnce($"{MindsMod.Tag} capacity execution failed: {error}", 0x61a01);
            }
        }
        if (!ColonyMindComponent.Enabled) { state.Skip("capacity", "planner_disabled", now); return; }
        if (!state.map.IsPlayerHome) { state.Skip("capacity", "not_player_home", now); return; }
        if (now < state.capacityState.NextScan) return;
        var live = Active(state).ToList();
        var active = live.Select(e => e.attempt.Capacity).ToList();
        if (active.Count >= Limits.MaxPlans && active.All(r => Utility(r.Proposal) <= 0f)) { state.Skip("capacity", "plans_at_capacity", now); return; }
        state.capacityState.NextScan = now + Limits.ScanIntervalTicks;
        var ready = new List<(ICapacityDomain domain, CapacityObservation observation, int running, int order)>();
        for (int order = 0; order < Domains.Length; order++)
        {
            ICapacityDomain next = Domains[order];
            int running = active.Count(run => run.Proposal.Domain == next.Key);
            if (running >= Limits.PlansFor(next.Key)) state.Skip("capacity", "domain_plan_in_flight", now);
            CapacityObservation observed = next.Observe(state, now);
            if (observed.Truncated)
            { state.Skip("capacity", "observation_truncated", now); state.capacityState.DeficitSince.Remove(next.Key); continue; }
            if (observed.Deficit == 0)
            { state.Skip("capacity", "no_deficit", now); state.capacityState.DeficitSince.Remove(next.Key); continue; }
            state.capacityState.DeficitSince.TryAdd(next.Key, now);
            if (now - state.capacityState.DeficitSince[next.Key] < Limits.PersistenceTicks)
            { state.Skip("capacity", "persistence_wait", now); continue; }
            ready.Add((next, observed, running, order));
        }
        if (ready.Count == 0) return;
        ready = ready.OrderBy(r => r.running).ThenByDescending(r => r.observation.Deficit / (float)Math.Max(r.observation.Deficit, r.observation.RequiredSlots))
            .ThenBy(r => state.capacityState.DeficitSince[r.domain.Key]).ThenBy(r => r.order).ToList();
        if (state.capacityState.Owned.Count >= Limits.MaxOwnedDestinations)
        { state.Skip("capacity", "owned_capacity_exhausted", now); return; }
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(state.map);
        Pawn actor = Authority.Leader(colonists, Authority.Speaker(colonists, state.speakerId))?.Pawn;
        string blocked = !Authority.Able(actor) ? "no_authority"
            : actor.Drafted ? "actor_drafted"
            : !actor.Awake() ? "actor_asleep"
            : actor.CurJob?.playerForced == true ? "player_forced_job"
            : actor.jobs?.jobQueue.Count > 0 ? "job_queue"
            : CapabilityPlanner.Holds(state, actor) ? "capability_plan_in_flight"
            : ThreatGate.Blocker(actor);
        if (blocked != null) { state.Skip("capacity", blocked, now); return; }
        (ICapacityDomain domain, CapacityObservation observation, List<DecisionCandidate> candidates, DecisionCandidate chosen) first = default;
        List<(ColonyDecision decision, DecisionAttempt attempt)> displaced = new();
        foreach ((ICapacityDomain domain, CapacityObservation observation, int running, _) in ready)
        {
            state.capacityState.Observation = observation;
            List<CapacityProposal> proposals = domain.Propose(state, actor, observation);
            if (proposals.Count == 0) state.Skip("capacity", "no_feasible_proposal:" + (observation.Blocker ?? "unknown"), now);
            int offered = proposals.Count;
            proposals = proposals.Where(Valid).ToList();
            if (proposals.Count < offered) state.Skip("capacity", "invalid_proposal:" + domain.Key, now);
            var outbid = new Dictionary<CapacityProposal, List<(ColonyDecision decision, DecisionAttempt attempt)>>();
            foreach (CapacityProposal proposal in proposals.Where(p => p.Blocker == null))
            {
                float worth = Utility(proposal);
                List<int[]> cells = Footprint(state.map, domain, proposal);
                List<int> binds = domain.Binds(proposal).ToList();
                List<string> measures = domain.Measures(proposal).ToList();
                proposal.Blocker = CapacityClaims.Conflict(cells, binds, measures, active.Where(r => Utility(r) >= worth));
                if (proposal.Blocker != null) continue;
                var lose = live.Where(e => Utility(e.attempt.Capacity) < worth
                    && (CapacityClaims.Conflict(cells, binds, measures, new[] { e.attempt.Capacity }) != null
                        || e.attempt.Capacity.Proposal.Stock?.Keys.Any(k => proposal.Stock?.ContainsKey(k) == true) == true)).ToList();
                var scope = live.Except(lose).Where(e => e.attempt.Capacity.Proposal.Domain == domain.Key).ToList();
                if (scope.Count >= Limits.PlansFor(domain.Key) && scope.MinBy(e => Utility(e.attempt.Capacity)) is var weakest
                    && Utility(weakest.attempt.Capacity) < worth) lose.Add(weakest);
                if (live.Count - lose.Count >= Limits.MaxPlans && live.Except(lose).MinBy(e => Utility(e.attempt.Capacity)) is var least
                    && least.attempt != null && Utility(least.attempt.Capacity) < worth) lose.Add(least);
                if (live.Where(e => e.attempt.Capacity.Proposal.Domain == domain.Key).Except(lose).Count() >= Limits.PlansFor(domain.Key) || live.Count - lose.Count >= Limits.MaxPlans)
                    proposal.Blocker = "plan_slots_held_by_higher_value";
                else outbid[proposal] = lose;
            }
            var candidates = proposals.OrderBy(p => p.Blocker != null).ThenByDescending(p => p.Gain / p.Cost)
                .Take(ColonyDecisionContract.Current.MaxCandidates - 1).Select((p, index) => new DecisionCandidate
                {
                    Action = "capacity/" + index, Authority = actor.thingIDNumber, Reason = domain.Key, Capacity = p,
                    Utility = p.Gain / p.Cost, Blocker = p.Blocker, Feasibility = p.Blocker == null ? "ready" : "blocked",
                }).ToList();
            DecisionCandidate chosen = candidates.FirstOrDefault(c => c.Blocker == null && c.Utility > 0);
            if (first.domain == null || chosen != null) first = (domain, observation, candidates, chosen);
            if (chosen != null) { displaced = outbid[chosen.Capacity]; break; }
        }
        if (first.chosen != null) first.chosen.ChoiceProbability = 1;
        first.candidates.Add(new() { Action = "wait", Authority = actor.thingIDNumber, Reason = "no_supported_capacity_option", Feasibility = "ready" });
        state.journal ??= new DecisionJournal();
        ColonyDecision decision = state.journal.Begin(actor.thingIDNumber, now, CapabilityPlanner.Observe(actor), first.candidates);
        if (decision == null) return;
        decision.Scope = "capacity";
        decision.Policy = "capacity-priors-v1";
        if (first.chosen != null)
        {
            CapacityProposal proposal = first.chosen.Capacity;
            ValidateProposal(proposal);
            foreach ((ColonyDecision older, DecisionAttempt weaker) in displaced.Distinct())
            {
                Finish(state, older, weaker, "cancelled", "superseded_by_higher_value_plan", now);
                ColonyDecisions.Emit(state, older, now);
            }
            DecisionAttempt attempt = state.journal.Plan(decision, first.chosen.Action, now);
            attempt.Deadline = checked(now + Schedule(first.domain, proposal));
            attempt.Capacity = new() { Proposal = proposal, Contract = CapacityContract.Hash, BaselineDeficit = first.observation.Deficit,
                BaselineStoredUnits = first.domain.BaselineUnits(state, proposal), Claimed = Footprint(state.map, first.domain, proposal),
                Resources = first.domain.Binds(proposal).Distinct().ToList(), Measures = first.domain.Measures(proposal).ToList() };
            state.capacityState.Observation = first.observation;
            state.journal.Advance(attempt, "issued", now, "capacity_plan_committed");
            Chronicle.Add(Chronicle.Decision, actor, "Minds_CapacityPlan".Translate().Resolve(), "Minds_CapacityReason".Translate(first.observation.Deficit).Resolve());
            state.decisionsBy[actor.thingIDNumber] = state.decisionsBy.GetValueOrDefault(actor.thingIDNumber) + 1;
            Track(state, decision, attempt, now);
        }
        ColonyDecisions.Emit(state, decision, now);
    }

    private static readonly HashSet<string> Gathers = new() { "harvest", "mine", "deconstruct", "hunt", "animal", "gather", "trade" };

    internal static List<int[]> Footprint(Map map, ICapacityDomain domain, CapacityProposal proposal)
    {
        var cells = new HashSet<IntVec3>(domain.Occupies(proposal).Select(c => new IntVec3(c[0], 0, c[1])));
        foreach (CapacityNode node in proposal.Nodes.Where(n => n.Action == "construct" && n.Cell?.Length == 2))
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(node.Product);
            var at = new IntVec3(node.Cell[0], 0, node.Cell[1]);
            var rotation = new Rot4(node.Rotation);
            cells.UnionWith(GenAdj.OccupiedRect(at, rotation, def?.size ?? IntVec2.One).Cells);
            if (def?.hasInteractionCell == true) cells.Add(ThingUtility.InteractionCellWhenAt(def, at, rotation, map));
        }
        return cells.OrderBy(c => c.x).ThenBy(c => c.z).Select(c => new[] { c.x, c.z }).ToList();
    }

    internal static IEnumerable<int> Bound(CapacityProposal proposal, bool targets) => proposal.Nodes
        .SelectMany(n => (n.Targets ?? new List<int>()).Concat(Gathers.Contains(n.Action) && n.Target > 0 ? new[] { n.Target.Value } : Array.Empty<int>()))
        .Concat(targets ? proposal.Targets.Where(t => t.Thing > 0).Select(t => t.Thing) : Enumerable.Empty<int>()).Distinct();

    internal static IEnumerable<string> Measured(CapacityProposal proposal) => proposal.Nodes
        .Where(n => Gathers.Contains(n.Action) && n.Action != "gather").Select(n => n.Product).Concat(proposal.Nodes.Select(n => n.Measure))
        .Concat(proposal.Targets.Select(t => t.Def)).Where(d => !string.IsNullOrWhiteSpace(d) && DefDatabase<ThingDef>.GetNamedSilentFail(d) != null).Distinct();

    internal static bool CellClaimed(ColonyMindComponent state, IntVec3 cell, CapacityExecution except = null) =>
        Active(state).Any(e => e.attempt.Capacity != except && e.attempt.Capacity.Claimed.Any(c => c[0] == cell.x && c[1] == cell.z));

    internal static int StockClaimed(ColonyMindComponent state, ThingDef def, CapacityExecution except = null, float outbid = 0f) => def == null ? 0
        : Active(state).Where(e => e.attempt.Capacity != except && (outbid <= 0f || Utility(e.attempt.Capacity) >= outbid)).Sum(e => e.attempt.Capacity.Proposal.Stock?.GetValueOrDefault(def.defName) ?? 0);

    private static readonly HashSet<string> AcuteMetrics = new() { "food", "rest" };

    private static bool Acute(ColonyMindComponent state)
    {
        foreach (NeedObservation need in state.needObservations.Where(o => o.Present && o.Demand >= Limits.UrgentDemand))
        {
            ObjectiveSpec spec = ObjectiveModel.Find(need.Goal);
            if (spec != null && (AcuteMetrics.Contains(spec.Value) || AcuteMetrics.Contains(spec.WeightMetric))) return true;
        }
        return false;
    }

    private static void Track(ColonyMindComponent state, ColonyDecision decision, DecisionAttempt attempt, int now)
    {
        CapacityExecution run = attempt.Capacity;
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(state.map);
        Pawn leader = Authority.Leader(colonists, Authority.Speaker(colonists, state.speakerId))?.Pawn;
        Pawn actor = colonists.FirstOrDefault(p => p.thingIDNumber == decision.Actor);
        Pawn authority = Authority.Able(actor) && !actor.Drafted ? actor : leader;
        if (!ColonyMindComponent.Enabled || !Authority.Able(authority) || authority.Drafted || run.Contract != CapacityContract.Hash)
        { Finish(state, decision, attempt, "cancelled", "authority_or_contract_changed", now); return; }
        if (now >= attempt.Deadline) { Finish(state, decision, attempt, "expired", "capacity_benefit_unobserved", now); return; }
        ICapacityDomain domain = Domains.SingleOrDefault(d => d.Key == run.Proposal.Domain);
        if (domain == null) { Finish(state, decision, attempt, "cancelled", "authority_or_contract_changed", now); return; }
        if (!domain.Urgent(run) && Acute(state)) { Finish(state, decision, attempt, "cancelled", "urgent_need_precedence", now); return; }
        if (run.Destination >= 0)
        {
            IHaulDestination destination = StorageCapacity.Destination(state.map, run.DestinationKind, run.Destination);
            if (destination == null || StorageCapacity.Binding(destination) != run.DestinationBinding)
            { Finish(state, decision, attempt, "cancelled", "destination_edited_or_lost", now); return; }
        }
        if (run.Construction.HasValue)
        {
            Thing construction = CapabilityPlanner.FindThing(state.map, run.Construction);
            if (construction == null || construction.Destroyed || construction.IsForbidden(Faction.OfPlayer) || !MatchesConstruction(run, construction))
            { Finish(state, decision, attempt, "cancelled", "construction_edited_or_lost", now); return; }
        }
        foreach (WorkLease lease in run.WorkLeases)
        {
            Pawn leased = colonists.FirstOrDefault(p => p.thingIDNumber == lease.Pawn)
                ?? PawnsFinder.AllMapsWorldAndTemporary_Alive.FirstOrDefault(p => p.thingIDNumber == lease.Pawn);
            if (leased == null || !WorkLeases.Held(leased, lease, now))
            { Finish(state, decision, attempt, "cancelled", "work_priority_overridden", now); return; }
        }
        foreach (WorkTypeDef work in domain.WorkNeeded(run))
        {
            if (run.WorkLeases.Any(l => l.Work == work.defName)) continue;
            bool leased = colonists.Where(p => Authority.Able(p) && !p.Drafted && p.workSettings?.EverWork == true && !p.WorkTypeIsDisabled(work))
                .OrderByDescending(p => p.workSettings.GetPriority(work)).ThenBy(p => p.thingIDNumber)
                .Any(p => WorkLeases.Borrow(p, work, run.WorkLeases, now));
            if (!leased) { Finish(state, decision, attempt, "blocked", "no_work_authority", now); return; }
        }
        foreach (CapacityNode node in PrerequisiteGraph.Order(run.Proposal.Nodes, Limits.MaxNodes))
        {
            if (run.Stages.GetValueOrDefault(node.Id) == "done") continue;
            if (node.Requires.Any(id => run.Stages.GetValueOrDefault(id) != "done")) return;
            if (node.Action == "use")
            {
                CapacityObservation observed = domain.Observe(state, now);
                state.capacityState.Observation = observed;
                if (domain.Used(state, run, observed))
                { run.Stages[node.Id] = "done"; Finish(state, decision, attempt, "succeeded", domain.Key == "acquisition" ? "acquired_input_delivered_and_capability_unblocked" : domain.Key == InstallCapacity.Domain ? "packed_building_installed" : "bound_haul_capacity_used_and_backlog_reduced", now); }
                else if (run.Failure != null) Finish(state, decision, attempt, "failed", run.Failure, now);
                else if (observed.Deficit == 0 && run.StoredUnits == 0 && run.Proposal.Targets.All(t => t.Thing <= 0 || CapabilityPlanner.FindThing(state.map, t.Thing) == null))
                    Finish(state, decision, attempt, "cancelled", "need_resolved_without_bound_use", now);
                return;
            }
            bool done = domain.Step(state, run, node, now);
            if (run.Failure != null) { Finish(state, decision, attempt, "failed", run.Failure, now); return; }
            if (done) run.Stages[node.Id] = "done";
            if (!run.HasIssued && (done || run.Stages.GetValueOrDefault(node.Id) == "issued"))
            {
                run.HasIssued = true;
                state.journal.Advance(attempt, "running", now, "native_capacity_stage_issued");
                ColonyDecisions.Emit(state, decision, now);
            }
            if (!done) return;
        }
    }

    private static float Utility(CapacityProposal proposal) => proposal == null || proposal.Cost <= 0f ? 0f : proposal.Gain / proposal.Cost;

    private static float Utility(CapacityExecution run)
    {
        List<CapacityNode> steps = run?.Proposal?.Nodes?.Where(n => n.Action != "use").ToList();
        if (steps == null || steps.Count == 0) return Utility(run?.Proposal);
        float left = steps.Count(n => run.Stages.GetValueOrDefault(n.Id) != "done") / (float)steps.Count;
        return left <= 0f ? float.MaxValue : Utility(run.Proposal) / left;
    }

    private static readonly Dictionary<string, List<int>> overruns = new();

    internal static int Schedule(ICapacityDomain domain, CapacityProposal proposal)
    {
        if (proposal?.LeadTicks is not > 0) return domain.Timeout;
        List<int> seen = overruns.GetValueOrDefault(domain.Key) ?? new List<int>();
        int slack = Math.Max(domain.Timeout / (1 + seen.Count), seen.DefaultIfEmpty(0).Max());
        return (int)Math.Min(int.MaxValue / 4L, (long)proposal.LeadTicks + slack);
    }

    private static void Learn(DecisionAttempt attempt, int now)
    {
        CapacityProposal proposal = attempt.Capacity?.Proposal;
        if (proposal?.LeadTicks is not > 0 || proposal.Domain == null) return;
        if (!overruns.TryGetValue(proposal.Domain, out List<int> seen)) overruns[proposal.Domain] = seen = new List<int>();
        seen.Add(Math.Max(0, now - attempt.Tick - proposal.LeadTicks));
        if (seen.Count > 64) seen.RemoveAt(0);
    }

    private static void Finish(ColonyMindComponent state, ColonyDecision decision, DecisionAttempt attempt, string terminal, string reason, int now)
    {
        if (terminal == "succeeded") Learn(attempt, now);
        Pawn actor = state.map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == decision.Actor);
        if (!state.journal.Advance(attempt, terminal, now, reason, actor == null ? null : CapabilityPlanner.Observe(actor), terminal == "succeeded" ? reason : null)) return;
        CapacityExecution run = attempt.Capacity;
        Domains.FirstOrDefault(d => d.Key == run.Proposal?.Domain)?.Cancel(state, run);
        if (terminal != "succeeded" && CapabilityPlanner.FindThing(state.map, run.Construction) is Thing construction && construction is Blueprint or Frame
            && !construction.IsForbidden(Faction.OfPlayer) && MatchesConstruction(run, construction))
        {
            WorkOpportunities.CensorTarget(state, construction, "capacity_plan_cancelled");
            construction.Destroy(DestroyMode.Cancel);
        }
        run.Resources.Clear();
        run.Claimed.Clear();
        run.Measures.Clear();
        foreach (WorkLease lease in run.WorkLeases)
            WorkLeases.Release(lease, now);
        run.WorkLeases.Clear();
        if (run.Proposal?.Domain != null) state.capacityState.DeficitSince.Remove(run.Proposal.Domain);
        state.capacityState.NextScan = now + Limits.RetryTicks;
        foreach (NeedObservation need in state.needObservations.Where(n => n.Demand >= Limits.UrgentDemand)) need.NextQuery = Math.Min(now, need.NextQuery);
        state.Dirty(ViewDirty.World);
        ColonyDecisions.Emit(state, decision, now);
    }

    internal static void JobEnded(Pawn pawn, Job job, JobCondition condition)
    {
        ColonyMindComponent state = ColonyMindComponent.For(pawn?.Map);
        if (state == null || job == null || condition != JobCondition.Succeeded || job.def != JobDefOf.HaulToCell) return;
        foreach (var entry in Active(state))
        {
            CapacityExecution run = entry.attempt.Capacity;
            int id = job.targetA.Thing?.thingIDNumber ?? -1;
            if (run.Proposal.Targets.Any(t => t.Thing == id) && run.Proposal.Cells.Any(c => job.targetB.Cell == new IntVec3(c[0], 0, c[1])))
            {
                if (!run.HauledTargets.Contains(id)) run.HauledTargets.Add(id);
                ColonyDecisions.Emit(state, entry.decision, Find.TickManager.TicksGame);
            }
        }
    }

    internal static void ConstructionReplaced(Map map, int previous, Thing created)
    {
        ColonyMindComponent state = ColonyMindComponent.For(map);
        if (state == null || created?.Spawned != true) return;
        var entry = Active(state).FirstOrDefault(e => e.attempt.Capacity.Construction == previous);
        if (entry.attempt == null) return;
        CapacityExecution run = entry.attempt.Capacity;
        run.Resources.Remove(previous);
        run.Bind(created.thingIDNumber);
        run.Construction = created.thingIDNumber;
        if (created is Building_Storage storage) StorageCapacity.BindBuilt(state, run, storage);
        ColonyDecisions.Emit(state, entry.decision, Find.TickManager.TicksGame);
    }

    internal static bool MatchesConstruction(CapacityExecution run, Thing thing)
    {
        CapacityNode node = run.Proposal.Nodes.SingleOrDefault(n => n.Action == "construct");
        if (node == null) return false;
        ThingDef product = thing.def.entityDefToBuild as ThingDef ?? thing.def;
        ThingDef stuff = thing is Blueprint blueprint ? blueprint.EntityToBuildStuff() : thing.Stuff;
        return product.defName == node.Product && stuff?.defName == node.Stuff && thing.Position == new IntVec3(node.Cell[0], 0, node.Cell[1])
            && thing.Rotation.AsInt == node.Rotation && thing.Faction == Faction.OfPlayer;
    }

    private static bool Valid(CapacityProposal proposal)
    {
        try { ValidateProposal(proposal); return true; }
        catch (InvalidDataException) { return false; }
    }

    internal static void ValidateProposal(CapacityProposal proposal)
    {
        int maxNodes = Limits?.MaxNodes ?? 128;
        if (proposal == null || !Domains.Any(d => d.Key == proposal.Domain) || !new[] { "zone", "expand", "configure", "construct", "produce", "acquire", "install" }.Contains(proposal.Action)
            || proposal.Domain == InstallCapacity.Domain && (proposal.Action != "install" || proposal.Targets?.Count != 1)
            || proposal.Cells == null || proposal.Cells.Count == 0 || proposal.Cells.Count > (Limits?.MaxAddedCells ?? 128)
            || proposal.Cells.Any(c => c?.Length != 2 || c.Any(n => n < 0))
            || proposal.Cells.Select(c => (c[0], c[1])).Distinct().Count() != proposal.Cells.Count
            || proposal.Targets == null || proposal.Targets.Count == 0 || proposal.Targets.Count > (Limits?.MaxItems ?? 128)
            || proposal.Targets.Any(t => t.Thing < 0 || (t.Thing == 0 && proposal.Domain is not ("production" or "acquisition")) || string.IsNullOrWhiteSpace(t.Def) || t.Count <= 0)
            || proposal.Domain == "production" && !(proposal.Nodes ?? new()).Any(n => n.Action == "bill")
            || proposal.Domain == "acquisition" && (proposal.Action != "acquire" || proposal.Targets.Count != 1 || proposal.Targets[0].Kind is not (Acquisition.Material or Acquisition.Sow))
            || (proposal.Nodes ?? new()).Count(n => n?.Action == "construct") > 1
            || proposal.Targets.Any(t => t.Value.HasValue && (!float.IsFinite(t.Value.Value) || t.Value.Value <= 0f))
            || proposal.Stock == null || proposal.Stock.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value <= 0)
            || !float.IsFinite(proposal.Gain) || proposal.Gain <= 0 || !float.IsFinite(proposal.Cost) || proposal.Cost <= 0)
            throw new InvalidDataException("invalid capacity proposal");
        int maxTargets = Limits?.Acquisition?.MaxTargets ?? 128;
        var constructs = proposal.Nodes.Where(n => n.Action == "construct").Select(n => n.Id).ToHashSet();
        foreach (CapacityNode node in PrerequisiteGraph.Order(proposal.Nodes, maxNodes))
            if (!new[] { "zone", "gather", "construct", "use", "bill", "harvest", "mine", "deconstruct", "hunt", "animal", "unlock", "sow", "trade", "install" }.Contains(node.Action)
                || node.Action != "use" && proposal.Domain != "acquisition" && !new[] { "zone", "gather", "construct", "bill", "install" }.Contains(node.Action)
                || (node.Action == "install") != (proposal.Domain == InstallCapacity.Domain && node.Action != "use")
                || node.Action == "install" && (string.IsNullOrWhiteSpace(node.Product) || node.Cell?.Length != 2 || node.Rotation is < 0 or > 3 || node.Target.GetValueOrDefault() <= 0)
                || node.Action == "construct" && (string.IsNullOrWhiteSpace(node.Product) || node.Cell?.Length != 2 || node.Rotation is < 0 or > 3)
                || node.Action == "gather" && (node.Target <= 0 || node.Count <= 0 || string.IsNullOrWhiteSpace(node.Product))
                || node.Action == "bill" && (string.IsNullOrWhiteSpace(node.Product) || node.Count <= 0
                    || node.Target.GetValueOrDefault() <= 0 && !(proposal.Domain == "acquisition" && node.Target == 0 && node.Requires.Any(constructs.Contains))
                    || proposal.Domain == "acquisition" && string.IsNullOrWhiteSpace(node.Measure))
                || node.Action is "harvest" or "mine" or "deconstruct" or "hunt" or "animal" && (string.IsNullOrWhiteSpace(node.Product) || node.Count <= 0
                    || node.Targets == null || node.Targets.Count == 0 || node.Targets.Count > maxTargets || node.Targets.Any(id => id <= 0) || node.Targets.Distinct().Count() != node.Targets.Count)
                || node.Action == "unlock" && (string.IsNullOrWhiteSpace(node.Product) || string.IsNullOrWhiteSpace(node.Measure))
                || node.Action == "sow" && string.IsNullOrWhiteSpace(node.Product)
                || node.Action == "trade" && (string.IsNullOrWhiteSpace(node.Product) || node.Count <= 0 || node.Target.GetValueOrDefault() <= 0))
                throw new InvalidDataException("unsupported prerequisite node");
    }

    internal static void ValidateExecution(CapacityExecution run, bool terminal)
    {
        ValidateProposal(run.Proposal);
        if (run.Stages == null || run.Stages.Any(p => !run.Proposal.Nodes.Any(n => n.Id == p.Key) || !new[] { "issued", "done" }.Contains(p.Value))
            || run.Resources == null || run.Resources.Any(i => i <= 0) || run.Resources.Distinct().Count() != run.Resources.Count
            || terminal && run.Resources.Count != 0 || run.BaselineDeficit <= 0 || run.ObservedDeficit < 0 || run.StoredUnits < 0
            || run.BaselineStoredUnits < 0 || run.Bill != null && string.IsNullOrWhiteSpace(run.Bill) || !WorkLeases.Validate(run.WorkLeases, Limits.MaxOwnedDestinations)
            || run.HauledTargets == null || run.HauledTargets.Any(id => !run.Proposal.Targets.Any(t => t.Thing == id))
            || run.Baselines == null || run.Delivered == null || run.Baselines.Concat(run.Delivered).Any(p => !run.Proposal.Nodes.Any(n => n.Id == p.Key) || p.Value < 0)
            || run.Claimed == null || run.Claimed.Any(c => c?.Length != 2 || c.Any(n => n < 0)) || run.Measures == null || run.Measures.Any(string.IsNullOrWhiteSpace)
            || terminal && (run.Claimed.Count != 0 || run.Measures.Count != 0)
            || run.Failure != null && (string.IsNullOrWhiteSpace(run.Failure) || !terminal))
            throw new InvalidDataException("invalid saved capacity execution");
    }
}

[HarmonyPatch(typeof(Blueprint), nameof(Blueprint.TryReplaceWithSolidThing))]
internal static class CapacityBlueprintObservation
{
    private static void Postfix(Blueprint __instance, Thing createdThing, bool __result)
    {
        try { if (__result && createdThing?.Map != null) CapacityPlanner.ConstructionReplaced(createdThing.Map, __instance.thingIDNumber, createdThing); }
        catch (Exception error) { Log.ErrorOnce($"{MindsMod.Tag} capacity blueprint observation failed: {error}", 0x61a03); }
    }
}

[HarmonyPatch(typeof(Frame), nameof(Frame.CompleteConstruction))]
internal static class CapacityConstructionObservation
{
    private static void Prefix(Frame __instance, out (Map map, IntVec3 cell) __state) => __state = (__instance.Map, __instance.Position);
    private static void Postfix(Frame __instance, (Map map, IntVec3 cell) __state)
    {
        if (!__instance.Destroyed || __state.map == null) return;
        try
        {
            Building built = __state.cell.GetThingList(__state.map).OfType<Building>().FirstOrDefault(b => b.def == __instance.def.entityDefToBuild);
            if (built != null) CapacityPlanner.ConstructionReplaced(__state.map, __instance.thingIDNumber, built);
        }
        catch (Exception error) { Log.ErrorOnce($"{MindsMod.Tag} capacity construction observation failed: {error}", 0x61a04); }
    }
}
