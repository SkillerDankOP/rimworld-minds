using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal static class Deliberation
{
    internal const string MemoryKind = "decision";
    private const double SlowMs = 50.0;
    private static readonly HashSet<string> Delegated = new() { Concerns.Bed, Concerns.Craft, Concerns.Idle };
    private static int Interval => Math.Max(GenTicks.TickRareInterval, (int)(GenDate.TicksPerDay / Math.Max(0.1f, PlannerWeights.Deliberation.PerDay)));

    internal static void Tick(Map map, ColonyMindComponent state, int now)
    {
        if (Gym.CapabilityExecutionProbe.Isolated(map)) return;
        NarrativeComponent component = NarrativeComponent.Instance;
        if (component == null)
        {
            return;
        }
        foreach (Pawn pawn in ColonyNeeds.ColonistsOf(map))
        {
            PawnMind mind = component.MindOf(pawn, true);
            if (mind == null)
            {
                continue;
            }
            Track(pawn, mind, now);
            if (CapabilityPlanner.Holds(state, pawn)) continue;
            if (mind.nextDeliberation < 0)
            {
                int window = Math.Max(1, (int)(PlannerWeights.Deliberation.FirstWindowHours * GenDate.TicksPerHour));
                mind.nextDeliberation = now + (int)((uint)Gen.HashCombineInt(pawn.thingIDNumber, 0x6d1d) % (uint)window);
                mind.name = pawn.LabelShort;
            }
            if (now >= mind.nextDeliberation)
            {
                if (!ColonyMindComponent.Spread) Deliberate(pawn, mind, map, state, now);
                else if (!state.deliberationQueue.Contains(pawn.thingIDNumber)) state.deliberationQueue.Enqueue(pawn.thingIDNumber);
            }
        }
        if (ColonyMindComponent.Spread) Resume(map, state, now);
    }

    internal static void Resume(Map map, ColonyMindComponent state, int now)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        while (component != null && state.deliberationQueue.Count > 0)
        {
            int id = state.deliberationQueue.Dequeue();
            Pawn pawn = ColonyNeeds.ColonistsOf(map).FirstOrDefault(p => p.thingIDNumber == id);
            PawnMind mind = pawn == null ? null : component.MindOf(pawn, true);
            if (mind == null || CapabilityPlanner.Holds(state, pawn) || now < mind.nextDeliberation) continue;
            Deliberate(pawn, mind, map, state, now);
            return;
        }
    }

    private static void Track(Pawn pawn, PawnMind mind, int now)
    {
        ConcernWeights weights = PlannerWeights.Concern;
        if (Idle(pawn))
        {
            mind.busySince = -1;
            if (mind.idleSince < 0)
            {
                mind.idleSince = now;
                return;
            }
            if (now - mind.idleSince >= Delegation.Hours(weights.IdleRampHours) && !mind.tasks.Any(task => task.kind == Concerns.Idle && task.Open(now)))
            {
                Wake(pawn, now);
            }
            return;
        }
        if (mind.busySince < 0)
        {
            mind.busySince = now;
        }
        else if (now - mind.busySince >= Delegation.Hours(weights.IdleGraceHours))
        {
            mind.idleSince = -1;
        }
    }

    internal static bool Idle(Pawn pawn)
    {
        if (pawn == null || !pawn.Spawned || pawn.Dead || pawn.Downed || pawn.Drafted || pawn.InMentalState || pawn.Awake() == false)
        {
            return false;
        }
        if (pawn.CurJob != null && pawn.CurJobDef != JobDefOf.Wait && pawn.CurJobDef != JobDefOf.Wait_Wander && pawn.CurJobDef != JobDefOf.GotoWander)
        {
            return false;
        }
        return pawn.workSettings?.EverWork == true;
    }

    internal static void Wake(Pawn pawn, int now, bool urgent = false)
    {
        PawnMind mind = pawn == null ? null : NarrativeComponent.Instance?.MindOf(pawn, true);
        if (mind == null)
        {
            return;
        }
        int gap = urgent ? 0 : Delegation.Hours(PlannerWeights.Deliberation.WakeGapHours);
        int earliest = mind.lastDeliberation < 0 ? now : mind.lastDeliberation + gap;
        if (mind.nextDeliberation > earliest)
        {
            mind.nextDeliberation = Math.Max(now, earliest);
        }
    }

    private static void Deliberate(Pawn pawn, PawnMind mind, Map map, ColonyMindComponent state, int now)
    {
        long started = HookTimer.Start(Hook.Planner);
        long clock = Stopwatch.GetTimestamp();
        DeliberationWeights weights = PlannerWeights.Deliberation;
        var tried = new List<string>();
        try
        {
            Delegation.Maintain(pawn, mind, now);
            if (!Authority.Able(pawn))
            {
                return;
            }
            if (PrisonPlan.Arresting(pawn))
            {
                return;
            }
            ColonyView view = state.View(now);
            List<Concern> concerns = ConcernEvaluator.Evaluate(pawn, mind, view, now);
            ColonyDecision decision = ColonyDecisions.Begin(pawn, mind, state, concerns.Where(c => !Delegated.Contains(c.Kind)).ToList(), now);
            mind.concerns = concerns.Take(weights.DecisionsKept).Select(c => new MindConcern
            {
                kind = c.Kind,
                utility = c.Utility,
                threshold = c.Threshold,
                reason = c.Reason,
                authority = c.Authority?.Pawn?.LabelShort,
            }).ToList();
            mind.concernTick = now;
            int attempts = 0;
            foreach (Concern concern in concerns.Where(c => c.Utility >= c.Threshold).OrderBy(c => Stalled(mind, c.Kind, now) ? 1 : 0))
            {
                if (Delegated.Contains(concern.Kind))
                {
                    continue;
                }
                if (attempts >= weights.AttemptsPerDeliberation)
                {
                    break;
                }
                if (Waiting(pawn, mind, concern, now) || BackedOff(mind, concern.Kind, concern.Utility, now))
                {
                    continue;
                }
                attempts++;
                tried.Add(concern.Kind);
                DecisionAttempt attempt = state.journal.Plan(decision, concern.Kind, now);
                Dictionary<string, float> before = attempt == null ? null : Measured(pawn, mind, concern.Kind, view, now);
                bool acted;
                string failure = "no_action_issued";
                try
                {
                    acted = Pursue(pawn, mind, concern, view, now);
                }
                catch (Exception e)
                {
                    acted = false;
                    failure = "handler_exception";
                    Log.ErrorOnce($"{MindsMod.Tag} {pawn.LabelShort} could not act on {concern.Kind}: {e}", Gen.HashCombineInt(concern.Kind.GetHashCode(), 0x5c03));
                }
                string label = acted ? null : failure == "handler_exception" ? ConcernOutcomeLimits.Failed : ConcernOutcomeLimits.Blocked;
                if (state.journal.Advance(attempt, acted ? "issued" : ColonyDecisionContract.Current.ConcernOutcomes.Labels[label], now,
                    acted ? "concern_outcome_pending" : failure))
                {
                    if (acted)
                    {
                        state.journal.Measure(attempt, before, now);
                        foreach (ColonyDecision older in state.journal.Supersede(decision, attempt, now)) ColonyDecisions.Emit(state, older, now);
                    }
                    else state.journal.Tally(concern.Kind, label);
                }
                if (acted)
                {
                    state.Dirty(ViewDirty.World | ViewDirty.People);
                    break;
                }
                Learn(mind, concern.Kind, label, now);
            }
            ColonyDecisions.Emit(state, decision, now);
        }
        finally
        {
            double ms = (Stopwatch.GetTimestamp() - clock) * 1000.0 / Stopwatch.Frequency;
            state.deliberations++;
            state.deliberationMs += ms;
            state.deliberationMaxMs = Math.Max(state.deliberationMaxMs, ms);
            if (ms >= SlowMs && Gym.GymBoot.Active)
            {
                Log.Message($"{MindsMod.Tag} slow deliberation: {pawn.LabelShort} took {ms:0.0} ms trying {string.Join(", ", tried)}");
            }
            mind.lastDeliberation = now;
            mind.nextDeliberation = now + Interval;
            HookTimer.Stop(Hook.Planner, started);
        }
    }

    private static bool Waiting(Pawn pawn, PawnMind mind, Concern concern, int now)
    {
        Pawn authority = concern.Authority?.Pawn;
        if (authority == null)
        {
            return true;
        }
        if (authority == pawn || concern.Kind is Concerns.Wish or Concerns.Role)
        {
            return false;
        }
        int id = authority.thingIDNumber;
        return Delegation.AskedRecently(mind, concern.Kind, id, now) && !Delegation.FailedBefore(mind, concern.Kind, id, now)
            || NarrativeComponent.Instance?.MindOf(authority, false)?.tasks.Any(task => task.kind == concern.Kind && task.Open(now)) == true;
    }

    private static bool Stalled(PawnMind mind, string kind, int now) => mind.backoffUntil.TryGetValue(kind, out int until) && now < until;

    internal static bool BackedOff(PawnMind mind, string kind, float utility, int now)
    {
        if (!mind.backoffUntil.TryGetValue(kind, out int until) || now >= until)
        {
            return false;
        }
        int cap = now + Delegation.Hours(ColonyDecisionContract.Current.ConcernOutcomes.UrgentBackoffHours);
        if (utility >= PlannerWeights.Concern.Missing && until > cap)
        {
            mind.backoffUntil[kind] = until = cap;
        }
        return now < until;
    }

    private static void Learn(PawnMind mind, string kind, string label, int now)
    {
        ConcernOutcomeLimits limits = ColonyDecisionContract.Current.ConcernOutcomes;
        if (label == ConcernOutcomeLimits.Improved)
        {
            mind.backoffCount.Remove(kind);
            mind.backoffUntil.Remove(kind);
            return;
        }
        bool none = label is ConcernOutcomeLimits.Blocked or ConcernOutcomeLimits.Failed;
        if (!none && label is not (ConcernOutcomeLimits.Unchanged or ConcernOutcomeLimits.Worsened))
        {
            return;
        }
        int count = mind.backoffCount.GetValueOrDefault(kind) + 1;
        mind.backoffCount[kind] = count;
        int after = none ? 1 : limits.BackoffAfter;
        if (count < after)
        {
            return;
        }
        DeliberationWeights weights = PlannerWeights.Deliberation;
        float hours = Math.Min(weights.BackoffHours * (1 << Math.Min(count - after, 8)), weights.BackoffMaxDays * GenDate.HoursPerDay);
        mind.backoffUntil[kind] = Math.Max(mind.backoffUntil.GetValueOrDefault(kind), now + Delegation.Hours(hours));
    }

    private static Dictionary<string, float> Measured(Pawn pawn, PawnMind mind, string kind, ColonyView view, int now)
    {
        return ColonyDecisionContract.Current.ConcernOutcomes.Bindings.TryGetValue(kind, out ConcernBinding binding)
            ? ConcernBindings.Read(ConcernEvaluator.Inputs(pawn, mind, view, now), binding)
            : null;
    }

    private static int sampledTick = -1;
    private static Map sampledMap;
    private static bool sampledDanger;
    private static readonly Dictionary<string, int> sampledWork = new();

    private static void Sample(Map map, int now)
    {
        if (sampledTick == now && sampledMap == map)
        {
            return;
        }
        sampledTick = now;
        sampledMap = map;
        sampledWork.Clear();
        sampledDanger = map.dangerWatcher.DangerRating != StoryDanger.None;
        foreach (Pawn colonist in ColonyNeeds.ColonistsOf(map))
        {
            string work = colonist.CurJob?.workGiverDef?.workType?.defName;
            if (work != null)
            {
                sampledWork[work] = sampledWork.GetValueOrDefault(work) + 1;
            }
        }
    }

    internal static bool Settle(ColonyMindComponent state, DecisionAttempt attempt, Pawn actor, int now, Func<Pawn, Dictionary<string, float>> observe)
    {
        DecisionJournal journal = state.journal;
        ConcernMeasure measure = attempt.Measure;
        bool gone = actor == null || actor.Dead || actor.Faction != Faction.OfPlayer;
        bool disabled = !ColonyMindComponent.Enabled;
        if (measure == null)
        {
            if (!gone && !disabled && now < attempt.Deadline) return false;
            return journal.Advance(attempt, gone || disabled ? "cancelled" : "expired", now,
                gone ? "actor_unavailable" : disabled ? "planner_disabled" : "completion_unobserved", actor == null ? null : observe(actor));
        }
        ConcernBinding binding = ColonyDecisionContract.Current.ConcernOutcomes.Bindings[attempt.Action];
        bool isolated = Gym.CapabilityExecutionProbe.Isolated(state.map);
        if (!gone && !disabled && !isolated && now < measure.Horizon)
        {
            Sample(state.map, now);
            measure.Effort += GenTicks.TickRareInterval * binding.Work.Sum(work => sampledWork.GetValueOrDefault(work));
            measure.ThreatSeen |= sampledDanger;
            return false;
        }
        string reason = gone ? "actor_unavailable" : disabled ? "planner_disabled" : isolated ? "probe_isolated"
            : measure.ThreatSeen && attempt.Action is not (Concerns.Defense or Concerns.Threat) ? "threat_interrupted" : null;
        PawnMind mind = reason == null ? NarrativeComponent.Instance?.MindOf(actor, false) : null;
        if (reason == null && mind != null)
        {
            Dictionary<string, float> after = Measured(actor, mind, attempt.Action, state.View(now), now);
            string label = after == null ? null : journal.Label(attempt, after, now);
            if (label != null && journal.Settle(attempt, label, now, "measured_" + label, after, observe(actor)))
            {
                Learn(mind, attempt.Action, label, now);
                return true;
            }
        }
        return journal.Settle(attempt, ConcernOutcomeLimits.Interrupted, now, reason ?? "measurement_unavailable",
            observed: actor == null ? null : observe(actor));
    }

    private static bool Pursue(Pawn pawn, PawnMind mind, Concern concern, ColonyView view, int now)
    {
        Pawn authority = concern.Authority?.Pawn;
        if (authority == null)
        {
            return false;
        }
        if (authority == pawn)
        {
            return Act(pawn, mind, concern.Kind, concern.Reason, concern.Authority, view, null, now);
        }
        string target = concern.Kind == Concerns.Wish ? ConcernEvaluator.WishOf(mind, view.Map, now)?.target
            : concern.Kind == Concerns.Role && view.RoleVacancy != null ? "Minds_AskRoleGive".Translate(pawn.LabelShort, view.RoleVacancy.LabelCap).Resolve()
            : null;
        return Delegation.Ask(pawn, mind, authority, concern.Kind, target, concern.Reason, view, now);
    }

    internal static void Take(Pawn pawn, PawnMind mind, MindTask task, ColonyView view, int now)
    {
        if (task.kind == Concerns.Rest)
        {
            task.done = true;
            return;
        }
        Authority.Holder holder = view.AuthorityFor(task.kind, pawn);
        if (holder?.Pawn != pawn && task.kind != Concerns.Role)
        {
            task.done = true;
            return;
        }
        string reason = "Minds_ConcernTask".Translate(task.fromName ?? "-", task.reason ?? "").Resolve();
        task.done = Act(pawn, mind, task.kind, reason, holder?.Pawn == pawn ? holder : null, view, task, now);
        view.State.Dirty(ViewDirty.World | ViewDirty.People);
    }

    private static bool Act(Pawn pawn, PawnMind mind, string kind, string reason, Authority.Holder holder, ColonyView view, MindTask task, int now)
    {
        string phrase = Decide(kind, pawn, mind, view, task, now)?.StripTags();
        if (phrase.NullOrEmpty())
        {
            return false;
        }
        string why = holder?.Speaker == true && Concerns.Scope(kind) is ConcernScope.Leader or ConcernScope.Moralist
            ? "Minds_DecisionSpeaker".Translate(reason, holder.Why ?? "").Resolve()
            : holder?.Role != null && Concerns.Scope(kind) != ConcernScope.Self
                ? "Minds_DecisionRole".Translate(reason, holder.Role.LabelCap).Resolve()
                : reason;
        Record(pawn, mind, kind, phrase, reason, why, view, now);
        return true;
    }

    private static void Record(Pawn pawn, PawnMind mind, string kind, string phrase, string reason, string why, ColonyView view, int now)
    {
        phrase = phrase.StripTags();
        why = why.StripTags();
        Chronicle.Add(Chronicle.Decision, pawn, phrase.CapitalizeFirst() + ".", why);
        NarrativeComponent.Remember(pawn, MemoryKind, "Minds_MemoryDecision".Translate(phrase, reason).Resolve().StripTags(), 2, null);
        mind.AddDecision(new MindDecision { tick = now, kind = kind, text = phrase, reason = why }, PlannerWeights.Deliberation.DecisionsKept);
        view.State.decisionsBy[pawn.thingIDNumber] = view.State.decisionsBy.GetValueOrDefault(pawn.thingIDNumber) + 1;
    }

    private static string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        Map map = view.Map;
        ColonyMindComponent state = view.State;
        ColonyNeeds needs = view.Needs;
        int id = pawn.thingIDNumber;
        switch (kind)
        {
            case Concerns.Work:
                return Work(pawn, mind, state, now);
            case Concerns.Bed:
                return null;
            case Concerns.Shelter:
            {
                if (CapabilityPlanner.Active(state).Any(e => e.attempt.Execution.Goal == CapabilityPlanner.Rest)) return null;
                (int beds, PlannedRoom barracks) = BuildPlanner.Shelter(map, view.Anchor, needs, state, now, id);
                return barracks != null ? "Minds_DoBarracks".Translate(barracks.bedSlots.Count).Resolve() : beds > 0 ? "Minds_DoBeds".Translate(beds).Resolve() : null;
            }
            case Concerns.Stockpile:
            {
                var parts = new List<string>();
                int dump = view.Inputs.CorpsesNear > 0 && !view.Inputs.CorpseDump ? BuildPlanner.PlaceDump(map, view.Anchor, state, now, id) : 0;
                if (dump > 0)
                {
                    parts.Add("Minds_DoDump".Translate(dump, (int)PlannerWeights.Build.DumpDistance).Resolve());
                }
                int claimed = SupplyPlanner.Claim(map, view.Anchor, view.Inputs.NutritionDays < PlannerWeights.Supply.UrgentFoodDays);
                if (claimed > 0)
                {
                    parts.Add("Minds_DoClaim".Translate(claimed).Resolve());
                }
                return Join(parts);
            }
            case Concerns.Food:
                return FoodSecurity.Act(pawn, mind, view, now);
            case Concerns.Hunt:
            {
                Thing weapon = SupplyPlanner.ArmSelf(pawn);
                var parts = new List<string>();
                if (WorkPlanner.Raise(state, pawn, WorkTypeDefOf.Hunting, now, Concerns.Hunt))
                {
                    parts.Add("Minds_DoHuntFirst".Translate().Resolve());
                }
                if (weapon != null)
                {
                    parts.Add("Minds_DoArm".Translate(weapon.LabelShort).Resolve());
                }
                return Join(parts);
            }
            case Concerns.Wood:
            {
                int trees = SupplyPlanner.Chop(map, view.Anchor, view.Inputs.WoodWanted - view.Inputs.Wood);
                return trees > 0 ? "Minds_DoChop".Translate(trees).Resolve() : null;
            }
            case Concerns.Stone:
            {
                int bills = SupplyPlanner.Stonecut(view.Map, view.Needs, pawn, view.State);
                if (bills > 0)
                {
                    return "Minds_DoStonecut".Translate().Resolve();
                }
                int rocks = SupplyPlanner.Mine(view.Map, view.Anchor, view.Inputs.StoneWanted);
                return rocks > 0 ? "Minds_DoMine".Translate(rocks).Resolve() : null;
            }
            case Concerns.Meals:
                return Meals(pawn, mind, view, now);
            case Concerns.Kitchen:
            {
                var parts = new List<string>();
                string room = Room(pawn, view, RoomPlanner.Kitchen, now);
                if (room != null)
                {
                    parts.Add(room);
                }
                string spot = Concerns.CookFireWanted(view.Inputs, PlannerWeights.Supply) ? RoomPlanner.CookingSpot(map, view.Anchor, needs, state, now, id) : null;
                if (spot != null)
                {
                    parts.Add("Minds_DoCookingSpot".Translate(spot).Resolve());
                }
                return Join(parts);
            }
            case Concerns.Fuel:
            {
                WorkTypeDef hauling = WorkTypeDefOf.Hauling;
                int was = pawn.workSettings?.GetPriority(hauling) ?? 0;
                Building stove = view.ColdStove;
                if (stove == null || was == 1 || !pawn.CanReach(stove, Verse.AI.PathEndMode.Touch, Danger.Some) || !RefuelWorkGiverUtility.CanRefuel(pawn, stove)
                    || !Priorities.Set(pawn, mind, hauling, 1, now, adopt: false))
                {
                    return null;
                }
                Verse.AI.Job refuel = RefuelWorkGiverUtility.RefuelJob(pawn, stove);
                if (refuel != null)
                {
                    pawn.jobs.TryTakeOrderedJob(refuel, Verse.AI.JobTag.Misc, requestQueueing: true);
                }
                int span = Delegation.Hours(PlannerWeights.Deliberation.TaskHours);
                mind.tasks.Add(new MindTask { kind = Concerns.Fuel, work = hauling.defName, from = pawn.thingIDNumber, fromName = pawn.LabelShort, reason = "-", created = now, until = now + span, done = true, set = 1, restore = was });
                state.Claim(Concerns.Fuel, pawn, now + span);
                return "Minds_DoFuel".Translate(view.ColdStove?.LabelShort ?? "-").Resolve();
            }
            case Concerns.Workshop:
            {
                string label = RoomPlanner.ServeBench(map, needs, state, view.Inputs.CanStartRoom, now, id);
                return label == null ? null : "Minds_DoWorkshop".Translate(label).Resolve();
            }
            case Concerns.Hospital:
                return Hospital(pawn, mind, view, now);
            case Concerns.Climate:
                return ClimatePreparedness.Act(pawn, mind, view, now);
            case Concerns.Defense:
                return Defense(pawn, mind, view, now);
            case Concerns.Threat:
                return ThreatResponse.Decide(map, now);
            case Concerns.Projects:
            {
                int seats = RoomPlanner.ServeSeats(map, needs, state, view.Inputs.CanStartRoom, now, id);
                return seats > 0 ? "Minds_DoSeats".Translate(seats).Resolve() : null;
            }
            case Concerns.Mood:
                return Mood(pawn, view, now);
            case Concerns.Wish:
                return Wish(pawn, mind, view, task, now);
            case Concerns.Role:
                return Role(pawn, mind, view, task, now);
            case Concerns.Research:
                return ResearchStep(pawn, view, now);
            case Concerns.Idle:
                return null;
            case Concerns.Tidy:
                return TidyStep(pawn, mind, view, now);
            case Concerns.Craft:
            {
                (int bills, string label) = SupplyPlanner.Craft(view.Map, view.Needs, pawn, view.State);
                return bills > 0 ? "Minds_DoCraft".Translate(label).Resolve() : null;
            }
            case Concerns.Upkeep:
            {
                bool applied = view.Upkeep != null && Renovation.Apply(view.Map, view.Upkeep, view.State, now, pawn.thingIDNumber);
                if (Gym.GymBoot.Active)
                {
                    Log.Message($"{MindsMod.Tag} upkeep {view.Upkeep?.Kind ?? "none"} cells {view.Upkeep?.Cells.Count} applied {applied}");
                }
                if (!applied)
                {
                    return null;
                }
                view.State.upkeepKind = view.Upkeep.Kind;
                view.State.upkeepTarget = view.Upkeep.TargetId;
                view.State.upkeepTick = now;
                return "Minds_DoUpkeep".Translate(view.Upkeep.TargetLabel ?? "-", view.Upkeep.Kind.Replace('_', ' ')).Resolve();
            }
            case Concerns.Ambition:
            {
                RenovationProposal build = view.Expansion;
                if (build == null || !Renovation.Apply(view.Map, build, view.State, now, pawn.thingIDNumber))
                {
                    return null;
                }
                view.State.upkeepKind = build.Kind;
                view.State.upkeepTarget = build.TargetId;
                view.State.upkeepTick = now;
                return "Minds_DoAmbition".Translate(build.TargetLabel ?? "-", build.Reason).Resolve();
            }
            case Concerns.Amends:
                return AmendsStep(pawn, mind, view, now);
            case Concerns.Recruit:
                return Recruit(pawn, mind, view, now);
            case Concerns.Protect:
                return StorageCapacity.Urge(view.State, now);
            case Concerns.Ritual:
                return IdeoRituals.Begin(pawn, ConcernEvaluator.Inputs(pawn, mind, view, now), now);
            case Concerns.Heat:
            {
                if (SchedulePlanner.HotHours(pawn, view.Forecast) > 0)
                {
                    int start = SchedulePlanner.HottestStart(view.Forecast);
                    int changed = SchedulePlanner.SleepFrom(pawn, mind, start);
                    mind.siestaStart = start;
                    return changed > 0 ? "Minds_DoSiesta".Translate(start, changed).Resolve() : null;
                }
                int back = SchedulePlanner.SleepFrom(pawn, mind, SchedulePlanner.NightStart(pawn));
                mind.siestaStart = -1;
                return back > 0 ? "Minds_DoNightSleep".Translate(back).Resolve() : null;
            }
            default:
                return null;
        }
    }

    private static string Join(List<string> parts)
    {
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private static string Work(Pawn pawn, PawnMind mind, ColonyMindComponent state, int now)
    {
        bool first = !mind.workAssessed;
        int changed = first ? WorkPlanner.Assess(pawn, state, now) : 0;
        int hours = SchedulePlanner.OwnSleep(pawn, mind);
        if (changed == 0 && hours == 0)
        {
            return first ? "Minds_DoWorkKept".Translate().Resolve() : null;
        }
        var parts = new List<string>();
        if (changed > 0)
        {
            parts.Add("Minds_DoWork".Translate(changed).Resolve());
        }
        if (hours > 0)
        {
            parts.Add("Minds_DoNightOwl".Translate(hours).Resolve());
        }
        return Join(parts);
    }

    private static string Room(Pawn pawn, ColonyView view, string role, int now)
    {
        if (!view.Inputs.CanStartRoom)
        {
            return null;
        }
        if (RoomPlanner.HasRoom(view.Map, view.State, role))
        {
            return role == RoomPlanner.Kitchen ? Stove(pawn, view, now) : null;
        }
        PlannedRoom room = RoomPlanner.PlanRoom(view.Map, view.Anchor, view.Needs, role, view.State, now, pawn.thingIDNumber);
        return room == null ? null : "Minds_DoRoom".Translate(ColonyMindComponent.PlanKindLabel(role)).Resolve();
    }

    private static string Stove(Pawn pawn, ColonyView view, int now)
    {
        if (view.Inputs.Stove || view.Needs.Colonists.Count == 0)
        {
            return null;
        }
        PlannedRoom room = RoomPlanner.Planned(view.State, RoomPlanner.Kitchen);
        if (room == null || !RoomPlanner.Built(view.Map, room))
        {
            return null;
        }
        ThingDef placed = RoomPlanner.PlaceStove(view.Map, room, view.Needs, view.State, now, pawn.thingIDNumber);
        return placed == null ? null : "Minds_DoStove".Translate(placed.label).Resolve();
    }

    private static string Meals(Pawn pawn, PawnMind mind, ColonyView view, int now)
    {
        ColonyNeeds needs = view.Needs;
        ConcernInputs c = view.Inputs;
        CrisisWeights crisis = PlannerWeights.Crisis;
        var parts = new List<string>();
        if (c.Stove && !c.CookBill)
        {
            (int created, string label) = RoomPlanner.KitchenBills(view.Map, needs, pawn, view.State);
            if (created > 0)
            {
                parts.Add("Minds_DoBill".Translate(label).Resolve());
            }
        }
        if (c.MealsEmptyHours >= crisis.RawFoodHours && c.NutritionDays >= crisis.RawFoodDays && !c.RawOpen)
        {
            int changed = CrisisPlanner.RawFood(needs, view.State, now);
            int opened = RoomPlanner.OpenMealBills(view.Map, needs, view.State);
            if (changed > 0 || opened > 0)
            {
                parts.Add("Minds_DoRawFood".Translate(changed, opened).Resolve());
            }
        }
        if (c.HungryLong > 0 && c.NutritionDays > crisis.MealNutritionDays && !c.MealStockpile)
        {
            (int cells, string room) = CrisisPlanner.MealStockpile(view.Map, view.State, now, pawn.thingIDNumber);
            if (cells > 0)
            {
                parts.Add("Minds_DoMealStockpile".Translate(cells, room).Resolve());
            }
        }
        string retired = RoomPlanner.RetireStopgap(view.Map, view.Stoves);
        if (retired != null)
        {
            parts.Add(retired);
        }
        return Join(parts);
    }

    private static string Hospital(Pawn pawn, PawnMind mind, ColonyView view, int now)
    {
        ColonyNeeds needs = view.Needs;
        ConcernInputs c = view.Inputs;
        var parts = new List<string>();
        if (c.Patients > 0 && WorkPlanner.Raise(view.State, pawn, WorkTypeDefOf.Doctor, now, Concerns.Hospital))
        {
            parts.Add("Minds_DoDoctorFirst".Translate(c.Patients).Resolve());
        }
        if (!c.MedicalBed && (c.Patients > 0 || c.Sheltered))
        {
            string where = CrisisPlanner.PlaceMedicalSpot(view.Map, view.Anchor, view.State, now, pawn.thingIDNumber);
            if (where != null)
            {
                parts.Add("Minds_DoMedicalSpot".Translate(where).Resolve());
            }
        }
        List<Pawn> unreachable = CrisisPlanner.Unreachable(view.Map, view.State, needs.Colonists);
        if (unreachable.Count > 0)
        {
            parts.Add("Minds_DoOpenRescue".Translate(CrisisPlanner.OpenRescue(view.Map, view.State, unreachable), string.Join(", ", unreachable.Select(p => p.LabelShort))).Resolve());
        }
        List<Pawn> untreated = CrisisPlanner.Untreated(needs.Colonists);
        int doctors = needs.Colonists.Count(p => Authority.Able(p) && !CrisisPlanner.Incapacitated(p) && p.workSettings?.GetPriority(WorkTypeDefOf.Doctor) == 1);
        Pawn helper = untreated.Count <= doctors ? null : needs.Colonists
            .Where(p => p != pawn && Authority.Able(p) && !CrisisPlanner.Incapacitated(p) && p.workSettings?.EverWork == true
                && !p.WorkTypeIsDisabled(WorkTypeDefOf.Doctor) && p.workSettings.GetPriority(WorkTypeDefOf.Doctor) != 1)
            .OrderByDescending(p => p.skills?.GetSkill(SkillDefOf.Medicine)?.Level ?? 0).FirstOrDefault();
        if (helper != null && Delegation.Ask(pawn, mind, helper, Concerns.Hospital, null, "Minds_ConcernCare".Translate(untreated.Count, doctors).Resolve(), view, now))
        {
            parts.Add("Minds_DoAskDoctor".Translate(helper.LabelShort).Resolve());
        }
        if (c.IncapacitatedWards > 0 && WorkPlanner.Raise(view.State, pawn, WorkTypeDefOf.Warden, now, Concerns.Hospital))
        {
            parts.Add("Minds_DoWardenFirst".Translate(c.IncapacitatedWards).Resolve());
        }
        if (c.Patients > 0)
        {
            int raised = CrisisPlanner.RaiseCare(needs, view.State);
            if (raised > 0)
            {
                parts.Add("Minds_DoCare".Translate(raised, CrisisPlanner.Care(needs).GetLabel()).Resolve());
            }
            int asked = 0;
            foreach (Pawn patient in CrisisPlanner.Unrested(view.Patients))
            {
                if (patient == pawn)
                {
                    asked += WorkPlanner.Raise(view.State, pawn, CrisisPlanner.BedRest(), now, Concerns.Rest) ? 1 : 0;
                    continue;
                }
                asked += Delegation.Ask(pawn, mind, patient, Concerns.Rest, null, "Minds_ConcernRest".Translate(patient.LabelShort).Resolve(), view, now) ? 1 : 0;
            }
            if (asked > 0)
            {
                parts.Add("Minds_DoRest".Translate(asked).Resolve());
            }
        }
        if (c.Diseased > 0 && c.Medicine <= 0 && !c.HerbalBilled)
        {
            (string bench, int healroot) = CrisisPlanner.Medicine(view.Map, needs, pawn, view.State, now);
            if (bench != null)
            {
                parts.Add("Minds_DoHerbal".Translate(bench).Resolve());
            }
            else if (healroot > 0)
            {
                parts.Add("Minds_DoHealroot".Translate(healroot).Resolve());
            }
        }
        int marked = RoomPlanner.MarkMedical(view.Map, view.State);
        if (marked > 0)
        {
            parts.Add("Minds_DoMedicalBeds".Translate(marked).Resolve());
        }
        if (Concerns.MedicalRoomPull(c, PlannerWeights.Concern) >= Concerns.Threshold(Concerns.Hospital, PlannerWeights.Concern))
        {
            int beds = RoomPlanner.ServeMedicalBeds(view.Map, needs, view.State, c.Patients, c.CanStartRoom, now, pawn.thingIDNumber);
            if (beds > 0)
            {
                parts.Add("Minds_DoMedicalRoomBeds".Translate(beds).Resolve());
            }
        }
        return Join(parts);
    }

    private static string Defense(Pawn pawn, PawnMind mind, ColonyView view, int now)
    {
        ColonyMindComponent state = view.State;
        if (view.Inputs.Retreating && view.Inputs.RetreatOver)
        {
            int freed = CrisisPlanner.Release(view.Map, state);
            return "Minds_DoRelease".Translate(freed).Resolve();
        }
        WildlifeAssessment threat = Wildlife.Assess(view.Map);
        Pawn animal = threat.Worst?.Animal;
        if (animal == null)
        {
            return null;
        }
        string odds = threat.Odds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        if (threat.Engage)
        {
            int freed = view.Inputs.Retreating ? CrisisPlanner.Release(view.Map, state) : 0;
            int marked = Wildlife.Mark(view.Map, state, threat);
            if (marked == 0 && freed == 0)
            {
                return null;
            }
            WorkPlanner.Reallocate(state, now, Concerns.Defense);
            Wildlife.Dispatch(view.Map, now);
            return "Minds_DoEngage".Translate(animal.LabelShort, threat.Responders.Count, odds).Resolve();
        }
        if (view.Inputs.Retreating)
        {
            return null;
        }
        bool unmarked = Wildlife.Unmark(view.Map, state, _ => true) > 0;
        (int restricted, int animals) = CrisisPlanner.Retreat(view.Map, state, animal, pawn, now);
        if (restricted == 0 && state.retreatAreaId < 0)
        {
            return unmarked ? "Minds_DoUnmarkThreat".Translate().Resolve() : null;
        }
        string penned = animals > 0 ? "; " + "Minds_DoRetreatAnimals".Translate(animals).Resolve() : "";
        return "Minds_DoRetreatHold".Translate(animal.LabelShort, restricted, odds).Resolve() + penned + (unmarked ? "; " + "Minds_DoUnmarkThreat".Translate().Resolve() : "");
    }

    private static string Recruit(Pawn pawn, PawnMind mind, ColonyView view, int now)
    {
        ColonyMindComponent state = view.State;
        var parts = new List<string>();
        List<Pawn> capturable = view.Capturable;
        if (capturable.Count > 0 && !view.Inputs.PrisonerSpot)
        {
            string where = PrisonPlan.PlaceSpot(view.Map, view.Anchor, state, now, pawn.thingIDNumber);
            if (where != null)
            {
                parts.Add("Minds_DoPrisonSpot".Translate(where).Resolve());
            }
        }
        if (PrisonPlan.RestoreCell(view.Map))
        {
            parts.Add("Minds_DoPrisonCell".Translate().Resolve());
        }
        if (view.Inputs.RecruitOpen > 0)
        {
            Pawn warden = PrisonPlan.Warden(view.Needs.Colonists) ?? pawn;
            if (WorkPlanner.Raise(state, warden, WorkTypeDefOf.Warden, now, Concerns.Recruit))
            {
                parts.Add("Minds_DoWard".Translate(warden.LabelShort).Resolve());
            }
        }
        Pawn victim = capturable.FirstOrDefault();
        if (victim != null && now - state.lastCaptureTick >= PlannerWeights.Concern.CaptureRetryTicks)
        {
            state.lastCaptureTick = now;
            Pawn arrestor = PrisonPlan.Arrestor(view.Map, view.Needs.Colonists, victim, pawn);
            if (arrestor != null && PrisonPlan.Arrest(arrestor, victim))
            {
                parts.Add("Minds_DoCapture".Translate(arrestor.LabelShort, victim.LabelShort).Resolve());
            }
        }
        int opened = PrisonPlan.Open(view.Map);
        if (opened > 0)
        {
            parts.Add("Minds_DoRecruitMode".Translate(opened).Resolve());
        }
        return Join(parts);
    }

    private static string Mood(Pawn pawn, ColonyView view, int now)
    {
        string placed = view.Inputs.Recreation ? null : RoomPlanner.PlaceRecreation(view.Map, view.Anchor, view.Needs, view.State, now, pawn.thingIDNumber);
        return placed == null ? null : "Minds_DoRecreation".Translate(placed).Resolve();
    }

    private static string Role(Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        Precept_Role role = view.RoleVacancy;
        if (role == null || role.ChosenPawnSingle() != null)
        {
            return null;
        }
        bool voice = view.Leader?.Pawn == pawn;
        Pawn from = task == null ? null : view.Needs.Colonists.FirstOrDefault(colonist => colonist.thingIDNumber == task.from);
        if (task != null && !voice)
        {
            return Authority.Claim(role, pawn) ? "Minds_DoRoleAccepted".Translate(role.LabelCap, task.fromName ?? "-").Resolve() : null;
        }
        if (task != null && from != null && from != pawn)
        {
            return Authority.Claim(role, from) ? "Minds_DoRoleGiven".Translate(from.LabelShort, role.LabelCap).Resolve() : null;
        }
        if (!voice)
        {
            return null;
        }
        string reason = "Minds_ConcernRole".Translate(role.LabelCap, view.RoleCandidates[0].LabelShort, Authority.Standing(view.RoleCandidates[0], view.Needs.Colonists)).Resolve();
        foreach (Pawn candidate in view.RoleCandidates)
        {
            if (candidate == pawn)
            {
                return Authority.Claim(role, pawn) ? "Minds_DoRoleSelf".Translate(role.LabelCap).Resolve() : null;
            }
            if (Delegation.AskedRecently(mind, Concerns.Role, candidate.thingIDNumber, now))
            {
                continue;
            }
            string ask = "Minds_AskRoleTake".Translate(role.LabelCap).Resolve();
            return Delegation.Ask(pawn, mind, candidate, Concerns.Role, ask, reason, view, now) ? "Minds_DoRolePropose".Translate(candidate.LabelShort, role.LabelCap).Resolve() : null;
        }
        return null;
    }

    private static string ResearchStep(Pawn pawn, ColonyView view, int now)
    {
        if (view.ResearchBenches.Count == 0)
        {
            string room = view.Inputs.ResearchBenchWanted ? Research.PlaceBench(view.Map, view.Needs, view.State, now, pawn.thingIDNumber) : null;
            return room == null ? null : "Minds_DoResearchBench".Translate(room).Resolve();
        }
        if (!Research.Idle || view.ResearchOpen.Count == 0)
        {
            return null;
        }
        (ResearchProjectDef project, string need) = Research.Choose(view.ResearchOpen, view.Inputs, view.Needs);
        if (project == null)
        {
            return null;
        }
        Find.ResearchManager.SetCurrentProject(project);
        if (Find.ResearchManager.GetProject() != project)
        {
            return null;
        }
        string why = ("Minds_ResearchNeed_" + (need ?? "none")).Translate().Resolve();
        return "Minds_DoResearch".Translate(project.LabelCap, why).Resolve();
    }


    private static string AmendsStep(Pawn pawn, PawnMind mind, ColonyView view, int now)
    {
        WorkTypeDef work = ConcernEvaluator.MeditationWork(pawn);
        if (work == null)
        {
            return null;
        }
        int was = pawn.workSettings.GetPriority(work);
        if (was != 1 && !Priorities.Set(pawn, mind, work, 1, now, adopt: false))
        {
            return null;
        }
        int span = Delegation.Hours(PlannerWeights.Deliberation.TaskHours);
        mind.tasks.Add(new MindTask
        {
            kind = Concerns.Amends,
            work = work.defName,
            from = pawn.thingIDNumber,
            fromName = pawn.LabelShort,
            reason = view.Inputs.AmendsReason,
            created = now,
            until = now + span,
            done = true,
            set = 1,
            restore = was,
        });
        return "Minds_DoAmends".Translate(ReflectionPrompt.Sentence(view.Inputs.AmendsReason ?? "", 90)).Resolve();
    }

    private static string TidyStep(Pawn pawn, PawnMind mind, ColonyView view, int now)
    {
        WorkTypeDef work = ConcernEvaluator.TidyWork(pawn, view.Inputs);
        if (work == null || mind.tasks.Any(task => task.kind == Concerns.Tidy && task.Open(now)))
        {
            return null;
        }
        int was = pawn.workSettings.GetPriority(work);
        if (!Priorities.Set(pawn, mind, work, 1, now, adopt: false))
        {
            return null;
        }
        string reason = "Minds_ConcernTidy".Translate(view.Inputs.Clutter, view.Inputs.Filth).Resolve();
        int span = Delegation.Hours(PlannerWeights.Deliberation.TaskHours);
        mind.tasks.Add(new MindTask
        {
            kind = Concerns.Tidy,
            work = work.defName,
            from = pawn.thingIDNumber,
            fromName = pawn.LabelShort,
            reason = reason,
            created = now,
            until = now + span,
            done = true,
            set = 1,
            restore = was,
        });
        string label = work.gerundLabel.NullOrEmpty() ? work.labelShort : work.gerundLabel;
        return "Minds_DoTidy".Translate(label, view.Inputs.Clutter, view.Inputs.Filth).Resolve();
    }

    private static string Wish(Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        PawnMind wisherMind = mind;
        if (task != null && task.from >= 0 && task.from != pawn.thingIDNumber)
        {
            wisherMind = NarrativeComponent.Instance?.MindOf(task.from) ?? mind;
        }
        MindGoal goal = task?.target != null
            ? wisherMind.goals.FirstOrDefault(g => g.kind == "build" && g.target == task.target && !g.fulfilled)
            : ConcernEvaluator.WishOf(wisherMind, view.Map, now);
        if (goal == null)
        {
            return null;
        }
        string placed = BuildPlanner.Wish(view.Map, view.Anchor, view.Needs, goal.target, view.State, now, pawn.thingIDNumber);
        if (placed == null)
        {
            return null;
        }
        goal.fulfilled = true;
        return wisherMind == mind ? "Minds_DoWish".Translate(placed).Resolve() : "Minds_DoWishFor".Translate(placed, task.fromName ?? "-").Resolve();
    }
}

internal static class Watchers
{
    internal static void Watch(Map map, ColonyMindComponent state, int now)
    {
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        if (colonists.Count == 0)
        {
            return;
        }
        WildlifeAssessment wildlife = Wildlife.Assess(map);
        bool retreatOver = CrisisPlanner.RetreatOver(map, state, now);
        bool turned = wildlife.Engage && state.retreatAreaId >= 0;
        bool loose = wildlife.Worst != null && (state.retreatAreaId < 0 || turned) && now - state.lastDefenseWake >= GenDate.TicksPerHour;
        if (loose || retreatOver)
        {
            state.lastDefenseWake = now;
            state.Dirty(ViewDirty.World | ViewDirty.People);
            Deliberation.Wake(Authority.Leader(colonists, Authority.Speaker(colonists, state.speakerId))?.Pawn, now, urgent: true);
        }
        CrisisPlanner.ReleaseStrained(map, state);
        Wildlife.Settle(map, state);
        Wildlife.Dispatch(map, now);
        MentalCrisis.RescueBeforeHarm(map);
        CrisisPlanner.DispatchCare(map, state, colonists, now);
        if (now % GenDate.TicksPerHour != 0)
        {
            return;
        }
        FoodSecurity.Free(map, colonists);
        MentalCrisis.Prevent(map, now);
        RoomPlanner.Rehouse(map, colonists);
        int patients = CrisisPlanner.Patients(colonists).Count;
        if (patients > state.patientsSeen)
        {
            state.Dirty(ViewDirty.People);
            Deliberation.Wake(Authority.ForWork(WorkTypeDefOf.Doctor, colonists)?.Pawn, now, urgent: true);
        }
        state.patientsSeen = patients;
        Building stove = RoomPlanner.ColdestStove(map, out float fuel);
        if (stove != null && fuel < PlannerWeights.Crisis.StoveFuelFloor && !state.claims.Any(claim => claim.kind == Concerns.Fuel && claim.until > now))
        {
            Deliberation.Wake(CrisisPlanner.NearestHauler(colonists, stove), now);
        }
    }
}
