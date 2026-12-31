using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony.Tactics;

internal readonly record struct Post(IntVec3 Cell, float Cover, IntVec3 Kill, float Coverage);

internal sealed class PreparedPositions
{
    private readonly Dictionary<(int entry, int reach), List<Post>> cache = new();
    private int builds = -1;

    internal static int EntryOf(TacticalField field, Map map, IntVec3 lead)
    {
        ApproachField approach = field.Approach;
        int index = map.cellIndices.CellToIndex(lead);
        int best = -1;
        float share = 0f;
        for (int e = 0; e < ApproachField.Sides; e++)
        {
            if (approach != null && approach.Share[e][index] > share)
            {
                (best, share) = (e, approach.Share[e][index]);
            }
        }
        if (best >= 0)
        {
            return best;
        }
        int[] gaps = { map.Size.z - 1 - lead.z, map.Size.x - 1 - lead.x, lead.z, lead.x };
        return Array.IndexOf(gaps, gaps.Min());
    }

    internal List<Post> For(TacticalField field, Map map, int entry, float reach, float radius, float spread, DefenceContract c)
    {
        if (builds != field.StaticBuilds)
        {
            cache.Clear();
            builds = field.StaticBuilds;
        }
        var key = (entry, (int)Math.Round(reach));
        if (!cache.TryGetValue(key, out List<Post> posts))
        {
            posts = Compute(field, map, entry, key.Item2, radius, spread, c);
            cache[key] = posts;
        }
        return posts;
    }

    private static List<Post> Compute(TacticalField field, Map map, int entry, float reach, float radius, float spread, DefenceContract c)
    {
        var found = new List<Post>();
        ApproachField approach = field.Approach;
        IntVec3 anchor = field.Anchor;
        if (approach == null || !anchor.IsValid)
        {
            return found;
        }
        CellIndices cells = map.cellIndices;
        float[] share = approach.Share[entry];
        var samples = new List<(IntVec3 cell, float share)>();
        int count = GenRadial.NumCellsInRadius(Math.Min(radius + reach, GenRadial.MaxRadialPatternRadius - 1f));
        for (int i = 0; i < count; i++)
        {
            IntVec3 cell = anchor + GenRadial.RadialPattern[i];
            if (cell.InBounds(map) && share[cells.CellToIndex(cell)] >= c.PreparedMinShare && (cell.x + cell.z) % c.PreparedSampleStride == 0)
            {
                samples.Add((cell, share[cells.CellToIndex(cell)]));
            }
        }
        if (samples.Count == 0)
        {
            return found;
        }
        samples = samples.OrderByDescending(s => s.cell.DistanceToSquared(anchor)).ThenBy(s => s.cell.x).ThenBy(s => s.cell.z).Take(c.PreparedMaxSamples).ToList();
        float total = samples.Sum(s => s.share);
        int candidates = GenRadial.NumCellsInRadius(Math.Min(radius, GenRadial.MaxRadialPatternRadius - 1f));
        foreach (bool covered in new[] { true, false })
        {
            for (int i = 0; i < candidates; i++)
            {
                IntVec3 cell = anchor + GenRadial.RadialPattern[i];
                if (!cell.InBounds(map) || !cell.Standable(map) || cell.Fogged(map) || share[cells.CellToIndex(cell)] > 0f || !float.IsFinite(approach.Dist[cells.CellToIndex(cell)]))
                {
                    continue;
                }
                if (covered && !GenAdj.AdjacentCells.Any(o => (cell + o).InBounds(map) && map.coverGrid[cell + o] != null))
                {
                    continue;
                }
                float seen = 0f;
                float block = 0f;
                int visible = 0;
                IntVec3 kill = IntVec3.Invalid;
                float killShare = -1f;
                foreach ((IntVec3 sample, float weight) in samples)
                {
                    if (!cell.InHorDistOf(sample, reach) || !GenSight.LineOfSight(cell, sample, map, skipFirstCell: true))
                    {
                        continue;
                    }
                    seen += weight;
                    block += CoverUtility.CalculateOverallBlockChance(cell, sample, map);
                    visible++;
                    if (weight > killShare)
                    {
                        (kill, killShare) = (sample, weight);
                    }
                }
                if (visible > 0)
                {
                    found.Add(new Post(cell, block / visible, kill, seen / total));
                }
            }
            if (found.Count > 0)
            {
                break;
            }
        }
        if (found.Count == 0)
        {
            return found;
        }
        float Score(Post p) => p.Cover + c.PreparedCoverageWeight * p.Coverage;
        Post best = found.OrderByDescending(Score).ThenBy(p => approach.Dist[cells.CellToIndex(p.Cell)]).ThenBy(p => p.Cell.x).ThenBy(p => p.Cell.z).First();
        return found.Where(p => p.Cell.InHorDistOf(best.Cell, spread)).OrderByDescending(Score).ThenBy(p => p.Cell.DistanceToSquared(best.Cell)).ThenBy(p => p.Cell.x).ThenBy(p => p.Cell.z).ToList();
    }

    internal static List<IntVec3> FallbackLine(Map map, List<IntVec3> line, IntVec3 casualty, int wanted, float reach, float radius)
    {
        var result = new List<IntVec3>();
        if (line.Count == 0 || !casualty.IsValid || wanted <= 0)
        {
            return result;
        }
        var front = new IntVec3((int)line.Average(c => c.x), 0, (int)line.Average(c => c.z));
        var middle = new IntVec3((front.x + casualty.x) / 2, 0, (front.z + casualty.z) / 2);
        var claimed = new HashSet<IntVec3>(line);
        var scored = new List<(IntVec3 cell, float score)>();
        int count = GenRadial.NumCellsInRadius(Math.Min(radius, GenRadial.MaxRadialPatternRadius - 1f));
        for (int i = 0; i < count; i++)
        {
            IntVec3 cell = middle + GenRadial.RadialPattern[i];
            if (!cell.InBounds(map) || !cell.Standable(map) || claimed.Contains(cell) || cell.DistanceToSquared(casualty) >= front.DistanceToSquared(casualty)
                || !GenAdj.AdjacentCells.Any(o => (cell + o).InBounds(map) && map.coverGrid[cell + o] != null))
            {
                continue;
            }
            float block = 0f;
            int visible = 0;
            foreach (IntVec3 post in line)
            {
                if (cell.InHorDistOf(post, reach) && GenSight.LineOfSight(cell, post, map, skipFirstCell: true))
                {
                    block += CoverUtility.CalculateOverallBlockChance(cell, post, map);
                    visible++;
                }
            }
            if (visible > 0)
            {
                scored.Add((cell, block / visible + visible / (float)line.Count));
            }
        }
        foreach ((IntVec3 cell, float _) in scored.OrderByDescending(s => s.score).ThenBy(s => s.cell.x).ThenBy(s => s.cell.z))
        {
            if (result.Count >= wanted)
            {
                break;
            }
            if (result.All(r => !r.AdjacentTo8WayOrInside(cell)))
            {
                result.Add(cell);
            }
        }
        return result;
    }
}
