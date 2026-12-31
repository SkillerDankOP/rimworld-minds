using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using WaylithMinds.Minds;

namespace WaylithMinds.Colony.Tactics;

internal readonly record struct SearchWeights(float End, float Route, float Danger, float Distance, float Band);

internal static class ExposureSearch
{
    private static readonly PriorityQueue<int, float> queue = new();
    private static readonly Dictionary<int, (float cost, float walk, float route)> reached = new();
    private static readonly List<(int index, float block)> blocks = new();

    internal static IntVec3 Best(Pawn pawn, IReadOnlyList<IntVec3> threats, float radius, Predicate<IntVec3> extra, bool reserve, SearchWeights w, string why)
    {
        Map map = pawn.Map;
        TacticalField field = TacticalField.For(map);
        FieldLayer hostile = field?.Ready == true ? field.Layer(TacticalField.Hostile) : null;
        CellIndices cells = map.cellIndices;
        PathGrid grid = map.pathing.Normal.pathGrid;
        int now = Find.TickManager.TicksGame;
        int unit = Math.Max(1, Mathf.RoundToInt(DefenceContract.Get.DangerTicksPerPercent));
        IntVec3 origin = pawn.Position;
        float r2 = radius * radius;
        reached.Clear();
        queue.Clear();
        int start = cells.CellToIndex(origin);
        reached[start] = (0f, 0f, 0f);
        queue.Enqueue(start, 0f);
        while (queue.TryDequeue(out int index, out float cost))
        {
            (float best, float walk, float route) = reached[index];
            if (cost > best)
            {
                continue;
            }
            IntVec3 c = cells.IndexToCell(index);
            for (int k = 0; k < 8; k++)
            {
                IntVec3 step = GenAdj.AdjacentCells[k];
                IntVec3 next = c + step;
                if (!next.InBounds(map) || (next - origin).LengthHorizontalSquared > r2)
                {
                    continue;
                }
                int j = cells.CellToIndex(next);
                bool diagonal = step.x != 0 && step.z != 0;
                if (!grid.WalkableFast(j) || diagonal && (!grid.WalkableFast(c.x + step.x, c.z) || !grid.WalkableFast(c.x, c.z + step.z)))
                {
                    continue;
                }
                float length = diagonal ? 1.4142135f : 1f;
                float seen = hostile == null ? 0f : hostile.Exposure(j) * length;
                float nc = cost + length * w.Distance + seen * w.Route;
                if (reached.TryGetValue(j, out var old) && old.cost <= nc)
                {
                    continue;
                }
                reached[j] = (nc, walk + length, route + seen);
                queue.Enqueue(j, nc);
            }
        }
        blocks.Clear();
        float top = 0f;
        foreach (int index in reached.Keys)
        {
            IntVec3 cell = cells.IndexToCell(index);
            if (!Usable(pawn, cell, threats, extra, reserve))
            {
                continue;
            }
            float block = 0f;
            for (int t = 0; t < threats.Count; t++)
            {
                block += CoverUtility.CalculateOverallBlockChance(cell, threats[t], map);
            }
            block = threats.Count > 0 ? block / threats.Count : 0f;
            blocks.Add((index, block));
            top = Math.Max(top, block);
        }
        IntVec3 pick = IntVec3.Invalid;
        IntVec3 plain = IntVec3.Invalid;
        float pickScore = float.PositiveInfinity;
        float plainScore = float.PositiveInfinity;
        foreach ((int index, float block) in blocks)
        {
            if (block < top - w.Band)
            {
                continue;
            }
            IntVec3 cell = cells.IndexToCell(index);
            (float _, float walk, float route) = reached[index];
            float end = hostile == null ? 0f : w.End * hostile.Exposure(index) + w.Danger * hostile.Danger(index, now, unit);
            float baseScore = end + w.Distance * walk;
            float full = baseScore + w.Route * route;
            if (full < pickScore || full == pickScore && Earlier(cell, pick))
            {
                (pick, pickScore) = (cell, full);
            }
            if (baseScore < plainScore || baseScore == plainScore && Earlier(cell, plain))
            {
                (plain, plainScore) = (cell, baseScore);
            }
        }
        if (pick.IsValid && plain.IsValid && pick != plain)
        {
            PostureSeam.GymNote($"route exposure: {pawn} {why} to {pick} over {plain}, route {reached[cells.CellToIndex(pick)].route:0.0} against {reached[cells.CellToIndex(plain)].route:0.0}");
        }
        return pick;
    }

    private static bool Earlier(IntVec3 a, IntVec3 b) => !b.IsValid || a.x < b.x || a.x == b.x && a.z < b.z;

    private static bool Usable(Pawn pawn, IntVec3 cell, IReadOnlyList<IntVec3> threats, Predicate<IntVec3> extra, bool reserve)
    {
        Map map = pawn.Map;
        if (!cell.Standable(map) || extra != null && !extra(cell))
        {
            return false;
        }
        for (int t = 0; t < threats.Count; t++)
        {
            if (cell == threats[t])
            {
                return false;
            }
        }
        return !reserve || cell == pawn.Position || map.pawnDestinationReservationManager.CanReserve(cell, pawn);
    }
}
