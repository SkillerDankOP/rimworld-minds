using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal static class RoomFlooring
{
    internal const string Kind = "floor_room";
    private const int MaxCells = 64;

    internal static RenovationProposal Propose(Map map, Room room, ColonyMindComponent state, ColonyNeeds needs)
    {
        if (state == null || needs == null || room?.Role != RoomRoleDefOf.Bedroom || !RoomFacts.Enclosed(room)
            || needs.BedsNeeded > 0 || needs.NutritionDays < PlannerWeights.Supply.UrgentFoodDays
            || !needs.Colonists.Any(pawn => PawnPick.Fits(pawn, WorkTypeDefOf.Construction)
                && pawn.workSettings.GetPriority(WorkTypeDefOf.Construction) > 0))
        {
            return null;
        }
        List<IntVec3> cells = room.Cells.Take(MaxCells + 1).ToList();
        if (cells.Count == 0 || cells.Count > MaxCells || !state.rooms.Any(plan => plan.role == RoomPlanner.Bedroom
            && plan.rect.ContractedBy(1).Area == cells.Count && cells.All(plan.rect.ContractedBy(1).Contains)
            && RoomPlanner.Built(map, plan)))
        {
            return null;
        }
        int occupants = room.ContainedBeds.Where(bed => bed.Faction == Faction.OfPlayer && !bed.Medical && !bed.ForPrisoners)
            .SelectMany(bed => bed.OwnersForReading).Count(pawn => pawn.Spawned && pawn.Map == map && pawn.IsFreeColonist);
        TerrainDef floor = DefDatabase<TerrainDef>.GetNamedSilentFail("WoodPlankFloor");
        if (occupants == 0 || floor?.blueprintDef == null || !floor.IsResearchFinished
            || cells.Any(cell => !map.roofGrid.Roofed(cell) || !cell.GetTerrain(map).natural || cell.GetZone(map) != null
                || BuildPlanner.HasConstruction(map, cell) || map.designationManager.DesignationAt(cell, DesignationDefOf.SmoothFloor) != null
                || !GenConstruct.CanPlaceBlueprintAt(floor, cell, Rot4.North, map).Accepted))
        {
            return null;
        }
        float beauty = floor.GetStatValueAbstract(StatDefOf.Beauty);
        float gain = beauty - cells.Average(cell => cell.GetTerrain(map).GetStatValueAbstract(StatDefOf.Beauty));
        if (gain <= 0f)
        {
            return null;
        }
        if (floor.CostList is not { Count: 1 } costs || costs[0].thingDef != ThingDefOf.WoodLog)
        {
            return null;
        }
        int wood = costs[0].count * cells.Count;
        if (needs.Available(ThingDefOf.WoodLog) - PlannerWeights.Build.StoneWoodFloor < wood)
        {
            return null;
        }
        return new RenovationProposal
        {
            Kind = Kind, TargetKind = "room", TargetId = room.ID, TargetRole = room.Role.defName,
            TargetLabel = room.GetRoomRoleLabel(), Piece = floor.defName, Cells = cells.Select(c => new RenovationCell(c.x, c.z)).ToList(),
            Reason = $"{occupants} residents sleep over {cells.Count} cells of bare ground",
            Materials = new() { new() { Def = ThingDefOf.WoodLog.defName, Count = wood } },
            EffortTicks = cells.Count * floor.GetStatValueAbstract(StatDefOf.WorkToBuild), Benefit = occupants * gain,
        };
    }

    internal static bool Apply(Map map, RenovationProposal proposal, List<IntVec3> cells, ColonyMindComponent state)
    {
        Room room = cells.Count > 0 ? cells[0].GetRoom(map) : null;
        if (room == null || room.ID != proposal.TargetId)
        {
            return false;
        }
        RenovationProposal current = Propose(map, room, state, ColonyNeeds.Compute(map, ViewDirty.People | ViewDirty.World));
        if (current == null || current.Piece != proposal.Piece || current.Cells.Count != cells.Count
            || !current.Cells.All(c => cells.Contains(new IntVec3(c.X, 0, c.Z))))
        {
            return false;
        }
        TerrainDef floor = DefDatabase<TerrainDef>.GetNamed(current.Piece);
        foreach (RenovationCell c in current.Cells)
        {
            IntVec3 cell = new(c.X, 0, c.Z);
            GenConstruct.PlaceBlueprintForBuild(floor, cell, map, Rot4.North, Faction.OfPlayer, null);
        }
        return true;
    }
}
