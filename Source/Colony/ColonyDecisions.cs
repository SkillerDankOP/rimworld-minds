using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal static class ColonyDecisions
{
    internal static ColonyDecision Begin(Pawn pawn, PawnMind mind, ColonyMindComponent state, List<Concern> concerns, int now)
    {
        state.journal ??= new DecisionJournal();
        List<DecisionCandidate> candidates = concerns.Select(c => new DecisionCandidate
        {
            Action = c.Kind,
            Authority = c.Authority?.Pawn?.thingIDNumber ?? -1,
            Utility = c.Utility,
            Threshold = c.Threshold,
            Reason = c.Reason,
            Blocker = c.Utility < c.Threshold ? "below_threshold"
                : c.Authority?.Pawn == null ? "no_authority"
                : Deliberation.BackedOff(mind, c.Kind, c.Utility, now) ? "backoff" : null,
        }).ToList();
        ColonyDecision decision = state.journal.Begin(pawn.thingIDNumber, now, Observe(pawn), candidates);
        Emit(state, decision, now);
        return decision;
    }

    internal static void Emit(ColonyMindComponent state, ColonyDecision decision, int now)
    {
        if (decision != null)
        {
            Telemetry.RecordColonyDecision(state.map.uniqueID, state.journal.Id, decision, now);
        }
    }

    internal static void Tick(ColonyMindComponent state, int now)
    {
        DecisionJournal journal = state.journal;
        if (journal == null || !ColonyDecisionContract.Ready
            || journal.Decisions.All(d => d.Attempts.All(a => ColonyDecisionContract.Current.Terminal(a.State))))
        {
            return;
        }
        Dictionary<int, Pawn> pawns = state.map.mapPawns.AllPawnsSpawned.ToDictionary(p => p.thingIDNumber);
        foreach (ColonyDecision decision in journal.Decisions)
        {
            bool changed = false;
            foreach (DecisionAttempt attempt in decision.Attempts.Where(a => a.Execution == null && a.Capacity == null && !ColonyDecisionContract.Current.Terminal(a.State)))
            {
                pawns.TryGetValue(decision.Actor, out Pawn actor);
                bool gone = actor == null || actor.Dead || actor.Faction != Faction.OfPlayer;
                if (!gone && ColonyMindComponent.Enabled && attempt.Reason == FoodSecurity.Issued && now % GenDate.TicksPerHour == 0
                    && FoodSecurity.Settle(state, attempt, now, out Dictionary<string, float> fed) is string evidence)
                {
                    changed |= journal.Advance(attempt, "succeeded", now, "food_supply_measured", fed, evidence);
                    continue;
                }
                if (!gone && ColonyMindComponent.Enabled && attempt.Reason == ClimatePreparedness.Issued && now % GenDate.TicksPerHour == 0
                    && ClimatePreparedness.Settle(state, attempt, now, out Dictionary<string, float> sheltered) is string shelter)
                {
                    changed |= journal.Advance(attempt, "succeeded", now, "climate_exposure_measured", sheltered, shelter);
                    continue;
                }
                changed |= Deliberation.Settle(state, attempt, actor, now, Observe);
            }
            if (changed)
            {
                Emit(state, decision, now);
            }
        }
    }

    private static Dictionary<string, float> Observe(Pawn pawn)
    {
        var metrics = new Dictionary<string, float>();
        Add("food", pawn.needs?.food?.CurLevel);
        Add("rest", pawn.needs?.rest?.CurLevel);
        Add("mood", pawn.needs?.mood?.CurLevel);
        Add("health", pawn.health?.summaryHealth?.SummaryHealthPercent);
        return metrics;

        void Add(string key, float? value)
        {
            if (value.HasValue && float.IsFinite(value.Value))
            {
                metrics.Add(key, value.Value);
            }
        }
    }
}
