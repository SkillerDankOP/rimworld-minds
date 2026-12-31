using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace WaylithMinds.Colony;

internal static partial class RoomPlanner
{
    internal static (int basins, int sown) GreenhouseStep(Map map, IntVec3 anchor, ColonyNeeds needs, ColonyMindComponent state, int now, int pawnId, ThingDef crop)
    {
        Bind();
        Discover();
        if (crop == null)
        {
            return (0, 0);
        }
        PlannedRoom room = Planned(state, Greenhouse);
        if (room != null)
        {
            return (0, Sow(map, room, crop));
        }
        BuildWeights weights = PlannerWeights.Build;
        if (!state.cooldowns.Ready(Cooldowns.GreenhouseBlocked, now, (int)(weights.GreenhouseRetryHours * GenDate.TicksPerHour)))
        {
            return (0, 0);
        }
        ThingDef lamp = GreenhouseDef(lamps, "SunLamp");
        ThingDef basin = GreenhouseDef(basins, "HydroponicsBasin");
        string blocker = lamp == null || basin == null ? "no_definition" : !lamp.IsResearchFinished || !basin.IsResearchFinished ? "research" : null;
        if (blocker != null)
        {
            return GreenhouseBlocked(state, blocker, now);
        }
        if (crop.plant == null || !crop.plant.sowTags.Contains(basin.building.sowTag))
        {
            return GreenhouseBlocked(state, "no_crop", now);
        }
        var budget = new Budget(needs);
        int count = Mathf.Max(1, weights.GreenhouseBasins);
        if (!PowerGrid.GreenhousePower(map, state, budget, now, pawnId, PowerGrid.Draw(lamp) + count * PowerGrid.Draw(basin)))
        {
            return GreenhouseBlocked(state, "no_power", now);
        }
        Rot4 rot = basin.defaultPlacingRot;
        CellRect footprint = GenAdj.OccupiedRect(IntVec3.Zero, rot, basin.size);
        int perRow = Mathf.Max(1, weights.GreenhouseColumns);
        int rows = Mathf.CeilToInt((float)count / perRow);
        int width = Mathf.Max(footprint.Width * perRow, weights.GreenhouseMinRoom);
        int depth = Mathf.Max(footprint.Height * rows + 1, weights.GreenhouseMinRoom);
        int walls = BuildPlanner.Perimeter(BuildPlanner.WithWalls(width), BuildPlanner.WithWalls(depth));
        ThingDef stuff = SitePlan.WallStuffOrder(map, new[] { needs.StoneStuff, ThingDefOf.WoodLog, ThingDefOf.Steel })
            .FirstOrDefault(candidate => candidate?.stuffProps != null && candidate.stuffProps.CanMake(ThingDefOf.Wall) && candidate.stuffProps.CanMake(ThingDefOf.Door)
                && budget.TryTake((ThingDefOf.Wall, candidate, walls - 1), (ThingDefOf.Door, candidate, 1)));
        if (stuff == null || !budget.TryTake((lamp, null, 1)))
        {
            return GreenhouseBlocked(state, "no_materials", now);
        }
        PlannedRoom planned = BuildPlanner.PlanEnclosure(map, BuildPlanner.WithWalls(width), BuildPlanner.WithWalls(depth), stuff, Greenhouse, state, now, pawnId,
            out _, out _);
        IntVec3 lampCell = planned == null ? IntVec3.Invalid : PlaceInside(map, planned, lamp, Greenhouse, state, now, pawnId);
        if (!lampCell.IsValid)
        {
            return GreenhouseBlocked(state, "no_site", now);
        }
        PowerGrid.Route(map, lampCell, state, budget, now, pawnId);
        CellRect interior = planned.rect.ContractedBy(1);
        var taken = new HashSet<IntVec3>(GenAdj.OccupiedRect(lampCell, lamp.defaultPlacingRot, lamp.size).Cells);
        int placed = 0;
        foreach (IntVec3 cell in interior.Cells.OrderBy(cell => cell.DistanceToSquared(lampCell)))
        {
            if (placed >= count || !budget.CanTake((basin, null, 1)))
            {
                break;
            }
            CellRect occupied = GenAdj.OccupiedRect(cell, rot, basin.size);
            if (!occupied.Cells.All(interior.Contains) || occupied.Cells.Any(taken.Contains) || !budget.TryTake((basin, null, 1)))
            {
                continue;
            }
            if (BuildService.Place(state, basin, null, cell, rot, Greenhouse, pawnId, now) != null)
            {
                placed++;
                taken.AddRange(occupied.Cells);
            }
        }
        return (placed, 0);
    }

    private static ThingDef GreenhouseDef(List<ThingDef> found, string fallback)
    {
        return found.FirstOrDefault(def => def.IsResearchFinished) ?? DefDatabase<ThingDef>.GetNamedSilentFail(fallback);
    }

    private static (int basins, int sown) GreenhouseBlocked(ColonyMindComponent state, string reason, int now)
    {
        state.Skip("greenhouse", reason, now);
        state.cooldowns.Mark(Cooldowns.GreenhouseBlocked, now);
        return (0, 0);
    }

    private static int Sow(Map map, PlannedRoom room, ThingDef crop)
    {
        int sown = 0;
        foreach (IPlantToGrowSettable grower in ThingsInside(map, room).OfType<IPlantToGrowSettable>())
        {
            if (grower.GetPlantDefToGrow() == null && PlantUtility.CanSowOnGrower(crop, grower))
            {
                grower.SetPlantDefToGrow(crop);
                sown++;
            }
        }
        return sown;
    }
}
