using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony.Economy;

internal static class Growth
{
    private static readonly Dictionary<int, float> slack = new();

    static Growth()
    {
        GameReset.Register(slack.Clear);
    }

    private static GrowthWeights Weights => EconomyConfig.Growth;

    internal static void Sample(Map map)
    {
        if (!EconomyConfig.Ready) return;
        List<Pawn> awake = Production.Colonists(map).Where(p => p.Awake() && !p.Downed).ToList();
        if (awake.Count == 0) return;
        float share = awake.Count(Deliberation.Idle) / (float)awake.Count;
        float rate = Math.Min(1f, GenTicks.TickRareInterval / Math.Max(1f, Weights.SlackHours * GenDate.TicksPerHour));
        float before = slack.GetValueOrDefault(map.uniqueID);
        slack[map.uniqueID] = before + (share - before) * rate;
    }

    internal static float Slack(ColonyMindComponent state, int now) => EconomyConfig.Ready && BasicsMet(state, now) ? slack.GetValueOrDefault(state.map.uniqueID) : 0f;

    private static bool BasicsMet(ColonyMindComponent state, int now)
    {
        Map map = state.map;
        if (ColdShelter.AtRisk(map) || CrisisPlanner.Crisis(map) != null || CrisisPlanner.Patients(Production.Colonists(map)).Count > 0) return false;
        ColonyView view = state.View(now);
        return view.Inputs.NutritionDays >= Weights.FoodDays && FoodSecurity.Current(state, view.Needs, view.Anchor, now).Demand < Weights.FoodCalm;
    }

    internal static BuildStage Next(IReadOnlyList<BuildStage> stages) => stages.FirstOrDefault(s => !s.Done && !s.Started);

    internal static void Tick(ColonyMindComponent state, int now)
    {
        if (!EconomyConfig.Ready || !state.cooldowns.Ready(Cooldowns.Growth, now, (int)(Weights.CheckHours * GenDate.TicksPerHour))) return;
        state.cooldowns.Mark(Cooldowns.Growth, now);
        float spare = Slack(state, now);
        if (spare < Weights.SlackFloor) return;
        IBuildOrder order = BuildOrders.Current;
        BuildStage stage = Next(order.Stages(state, now));
        if (stage == null) return;
        Pawn actor = PawnPick.Best(Production.Colonists(state.map), stage.Work ?? WorkTypeDefOf.Construction);
        if (actor == null || !order.StartNext(state, stage, actor, now))
        {
            state.Skip("growth", stage.Key, now);
            return;
        }
        DecisionRecord.Write(actor, Concerns.Ambition, "Minds_DoGrowth".Translate(stage.Label).Resolve(), "Minds_GrowthWhy".Translate(spare.ToStringPercent()).Resolve());
    }
}
