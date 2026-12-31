using System.Collections.Generic;
using RimWorld;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class StockpileConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Stockpile };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        var parts = new List<string>();
        int dump = view.Inputs.CorpsesNear > 0 && !view.Inputs.CorpseDump ? BuildPlanner.PlaceDump(view.Map, view.Anchor, view.State, now, pawn.thingIDNumber) : 0;
        if (dump > 0)
        {
            parts.Add("Minds_DoDump".Translate(dump, (int)PlannerWeights.Build.DumpDistance).Resolve());
        }
        int claimed = SupplyPlanner.Claim(view.Map, view.Anchor, view.Inputs.NutritionDays < PlannerWeights.Supply.UrgentFoodDays);
        if (claimed > 0)
        {
            parts.Add("Minds_DoClaim".Translate(claimed).Resolve());
        }
        return ConcernHandlers.Join(parts);
    }
}

internal sealed class FoodConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Food };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now) => FoodSecurity.Act(pawn, mind, view, now);
}

internal sealed class HuntConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Hunt };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        Thing weapon = SupplyPlanner.ArmSelf(pawn);
        var parts = new List<string>();
        if (WorkPlanner.Raise(view.State, pawn, WorkTypeDefOf.Hunting, now, Concerns.Hunt))
        {
            parts.Add("Minds_DoHuntFirst".Translate().Resolve());
        }
        if (weapon != null)
        {
            parts.Add("Minds_DoArm".Translate(weapon.LabelShort).Resolve());
        }
        return ConcernHandlers.Join(parts);
    }
}

internal sealed class WoodConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Wood };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        SupplyPlanner.ChopPlan plan = SupplyPlanner.Chop(view.Map, view.Anchor, view.Needs.Colonists, view.Inputs.Wood, view.Inputs.WoodWanted);
        if (plan.Trees.Count == 0 && plan.Spared > 0)
        {
            view.State.cooldowns.Mark(Cooldowns.TreeSpare, now);
            return "Minds_DoSpareTrees".Translate(plan.Spared, plan.Price.ToString("0"), plan.Gain.ToString("0")).Resolve();
        }
        if (plan.Trees.Count == 0)
        {
            return null;
        }
        return plan.Routed ? "Minds_DoChopBy".Translate(plan.Cutter.LabelShort, plan.Trees.Count).Resolve() : "Minds_DoChop".Translate(plan.Trees.Count).Resolve();
    }
}

internal sealed class StoneConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Stone };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        int bills = SupplyPlanner.Stonecut(view.Map, view.Needs, pawn, view.State);
        if (bills > 0)
        {
            return "Minds_DoStonecut".Translate().Resolve();
        }
        int rocks = SupplyPlanner.Mine(view.Map, view.Anchor, view.Inputs.StoneWanted);
        return rocks > 0 ? "Minds_DoMine".Translate(rocks).Resolve() : null;
    }
}

internal sealed class FuelConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Fuel };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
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
        view.State.Claim(Concerns.Fuel, pawn, now + span);
        return "Minds_DoFuel".Translate(view.ColdStove?.LabelShort ?? "-").Resolve();
    }
}
