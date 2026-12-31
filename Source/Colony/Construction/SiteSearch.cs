using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal static class SiteSearch
{
    internal static IEnumerable<IntVec3> Radial(Map map, IntVec3 center, float radius, int limit = int.MaxValue) =>
        GenRadial.RadialCellsAround(center, radius, true).Take(limit).Where(c => c.InBounds(map));

    internal static IEnumerable<(IntVec3 cell, Rot4 rot, CellRect rect, IntVec3 use)> Footprints(Map map, IEnumerable<IntVec3> candidates, ThingDef def,
        IEnumerable<Rot4> rotations, Func<CellRect, bool> rectOk, Func<IntVec3, bool> useOk = null, ThingDef stuff = null, Thing ignore = null,
        Func<IntVec3, bool> reach = null)
    {
        List<Rot4> turns = rotations.ToList();
        foreach (IntVec3 cell in candidates)
        {
            foreach (Rot4 rot in turns)
            {
                CellRect rect = GenAdj.OccupiedRect(cell, rot, def.size);
                if (!rectOk(rect))
                {
                    continue;
                }
                IntVec3 use = def.hasInteractionCell ? ThingUtility.InteractionCellWhenAt(def, cell, rot, map) : IntVec3.Invalid;
                if (use.IsValid && useOk != null && !useOk(use))
                {
                    continue;
                }
                if (!BuildService.Placeable(map, def, cell, rot, stuff, ignore) || (reach != null && !reach(cell)))
                {
                    continue;
                }
                yield return (cell, rot, rect, use);
            }
        }
    }

    internal static bool Free(ColonyMindComponent state, IntVec3 cell, CapacityExecution except = null) =>
        !Reserved(cell, state) && !CapacityPlanner.CellClaimed(state, cell, except);

    internal static bool Reserved(IntVec3 cell, ColonyMindComponent state)
    {
        if (state.settlement?.plan?.line is { } line && line.entrySpace.Contains(cell)) return true;
        foreach (PlannedRoom planned in state.rooms)
        {
            if (planned.rect.Contains(cell) || SitePlan.Outward(planned.rect, planned.door) == cell)
            {
                return true;
            }
        }
        return false;
    }

    private static Map interactionMap;
    private static int interactionTick = -1;
    private static readonly HashSet<IntVec3> interactionCells = new();

    internal static HashSet<IntVec3> InteractionCells(Map map, bool refresh = false)
    {
        int now = Find.TickManager.TicksGame;
        if (!refresh && map == interactionMap && now == interactionTick)
        {
            return interactionCells;
        }
        interactionMap = map;
        interactionTick = now;
        interactionCells.Clear();
        foreach (ThingRequestGroup group in new[] { ThingRequestGroup.BuildingArtificial, ThingRequestGroup.Blueprint, ThingRequestGroup.BuildingFrame })
        {
            foreach (Thing thing in map.listerThings.ThingsInGroup(group))
            {
                ThingDef def = thing is Blueprint or Frame ? thing.def.entityDefToBuild as ThingDef : thing.def;
                if (def != null && def.HasSingleOrMultipleInteractionCells)
                {
                    interactionCells.AddRange(ThingUtility.InteractionCellsWhenAt(def, thing.Position, thing.Rotation, map));
                }
            }
        }
        return interactionCells;
    }

    internal static CellRect RectAround(IntVec3 center, int width, int height) =>
        new(center.x - width / 2, center.z - height / 2, width, height);

    internal static bool NearestRect(Map map, IntVec3 anchor, int width, int height, float radius, Predicate<IntVec3> cellOk, Func<CellRect, bool> rectOk,
        out CellRect found)
    {
        Predicate<IntVec3> ok = Memo(map, cellOk);
        foreach (IntVec3 center in GenRadial.RadialCellsAround(anchor, radius, true))
        {
            CellRect rect = RectAround(center, width, height);
            if (rect.InBounds(map) && rect.Cells.All(cell => ok(cell)) && (rectOk == null || rectOk(rect)))
            {
                found = rect;
                return true;
            }
        }
        found = default;
        return false;
    }

    internal static bool BestRect(Map map, IntVec3 anchor, int width, int height, float radius, Predicate<IntVec3> cellOk, Func<CellRect, bool> rectOk,
        Func<CellRect, float> cost, int limit, out CellRect found)
    {
        Predicate<IntVec3> ok = Memo(map, cellOk);
        float best = float.MaxValue;
        int seen = 0;
        found = default;
        foreach (IntVec3 center in GenRadial.RadialCellsAround(anchor, radius, true))
        {
            if (seen >= limit)
            {
                break;
            }
            CellRect rect = RectAround(center, width, height);
            if (!rect.InBounds(map) || rect.Cells.Any(cell => !ok(cell)) || (rectOk != null && !rectOk(rect)))
            {
                continue;
            }
            seen++;
            float at = cost(rect);
            if (at < best)
            {
                best = at;
                found = rect;
            }
        }
        return best < float.MaxValue;
    }

    private static Predicate<IntVec3> Memo(Map map, Predicate<IntVec3> predicate)
    {
        var cache = new Dictionary<int, bool>();
        return cell =>
        {
            int index = map.cellIndices.CellToIndex(cell);
            if (!cache.TryGetValue(index, out bool ok))
            {
                ok = predicate(cell);
                cache[index] = ok;
            }
            return ok;
        };
    }
}
