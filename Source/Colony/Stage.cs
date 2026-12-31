using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace WaylithMinds.Colony;

internal static class Stage
{
    private static readonly Dictionary<int, (int stage, int tick)> cache = new();

    static Stage()
    {
        GameReset.Register(cache.Clear);
    }

    internal static int Max => Math.Max(1, PlannerWeights.Stage.MaxStage);

    internal static int Of(Map map)
    {
        return Of(map, Find.TickManager.TicksGame);
    }

    internal static int Of(Map map, int now)
    {
        if (map == null)
        {
            return 0;
        }
        if (cache.TryGetValue(map.uniqueID, out (int stage, int tick) cached) && now - cached.tick < GenDate.TicksPerHour)
        {
            return cached.stage;
        }
        int stage = Measure(map, now);
        cache[map.uniqueID] = (stage, now);
        return stage;
    }

    private static int Measure(Map map, int now)
    {
        StageWeights weights = PlannerWeights.Stage;
        if (now < weights.QuietDays * GenDate.TicksPerDay)
        {
            return 0;
        }
        float wealth = map.wealthWatcher?.WealthTotal ?? 0f;
        int colonists = ColonyNeeds.ColonistsOf(map).Count;
        int byWealth = (int)(wealth / Math.Max(1f, weights.WealthPerStage));
        int bySize = colonists / Math.Max(1, weights.ColonistsPerStage);
        return Mathf.Clamp(Math.Min(byWealth, bySize), 0, Max);
    }

    internal static int Reached(ColonyMindComponent state, Map map, int now)
    {
        int now_ = Of(map, now);
        if (now_ > state.stageReached)
        {
            state.stageReached = now_;
        }
        return state.stageReached;
    }

    internal static int Reached(ColonyMindComponent state)
    {
        return state.stageReached;
    }

    internal static float Threshold(Map map, string kind, float threshold)
    {
        if (!PlannerWeights.Concern.Progress.TryGetValue(kind, out float weight) || weight <= 0f)
        {
            return threshold;
        }
        return threshold + PlannerWeights.Stage.ThresholdStep * Of(map) * weight;
    }

    internal static float Ambition(Map map)
    {
        float ceiling = PlannerWeights.Stage.AmbitionCeiling;
        return Math.Min(ceiling, PlannerWeights.Stage.AmbitionPerStage * Of(map));
    }

    internal static float IdleBonus(float idleHours)
    {
        return Math.Min(PlannerWeights.Stage.AmbitionCeiling, idleHours / Math.Max(0.5f, PlannerWeights.Stage.IdleHoursPerPoint));
    }
}
