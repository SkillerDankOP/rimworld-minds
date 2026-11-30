using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal static class SpotPlacement
{
    internal static IEnumerable<(IntVec3 cell, Rot4 rot, string where)> Cells(Map map, IntVec3 anchor, ColonyMindComponent state, ThingDef def)
    {
        var slots = new HashSet<IntVec3>();
        foreach (PlannedRoom room in state.rooms)
        {
            foreach (IntVec3 slot in room.bedSlots)
            {
                slots.AddRange(GenAdj.OccupiedRect(slot, room.bedRot, ThingDefOf.Bed.size).Cells);
            }
        }
        foreach (PlannedRoom room in state.rooms.Where(room => room.role == BuildPlanner.Barracks || room.role == RoomPlanner.Hospital))
        {
            IntVec3 entry = room.door + (room.door.z == room.rect.maxZ ? IntVec3.South : IntVec3.North);
            foreach (IntVec3 cell in room.rect.ContractedBy(1).Cells.OrderByDescending(cell => cell.DistanceToSquared(entry)))
            {
                if (!GenAdj.OccupiedRect(cell, room.bedRot, def.size).Cells.Any(c => slots.Contains(c) || c == entry || !room.rect.ContractedBy(1).Contains(c)))
                {
                    yield return (cell, room.bedRot, "Minds_SpotIn".Translate(ColonyMindComponent.PlanKindLabel(room.role)).Resolve());
                }
            }
        }
        string near = "Minds_NearColony".Translate().Resolve();
        int count = GenRadial.NumCellsInRadius(PlannerWeights.Build.SearchRadius);
        for (int i = 0; i < count; i++)
        {
            IntVec3 cell = anchor + GenRadial.RadialPattern[i];
            if (cell.InBounds(map) && !cell.Fogged(map) && map.zoneManager.ZoneAt(cell) == null
                && !GenAdj.OccupiedRect(cell, Rot4.North, def.size).Cells.Any(c => slots.Contains(c) || state.rooms.Any(room => room.rect.ExpandedBy(1).Contains(c))))
            {
                yield return (cell, Rot4.North, near);
            }
        }
    }
}
