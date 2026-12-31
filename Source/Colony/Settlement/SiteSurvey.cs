using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Colony.Tactics;

namespace WaylithMinds.Colony;

public sealed class RuinSlot : IExposable
{
    internal CellRect rect;
    internal int standing;
    internal int missing;
    internal int floor;
    internal int roofed;
    internal IntVec3 door = IntVec3.Invalid;
    internal string role;
    internal int roomTick = -1;

    internal int Edge => 2 * (rect.Width + rect.Height) - 4;

    internal float StandingShare => standing / (float)Math.Max(1, Edge);

    public void ExposeData()
    {
        Scribe_Values.Look(ref rect, "rect");
        Scribe_Values.Look(ref standing, "standing");
        Scribe_Values.Look(ref missing, "missing");
        Scribe_Values.Look(ref floor, "floor");
        Scribe_Values.Look(ref roofed, "roofed");
        Scribe_Values.Look(ref door, "door", IntVec3.Invalid);
        Scribe_Values.Look(ref role, "role");
        Scribe_Values.Look(ref roomTick, "roomTick", -1);
    }
}

public sealed class FunnelGap : IExposable
{
    internal IntVec3 cell;
    internal List<IntVec3> run = new();
    internal float share;
    internal int side;
    internal float distance;

    internal float Score => share / Math.Max(1, run.Count);

    public void ExposeData()
    {
        Scribe_Values.Look(ref cell, "cell");
        Scribe_Collections.Look(ref run, "run", LookMode.Value);
        Scribe_Values.Look(ref share, "share");
        Scribe_Values.Look(ref side, "side");
        Scribe_Values.Look(ref distance, "distance");
        run ??= new List<IntVec3>();
    }
}

public sealed class LandSurvey : IExposable
{
    internal int tick = -1;
    internal IntVec3 start = IntVec3.Invalid;
    internal int buildable;
    internal int fertile;
    internal int water;
    internal int rockFaces;
    internal int caves;
    internal int ruinWalls;
    internal float sun;
    internal float wind;
    internal List<RuinSlot> ruins = new();
    internal List<FunnelGap> gaps = new();

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick", -1);
        Scribe_Values.Look(ref start, "start", IntVec3.Invalid);
        Scribe_Values.Look(ref buildable, "buildable");
        Scribe_Values.Look(ref fertile, "fertile");
        Scribe_Values.Look(ref water, "water");
        Scribe_Values.Look(ref rockFaces, "rockFaces");
        Scribe_Values.Look(ref caves, "caves");
        Scribe_Values.Look(ref ruinWalls, "ruinWalls");
        Scribe_Values.Look(ref sun, "sun");
        Scribe_Values.Look(ref wind, "wind");
        Scribe_Collections.Look(ref ruins, "ruins", LookMode.Deep);
        Scribe_Collections.Look(ref gaps, "gaps", LookMode.Deep);
        ruins ??= new List<RuinSlot>();
        gaps ??= new List<FunnelGap>();
    }
}

internal enum Ground : byte
{
    Open,
    Tree,
    Rock,
    Ruin,
    Water,
    Built,
    Blocked,
}

internal sealed class GroundGrid
{
    internal int Tick;
    internal int Width;
    internal int Height;
    internal Ground[] Kind;
    internal float[] Fertility;
    internal ApproachField Approach;
    internal IntVec3 Start;

    internal int Index(int x, int z) => z * Width + x;
}

internal static class SiteSurvey
{
    private static readonly Dictionary<int, GroundGrid> grids = new();

    static SiteSurvey() => GameReset.Register(grids.Clear);

    private static SurveyConfig C => SettlementConfig.Current.Survey;

    internal static bool Ruin(Map map, IntVec3 cell)
    {
        return cell.InBounds(map) && cell.GetEdifice(map) is Building b && RuinPiece(b);
    }

    internal static bool RuinPiece(Building b)
    {
        ThingDef def = b.def;
        return def.category == ThingCategory.Building && def.building != null && !def.building.isNaturalRock && b.Faction != Faction.OfPlayer && def.size == IntVec2.One
            && (def.IsDoor || def.holdsRoof && def.passability == Traversability.Impassable) && b.ClaimableBy(Faction.OfPlayer).Accepted;
    }

    internal static bool Solid(Map map, IntVec3 cell)
    {
        return cell.InBounds(map) && (SitePlan.HasWall(map, cell) || Ruin(map, cell) && !cell.GetEdifice(map).def.IsDoor);
    }

    internal static GroundGrid Grid(Map map, IntVec3 start, bool force = false)
    {
        int now = Find.TickManager.TicksGame;
        if (!force && grids.TryGetValue(map.uniqueID, out GroundGrid known) && known.Start == start && now >= known.Tick
            && now - known.Tick < C.GridRefreshHours * GenDate.TicksPerHour)
        {
            return known;
        }
        var grid = new GroundGrid { Tick = now, Width = map.Size.x, Height = map.Size.z, Start = start };
        int count = grid.Width * grid.Height;
        grid.Kind = new Ground[count];
        grid.Fertility = new float[count];
        var step = new float[count];
        PathGrid paths = map.pathing.Normal.pathGrid;
        foreach (IntVec3 cell in map.AllCells)
        {
            int i = grid.Index(cell.x, cell.z);
            grid.Fertility[i] = cell.GetFertility(map);
            step[i] = paths.WalkableFast(cell) ? 1f : float.PositiveInfinity;
            Building edifice = cell.GetEdifice(map);
            TerrainDef terrain = cell.GetTerrain(map);
            grid.Kind[i] = cell.InNoBuildEdgeArea(map) ? Ground.Blocked
                : edifice is Mineable rock && rock.def.building.isNaturalRock ? Ground.Rock
                : edifice != null && RuinPiece(edifice) ? Ground.Ruin
                : edifice != null && edifice.Faction == Faction.OfPlayer ? Ground.Built
                : terrain.IsWater ? Ground.Water
                : edifice != null || !GenConstruct.CanBuildOnTerrain(ThingDefOf.Wall, cell, map, Rot4.North) ? Ground.Blocked
                : cell.GetPlant(map)?.def.plant.IsTree == true ? Ground.Tree
                : Ground.Open;
        }
        if (start.IsValid && start.InBounds(map))
        {
            grid.Approach = new ApproachField(grid.Width, grid.Height, step, grid.Index(start.x, start.z));
            while (grid.Approach.FloodStep())
            {
            }
            grid.Approach.TraceRoutes(Math.Max(1, C.RouteStride), C.RouteSlack);
        }
        grids[map.uniqueID] = grid;
        return grid;
    }

    internal static void Forget(Map map) => grids.Remove(map.uniqueID);

    internal static LandSurvey Survey(Map map, IntVec3 start)
    {
        int now = Find.TickManager.TicksGame;
        GroundGrid grid = Grid(map, start, true);
        var survey = new LandSurvey { tick = now, start = start };
        foreach (IntVec3 cell in map.AllCells)
        {
            int i = grid.Index(cell.x, cell.z);
            switch (grid.Kind[i])
            {
                case Ground.Open:
                case Ground.Tree:
                    survey.buildable++;
                    survey.fertile += grid.Fertility[i] >= 1f ? 1 : 0;
                    break;
                case Ground.Water:
                    survey.water++;
                    break;
                case Ground.Rock:
                    survey.rockFaces += GenAdj.CardinalDirections.Any(d => (cell + d).InBounds(map) && (cell + d).Standable(map)) ? 1 : 0;
                    break;
            }
            if (grid.Kind[i] != Ground.Rock && cell.Walkable(map) && cell.GetRoof(map)?.isThickRoof == true)
            {
                survey.caves++;
            }
        }
        Ruins(map, grid, survey);
        Gaps(map, grid, survey);
        int samples = Math.Max(1, C.SunSamples);
        int ticksAbs = Find.TickManager.TicksAbs;
        survey.sun = Enumerable.Range(0, samples).Average(s => GenCelestial.CelestialSunGlow(map, ticksAbs + s * GenDate.TicksPerDay / samples));
        survey.wind = map.windManager.WindSpeed;
        return survey;
    }

    private static void Ruins(Map map, GroundGrid grid, LandSurvey survey)
    {
        var walls = new HashSet<IntVec3>();
        foreach (IntVec3 cell in GenRadial.RadialCellsAround(survey.start, Math.Min(C.RuinRadius, GenRadial.MaxRadialPatternRadius - 1f), true))
        {
            if (cell.InBounds(map) && grid.Kind[grid.Index(cell.x, cell.z)] == Ground.Ruin)
            {
                walls.Add(cell);
            }
        }
        survey.ruinWalls = walls.Count;
        var seen = new HashSet<IntVec3>();
        int join = Math.Max(1, C.RuinJoinCells);
        foreach (IntVec3 seed in walls.OrderBy(c => c.x).ThenBy(c => c.z))
        {
            if (!seen.Add(seed))
            {
                continue;
            }
            var cluster = new List<IntVec3> { seed };
            for (int k = 0; k < cluster.Count; k++)
            {
                IntVec3 at = cluster[k];
                for (int dx = -join; dx <= join; dx++)
                {
                    for (int dz = -join; dz <= join; dz++)
                    {
                        var next = new IntVec3(at.x + dx, 0, at.z + dz);
                        if (walls.Contains(next) && seen.Add(next))
                        {
                            cluster.Add(next);
                        }
                    }
                }
            }
            if (cluster.Count >= C.RuinMinWalls)
            {
                survey.ruins.AddRange(Rooms(map, grid, cluster));
            }
        }
        survey.ruins.Sort((a, b) => b.standing.CompareTo(a.standing));
    }

    private static IEnumerable<RuinSlot> Rooms(Map map, GroundGrid grid, List<IntVec3> cluster)
    {
        CellRect box = CellRect.FromLimits(cluster.Min(c => c.x), cluster.Min(c => c.z), cluster.Max(c => c.x), cluster.Max(c => c.z)).ExpandedBy(1).ClipInsideMap(map);
        int w = box.Width;
        int h = box.Height;
        var solid = new int[w * h];
        var bad = new int[w * h];
        foreach (IntVec3 cell in box)
        {
            int i = (cell.z - box.minZ) * w + cell.x - box.minX;
            Ground kind = grid.Kind[grid.Index(cell.x, cell.z)];
            solid[i] = kind is Ground.Ruin or Ground.Rock ? 1 : 0;
            bad[i] = kind is Ground.Water or Ground.Blocked or Ground.Built ? 1 : 0;
        }
        int[] rowSum = Prefix(solid, w, h, true);
        int[] colSum = Prefix(solid, w, h, false);
        int[] area = Area(solid, w, h);
        int[] badArea = Area(bad, w, h);
        int Row(int z, int x0, int x1) => rowSum[z * (w + 1) + x1 + 1] - rowSum[z * (w + 1) + x0];
        int Col(int x, int z0, int z1) => colSum[x * (h + 1) + z1 + 1] - colSum[x * (h + 1) + z0];
        int Sum(int[] s, int x0, int z0, int x1, int z1) => x1 < x0 || z1 < z0 ? 0
            : s[(z1 + 1) * (w + 1) + x1 + 1] - s[z0 * (w + 1) + x1 + 1] - s[(z1 + 1) * (w + 1) + x0] + s[z0 * (w + 1) + x0];
        var found = new List<(float score, int x0, int z0, int x1, int z1, int standing)>();
        int lo = Math.Max(3, C.RuinMinSide);
        for (int x0 = 0; x0 < w; x0++)
        {
            for (int z0 = 0; z0 < h; z0++)
            {
                for (int x1 = x0 + lo - 1; x1 < Math.Min(w, x0 + C.RuinMaxSide); x1++)
                {
                    for (int z1 = z0 + lo - 1; z1 < Math.Min(h, z0 + C.RuinMaxSide); z1++)
                    {
                        if (Sum(area, x0 + 1, z0 + 1, x1 - 1, z1 - 1) > 0 || Sum(badArea, x0 + 1, z0 + 1, x1 - 1, z1 - 1) > 0)
                        {
                            continue;
                        }
                        int edge = 2 * (x1 - x0 + 1 + z1 - z0 + 1) - 4;
                        int standing = Row(z0, x0, x1) + Row(z1, x0, x1) + Col(x0, z0 + 1, z1 - 1) + Col(x1, z0 + 1, z1 - 1);
                        if (standing < edge * C.RuinMinStanding)
                        {
                            continue;
                        }
                        found.Add((standing - (edge - standing) * C.RuinMissingWeight, x0, z0, x1, z1, standing));
                    }
                }
            }
        }
        var taken = new List<CellRect>();
        foreach ((float _, int x0, int z0, int x1, int z1, int standing) in found.OrderByDescending(f => f.score).ThenBy(f => f.x0).ThenBy(f => f.z0))
        {
            CellRect rect = CellRect.FromLimits(box.minX + x0, box.minZ + z0, box.minX + x1, box.minZ + z1);
            if (taken.Any(t => t.Overlaps(rect.ContractedBy(1))) || taken.Any(t => t.ContractedBy(1).Overlaps(rect)))
            {
                continue;
            }
            taken.Add(rect);
            var slot = new RuinSlot { rect = rect, standing = standing, missing = rect.EdgeCellsCount - standing };
            foreach (IntVec3 cell in rect.EdgeCells)
            {
                if (cell.GetEdifice(map) is Building b && b.def.IsDoor && RuinPiece(b) && !slot.door.IsValid)
                {
                    slot.door = cell;
                }
            }
            foreach (IntVec3 cell in rect.ContractedBy(1))
            {
                slot.floor += cell.GetTerrain(map).natural ? 0 : 1;
                slot.roofed += cell.Roofed(map) ? 1 : 0;
            }
            yield return slot;
        }
    }

    private static int[] Prefix(int[] v, int w, int h, bool rows)
    {
        int lines = rows ? h : w;
        int len = rows ? w : h;
        var sum = new int[lines * (len + 1)];
        for (int a = 0; a < lines; a++)
        {
            for (int b = 0; b < len; b++)
            {
                sum[a * (len + 1) + b + 1] = sum[a * (len + 1) + b] + (rows ? v[a * w + b] : v[b * w + a]);
            }
        }
        return sum;
    }

    internal static int[] Area(int[] v, int w, int h)
    {
        var s = new int[(w + 1) * (h + 1)];
        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                s[(z + 1) * (w + 1) + x + 1] = v[z * w + x] + s[z * (w + 1) + x + 1] + s[(z + 1) * (w + 1) + x] - s[z * (w + 1) + x];
            }
        }
        return s;
    }

    private static readonly IntVec3[] Axes = { new(1, 0, 0), new(0, 0, 1), new(1, 0, 1), new(1, 0, -1) };

    private static void Gaps(Map map, GroundGrid grid, LandSurvey survey)
    {
        ApproachField field = grid.Approach;
        if (field == null)
        {
            return;
        }
        var found = new List<FunnelGap>();
        foreach (IntVec3 cell in map.AllCells)
        {
            int i = grid.Index(cell.x, cell.z);
            float d = field.Dist[i];
            if (!float.IsFinite(d) || d < C.GapMinDistance || d > C.GapMaxDistance)
            {
                continue;
            }
            float share = field.MaxShare(i);
            if (share < C.GapMinShare)
            {
                continue;
            }
            List<IntVec3> best = null;
            foreach (IntVec3 axis in Axes)
            {
                List<IntVec3> run = Run(map, cell, axis);
                if (run != null && (best == null || run.Count < best.Count))
                {
                    best = run;
                }
            }
            if (best == null)
            {
                continue;
            }
            int side = Enumerable.Range(0, ApproachField.Sides).OrderByDescending(s => field.Share[s][i]).First();
            found.Add(new FunnelGap { cell = cell, run = best, share = share, side = side, distance = d });
        }
        foreach (FunnelGap gap in found.OrderByDescending(g => g.Score).ThenBy(g => g.distance).ThenBy(g => g.cell.x).ThenBy(g => g.cell.z))
        {
            if (survey.gaps.Count >= C.GapKeep)
            {
                break;
            }
            if (survey.gaps.Any(g => g.run.Any(c => gap.run.Any(o => o.InHorDistOf(c, C.GapMaxWidth)))))
            {
                continue;
            }
            survey.gaps.Add(gap);
        }
    }

    private static List<IntVec3> Run(Map map, IntVec3 cell, IntVec3 axis)
    {
        var run = new List<IntVec3> { cell };
        foreach (int sign in new[] { 1, -1 })
        {
            IntVec3 at = cell;
            while (true)
            {
                at += new IntVec3(axis.x * sign, 0, axis.z * sign);
                if (!at.InBounds(map) || run.Count > C.GapMaxWidth)
                {
                    return null;
                }
                if (!at.Walkable(map))
                {
                    if (!Massive(map, at))
                    {
                        return null;
                    }
                    break;
                }
                run.Add(at);
            }
        }
        return run.Count <= C.GapMaxWidth ? run.OrderBy(c => c.x).ThenBy(c => c.z).ToList() : null;
    }

    private static bool Massive(Map map, IntVec3 cell)
    {
        int solid = 0;
        foreach (IntVec3 near in CellRect.CenteredOn(cell, 2))
        {
            solid += near.InBounds(map) && !near.Walkable(map) && (SitePlan.Rock(map, near) || Solid(map, near)) ? 1 : 0;
        }
        return solid >= C.GapMinMass;
    }
}
