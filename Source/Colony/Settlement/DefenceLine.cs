using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

public sealed class LinePost : IExposable
{
    internal IntVec3 cell = IntVec3.Invalid;
    internal IntVec3 cover = IntVec3.Invalid;
    internal IntVec3 watch = IntVec3.Invalid;

    public void ExposeData()
    {
        Scribe_Values.Look(ref cell, "cell", IntVec3.Invalid);
        Scribe_Values.Look(ref cover, "cover", IntVec3.Invalid);
        Scribe_Values.Look(ref watch, "watch", IntVec3.Invalid);
    }
}

public sealed class DefencePlan : IExposable
{
    internal int tick = -1;
    internal int revision = -1;
    internal CellRect ring;
    internal CellRect entrySpace = CellRect.Empty;
    internal List<IntVec3> walls = new();
    internal List<int> wallPart = new();
    internal List<IntVec3> gates = new();
    internal List<IntVec3> gaps = new();
    internal List<LinePost> posts = new();
    internal int free;
    internal int leaks;
    internal int options;
    internal int segments;
    internal int postsTick = -1;
    internal int gapTick = -1;
    internal int doneTick = -1;

    internal IntVec3 MainGate => gates.Count == 0 ? IntVec3.Invalid : gates[0];

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick", -1);
        Scribe_Values.Look(ref revision, "revision", -1);
        Scribe_Values.Look(ref ring, "ring");
        Scribe_Values.Look(ref entrySpace, "entrySpace", CellRect.Empty);
        Scribe_Collections.Look(ref walls, "walls", LookMode.Value);
        Scribe_Collections.Look(ref wallPart, "wallPart", LookMode.Value);
        Scribe_Collections.Look(ref gates, "gates", LookMode.Value);
        Scribe_Collections.Look(ref gaps, "gaps", LookMode.Value);
        Scribe_Collections.Look(ref posts, "posts", LookMode.Deep);
        Scribe_Values.Look(ref free, "free");
        Scribe_Values.Look(ref leaks, "leaks");
        Scribe_Values.Look(ref options, "options");
        Scribe_Values.Look(ref segments, "segments");
        Scribe_Values.Look(ref postsTick, "postsTick", -1);
        Scribe_Values.Look(ref gapTick, "gapTick", -1);
        Scribe_Values.Look(ref doneTick, "doneTick", -1);
        walls ??= new List<IntVec3>();
        wallPart ??= new List<int>();
        gates ??= new List<IntVec3>();
        gaps ??= new List<IntVec3>();
        posts ??= new List<LinePost>();
    }
}

internal readonly record struct DefenceView(IReadOnlyList<IntVec3> Walls, IReadOnlyList<IntVec3> Gates, IReadOnlyList<LinePost> Posts, IntVec3 MainGate, bool Closed, float Built);

internal static class DefenceLine
{
    internal const string Wall = "line_wall";
    internal const string Gate = "line_gate";
    internal const string Cover = "line_cover";

    private static DefenceConfig D => SettlementConfig.Current.Defence;

    internal sealed class Option
    {
        internal List<FunnelGap> Gaps = new();
        internal List<IntVec3> Ring = new();
        internal int Free;
        internal int Leaks;
        internal bool[] Outside;
        internal int Cells => Ring.Count + Gaps.Sum(g => g.run.Count);
        internal float Cost => Cells + Leaks * D.LeakCells;
    }

    internal static CellRect Protected(IEnumerable<PlanDistrict> districts)
    {
        List<PlanDistrict> list = districts.ToList();
        List<PlanDistrict> built = list.Where(d => d.name != SettlementPlan.Fields).ToList();
        if (built.Count == 0)
        {
            return CellRect.Empty;
        }
        CellRect block = CellRect.FromLimits(built.Min(d => d.rect.minX), built.Min(d => d.rect.minZ), built.Max(d => d.rect.maxX), built.Max(d => d.rect.maxZ));
        foreach (PlanDistrict fields in list.Where(d => d.name == SettlementPlan.Fields && d.rect.ExpandedBy(D.FieldReach).Overlaps(block)))
        {
            block = CellRect.FromLimits(Math.Min(block.minX, fields.rect.minX), Math.Min(block.minZ, fields.rect.minZ), Math.Max(block.maxX, fields.rect.maxX), Math.Max(block.maxZ, fields.rect.maxZ));
        }
        return block;
    }

    internal static bool Started(Map map, DefencePlan line) =>
        line != null && (line.segments > 0 || line.posts.Any(p => p.cover.GetEdifice(map) != null || BuildPlanner.HasConstruction(map, p.cover)));

    internal static float Estimate(Map map, LandSurvey survey, CellRect block)
    {
        Option best = block.IsEmpty ? null : Options(map, survey, Ring(map, block), 1).OrderBy(o => o.Cost).FirstOrDefault();
        return best?.Cost ?? 0f;
    }

    private static CellRect Ring(Map map, CellRect block)
    {
        CellRect ring = block.ExpandedBy(D.Margin);
        return CellRect.FromLimits(Math.Max(1, ring.minX), Math.Max(1, ring.minZ), Math.Min(map.Size.x - 2, ring.maxX), Math.Min(map.Size.z - 2, ring.maxZ));
    }

    private static List<Option> Options(Map map, LandSurvey survey, CellRect ring, int most)
    {
        var options = new List<Option>();
        CellRect inner = ring.ContractedBy(1);
        int w = map.Size.x;
        int h = map.Size.z;
        PathGrid paths = map.pathing.Normal.pathGrid;
        var walk = new bool[w * h];
        for (int i = 0; i < walk.Length; i++)
        {
            walk[i] = paths.WalkableFast(i);
        }
        List<FunnelGap> gaps = survey.gaps.Where(g => g.distance <= D.MaxGapDistance && g.run.All(c => !ring.ExpandedBy(1).Contains(c))).Take(D.MaxGaps).ToList();
        for (int mask = 0; mask < 1 << gaps.Count; mask++)
        {
            List<FunnelGap> chosen = gaps.Where((_, k) => (mask & (1 << k)) != 0).ToList();
            if (chosen.Count > most)
            {
                continue;
            }
            var closed = new bool[w * h];
            foreach (IntVec3 cell in chosen.SelectMany(g => g.run))
            {
                closed[cell.z * w + cell.x] = true;
            }
            bool[] outside = Flood(w, h, walk, closed, inner);
            var option = new Option { Gaps = chosen, Outside = outside };
            foreach (IntVec3 cell in ring.EdgeCells)
            {
                int i = cell.z * w + cell.x;
                if (!walk[i])
                {
                    option.Free++;
                }
                else if (outside[i])
                {
                    if (Wallable(map, cell))
                    {
                        option.Ring.Add(cell);
                    }
                    else
                    {
                        option.Leaks++;
                    }
                }
            }
            options.Add(option);
        }
        return options;
    }

    private static bool Wallable(Map map, IntVec3 cell)
    {
        Building edifice = cell.GetEdifice(map);
        return (edifice == null || edifice.def.IsDoor && edifice.Faction == Faction.OfPlayer) && GenConstruct.CanBuildOnTerrain(ThingDefOf.Wall, cell, map, Rot4.North);
    }

    private static bool[] Flood(int w, int h, bool[] walk, bool[] closed, CellRect inner)
    {
        var seen = new bool[w * h];
        var queue = new Queue<int>();
        void Seed(int x, int z)
        {
            int i = z * w + x;
            if (walk[i] && !closed[i] && !seen[i])
            {
                seen[i] = true;
                queue.Enqueue(i);
            }
        }
        for (int x = 0; x < w; x++)
        {
            Seed(x, 0);
            Seed(x, h - 1);
        }
        for (int z = 0; z < h; z++)
        {
            Seed(0, z);
            Seed(w - 1, z);
        }
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            int x = i % w;
            int z = i / w;
            for (int k = 0; k < 4; k++)
            {
                int nx = x + (k == 1 ? 1 : k == 3 ? -1 : 0);
                int nz = z + (k == 0 ? 1 : k == 2 ? -1 : 0);
                if (nx < 0 || nz < 0 || nx >= w || nz >= h)
                {
                    continue;
                }
                int j = nz * w + nx;
                if (seen[j] || !walk[j] || closed[j] || inner.Contains(new IntVec3(nx, 0, nz)))
                {
                    continue;
                }
                seen[j] = true;
                queue.Enqueue(j);
            }
        }
        return seen;
    }

    internal static DefencePlan Compute(Map map, LandSurvey survey, SettlementPlan plan, List<PlannedRoom> rooms, int now)
    {
        CellRect block = Protected(plan.districts);
        foreach (PlannedRoom room in block.IsEmpty ? new List<PlannedRoom>() : rooms)
        {
            block = CellRect.FromLimits(Math.Min(block.minX, room.rect.minX), Math.Min(block.minZ, room.rect.minZ), Math.Max(block.maxX, room.rect.maxX), Math.Max(block.maxZ, room.rect.maxZ));
        }
        CellRect ring = Ring(map, block);
        List<Option> options = block.IsEmpty ? new List<Option>() : Options(map, survey, ring, D.MaxGaps);
        if (options.Count == 0)
        {
            return null;
        }
        Option best = options.OrderBy(o => o.Cost).ThenBy(o => o.Leaks).ThenByDescending(o => o.Gaps.Count).First();
        var line = new DefencePlan { tick = now, revision = plan.revision, ring = ring, free = best.Free, leaks = best.Leaks, options = options.Count, gaps = best.Gaps.Select(g => g.cell).ToList() };
        var cells = new List<IntVec3>(best.Ring);
        foreach (FunnelGap gap in best.Gaps)
        {
            cells.AddRange(gap.run.Where(c => Wallable(map, c)));
        }
        int w = map.Size.x;
        bool[] outside = best.Outside;
        var set = new HashSet<IntVec3>(cells);
        var links = new HashSet<IntVec3>(cells.Concat(ring.EdgeCells.Where(c => !c.Walkable(map))));
        var part = new Dictionary<IntVec3, int>();
        int parts = 0;
        foreach (IntVec3 seed in cells)
        {
            if (part.ContainsKey(seed))
            {
                continue;
            }
            var queue = new Queue<IntVec3>();
            queue.Enqueue(seed);
            part[seed] = parts;
            while (queue.Count > 0)
            {
                IntVec3 at = queue.Dequeue();
                foreach (IntVec3 next in GenAdj.AdjacentCells.Select(o => at + o))
                {
                    if (links.Contains(next) && !part.ContainsKey(next))
                    {
                        part[next] = parts;
                        queue.Enqueue(next);
                    }
                }
            }
            parts++;
        }
        GroundGrid grid = SiteSurvey.Grid(map, survey.start);
        bool Out(IntVec3 c) => c.InBounds(map) && outside[c.z * w + c.x];
        bool In(IntVec3 c) => c.InBounds(map) && !outside[c.z * w + c.x] && c.Walkable(map) && !set.Contains(c);
        CellRect Court(IntVec3 at)
        {
            IntVec3 inward = GenAdj.CardinalDirections.FirstOrDefault(d => In(at + d), IntVec3.Invalid);
            if (!inward.IsValid) return CellRect.Empty;
            IntVec3 across = new(inward.z, 0, inward.x);
            IntVec3 origin = at;
            for (int i = 0; i < D.PostMax && In(origin + inward) &&
                 !In(origin + inward + across) && !In(origin + inward - across); i++)
                origin += inward;
            IntVec3 near = origin + inward - across * 2;
            IntVec3 far = origin + inward * 6 + across * 2;
            var rect = CellRect.FromLimits(Math.Min(near.x, far.x), Math.Min(near.z, far.z), Math.Max(near.x, far.x), Math.Max(near.z, far.z));
            if (!rect.InBounds(map) || rooms.Any(room => rect.Overlaps(room.rect))) return CellRect.Empty;
            foreach (IntVec3 c in rect.Cells)
            {
                if (!In(c) || c.GetEdifice(map) != null || map.zoneManager.ZoneAt(c) != null
                    || BuildPlanner.HasConstruction(map, c)) return CellRect.Empty;
            }
            return rect;
        }
        var gateOf = new Dictionary<int, IntVec3>();
        for (int p = 0; p < parts; p++)
        {
            IntVec3 gate = cells.Where(c => part[c] == p && GenAdj.CardinalDirections.Any(d => Out(c + d) && !set.Contains(c + d)) && GenAdj.CardinalDirections.Any(d => In(c + d)))
                .OrderByDescending(c => Stands(map, c, true)).ThenByDescending(c => !Court(c).IsEmpty)
                .ThenByDescending(c => grid.Approach?.MaxShare(grid.Index(c.x, c.z)) ?? 0f).ThenBy(c => c.DistanceToSquared(plan.core))
                .ThenBy(c => c.x).ThenBy(c => c.z)
                .FirstOrDefault(IntVec3.Invalid);
            if (gate.IsValid)
            {
                gateOf[p] = gate;
            }
        }
        line.gates = gateOf.Values.OrderByDescending(c => grid.Approach?.MaxShare(grid.Index(c.x, c.z)) ?? 0f).ThenBy(c => c.x).ThenBy(c => c.z).ToList();
        foreach (IntVec3 cell in cells.Where(c => !line.gates.Contains(c)))
        {
            line.walls.Add(cell);
            line.wallPart.Add(gateOf.TryGetValue(part[cell], out IntVec3 g) ? line.gates.IndexOf(g) : -1);
        }
        if (line.MainGate.IsValid)
        {
            line.entrySpace = Court(line.MainGate);
            line.posts = Posts(map, line.MainGate, set, In, rooms);
        }
        return line;
    }

    private static List<LinePost> Posts(Map map, IntVec3 gate, HashSet<IntVec3> line, Func<IntVec3, bool> inside, List<PlannedRoom> rooms)
    {
        var posts = new List<LinePost>();
        IntVec3 inward = GenAdj.CardinalDirections.FirstOrDefault(d => inside(gate + d), IntVec3.Invalid);
        if (!inward.IsValid)
        {
            return posts;
        }
        IntVec3 lateral = new(inward.z, 0, inward.x);
        IntVec3 mouth = gate + inward;
        for (int k = 0; k < D.PostMax && inside(mouth + inward) && !(mouth + lateral).Walkable(map) && !(mouth - lateral).Walkable(map); k++)
        {
            mouth += inward;
        }
        var lane = new HashSet<IntVec3>();
        for (int k = 0; k <= D.PostMax + gate.DistanceTo(mouth); k++)
        {
            for (int j = -1; j <= 1; j++)
            {
                lane.Add(gate + inward * k + lateral * j);
            }
        }
        gate = mouth;
        bool Free(IntVec3 c) => inside(c) && !lane.Contains(c) && !line.Contains(c) && !rooms.Any(r => r.rect.Contains(c)) && map.zoneManager.ZoneAt(c) == null
            && c.Standable(map) && c.GetEdifice(map) == null && !BuildPlanner.HasConstruction(map, c);
        float mid = (D.PostMin + D.PostMax) / 2f;
        var taken = new List<IntVec3>();
        foreach (IntVec3 cell in GenRadial.RadialCellsAround(gate, D.PostMax, false).Where(c => c.InBounds(map) && c.DistanceTo(gate) >= D.PostMin)
                     .OrderBy(c => Math.Abs(c.DistanceTo(gate) - mid)).ThenBy(c => c.x).ThenBy(c => c.z))
        {
            if (posts.Count >= D.Posts)
            {
                break;
            }
            var cover = new IntVec3(cell.x + Math.Sign(gate.x - cell.x), 0, cell.z + Math.Sign(gate.z - cell.z));
            if (!Free(cell) || !Free(cover) || taken.Any(t => t.InHorDistOf(cell, D.PostSpacing) || t.InHorDistOf(cover, D.PostSpacing))
                || !GenSight.LineOfSight(cell, gate, map, skipFirstCell: true))
            {
                continue;
            }
            posts.Add(new LinePost { cell = cell, cover = cover, watch = gate });
            taken.Add(cell);
            taken.Add(cover);
        }
        return posts;
    }

    internal static bool Stands(Map map, IntVec3 cell, bool door)
    {
        Building edifice = cell.GetEdifice(map);
        return door ? edifice != null && edifice.Faction == Faction.OfPlayer && edifice.def.IsDoor : SitePlan.HasWall(map, cell, includePlanned: false);
    }

    internal static bool CoverStands(Map map, IntVec3 cell)
    {
        Building edifice = cell.GetEdifice(map);
        return edifice != null && edifice.Faction == Faction.OfPlayer && edifice.def.fillPercent >= D.CoverMinFill;
    }

    internal static int Pending(Map map, DefencePlan line)
    {
        return line.walls.Concat(line.gates).Concat(line.posts.Select(p => p.cover)).Count(c => BuildPlanner.HasConstruction(map, c));
    }

    internal static DefenceView View(Map map, DefencePlan line)
    {
        int total = line.walls.Count + line.gates.Count + line.posts.Count;
        int built = line.walls.Count(c => Stands(map, c, false)) + line.gates.Count(c => Stands(map, c, true)) + line.posts.Count(p => CoverStands(map, p.cover));
        return new DefenceView(line.walls, line.gates, line.posts, line.MainGate, built == total && line.leaks == 0, total == 0 ? 0f : built / (float)total);
    }

    internal static void Observe(Map map, DefencePlan line, IntVec3 bestGap, int now)
    {
        if (line.postsTick < 0 && line.posts.Count > 0 && line.posts.All(p => CoverStands(map, p.cover)))
        {
            line.postsTick = now;
        }
        if (line.gapTick < 0 && bestGap.IsValid && line.gaps.Contains(bestGap))
        {
            int gate = line.gates.FindIndex(g => g.InHorDistOf(bestGap, SettlementConfig.Current.Survey.GapMaxWidth));
            if (gate >= 0 && Stands(map, line.gates[gate], true) && line.walls.Where((_, k) => line.wallPart[k] == gate).All(c => Stands(map, c, false)))
            {
                line.gapTick = now;
            }
        }
        if (line.doneTick < 0 && View(map, line).Built >= 1f)
        {
            line.doneTick = now;
        }
    }

    internal static string Advance(ColonyMindComponent state, DefencePlan line, IntVec3 core, int now, Pawn actor)
    {
        Map map = state.map;
        if (Pending(map, line) > 0)
        {
            return "building";
        }
        ColonyNeeds needs = ColonyNeeds.Compute(map);
        int pawnId = actor?.thingIDNumber ?? -1;
        List<LinePost> open = line.posts.Where(p => !CoverStands(map, p.cover)).ToList();
        if (open.Count > 0)
        {
            (ThingDef def, ThingDef stuff)? cover = SettlementChoices.Cover(CoverOptions(needs, open.Count));
            if (cover == null)
            {
                return "cover_materials";
            }
            int placed = open.Count(p => BuildService.Place(state, cover.Value.def, cover.Value.stuff, p.cover, Rot4.North, Cover, pawnId, now) != null);
            if (placed > 0)
            {
                line.segments++;
                DecisionRecord.Write(actor, SettlementPlanner.Kind, "Minds_DoLinePosts".Translate(placed, cover.Value.def.label, line.MainGate.x, line.MainGate.z).Resolve(),
                    "Minds_LinePostsWhy".Translate(D.PostMin, D.PostMax).Resolve());
                return null;
            }
        }
        var todo = new List<(IntVec3 cell, bool door, int part)>();
        for (int k = 0; k < line.walls.Count; k++)
        {
            if (!Stands(map, line.walls[k], false))
            {
                todo.Add((line.walls[k], false, line.wallPart[k]));
            }
        }
        for (int g = 0; g < line.gates.Count; g++)
        {
            if (!Stands(map, line.gates[g], true))
            {
                todo.Add((line.gates[g], true, g));
            }
        }
        if (todo.Count == 0)
        {
            return "done";
        }
        (IntVec3 seed, bool _, int seedPart) = todo.OrderBy(t => t.cell.DistanceToSquared(core)).ThenBy(t => t.cell.x).ThenBy(t => t.cell.z).First();
        var segment = new List<(IntVec3 cell, bool door, int part)>();
        if (seedPart >= 0 && todo.FirstOrDefault(t => t.door && t.part == seedPart) is { door: true } gate)
        {
            segment.Add(gate);
        }
        var queue = new Queue<IntVec3>();
        var seen = new HashSet<IntVec3> { seed };
        queue.Enqueue(seed);
        var pending = todo.Where(t => !t.door).ToDictionary(t => t.cell, t => t);
        while (queue.Count > 0 && segment.Count < D.SegmentCells)
        {
            IntVec3 at = queue.Dequeue();
            if (pending.TryGetValue(at, out var wall))
            {
                segment.Add(wall);
            }
            foreach (IntVec3 next in GenAdj.AdjacentCells.Select(o => at + o).Where(c => pending.ContainsKey(c) && seen.Add(c)).OrderBy(c => c.DistanceToSquared(core)))
            {
                queue.Enqueue(next);
            }
        }
        int walls = segment.Count(s => !s.door);
        int doors = segment.Count(s => s.door);
        ThingDef stuff = SitePlan.WallStuffOrder(map, new[] { BuildPlanner.WallStuff(needs, walls, 0) })
            .FirstOrDefault(s => needs.Available(s) >= walls * BuildPlanner.Cost(ThingDefOf.Wall, s) + doors * BuildPlanner.Cost(ThingDefOf.Door, s));
        if (stuff == null)
        {
            return "materials";
        }
        int done = 0;
        foreach ((IntVec3 cell, bool door, int _) in segment)
        {
            done += BuildService.Place(state, door ? ThingDefOf.Door : ThingDefOf.Wall, stuff, cell, Rot4.North, door ? Gate : Wall,
                pawnId, now, accessGates: line.gates) != null ? 1 : 0;
        }
        if (done == 0)
        {
            int checks = D.SegmentCells;
            int available = needs.Available(stuff);
            foreach (var next in todo.Where(t => !segment.Contains(t))
                .OrderBy(t => t.cell.DistanceToSquared(core)).ThenBy(t => t.cell.x).ThenBy(t => t.cell.z))
            {
                ThingDef def = next.door ? ThingDefOf.Door : ThingDefOf.Wall;
                if (available < BuildPlanner.Cost(def, stuff) || !BuildService.Placeable(map, def, next.cell, Rot4.North, stuff))
                {
                    continue;
                }
                if (BuildService.Place(state, def, stuff, next.cell, Rot4.North, next.door ? Gate : Wall, pawnId, now, accessGates: line.gates) != null)
                {
                    seed = next.cell;
                    doors = next.door ? 1 : 0;
                    done = 1;
                    break;
                }
                if (--checks == 0)
                {
                    break;
                }
            }
        }
        if (done == 0)
        {
            return "unplaceable";
        }
        line.segments++;
        DecisionRecord.Write(actor, SettlementPlanner.Kind, "Minds_DoLineSegment".Translate(done, stuff.label, seed.x, seed.z, doors).Resolve(),
            "Minds_LineSegmentWhy".Translate(todo.Count - done, seed.DistanceTo(core).ToString("0")).Resolve());
        return null;
    }

    private static IEnumerable<(ThingDef def, ThingDef stuff, float work, bool affordable)> CoverOptions(ColonyNeeds needs, int count)
    {
        foreach (ThingDef def in DefDatabase<ThingDef>.AllDefsListForReading)
        {
            if (!def.BuildableByPlayer || def.size != IntVec2.One || def.passability != Traversability.PassThroughOnly || def.fillPercent < D.CoverMinFill || def.IsDoor
                || def.building == null || !def.IsResearchFinished || !BuildPlanner.Buildable(def))
            {
                continue;
            }
            IEnumerable<ThingDef> stuffs = def.MadeFromStuff ? GenStuff.AllowedStuffsFor(def) : new ThingDef[] { null };
            foreach (ThingDef stuff in stuffs)
            {
                bool affordable = def.CostListAdjusted(stuff, false).All(c => needs.Available(c.thingDef) >= c.count * count);
                yield return (def, stuff, def.GetStatValueAbstract(StatDefOf.WorkToBuild, stuff), affordable);
            }
        }
    }
}
