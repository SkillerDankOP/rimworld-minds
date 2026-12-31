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
            if (now >= mind.nextDeliberation && !state.deliberationQueue.Contains(pawn.thingIDNumber))
            {
                state.deliberationQueue.Enqueue(pawn.thingIDNumber);
            }
        }
        Resume(map, state, now);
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
            Customs.CustomsGate.Deliberate(pawn, concerns, view, now);
            ColonyDecision decision = ColonyDecisions.Begin(pawn, mind, state, concerns.Where(c => !ConcernHandlers.Delegated(c.Kind)).ToList(), now);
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
                if (ConcernHandlers.Delegated(concern.Kind))
                {
                    continue;
                }
                if (attempts >= weights.AttemptsPerDeliberation)
                {
                    break;
                }
                if (Waiting(pawn, mind, concern, now) || !Revisit(pawn, mind, concern.Kind, view, now) && BackedOff(mind, concern.Kind, concern.Utility, now))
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
                if (acted && concern.Authority?.Pawn == pawn && concern.BreachCustom != null)
                {
                    Customs.Living.Record(map, pawn, concern.BreachCustom, concern.Kind, concern.BreachSeverity, now);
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
                Learn(pawn, mind, concern.Kind, label, before, now);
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

    private static readonly Dictionary<(int pawn, string kind), (int tick, Dictionary<string, float> inputs)> backoffInputs = new();

    private static bool Revisit(Pawn pawn, PawnMind mind, string kind, ColonyView view, int now)
    {
        if (!mind.backoffUntil.TryGetValue(kind, out int until) || now >= until
            || !ColonyDecisionContract.Current.ConcernOutcomes.Bindings.TryGetValue(kind, out ConcernBinding binding))
        {
            return false;
        }
        Dictionary<string, float> current = Measured(pawn, mind, kind, view, now);
        var key = (pawn.thingIDNumber, kind);
        if (!backoffInputs.TryGetValue(key, out var seen))
        {
            backoffInputs[key] = (now, current);
            return false;
        }
        float days = (now - seen.tick) / (float)GenDate.TicksPerDay;
        float reset = PlannerWeights.Deliberation.BackoffResetUnits;
        if (!binding.Inputs.Any(input => input.Unit > 0f && seen.inputs.TryGetValue(input.Input, out float was)
            && Math.Abs(current[input.Input] - was - input.DriftPerDay * days) / input.Unit >= reset))
        {
            return false;
        }
        mind.backoffUntil.Remove(kind);
        mind.backoffCount.Remove(kind);
        backoffInputs.Remove(key);
        return true;
    }

    private static void Learn(Pawn pawn, PawnMind mind, string kind, string label, Dictionary<string, float> inputs, int now)
    {
        ConcernOutcomeLimits limits = ColonyDecisionContract.Current.ConcernOutcomes;
        if (label == ConcernOutcomeLimits.Improved)
        {
            mind.backoffCount.Remove(kind);
            mind.backoffUntil.Remove(kind);
            backoffInputs.Remove((pawn.thingIDNumber, kind));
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
        float hours = Math.Min(weights.BackoffHours * (1 << Math.Min(count - after, weights.BackoffDoublings)), weights.BackoffMaxDays * GenDate.HoursPerDay);
        mind.backoffUntil[kind] = Math.Max(mind.backoffUntil.GetValueOrDefault(kind), now + Delegation.Hours(hours));
        if (inputs == null)
        {
            backoffInputs.Remove((pawn.thingIDNumber, kind));
        }
        else
        {
            backoffInputs[(pawn.thingIDNumber, kind)] = (now, inputs);
        }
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

    static Deliberation()
    {
        GameReset.Register(() =>
        {
            sampledTick = -1;
            sampledMap = null;
            sampledDanger = false;
            sampledWork.Clear();
            backoffInputs.Clear();
        });
    }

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
        if (reason == null && attempt.Action == Concerns.Threat)
        {
            reason = ThreatMeasurementInterruption(actor.Downed, state.map.dangerWatcher.DangerRating != StoryDanger.None,
                ThreatResponse.Risk(state.map));
        }
        PawnMind mind = reason == null ? NarrativeComponent.Instance?.MindOf(actor, false) : null;
        if (reason == null && mind != null)
        {
            Dictionary<string, float> after = Measured(actor, mind, attempt.Action, state.View(now), now);
            string label = after == null ? null : journal.Label(attempt, after, now);
            if (label != null && journal.Settle(attempt, label, now, "measured_" + label, after, observe(actor)))
            {
                Learn(actor, mind, attempt.Action, label, after, now);
                return true;
            }
        }
        return journal.Settle(attempt, ConcernOutcomeLimits.Interrupted, now, reason ?? "measurement_unavailable",
            observed: actor == null ? null : observe(actor));
    }

    internal static string ThreatMeasurementInterruption(bool downed, bool danger, float loss)
    {
        if (downed) return "actor_downed";
        return danger && loss == 0f ? "threat_plan_unavailable" : null;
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
            task.done = CrisisPlanner.ArrangeRest(pawn, mind, task, now);
            if (task.done && task.restore >= 0) view.State.Dirty(ViewDirty.World | ViewDirty.People);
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
        string phrase = ConcernHandlers.Decide(kind, pawn, mind, view, task, now)?.StripTags();
        if (phrase.NullOrEmpty())
        {
            return false;
        }
        string why = holder?.Speaker == true && Concerns.Scope(kind) is ConcernScope.Leader or ConcernScope.Moralist
            ? "Minds_DecisionSpeaker".Translate(reason, holder.Why ?? "").Resolve()
            : holder?.Role != null && Concerns.Scope(kind) != ConcernScope.Self
                ? "Minds_DecisionRole".Translate(reason, holder.Role.LabelCap).Resolve()
                : reason;
        DecisionRecord.Write(pawn, kind, phrase, why);
        NarrativeComponent.Remember(pawn, MemoryKind, "Minds_MemoryDecision".Translate(phrase, reason).Resolve().StripTags(), 2, null);
        return true;
    }
}
