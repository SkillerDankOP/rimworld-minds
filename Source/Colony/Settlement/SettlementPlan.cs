using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

public sealed class PlanDistrict : IExposable
{
    internal string name;
    internal CellRect rect;

    public void ExposeData()
    {
        Scribe_Values.Look(ref name, "name");
        Scribe_Values.Look(ref rect, "rect");
    }
}

public sealed class LayoutOption : IExposable
{
    internal string label;
    internal IntVec3 core = IntVec3.Invalid;
    internal float walk;
    internal float build;
    internal float defence;
    internal float growth;
    internal float score;
    internal string failed;

    public void ExposeData()
    {
        Scribe_Values.Look(ref label, "label");
        Scribe_Values.Look(ref core, "core", IntVec3.Invalid);
        Scribe_Values.Look(ref walk, "walk");
        Scribe_Values.Look(ref build, "build");
        Scribe_Values.Look(ref defence, "defence");
        Scribe_Values.Look(ref growth, "growth");
        Scribe_Values.Look(ref score, "score");
        Scribe_Values.Look(ref failed, "failed");
    }
}

public sealed class SettlementPlan : IExposable
{
    internal const string Commons = "commons";
    internal const string Sleeping = "sleeping";
    internal const string Fields = "fields";

    internal int tick = -1;
    internal int created = -1;
    internal int revision;
    internal int colonists;
    internal IntVec3 core = IntVec3.Invalid;
    internal string label;
    internal string why;
    internal float walkPerDay;
    internal List<PlanDistrict> districts = new();
    internal List<LayoutOption> options = new();
    internal List<RuinSlot> ruins = new();
    internal DefencePlan line;

    internal PlanDistrict Get(string name) => districts.FirstOrDefault(d => d.name == name);

    internal CellRect Block
    {
        get
        {
            List<PlanDistrict> built = districts.Where(d => d.name != Fields).ToList();
            return built.Count == 0 ? CellRect.SingleCell(core)
                : CellRect.FromLimits(built.Min(d => d.rect.minX), built.Min(d => d.rect.minZ), built.Max(d => d.rect.maxX), built.Max(d => d.rect.maxZ));
        }
    }

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick", -1);
        Scribe_Values.Look(ref created, "created", -1);
        Scribe_Values.Look(ref revision, "revision");
        Scribe_Values.Look(ref colonists, "colonists");
        Scribe_Values.Look(ref core, "core", IntVec3.Invalid);
        Scribe_Values.Look(ref label, "label");
        Scribe_Values.Look(ref why, "why");
        Scribe_Values.Look(ref walkPerDay, "walkPerDay");
        Scribe_Collections.Look(ref districts, "districts", LookMode.Deep);
        Scribe_Collections.Look(ref options, "options", LookMode.Deep);
        Scribe_Collections.Look(ref ruins, "ruins", LookMode.Deep);
        Scribe_Deep.Look(ref line, "line");
        districts ??= new List<PlanDistrict>();
        options ??= new List<LayoutOption>();
        ruins ??= new List<RuinSlot>();
    }
}

internal static class SettlementLayout
{
    internal const float FrameWorkPerSpeedTick = 1.7f;
    private const float SpacePerStandable = 1.4f;
    private const float SpacePerWalkable = 0.5f;

    private static PlanConfig C => SettlementConfig.Current.Plan;

    internal sealed class Need
    {
        internal DistrictConfig Config;
        internal int Width;
        internal int Height;
        internal List<(string role, int count, int side)> Rooms = new();
    }

    internal static float WalkEstimate(int dx, int dz, float straight, float start, float end)
    {
        float bound = Math.Abs(start - end);
        if (!float.IsFinite(bound) || bound <= straight)
        {
            return straight;
        }
        dx = Math.Abs(dx);
        dz = Math.Abs(dz);
        float open = Math.Max(dx, dz) + Math.Min(dx, dz) * 0.41421356f;
        return bound > open + 0.001f ? bound : straight;
    }

    private sealed class Costs
    {
        internal float[] Dist;

        internal float Walk(IntVec3 from, IntVec3 to)
        {
            float straight = from.DistanceTo(to);
            return Dist == null ? straight : WalkEstimate(from.x - to.x, from.z - to.z, straight,
                Dist[from.z * W + from.x], Dist[to.z * W + to.x]);
        }

        internal int W;
        internal int H;
        internal double[] Build;
        internal int[] Bad;
        internal int[] FieldBad;
        internal int[] Open;
        internal double Sum(double[] s, CellRect r) => s[(r.maxZ + 1) * (W + 1) + r.maxX + 1] - s[r.minZ * (W + 1) + r.maxX + 1] - s[(r.maxZ + 1) * (W + 1) + r.minX] + s[r.minZ * (W + 1) + r.minX];
        internal int Sum(int[] s, CellRect r) => s[(r.maxZ + 1) * (W + 1) + r.maxX + 1] - s[r.minZ * (W + 1) + r.maxX + 1] - s[(r.maxZ + 1) * (W + 1) + r.minX] + s[r.minZ * (W + 1) + r.minX];
    }

    internal static string DistrictOfRole(string role)
    {
        if (role == null || !SettlementConfig.Ready)
        {
            return null;
        }
        string key = RoomPlanner.RoleKey(role);
        return C.Districts.FirstOrDefault(d => d.Rooms?.Any(r => r.Role == key) == true)?.Name;
    }

    internal static int InteriorFor(string spec, int furniture)
    {
        RoomSpecs.Resolve();
        float min = RoomSpecs.For(spec)?.SpaceMin ?? 0f;
        return Math.Max(furniture + 1, (int)Math.Ceiling(Math.Max(0f, min - SpacePerWalkable * furniture) / SpacePerStandable) + furniture);
    }

    internal static List<Need> Needs(int colonists)
    {
        var needs = new List<Need>();
        foreach (DistrictConfig d in C.Districts)
        {
            var need = new Need { Config = d };
            float area;
            if (d.Fertile)
            {
                area = colonists * d.CellsPerColonist;
            }
            else
            {
                area = 0f;
                foreach (RoomNeedConfig r in d.Rooms)
                {
                    int count = r.Fixed + (int)Math.Ceiling(r.PerColonist * colonists);
                    int side = (int)Math.Ceiling(Math.Sqrt(InteriorFor(r.Spec, r.Furniture + (int)Math.Ceiling(r.FurniturePerColonist * colonists))));
                    need.Rooms.Add((r.Role, count, side));
                    area += count * (side + 1) * (side + 1);
                }
                area *= 1f + C.PathShare + C.GrowthShare;
            }
            int w = Math.Max(3, (int)Math.Ceiling(Math.Sqrt(area)));
            need.Width = w;
            need.Height = Math.Max(3, (int)Math.Ceiling(area / w));
            needs.Add(need);
        }
        return needs;
    }

    internal static float WallWork(Map map)
    {
        ColonyNeeds needs = ColonyNeeds.Compute(map);
        ThingDef stuff = needs.StoneStuff ?? ThingDefOf.WoodLog;
        float speed = ColonyNeeds.ColonistsOf(map).Select(p => p.GetStatValue(StatDefOf.ConstructionSpeed)).DefaultIfEmpty(1f).Max();
        return ThingDefOf.Wall.GetStatValueAbstract(StatDefOf.WorkToBuild, stuff) / Math.Max(0.1f, speed * FrameWorkPerSpeedTick);
    }

    private static Costs Grid(Map map, GroundGrid grid)
    {
        int w = grid.Width;
        int h = grid.Height;
        var build = new double[w * h];
        var bad = new int[w * h];
        var fieldBad = new int[w * h];
        var open = new int[w * h];
        float least = BuildPlanner.FoodCrops(map).Select(def => def.plant.fertilityMin).DefaultIfEmpty(0.5f).Min();
        var mine = new Dictionary<ThingDef, float>();
        foreach (IntVec3 cell in map.AllCells)
        {
            int i = grid.Index(cell.x, cell.z);
            Ground kind = grid.Kind[i];
            bad[i] = kind is Ground.Water or Ground.Blocked ? 1 : 0;
            fieldBad[i] = kind is Ground.Open or Ground.Tree && grid.Fertility[i] >= least && !cell.Roofed(map) ? 0 : 1;
            open[i] = kind == Ground.Open ? 1 : 0;
            switch (kind)
            {
                case Ground.Tree:
                    build[i] = cell.GetPlant(map)?.def.plant.harvestWork ?? 0f;
                    break;
                case Ground.Rock when cell.GetEdifice(map) is Mineable rock:
                    if (!mine.TryGetValue(rock.def, out float ticks))
                    {
                        mine[rock.def] = ticks = SitePlan.MineTicks(map, rock);
                    }
                    build[i] = ticks;
                    break;
            }
            build[i] += grid.Fertility[i] >= 1f ? C.FertileCellTicks : 0f;
            build[i] += cell.GetFirstItem(map) != null || map.zoneManager.ZoneAt(cell) != null || kind == Ground.Built ? C.OccupiedCellTicks : 0f;
        }
        return new Costs { W = w, H = h, Dist = grid.Approach?.Dist, Build = Area(build, w, h), Bad = SiteSurvey.Area(bad, w, h), FieldBad = SiteSurvey.Area(fieldBad, w, h), Open = SiteSurvey.Area(open, w, h) };
    }

    private static double[] Area(double[] v, int w, int h)
    {
        var s = new double[(w + 1) * (h + 1)];
        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                s[(z + 1) * (w + 1) + x + 1] = v[z * w + x] + s[z * (w + 1) + x + 1] + s[(z + 1) * (w + 1) + x] - s[z * (w + 1) + x];
            }
        }
        return s;
    }

    internal static SettlementPlan Make(Map map, ColonyMindComponent state, LandSurvey survey, int colonists, IntVec3 keep, int now)
    {
        GroundGrid grid = SiteSurvey.Grid(map, survey.start);
        Costs costs = Grid(map, grid);
        List<Need> needs = Needs(colonists);
        float wallWork = WallWork(map);
        float stepTicks = ColonyNeeds.ColonistsOf(map).Select(p => p.TicksPerMoveCardinal).DefaultIfEmpty(13f).Average();
        var options = new List<(LayoutOption option, List<PlanDistrict> districts, List<RuinSlot> ruins)>();
        foreach ((string label, IntVec3 core) in SettlementChoices.CoreCandidates(map, grid, costs.Open, survey, keep, C))
        {
            options.Add(Lay(map, costs, needs, survey, label, core, colonists, wallWork, stepTicks));
        }
        var plan = new SettlementPlan { tick = now, colonists = colonists };
        plan.options = options.Select(o => o.option).ToList();
        int pick = SettlementChoices.PickLayout(plan.options);
        if (pick < 0)
        {
            plan.why = plan.options.Select(o => o.failed).FirstOrDefault() ?? "no_core";
            return plan;
        }
        (LayoutOption chosen, List<PlanDistrict> districts, List<RuinSlot> ruins) = options[pick];
        plan.core = chosen.core;
        plan.label = chosen.label;
        plan.districts = districts;
        plan.ruins = ruins;
        plan.walkPerDay = chosen.walk;
        foreach (PlannedRoom room in state.rooms)
        {
            PlanDistrict home =plan.Get(DistrictOfRole(room.role));
            if (home != null && !home.rect.Contains(room.rect.CenterCell))
            {
                home.rect = CellRect.FromLimits(Math.Min(home.rect.minX, room.rect.minX), Math.Min(home.rect.minZ, room.rect.minZ),
                    Math.Max(home.rect.maxX, room.rect.maxX), Math.Max(home.rect.maxZ, room.rect.maxZ));
            }
        }
        LayoutOption next = plan.options.Where(o => o != chosen && o.failed == null).OrderBy(o => o.score).FirstOrDefault();
        plan.why = next == null ? "Minds_SettlementOnly".Translate().Resolve() : "Minds_SettlementBeat".Translate(next.label, (next.score - chosen.score).ToString("0")).Resolve();
        return plan;
    }

    internal static int Grow(Map map, SettlementPlan plan, int colonists)
    {
        int grown = 0;
        foreach (Need need in Needs(colonists))
        {
            PlanDistrict district = plan.Get(need.Config.Name);
            if (district == null)
            {
                continue;
            }
            grown += Widen(map, plan, district, need.Width * need.Height);
        }
        return grown;
    }

    internal static bool Cover(Map map, SettlementPlan plan, PlanDistrict district, CellRect rect)
    {
        CellRect r = district.rect;
        CellRect union = CellRect.FromLimits(Math.Min(r.minX, rect.minX), Math.Min(r.minZ, rect.minZ), Math.Max(r.maxX, rect.maxX), Math.Max(r.maxZ, rect.maxZ));
        if (!union.InBounds(map) || plan.districts.Any(d => d != district && d.rect.Overlaps(union.ExpandedBy(C.PathCells))) || SettlementPlanner.Beyond(map, union))
        {
            return false;
        }
        district.rect = union;
        return true;
    }

    internal static int Widen(Map map, SettlementPlan plan, PlanDistrict district, int wanted)
    {
        int grown = 0;
        for (int guard = 0; district.rect.Area < wanted && guard < 4 * C.Window; guard++)
        {
            CellRect r = district.rect;
            CellRect[] sides =
            {
                CellRect.FromLimits(r.minX, r.minZ, r.maxX + 1, r.maxZ), CellRect.FromLimits(r.minX, r.minZ, r.maxX, r.maxZ + 1),
                CellRect.FromLimits(r.minX - 1, r.minZ, r.maxX, r.maxZ), CellRect.FromLimits(r.minX, r.minZ - 1, r.maxX, r.maxZ),
            };
            CellRect? next = sides.Skip(guard % 4).Concat(sides.Take(guard % 4))
                .Select(o => (CellRect?)o).FirstOrDefault(o => o.Value.InBounds(map) && !plan.districts.Any(d => d != district && d.rect.Overlaps(o.Value.ExpandedBy(C.PathCells)))
                    && (!DefenceLine.Started(map, plan.line) || district.name == SettlementPlan.Fields || plan.line.ring.ContractedBy(SettlementConfig.Current.Defence.Margin).Contains(new IntVec3(o.Value.minX, 0, o.Value.minZ))
                        && plan.line.ring.ContractedBy(SettlementConfig.Current.Defence.Margin).Contains(new IntVec3(o.Value.maxX, 0, o.Value.maxZ))));
            if (next == null)
            {
                break;
            }
            district.rect = next.Value;
            grown++;
        }
        return grown;
    }

    private static (LayoutOption, List<PlanDistrict>, List<RuinSlot>) Lay(Map map, Costs costs, List<Need> needs, LandSurvey survey, string label, IntVec3 core, int colonists, float wallWork,
        float stepTicks)
    {
        var option = new LayoutOption { label = label, core = core };
        var placed = new List<PlanDistrict>();
        var ruins = new List<RuinSlot>();
        Need commons = needs.First(n => n.Config.Name == SettlementPlan.Commons);
        CellRect? first = Best(costs, commons, core, core, placed, stepTicks, out double firstCost);
        if (first == null)
        {
            option.failed = "no_commons_ground";
            return (option, placed, ruins);
        }
        placed.Add(new PlanDistrict { name = SettlementPlan.Commons, rect = first.Value });
        double build = firstCost;
        IntVec3 hub = first.Value.CenterCell;
        float walk = 0f;
        foreach (Need need in needs.Where(n => n != commons))
        {
            CellRect? rect = Best(costs, need, core, hub, placed, stepTicks, out double cost);
            if (rect == null)
            {
                if (need.Config.Name == SettlementPlan.Sleeping)
                {
                    option.failed = "no_sleeping_ground";
                    return (option, placed, ruins);
                }
                continue;
            }
            placed.Add(new PlanDistrict { name = need.Config.Name, rect = rect.Value });
            build += cost;
            walk += need.Config.Trips * 2f * costs.Walk(rect.Value.CenterCell, hub);
        }
        foreach (PlanDistrict district in placed)
        {
            Need need = needs.First(n => n.Config.Name == district.name);
            foreach (RuinSlot slot in survey.ruins.Where(r => district.rect.Contains(r.rect.CenterCell) && ruins.All(o => !o.rect.Overlaps(r.rect.ContractedBy(1)))))
            {
                string role = SettlementChoices.RuinRole(slot, need.Rooms);
                if (role == null)
                {
                    continue;
                }
                ruins.Add(new RuinSlot { rect = slot.rect, standing = slot.standing, missing = slot.missing, floor = slot.floor, roofed = slot.roofed, door = slot.door, role = role });
                build -= slot.standing * wallWork;
            }
        }
        CellRect block = CellRect.FromLimits(placed.Where(d => d.name != SettlementPlan.Fields).Min(d => d.rect.minX), placed.Where(d => d.name != SettlementPlan.Fields).Min(d => d.rect.minZ),
            placed.Where(d => d.name != SettlementPlan.Fields).Max(d => d.rect.maxX), placed.Where(d => d.name != SettlementPlan.Fields).Max(d => d.rect.maxZ));
        option.walk = walk;
        option.build = (float)build;
        option.defence = DefenceLine.Estimate(map, survey, DefenceLine.Protected(placed)) * wallWork;
        CellRect ring = block.ExpandedBy(C.GrowthRing).ClipInsideMap(map);
        option.growth = (costs.Sum(costs.Open, ring) - costs.Sum(costs.Open, block.ClipInsideMap(map))) * C.GrowthCellTicks;
        option.score = C.WalkWeight * walk * colonists * C.WalkDays * stepTicks + C.BuildWeight * option.build + C.DefenceWeight * option.defence - C.GrowthWeight * option.growth;
        return (option, placed, ruins);
    }

    private static CellRect? Best(Costs costs, Need need, IntVec3 core, IntVec3 hub, List<PlanDistrict> placed, float stepTicks, out double cost)
    {
        cost = 0;
        CellRect? best = null;
        double bestScore = double.MaxValue;
        CellRect? densest = null;
        double densestScore = double.MaxValue;
        bool fertile = need.Config.Fertile;
        int r = fertile ? C.FieldWindow : C.Window;
        int gap = C.PathCells;
        float trips = need.Config.Trips;
        foreach ((int w, int h) in need.Width == need.Height ? new[] { (need.Width, need.Height) } : new[] { (need.Width, need.Height), (need.Height, need.Width) })
        {
            for (int x = core.x - r; x <= core.x + r - w; x++)
            {
                for (int z = core.z - r; z <= core.z + r - h; z++)
                {
                    var rect = new CellRect(x, z, w, h);
                    if (rect.minX < 1 || rect.minZ < 1 || rect.maxX >= costs.W - 1 || rect.maxZ >= costs.H - 1)
                    {
                        continue;
                    }
                    int bad = costs.Sum(fertile ? costs.FieldBad : costs.Bad, rect);
                    if (bad > 0 && !fertile)
                    {
                        continue;
                    }
                    CellRect spaced = rect.ExpandedBy(gap);
                    bool clash = false;
                    foreach (PlanDistrict other in placed)
                    {
                        if (other.rect.Overlaps(spaced))
                        {
                            clash = true;
                            break;
                        }
                    }
                    if (clash)
                    {
                        continue;
                    }
                    double build = fertile ? 0 : costs.Sum(costs.Build, rect);
                    double score = build + trips * 2f * costs.Walk(rect.CenterCell, hub) * C.WalkDays * stepTicks * C.WalkWeight + rect.CenterCell.DistanceTo(core);
                    if (fertile && bad > (1f - C.FieldMinShare) * rect.Area)
                    {
                        double sparse = bad * (double)C.Window * C.Window + costs.Walk(rect.CenterCell, hub);
                        if (bad < rect.Area && sparse < densestScore)
                        {
                            densestScore = sparse;
                            densest = rect;
                        }
                        continue;
                    }
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = rect;
                        cost = build;
                    }
                }
            }
        }
        return best ?? densest;
    }
}
