using System.Collections.Generic;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class MealsConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Meals };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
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
        return ConcernHandlers.Join(parts);
    }
}

internal sealed class KitchenConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Kitchen };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        var parts = new List<string>();
        string room = Room(pawn, view, now);
        if (room != null)
        {
            parts.Add(room);
        }
        string spot = Concerns.CookFireWanted(view.Inputs, PlannerWeights.Supply) ? RoomPlanner.CookingSpot(view.Map, view.Anchor, view.Needs, view.State, now, pawn.thingIDNumber) : null;
        if (spot != null)
        {
            parts.Add("Minds_DoCookingSpot".Translate(spot).Resolve());
        }
        return ConcernHandlers.Join(parts);
    }

    private static string Room(Pawn pawn, ColonyView view, int now)
    {
        if (!view.Inputs.CanStartRoom)
        {
            return null;
        }
        if (RoomPlanner.HasRoom(view.Map, view.State, RoomPlanner.Kitchen))
        {
            return Stove(pawn, view, now);
        }
        PlannedRoom room = RoomPlanner.PlanRoom(view.Map, view.Anchor, view.Needs, RoomPlanner.Kitchen, view.State, now, pawn.thingIDNumber);
        return room == null ? null : "Minds_DoRoom".Translate(ColonyMindComponent.PlanKindLabel(RoomPlanner.Kitchen)).Resolve();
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
}
