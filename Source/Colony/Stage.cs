using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace WaylithMinds.Colony;

internal static class Stage
{
    private const string Progress = "progress";

    private static int stage = -1;
    private static int stageTick = -1;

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
        if (stageTick >= 0 && stage >= 0 && now - stageTick < GenDate.TicksPerHour)
        {
            return stage;
        }
        stageTick = now;
        StageWeights weights = PlannerWeights.Stage;
        if (now < weights.QuietDays * GenDate.TicksPerDay)
        {
            stage = 0;
            return stage;
        }
        float wealth = map.wealthWatcher?.WealthTotal ?? 0f;
        int colonists = ColonyNeeds.ColonistsOf(map).Count;
        int byWealth = (int)(wealth / Math.Max(1f, weights.WealthPerStage));
        int bySize = colonists / Math.Max(1, weights.ColonistsPerStage);
        stage = Mathf.Clamp(Math.Min(byWealth, bySize), 0, Max);
        return stage;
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

    internal static float Threshold(string kind, float threshold)
    {
        if (!PlannerWeights.Concern.Progress.TryGetValue(kind, out float weight) || weight <= 0f)
        {
            return threshold;
        }
        return threshold + PlannerWeights.Stage.ThresholdStep * Current(kind) * weight;
    }

    internal static float Ambition()
    {
        float ceiling = PlannerWeights.Stage.AmbitionCeiling;
        return Math.Min(ceiling, PlannerWeights.Stage.AmbitionPerStage * Current(Progress));
    }

    internal static float IdleBonus(float idleHours)
    {
        return Math.Min(PlannerWeights.Stage.AmbitionCeiling, idleHours / Math.Max(0.5f, PlannerWeights.Stage.IdleHoursPerPoint));
    }

    private static int Current(string kind)
    {
        Map map = Find.AnyPlayerHomeMap;
        return map == null ? 0 : Of(map);
    }

    internal static void Reset()
    {
        stage = -1;
        stageTick = -1;
    }
}
