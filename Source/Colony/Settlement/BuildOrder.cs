using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

public sealed class BuildStage : IExposable
{
    internal string name;
    internal int started = -1;
    internal int committed = -1;
    internal int revised = -1;
    internal int done = -1;
    internal float work;
    internal string blocker;
    internal int slips;
    internal string slipBlocker;
    internal ThingDef stuff;
    internal int stuffShort;

    internal bool Late(int now) => done < 0 && committed >= 0 && now > committed;

    public void ExposeData()
    {
        Scribe_Values.Look(ref name, "name");
        Scribe_Values.Look(ref started, "started", -1);
        Scribe_Values.Look(ref committed, "committed", -1);
        Scribe_Values.Look(ref revised, "revised", -1);
        Scribe_Values.Look(ref done, "done", -1);
        Scribe_Values.Look(ref work, "work");
        Scribe_Values.Look(ref blocker, "blocker");
        Scribe_Values.Look(ref slips, "slips");
        Scribe_Values.Look(ref slipBlocker, "slipBlocker");
        Scribe_Defs.Look(ref stuff, "stuff");
        Scribe_Values.Look(ref stuffShort, "stuffShort");
    }
}

internal interface IBuildOrder
{
    IReadOnlyList<BuildStage> Stages { get; }
    BuildStage Current { get; }
    float WorkPerDay { get; }
}

public sealed class BuildOrder : IExposable, IBuildOrder
{
    internal const string Shelter = "shelter";
    internal const string Commons = "commons";
    internal const string Bedrooms = "bedrooms";
    internal const string Workshop = "workshop";
    internal const string Medical = "medical";
    internal const string Recreation = "recreation";
    internal const string Defences = "defences";
    internal static readonly string[] Known = { Shelter, Commons, Bedrooms, Workshop, Medical, Recreation, Defences };

    private static readonly HashSet<string> Ours = new() { "wall", "door", "bed", DefenceLine.Wall, DefenceLine.Gate, DefenceLine.Cover };
    internal const string Private = "private";
    internal const string Shared = "shared";
    internal const string Tent = "tent";
    internal const string Open = "open";

    internal List<BuildStage> stages = new();
    internal float built = -1f;
    internal int sampled = -1;
    internal float observed;
    internal float observedDays;
    internal int restuffed;

    private static OrderConfig O => SettlementConfig.Current.Order;

    public IReadOnlyList<BuildStage> Stages => stages;

    public BuildStage Current => stages.FirstOrDefault(s => s.done < 0);

    public float WorkPerDay { get; private set; }

    public void ExposeData()
    {
        Scribe_Collections.Look(ref stages, "stages", LookMode.Deep);
        Scribe_Values.Look(ref built, "built", -1f);
        Scribe_Values.Look(ref sampled, "sampled", -1);
        Scribe_Values.Look(ref observed, "observed");
        Scribe_Values.Look(ref observedDays, "observedDays");
        Scribe_Values.Look(ref restuffed, "restuffed");
        stages ??= new List<BuildStage>();
    }

    internal static string SleepKind(Pawn pawn)
    {
        if (pawn.ownership?.OwnedBed is not Building_Bed bed || !bed.Spawned)
        {
            return Open;
        }
        Room room = bed.GetRoom();
        if (RoomFacts.Enclosed(room))
        {
            return room.Role == RoomRoleDefOf.Bedroom ? Private : Shared;
        }
        return bed.Position.Roofed(bed.Map) ? Tent : Open;
    }

    internal void Tick(ColonyMindComponent state, int now, Pawn actor)
    {
        Map map = state.map;
        foreach (string name in O.Stages.Where(n => stages.All(s => s.name != n)))
        {
            stages.Add(new BuildStage { name = name });
        }
        Sample(map, now);
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        ColonyNeeds needs = ColonyNeeds.Compute(map);
        Restuff(state, needs, now, actor);
        RoomPlanner.Rehouse(map, colonists);
        bool fed = !Economy.EconomyConfig.Ready || state.View(now).Inputs.NutritionDays >= Economy.EconomyConfig.Growth.FoodDays;
        int active = 0;
        foreach (BuildStage stage in stages)
        {
            bool finished = Done(state, stage.name, colonists);
            if (finished)
            {
                if (stage.done < 0)
                {
                    stage.done = now;
                    stage.blocker = null;
                }
                continue;
            }
            if (stage.done >= 0)
            {
                (stage.done, stage.started, stage.committed, stage.slips, stage.slipBlocker) = (-1, -1, -1, 0, null);
            }
            if (active >= O.Parallel)
            {
                continue;
            }
            if (!fed && stage.name is not (Shelter or Commons))
            {
                stage.blocker = "food";
                continue;
            }
            stage.work = Remaining(state, stage.name, colonists, needs);
            int eta = now + (int)(stage.work / Math.Max(1f, WorkPerDay) * GenDate.TicksPerDay);
            if (stage.started < 0)
            {
                stage.started = now;
                stage.committed = now + (int)((eta - now) * (1f + O.Slack));
                DecisionRecord.Write(actor, SettlementPlanner.Kind, "Minds_DoBuildStage".Translate(Label(stage.name), Day(stage.committed)).Resolve(),
                    "Minds_BuildStageWhy".Translate(stage.work.ToString("0"), WorkPerDay.ToString("0")).Resolve());
            }
            stage.revised = eta;
            string blocker = Drive(state, stage, colonists, needs, now, actor);
            if (stage.Late(now) && (stage.slips == 0 || blocker != null && blocker != stage.slipBlocker))
            {
                stage.slips++;
                stage.slipBlocker = blocker;
                DecisionRecord.Write(actor, SettlementPlanner.Kind, "Minds_DoBuildSlip".Translate(Label(stage.name), Day(stage.committed), Day(stage.revised)).Resolve(),
                    "Minds_BuildSlipWhy".Translate(Label(stage.name), blocker ?? "work").Resolve());
            }
            stage.blocker = blocker;
            active += blocker is "research" or "site" ? 0 : 1;
        }
    }

    private static string Label(string stage) => ("Minds_BuildStage_" + stage).Translate().Resolve();

    private static string Day(int tick) => (tick / (float)GenDate.TicksPerDay).ToString("0.0");

    private void Sample(Map map, int now)
    {
        float total = 0f;
        foreach (Building building in map.listerBuildings.allBuildingsColonist)
        {
            if (building.def.BuildableByPlayer)
            {
                total += building.def.GetStatValueAbstract(StatDefOf.WorkToBuild, building.Stuff);
            }
        }
        if (built >= 0f && sampled >= 0 && now > sampled)
        {
            observed += Math.Max(0f, total - built);
            observedDays += (now - sampled) / (float)GenDate.TicksPerDay;
        }
        built = total;
        sampled = now;
        float prior = Prior(map);
        WorkPerDay = (observed + prior * O.PriorDays) / (observedDays + O.PriorDays);
    }

    private static float Prior(Map map)
    {
        float sum = 0f;
        foreach (Pawn pawn in ColonyNeeds.ColonistsOf(map))
        {
            if (!pawn.WorkTypeIsDisabled(WorkTypeDefOf.Construction))
            {
                sum += pawn.GetStatValue(StatDefOf.ConstructionSpeed);
            }
        }
        return sum * SettlementLayout.FrameWorkPerSpeedTick * O.BuildHoursPerDay * GenDate.TicksPerHour;
    }

    private static bool RoomDone(Map map, ColonyMindComponent state, string role)
    {
        string key = RoomPlanner.RoleKey(role);
        if (state.rooms.Any(r => r.role == key && RoomPlanner.Built(map, r)))
        {
            return true;
        }
        string spec = RoomPlanner.RoleDefName(key);
        RoomRoleDef def = spec == null ? null : DefDatabase<RoomRoleDef>.GetNamedSilentFail(spec);
        return def != null && map.regionGrid.AllRooms.Any(room => RoomFacts.Enclosed(room) && room.Role == def);
    }

    private static bool Done(ColonyMindComponent state, string stage, List<Pawn> colonists)
    {
        Map map = state.map;
        return stage switch
        {
            Shelter => colonists.All(p => SleepKind(p) is Private or Shared),
            Commons => RoomDone(map, state, RoomPlanner.Kitchen) && map.zoneManager.AllZones.OfType<Zone_Stockpile>().Any(),
            Bedrooms => colonists.Count(p => SleepKind(p) != Private) <= RoomPlanner.FreeBedroomSlots(map),
            Workshop => RoomDone(map, state, RoomPlanner.Workshop),
            Medical => RoomDone(map, state, RoomPlanner.Hospital),
            Recreation => RoomDone(map, state, RoomPlanner.Recreation),
            Defences => SettlementPlanner.Line(map) is not DefenceView view || view.Built >= 1f,
            _ => true,
        };
    }

    private static float RoomWork(Map map, ColonyMindComponent state, string role)
    {
        string key = RoomPlanner.RoleKey(role);
        PlannedRoom planned = state.rooms.FirstOrDefault(r => r.role == key && !RoomPlanner.Built(map, r));
        if (planned != null)
        {
            return planned.rect.Cells.Sum(c => PendingWork(map, c));
        }
        string spec = RoomPlanner.RoleDefName(key);
        int interior = spec == null ? 9 : SettlementLayout.InteriorFor(spec, O.FurnitureCells);
        int side = (int)Math.Ceiling(Math.Sqrt(interior)) + 2;
        return BuildPlanner.Perimeter(side, side) * WallWork() + O.FurnitureCells * O.FurnitureWork;
    }

    private static float WallWork() => ThingDefOf.Wall.GetStatValueAbstract(StatDefOf.WorkToBuild, ThingDefOf.WoodLog);

    private static float PendingWork(Map map, IntVec3 cell)
    {
        float work = 0f;
        foreach (Thing thing in cell.GetThingList(map))
        {
            if (thing is Frame frame && frame.Faction == Faction.OfPlayer)
            {
                work += Math.Max(0f, frame.WorkToBuild - frame.workDone);
            }
            else if (thing is Blueprint_Build blueprint && blueprint.Faction == Faction.OfPlayer && blueprint.def.entityDefToBuild is ThingDef def)
            {
                work += def.GetStatValueAbstract(StatDefOf.WorkToBuild, blueprint.stuffToUse);
            }
        }
        return work;
    }

    private static float Remaining(ColonyMindComponent state, string stage, List<Pawn> colonists, ColonyNeeds needs)
    {
        Map map = state.map;
        switch (stage)
        {
            case Shelter:
                int outdoors = colonists.Count(p => SleepKind(p) is Tent or Open);
                return (RoomDone(map, state, BuildPlanner.Barracks) ? 0f : RoomWork(map, state, BuildPlanner.Barracks)) + outdoors * O.FurnitureWork;
            case Commons:
                return RoomDone(map, state, RoomPlanner.Kitchen) ? 0f : RoomWork(map, state, RoomPlanner.Kitchen);
            case Bedrooms:
                int missing = colonists.Count(p => SleepKind(p) != Private);
                PlannedRoom open = state.rooms.FirstOrDefault(r => r.role == RoomPlanner.Bedroom && !RoomPlanner.Built(map, r));
                return Math.Max(0, missing - (open == null ? 0 : 1)) * RoomWork(map, state, RoomPlanner.Bedroom) + (open == null ? 0f : RoomWork(map, state, RoomPlanner.Bedroom));
            case Workshop:
                return RoomWork(map, state, RoomPlanner.Workshop);
            case Medical:
                return RoomWork(map, state, RoomPlanner.Hospital);
            case Recreation:
                return RoomWork(map, state, RoomPlanner.Recreation);
            case Defences:
                DefencePlan line = SettlementPlanner.Plan(map)?.line;
                if (line == null)
                {
                    return 0f;
                }
                return line.walls.Count(c => !DefenceLine.Stands(map, c, false)) * WallWork() + line.gates.Count(c => !DefenceLine.Stands(map, c, true)) * WallWork()
                    + line.posts.Count * O.FurnitureWork;
            default:
                return 0f;
        }
    }

    private string Drive(ColonyMindComponent state, BuildStage stage, List<Pawn> colonists, ColonyNeeds needs, int now, Pawn actor)
    {
        Map map = state.map;
        int pawnId = actor?.thingIDNumber ?? -1;
        if (colonists.All(p => p.WorkTypeIsDisabled(WorkTypeDefOf.Construction)))
        {
            return "builders";
        }
        string role = null;
        int count = 0;
        int atOnce = 1;
        switch (stage.name)
        {
            case Shelter:
                int want = colonists.Count(p => SleepKind(p) is Tent or Open);
                (int beds, PlannedRoom _) = BuildPlanner.Shelter(map, SettlementPlanner.Anchor(map, BuildPlanner.Barracks, BuildPlanner.Anchor(map)), needs, state, now, pawnId, want);
                return beds > 0 || want == 0 ? Short(state, stage, needs, BuildPlanner.Barracks) : Blocker(state, BuildPlanner.Barracks, stage, needs);
            case Commons:
                role = RoomPlanner.Kitchen;
                break;
            case Bedrooms:
                role = RoomPlanner.Bedroom;
                count = RoomPlanner.NextBedroomSize(map, colonists);
                atOnce = O.BedroomsAtOnce;
                break;
            case Workshop:
                role = RoomPlanner.Workshop;
                break;
            case Medical:
                role = RoomPlanner.Hospital;
                break;
            case Recreation:
                role = RoomPlanner.Recreation;
                break;
            case Defences:
                SettlementPlanner.AdvanceLine(state, now, out string held);
                return held is null or "building" or "done" ? Short(state, stage, needs, null) : held;
        }
        if (role == null || RoomDone(map, state, role) && stage.name != Bedrooms)
        {
            return stage.name == Commons && !map.zoneManager.AllZones.OfType<Zone_Stockpile>().Any() ? "stores" : null;
        }
        if (!RoomPlanner.CanStart(map, state, now) && stage.name != Shelter)
        {
            return Short(state, stage, needs, role) ?? "builders";
        }
        PlannedRoom placed = RoomPlanner.PlanRoom(map, SettlementPlanner.Anchor(map, role, BuildPlanner.Anchor(map)), needs, role, state, now, pawnId, count, atOnce);
        return placed != null ? Short(state, stage, needs, role) : Blocker(state, role, stage, needs);
    }

    private static string Blocker(ColonyMindComponent state, string role, BuildStage stage, ColonyNeeds needs)
    {
        string gate = "room:" + RoomPlanner.RoleKey(role) + ":";
        string skip = state.lastSkipTick == Find.TickManager.TicksGame && state.lastSkip?.StartsWith(gate, StringComparison.Ordinal) == true ? state.lastSkip.Substring(gate.Length) : null;
        string shortage = Short(state, stage, needs, role);
        return skip switch
        {
            null => shortage,
            "one_unbuilt" => shortage ?? (role == RoomPlanner.Bedroom ? "room_capacity" : null),
            "shelter_first" => "shelter_first",
            _ when skip.Contains("research") => "research",
            _ when skip.StartsWith("no_bed", StringComparison.Ordinal) || skip.StartsWith("no_bench", StringComparison.Ordinal) || skip.Contains("wall stuff") => shortage ?? "materials",
            _ when skip.Contains("site") || skip.Contains("layout") => "site",
            _ => shortage ?? skip,
        };
    }

    private static string Short(ColonyMindComponent state, BuildStage stage, ColonyNeeds needs, string role)
    {
        Map map = state.map;
        var wanted = new Dictionary<ThingDef, int>();
        string key = role == null ? null : RoomPlanner.RoleKey(role);
        List<CellRect> rects = state.rooms.Where(r => r.role == key).Select(r => r.rect).ToList();
        bool Mine(IntVec3 cell) => role == null ? SettlementPlanner.OnLine(map, cell) : rects.Any(r => r.Contains(cell));
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint))
        {
            if (thing is Blueprint_Build blueprint && blueprint.Faction == Faction.OfPlayer && blueprint.def.entityDefToBuild is ThingDef def
                && Mine(blueprint.Position) && !needs.PausedConstruction.Contains(blueprint.thingIDNumber))
            {
                foreach (ThingDefCountClass cost in def.CostListAdjusted(blueprint.stuffToUse, false))
                {
                    wanted[cost.thingDef] = wanted.GetValueOrDefault(cost.thingDef) + cost.count;
                }
            }
        }
        foreach ((ThingDef def, int count) in wanted.OrderByDescending(p => p.Value - needs.Available(p.Key)))
        {
            int shortfall = count - Math.Max(0, needs.Available(def));
            if (shortfall > 0)
            {
                stage.stuff = def;
                stage.stuffShort = shortfall;
                Acquisition.Want(map, new[] { def }, shortfall, "settlement:" + stage.name);
                return "materials";
            }
        }
        stage.stuff = null;
        stage.stuffShort = 0;
        return null;
    }

    private void Restuff(ColonyMindComponent state, ColonyNeeds needs, int now, Pawn actor)
    {
        var groups = new Dictionary<(ThingDef def, ThingDef stuff, string kind), List<Blueprint_Build>>();
        var owed = new Dictionary<ThingDef, int>(needs.Committed);
        var kinds = new Dictionary<(IntVec3, ThingDef), string>();
        foreach (PlannedPlacement p in state.placements)
        {
            kinds[(p.cell, p.def)] = p.kind;
        }
        foreach (Thing thing in state.map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint))
        {
            if (thing is Blueprint_Build blueprint && blueprint.Faction == Faction.OfPlayer && blueprint.stuffToUse != null && blueprint.def.entityDefToBuild is ThingDef built
                && !needs.PausedConstruction.Contains(blueprint.thingIDNumber)
                && kinds.TryGetValue((blueprint.Position, built), out string kind) && Ours.Contains(kind))
            {
                var key = (built, blueprint.stuffToUse, kind);
                (groups.TryGetValue(key, out List<Blueprint_Build> list) ? list : groups[key] = new List<Blueprint_Build>()).Add(blueprint);
            }
        }
        ThingDef[] common = { needs.StoneStuff, ThingDefOf.WoodLog, ThingDefOf.Steel };
        float cheap = common.Where(s => s != null).Max(s => s.BaseMarketValue);
        foreach (((ThingDef def, ThingDef stuff, string kind), List<Blueprint_Build> list) in groups)
        {
            int cost = list.Count * BuildPlanner.Cost(def, stuff);
            if (Held(needs, stuff) >= owed.GetValueOrDefault(stuff))
            {
                continue;
            }
            IEnumerable<ThingDef> defaults = common.Concat(GenStuff.AllowedStuffsFor(def).Where(s => s != ThingDefOf.Silver && s.BaseMarketValue <= cheap).OrderBy(s => s.defName));
            IEnumerable<(ThingDef, int, int)> options = (def == ThingDefOf.Wall || def.IsDoor ? SitePlan.WallStuffOrder(state.map, defaults) : defaults).Distinct()
                .Where(s => s != null && s != stuff && s.stuffProps != null && s.stuffProps.CanMake(def))
                .Select(s => (s, Held(needs, s), owed.GetValueOrDefault(s) + list.Count * BuildPlanner.Cost(def, s) + O.RestuffReserve));
            ThingDef other = SettlementChoices.Stuff(options);
            if (other == null)
            {
                continue;
            }
            int moved = list.Count(b => BuildService.Restuff(state, b, other, kind, actor?.thingIDNumber ?? -1, now) != null);
            if (moved > 0)
            {
                owed[stuff] -= moved * BuildPlanner.Cost(def, stuff);
                owed[other] = owed.GetValueOrDefault(other) + moved * BuildPlanner.Cost(def, other);
                restuffed += moved;
                DecisionRecord.Write(actor, SettlementPlanner.Kind, "Minds_DoRestuff".Translate(moved, stuff.label, other.label).Resolve(),
                    "Minds_RestuffWhy".Translate(stuff.label, Held(needs, stuff), cost, other.label, Held(needs, other)).Resolve());
            }
        }
    }

    private static int Held(ColonyNeeds needs, ThingDef stuff) => needs.Items.GetValueOrDefault(stuff);}
