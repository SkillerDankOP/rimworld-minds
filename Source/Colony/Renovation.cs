using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using RimWorld;
using UnityEngine;
using Verse;

namespace WaylithMinds.Colony;

public readonly struct RenovationCell
{
    public readonly int X;
    public readonly int Z;

    public RenovationCell(int x, int z)
    {
        X = x;
        Z = z;
    }
}

public sealed class RenovationMaterial
{
    public string Def;
    public int Count;
}

public sealed class RenovationProposal
{
    public string Kind;
    public string TargetKind;
    public int TargetId;
    public string TargetRole;
    public string TargetLabel;
    public string Stat;
    public string Label;
    public string Want;
    public string Reason;
    public List<RenovationCell> Cells = new();
    public List<RenovationCell> Walls = new();
    public string Piece;
    public string Stuff;
    public List<RenovationMaterial> Materials = new();
    public float EffortTicks;
    public float Benefit;
    public int Count;
    public int Unsupported;
    public float PerEffort => Benefit / Math.Max(EffortTicks, 1f);
}

internal sealed class WorkSpec
{
    public float RoofCell;
    public float DecoratePiece;
}

internal sealed class StorageSpec
{
    public float UnroofedShare;
    public float MinDeterioratingValue;
}

internal sealed class RoomSpec
{
    public string Role;
    public string Space;
    public string Impressiveness;
    public string Beauty;
    public string Cleanliness;
    public int ResidentsPerBed;
    public int SplitResidents;
    public float SpaceMin;
    public float ImpressMin;
    public float BeautyMin;
    public float CleanMin;
}

internal static class RoomSpecs
{
    internal const string FileName = "room_specs.json";
    internal const string Format = "minds-room-specs-v1";
    private static readonly string[] WorkKeys = { "def", "roof_cell", "decorate_piece" };
    private static readonly string[] StorageKeys = { "def", "unroofed_share", "min_deteriorating_value" };
    private static readonly string[] RoomKeys = { "def", "space", "impressiveness", "beauty", "cleanliness", "residents_per_bed", "split_residents" };
    private static readonly string[] GroupKeys = { "format", "work", "storage", "rooms" };
    private static readonly (string stat, Func<RoomSpec, string> label)[] StatLabels =
    {
        ("Space", spec => spec.Space), ("Impressiveness", spec => spec.Impressiveness), ("Beauty", spec => spec.Beauty), ("Cleanliness", spec => spec.Cleanliness),
    };

    private static WorkSpec work;
    private static StorageSpec storage;
    private static Dictionary<string, RoomSpec> rooms;
    private static bool tried;
    private static bool resolved;

    internal static string Failure { get; private set; }

    internal static WorkSpec Work
    {
        get
        {
            Ensure();
            return work;
        }
    }

    internal static StorageSpec Storage
    {
        get
        {
            Ensure();
            return storage;
        }
    }

    internal static RoomSpec For(string role)
    {
        Ensure();
        return rooms.TryGetValue(role, out RoomSpec spec) ? spec : null;
    }

    internal static void Resolve()
    {
        Ensure();
        if (resolved)
        {
            return;
        }
        foreach (string role in rooms.Keys)
        {
            if (DefDatabase<RoomRoleDef>.GetNamedSilentFail(role) == null)
            {
                throw new InvalidDataException($"{FileName}: {role} is not a RoomRoleDef");
            }
        }
        foreach (RoomSpec spec in rooms.Values)
        {
            spec.SpaceMin = Threshold("Space", spec.Space);
            spec.ImpressMin = Threshold("Impressiveness", spec.Impressiveness);
            spec.BeautyMin = Threshold("Beauty", spec.Beauty);
            spec.CleanMin = Threshold("Cleanliness", spec.Cleanliness);
        }
        resolved = true;
    }

    internal static float Threshold(string stat, string label)
    {
        RoomStatDef def = DefDatabase<RoomStatDef>.GetNamedSilentFail(stat) ?? throw new InvalidDataException($"{FileName}: no RoomStatDef {stat}");
        RoomStatScoreStage stage = def.scoreStages?.FirstOrDefault(candidate => (candidate.untranslatedLabel ?? candidate.label) == label);
        if (stage == null)
        {
            throw new InvalidDataException($"{FileName}: {stat} has no score stage {label}");
        }
        return stage.minScore;
    }

    private static void Ensure()
    {
        if (tried)
        {
            return;
        }
        tried = true;
        try
        {
            Load(Path.Combine(MindsMod.RootDir, "Minds", FileName));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or ArgumentNullException)
        {
            Failure = e.Message;
        }
    }

    private static void Load(string path)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out JsonElement format) || format.ValueKind != JsonValueKind.String
            || format.GetString() != Format)
        {
            throw new InvalidDataException($"{path} is not a {Format} file");
        }
        string unknown = root.EnumerateObject().Select(pair => pair.Name).FirstOrDefault(name => !GroupKeys.Contains(name));
        if (unknown != null)
        {
            throw new InvalidDataException($"{path}: {unknown} is not a spec group");
        }
        JsonElement workGroup = Group(root, "work", path, WorkKeys);
        var loadedWork = new WorkSpec
        {
            RoofCell = Number(workGroup, "roof_cell", path),
            DecoratePiece = Number(workGroup, "decorate_piece", path),
        };
        JsonElement storageGroup = Group(root, "storage", path, StorageKeys);
        var loadedStorage = new StorageSpec
        {
            UnroofedShare = Number(storageGroup, "unroofed_share", path),
            MinDeterioratingValue = Number(storageGroup, "min_deteriorating_value", path),
        };
        if (!root.TryGetProperty("rooms", out JsonElement roomGroup) || roomGroup.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{path}: rooms is missing");
        }
        var loadedRooms = new Dictionary<string, RoomSpec>();
        foreach (JsonProperty entry in roomGroup.EnumerateObject())
        {
            if (entry.Name == "def")
            {
                continue;
            }
            if (entry.Value.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"{path}: rooms.{entry.Name} must be an object");
            }
            JsonElement spec = Group(roomGroup, entry.Name, path, RoomKeys);
            loadedRooms[entry.Name] = new RoomSpec
            {
                Role = entry.Name,
                Space = Text(spec, "space", path, entry.Name),
                Impressiveness = Text(spec, "impressiveness", path, entry.Name),
                Beauty = Text(spec, "beauty", path, entry.Name),
                Cleanliness = Text(spec, "cleanliness", path, entry.Name),
                ResidentsPerBed = Count(spec, "residents_per_bed", path, entry.Name),
                SplitResidents = Count(spec, "split_residents", path, entry.Name),
            };
        }
        work = loadedWork;
        storage = loadedStorage;
        rooms = loadedRooms;
        Failure = null;
    }

    private static JsonElement Group(JsonElement root, string name, string path, string[] keys)
    {
        if (!root.TryGetProperty(name, out JsonElement group) || group.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{path}: group {name} is missing");
        }
        if (!group.TryGetProperty("def", out JsonElement def) || def.ValueKind != JsonValueKind.String || def.GetString().Length == 0)
        {
            throw new InvalidDataException($"{path}: {name}.def must be a non-empty string");
        }
        string unknown = group.EnumerateObject().Select(pair => pair.Name).FirstOrDefault(key => !keys.Contains(key));
        if (unknown != null)
        {
            throw new InvalidDataException($"{path}: {name}.{unknown} is not a known key");
        }
        string missing = keys.FirstOrDefault(key => !group.TryGetProperty(key, out _));
        if (missing != null)
        {
            throw new InvalidDataException($"{path}: {name}.{missing} is missing");
        }
        return group;
    }

    private static float Number(JsonElement group, string key, string path, string where = null)
    {
        if (!group.TryGetProperty(key, out JsonElement value) || value.ValueKind != JsonValueKind.Number)
        {
            throw new InvalidDataException($"{path}: {(where == null ? "" : where + ".")}{key} must be a number");
        }
        return value.GetSingle();
    }

    private static int Count(JsonElement group, string key, string path, string where = null)
    {
        if (!group.TryGetProperty(key, out JsonElement value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number))
        {
            throw new InvalidDataException($"{path}: {(where == null ? "" : where + ".")}{key} must be an integer");
        }
        return number;
    }

    private static string Text(JsonElement group, string key, string path, string where)
    {
        if (!group.TryGetProperty(key, out JsonElement value) || value.ValueKind != JsonValueKind.String || value.GetString().Length == 0)
        {
            throw new InvalidDataException($"{path}: {where}.{key} must be a non-empty string");
        }
        return value.GetString();
    }
}

public static class Renovation
{
    public const string RoofStorage = "roof_storage";
    public const string RoofRoom = "roof_room";
    public const string EnlargeRoom = "enlarge_room";
    public const string SplitBarracks = "split_barracks";
    public const string CleanRoom = "clean_room";
    public const string DecorateRoom = "decorate_room";
    public const string IdeoBuilding = "ideo_building";
    public const string RaiseRoom = "raise_room";
    public const string MoreRoom = "more_room";

    private static readonly (string name, Rot4 rot)[] Sides = { ("north", Rot4.North), ("south", Rot4.South), ("east", Rot4.East), ("west", Rot4.West) };

    private static readonly string[] StuffOrder = { "Stony", "Woody", "Metallic" };

    public static List<RenovationProposal> Audit(Map map) => Audit(map, null);

    internal static List<RenovationProposal> Audit(Map map, ColonyNeeds needs)
    {
        RoomSpecs.Resolve();
        OpenEnlargements(map);
        var proposals = new List<RenovationProposal>();
        proposals.AddRange(StorageProposals(map));
        proposals.AddRange(RoomProposals(map, needs));
        return Rank(proposals);
    }

    public static bool Apply(Map map, RenovationProposal proposal, ColonyMindComponent state, int now, int pawnId)
    {
        if (map == null || proposal == null)
        {
            return false;
        }
        if (ColdShelter.AtRisk(map) && proposal.Kind is SplitBarracks or DecorateRoom or EnlargeRoom or IdeoBuilding or MoreRoom or RoomFlooring.Kind)
        {
            state?.Skip("renovation", "shelter_first", now);
            return false;
        }
        ThingDef fallback = WallStuff(map);
        int walls = Math.Max(1, proposal.Walls.Count);
        ThingDef stuff = SitePlan.WallStuffOrder(map, new[] { fallback }).FirstOrDefault(s => s != null && MapStock.Count(map, s) >= walls * BuildPlanner.Cost(ThingDefOf.Wall, s)) ?? fallback;
        List<IntVec3> cells = proposal.Cells.Select(cell => new IntVec3(cell.X, 0, cell.Z)).Where(cell => cell.InBounds(map)).ToList();
        switch (proposal.Kind)
        {
            case CleanRoom:
                return Home(map, cells);
            case SplitBarracks:
                return Split(map, proposal, stuff, state, now, pawnId);
            case DecorateRoom:
                return Decorate(map, proposal, cells, state, now, pawnId);
            case RoomFlooring.Kind:
                return RoomFlooring.Apply(map, proposal, cells, state);
            case EnlargeRoom:
                return Grow(map, proposal, stuff, state, now, pawnId);
            case IdeoBuilding:
                return Ideo(map, proposal, state, now, pawnId);
            case MoreRoom:
                return More(map, proposal, state, now, pawnId);
            case RaiseRoom:
                return Raise(map, proposal, state, now, pawnId);
            default:
                return Roof(map, proposal, cells, stuff, state, now, pawnId);
        }
    }

    private static bool More(Map map, RenovationProposal proposal, ColonyMindComponent state, int now, int pawnId)
    {
        return RoomPlanner.PlanRoom(map, BuildPlanner.Anchor(map), ColonyNeeds.Compute(map), proposal.TargetLabel, state, now, pawnId, proposal.Count) != null;
    }

    private static bool Raise(Map map, RenovationProposal proposal, ColonyMindComponent state, int now, int pawnId)
    {
        RoomSpec spec = RoomSpecs.For(proposal.TargetRole);
        RoomStatDef stat = DefDatabase<RoomStatDef>.GetNamedSilentFail(proposal.Stat);
        if (spec == null || stat == null)
        {
            return false;
        }
        float target = RoomSpecs.Threshold(proposal.Stat, proposal.Label);
        foreach (RenovationProposal candidate in Audit(map))
        {
            if (candidate.TargetRole != proposal.TargetRole || candidate.Kind is not (DecorateRoom or EnlargeRoom or CleanRoom))
            {
                continue;
            }
            Room room = candidate.Cells.Count == 0 ? null : new IntVec3(candidate.Cells[0].X, 0, candidate.Cells[0].Z).GetRoom(map);
            if (room != null && room.GetStat(stat) < target && Apply(map, candidate, state, now, pawnId))
            {
                return true;
            }
        }
        return false;
    }

    private static bool Ideo(Map map, RenovationProposal proposal, ColonyMindComponent state, int now, int pawnId)
    {
        ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(proposal.TargetLabel);
        if (def == null || !def.IsResearchFinished)
        {
            return false;
        }
        ThingDef stuff = def.MadeFromStuff ? WallStuff(map) : null;
        foreach (IntVec3 cell in SitePlan.OutdoorCells(map, RoomPlanner.Worship))
        {
            if (!cell.Standable(map) || cell.Fogged(map) || cell.GetEdifice(map) != null || map.zoneManager.ZoneAt(cell) != null)
            {
                continue;
            }
            if (GenAdj.OccupiedRect(cell, def.defaultPlacingRot, def.size).All(c => c.InBounds(map) && c.Standable(map) && c.GetEdifice(map) == null))
            {
                return BuildService.Place(state, def, stuff, cell, def.defaultPlacingRot, IdeoBuilding, pawnId, now) != null;
            }
        }
        return false;
    }

    private static bool Roof(Map map, RenovationProposal proposal, List<IntVec3> cells, ThingDef stuff, ColonyMindComponent state, int now, int pawnId)
    {
        List<IntVec3> walls = proposal.Walls.Select(cell => new IntVec3(cell.X, 0, cell.Z)).Where(cell => cell.InBounds(map)).ToList();
        int placed = Home(map, cells.Concat(walls).ToList()) ? 1 : 0;
        foreach (IntVec3 cell in cells)
        {
            if (Roofable(map, cell))
            {
                map.areaManager.BuildRoof[cell] = true;
                placed++;
            }
        }
        foreach (IntVec3 cell in walls)
        {
            if (cell.GetEdifice(map) == null && BuildService.Place(state, ThingDefOf.Wall, stuff, cell, Rot4.North, proposal.Kind, pawnId, now) != null)
            {
                placed++;
            }
        }
        return placed > 0;
    }

    private static bool Roofable(Map map, IntVec3 cell)
    {
        return cell.InBounds(map) && !map.roofGrid.Roofed(cell) && !map.areaManager.BuildRoof[cell] && !map.areaManager.NoRoof[cell]
            && RoofCollapseUtility.WithinRangeOfRoofHolder(cell, map);
    }

    private static bool Wallable(Map map, IntVec3 cell, ThingDef stuff)
    {
        return cell.InBounds(map) && cell.GetEdifice(map) == null && !map.thingGrid.ThingsAt(cell).Any(thing => thing is Blueprint || thing is Frame)
            && BuildService.Placeable(map, ThingDefOf.Wall, cell, Rot4.North, stuff);
    }

    internal static bool Home(Map map, List<IntVec3> cells)
    {
        Area_Home home = map.areaManager?.Home;
        if (home == null)
        {
            return false;
        }
        int added = 0;
        foreach (IntVec3 cell in cells)
        {
            if (cell.InBounds(map) && !home[cell])
            {
                home[cell] = true;
                added++;
            }
        }
        return added > 0;
    }

    private static bool Outside(Map map, IntVec3 cell)
    {
        Area_Home home = map.areaManager?.Home;
        return home != null && cell.InBounds(map) && !home[cell];
    }

    private static List<IntVec3> Pillars(Map map, List<IntVec3> unsupported, ThingDef stuff)
    {
        var pillars = new List<IntVec3>();
        float reach = RoofCollapseUtility.RoofMaxSupportDistance - 1f;
        foreach (IntVec3 cell in unsupported)
        {
            if (pillars.Any(pillar => pillar.InHorDistOf(cell, reach)) || !Wallable(map, cell, stuff)
                || GenAdj.CellsAdjacent8Way(new TargetInfo(cell, map)).Any(near => near.InBounds(map) && (BuildService.Blocked(map, near) || pillars.Contains(near))))
            {
                continue;
            }
            pillars.Add(cell);
        }
        return pillars;
    }

    private static List<IntVec3> DividerCells(Map map, Room room, ThingDef stuff)
    {
        CellRect rect = room.ExtentsClose;
        foreach (int column in Enumerable.Range(rect.minX + 1, Math.Max(0, rect.Width - 2)).OrderBy(x => Math.Abs(x - rect.CenterCell.x)))
        {
            List<IntVec3> cells = Enumerable.Range(rect.minZ, rect.Height).Select(z => new IntVec3(column, 0, z)).ToList();
            if (new[] { new IntVec3(column, 0, rect.minZ - 1), new IntVec3(column, 0, rect.maxZ + 1) }.Any(end => end.InBounds(map) && end.GetDoor(map) != null)
                || !cells.All(cell => cell.InBounds(map) && room.ContainsCell(cell) && cell.GetEdifice(map) == null && !BuildPlanner.HasConstruction(map, cell)
                    && BuildService.Placeable(map, ThingDefOf.Wall, cell, Rot4.North, stuff)))
            {
                continue;
            }
            return cells;
        }
        return new List<IntVec3>();
    }

    private static bool Split(Map map, RenovationProposal proposal, ThingDef stuff, ColonyMindComponent state, int now, int pawnId)
    {
        var first = new IntVec3(proposal.Cells[0].X, 0, proposal.Cells[0].Z);
        if (!first.InBounds(map) || first.GetRoom(map) is not Room room)
        {
            return false;
        }
        List<IntVec3> divider = DividerCells(map, room, stuff);
        if (ClimatePreparedness.Divides(map, room, divider))
        {
            state.Skip(SplitBarracks, "splits_heat", now);
            return false;
        }
        int middle = room.ExtentsClose.CenterCell.z;
        IntVec3 door = divider.Where(cell => cell.GetFirstItem(map) == null && (cell + IntVec3.East).Standable(map) && (cell + IntVec3.West).Standable(map))
            .OrderBy(cell => Math.Abs(cell.z - middle)).FirstOrDefault(IntVec3.Invalid);
        if (!door.IsValid || BuildService.Place(state, ThingDefOf.Door, stuff, door, Rot4.North, SplitBarracks, pawnId, now) == null)
        {
            return false;
        }
        int placed = 1;
        foreach (IntVec3 cell in divider)
        {
            if (cell != door && BuildService.Place(state, ThingDefOf.Wall, stuff, cell, Rot4.North, SplitBarracks, pawnId, now) != null)
            {
                placed++;
            }
        }
        return placed > 1;
    }

    private static bool Grow(Map map, RenovationProposal proposal, ThingDef stuff, ColonyMindComponent state, int now, int pawnId)
    {
        Room room = map.regionGrid.AllRooms.FirstOrDefault(candidate => candidate.ID == proposal.TargetId);
        if (room == null)
        {
            return false;
        }
        (string side, List<IntVec3> strip) = Growth(map, room);
        CellRect e = room.ExtentsClose;
        Rot4 dir = Sides.FirstOrDefault(entry => entry.name == side).rot;
        int width = dir == Rot4.North || dir == Rot4.South ? e.Width : e.Height;
        int depth = side == null ? 0 : strip.Count / Math.Max(1, width);
        if (depth < 2)
        {
            return false;
        }
        IntVec3 At(int along, int across) => dir == Rot4.North ? new IntVec3(e.minX + across, 0, e.maxZ + 1 + along)
            : dir == Rot4.South ? new IntVec3(e.minX + across, 0, e.minZ - 1 - along)
            : dir == Rot4.East ? new IntVec3(e.maxX + 1 + along, 0, e.minZ + across)
            : new IntVec3(e.minX - 1 - along, 0, e.minZ + across);
        IntVec3 door = At(depth, width / 2);
        var ring = new List<IntVec3>();
        for (int across = 0; across < width; across++)
        {
            if (across != width / 2)
            {
                ring.Add(At(depth, across));
            }
        }
        for (int along = 1; along <= depth; along++)
        {
            ring.Add(At(along, -1));
            ring.Add(At(along, width));
        }
        bool Standing(IntVec3 cell) => cell.InBounds(map) && cell.GetEdifice(map)?.def.passability == Traversability.Impassable;
        if (ring.Any(cell => !Standing(cell) && !Wallable(map, cell, stuff)) || BuildService.Place(state, ThingDefOf.Door, stuff, door, Rot4.North, EnlargeRoom, pawnId, now) == null)
        {
            return false;
        }
        int placed = 1 + ring.Where(cell => !Standing(cell)).Count(cell => BuildService.Place(state, ThingDefOf.Wall, stuff, cell, Rot4.North, EnlargeRoom, pawnId, now) != null);
        Pending(map).Add(new Enlargement(door, ring, Enumerable.Range(0, width).Select(across => At(0, across)).ToList(), room.ExtentsClose));
        return placed > 0;
    }

    private sealed class Enlargement
    {
        internal readonly IntVec3 Door;
        internal readonly List<IntVec3> Ring;
        internal readonly List<IntVec3> Shared;
        internal readonly CellRect Room;

        internal Enlargement(IntVec3 door, List<IntVec3> ring, List<IntVec3> shared, CellRect room)
        {
            Door = door;
            Ring = ring;
            Shared = shared;
            Room = room;
        }
    }

    private static readonly Dictionary<Map, List<Enlargement>> enlargements = new();

    static Renovation() => GameReset.Register(enlargements.Clear);

    private static List<Enlargement> Pending(Map map)
    {
        foreach (Map gone in enlargements.Keys.Where(key => key.Disposed || Find.Maps?.Contains(key) != true).ToList())
        {
            enlargements.Remove(gone);
        }
        if (!enlargements.TryGetValue(map, out List<Enlargement> list))
        {
            enlargements[map] = list = new List<Enlargement>();
        }
        return list;
    }

    private static int OpenEnlargements(Map map)
    {
        int opened = 0;
        ColonyMindComponent state = ColonyMindComponent.For(map);
        List<Enlargement> pending = Pending(map);
        foreach (Enlargement growth in pending.ToList())
        {
            List<IntVec3> ring = growth.Ring.Append(growth.Door).ToList();
            bool Standing(IntVec3 cell) => cell.InBounds(map) && cell.GetEdifice(map) is Building building && building is not Frame && building.Faction == Faction.OfPlayer;
            if (!ring.All(cell => Standing(cell) || BuildPlanner.HasConstruction(map, cell)))
            {
                pending.Remove(growth);
                continue;
            }
            if (!ring.All(Standing))
            {
                continue;
            }
            List<Building> walls = growth.Shared.Select(cell => cell.GetEdifice(map)).Where(shared => shared != null && shared is not Building_Door
                && shared.Faction == Faction.OfPlayer && shared.DeconstructibleBy(Faction.OfPlayer).Accepted && map.designationManager.DesignationOn(shared, DesignationDefOf.Deconstruct) == null).ToList();
            if (ClimatePreparedness.Opens(map, walls.Select(wall => wall.Position).ToList()))
            {
                RoofExtension(map, growth);
                continue;
            }
            pending.Remove(growth);
            foreach (Building shared in walls)
            {
                map.designationManager.AddDesignation(new Designation(shared, DesignationDefOf.Deconstruct));
                opened++;
            }
            PlannedRoom planned = state?.rooms.FirstOrDefault(room => room.rect.ContractedBy(1) == growth.Room);
            if (planned != null)
            {
                CellRect grown = CellRect.FromLimits(Math.Min(planned.rect.minX, ring.Min(cell => cell.x)), Math.Min(planned.rect.minZ, ring.Min(cell => cell.z)),
                    Math.Max(planned.rect.maxX, ring.Max(cell => cell.x)), Math.Max(planned.rect.maxZ, ring.Max(cell => cell.z)));
                if (!grown.EdgeCells.Contains(planned.door))
                {
                    planned.door = growth.Door;
                }
                planned.rect = grown;
            }
        }
        return opened;
    }

    private static void RoofExtension(Map map, Enlargement growth)
    {
        foreach (IntVec3 wall in growth.Shared)
        {
            foreach (IntVec3 cell in GenAdj.CardinalDirections.Select(step => wall + step).Where(cell => cell.InBounds(map) && !growth.Room.Contains(cell)))
            {
                Room room = cell.GetRoom(map);
                if (room == null || room.TouchesMapEdge || room.IsDoorway)
                {
                    continue;
                }
                foreach (IntVec3 inside in room.Cells.Where(inside => Roofable(map, inside)))
                {
                    map.areaManager.BuildRoof[inside] = true;
                }
            }
        }
    }

    private static bool Decorate(Map map, RenovationProposal proposal, List<IntVec3> cells, ColonyMindComponent state, int now, int pawnId)
    {
        ThingDef piece = proposal.Piece == null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(proposal.Piece);
        ThingDef stuff = proposal.Stuff == null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(proposal.Stuff);
        if (piece == null || piece.MadeFromStuff && stuff == null)
        {
            return false;
        }
        HashSet<IntVec3> interaction = SiteSearch.InteractionCells(map, refresh: true);
        foreach (IntVec3 cell in cells)
        {
            if (DecorCell(map, cell, interaction) && BuildService.Place(state, piece, stuff, cell, piece.defaultPlacingRot, DecorateRoom, pawnId, now) != null)
            {
                return true;
            }
        }
        return false;
    }

    private static bool DecorCell(Map map, IntVec3 cell, HashSet<IntVec3> interaction)
    {
        return cell.InBounds(map) && cell.GetEdifice(map) == null && cell.Standable(map) && cell.GetFirstItem(map) == null
            && !interaction.Contains(cell) && !map.thingGrid.ThingsAt(cell).Any(thing => thing is Blueprint || thing is Frame)
            && !GenAdj.CardinalDirections.Select(step => cell + step).Any(next => next.InBounds(map)
                && next.GetThingList(map).Any(thing => (thing.def.entityDefToBuild as ThingDef ?? thing.def).IsDoor));
    }

    private static (ThingDef piece, ThingDef stuff) Decor(Map map)
    {
        ThingDef bestPiece = null;
        ThingDef bestStuff = null;
        float best = 0f;
        List<ThingDef> held = map.resourceCounter.AllCountedAmounts.Where(entry => entry.Key.IsStuff && entry.Value > 0).Select(entry => entry.Key)
            .OrderBy(def => def.defName, StringComparer.Ordinal).ToList();
        foreach (ThingDef def in DefDatabase<ThingDef>.AllDefsListForReading)
        {
            if (def.category != ThingCategory.Building || !def.BuildableByPlayer || def.size != IntVec2.One || !def.IsResearchFinished
                || def.passability == Traversability.Impassable || def.hasInteractionCell || def.IsBed || def.IsDoor || def.blueprintDef == null)
            {
                continue;
            }
            foreach (ThingDef stuff in def.MadeFromStuff ? held.Where(candidate => candidate.stuffProps.CanMake(def)) : new ThingDef[] { null })
            {
                if (!def.CostListAdjusted(stuff, false).All(cost => cost.thingDef != null && MapStock.Count(map, cost.thingDef) >= cost.count))
                {
                    continue;
                }
                float beauty = def.GetStatValueAbstract(StatDefOf.Beauty, stuff);
                if (beauty > best || beauty == best && bestPiece != null && string.CompareOrdinal(def.defName, bestPiece.defName) < 0)
                {
                    best = beauty;
                    bestPiece = def;
                    bestStuff = stuff;
                }
            }
        }
        return (bestPiece, bestStuff);
    }

    public static List<RenovationProposal> Rank(IEnumerable<RenovationProposal> proposals)
    {
        return proposals
            .OrderByDescending(proposal => proposal.PerEffort)
            .ThenByDescending(proposal => proposal.Benefit)
            .ThenBy(proposal => proposal.Kind, StringComparer.Ordinal)
            .ThenBy(proposal => proposal.TargetId)
            .ToList();
    }

    private static IEnumerable<RenovationProposal> StorageProposals(Map map)
    {
        StorageSpec spec = RoomSpecs.Storage;
        WorkSpec work = RoomSpecs.Work;
        ThingDef stuff = WallStuff(map);
        foreach (SlotGroup group in map.haulDestinationManager.AllGroupsListInPriorityOrder.ToList())
        {
            ISlotGroupParent parent = group.parent;
            if (parent is Thing owner && owner.Faction != Faction.OfPlayer)
            {
                continue;
            }
            (string kind, int id, string role, string label) = Target(parent);
            List<IntVec3> cells = group.CellsList;
            if (kind == null || cells.Count == 0)
            {
                continue;
            }
            var unroofedCells = cells.Where(cell => !map.roofGrid.Roofed(cell)).ToList();
            var stored = new HashSet<Thing>();
            foreach (IntVec3 cell in cells)
            {
                foreach (Thing thing in cell.GetThingList(map))
                {
                    if (thing.def.EverStorable(false))
                    {
                        stored.Add(thing);
                    }
                }
            }
            float storedValue = 0f;
            int deterioratingStacks = 0;
            var deteriorating = new Dictionary<ThingDef, float>();
            foreach (Thing thing in stored)
            {
                bool roofed = map.roofGrid.Roofed(thing.Position);
                Room room = thing.GetRoom();
                bool outdoors = room == null || room.UsesOutdoorTemperature;
                if (!thing.def.deteriorateFromEnvironmentalEffects || (roofed && !outdoors))
                {
                    continue;
                }
                if (SteadyEnvironmentEffects.FinalDeteriorationRate(thing, roofed, outdoors, thing.Position.GetTerrain(map)) <= 0f)
                {
                    continue;
                }
                deterioratingStacks++;
                float value = thing.MarketValue * thing.stackCount;
                storedValue += value;
                deteriorating[thing.def] = deteriorating.GetValueOrDefault(thing.def) + value;
            }
            if ((float)unroofedCells.Count / cells.Count < spec.UnroofedShare || storedValue < spec.MinDeterioratingValue)
            {
                continue;
            }
            List<IntVec3> roofable = unroofedCells.Where(cell => Roofable(map, cell)).ToList();
            var walls = new List<IntVec3>();
            if (roofable.Count == 0)
            {
                continue;
            }
            var materials = new List<RenovationMaterial>();
            AddCost(materials, ThingDefOf.Wall, stuff, walls.Count);
            string names = string.Join(", ", deteriorating.OrderByDescending(pair => pair.Value).Take(3).Select(pair => $"{pair.Key.label} {pair.Value:0}"));
            yield return new RenovationProposal
            {
                Kind = RoofStorage,
                TargetKind = kind,
                TargetId = id,
                TargetRole = role,
                TargetLabel = label,
                Reason = $"{unroofedCells.Count} of {cells.Count} cells unroofed, {deterioratingStacks} stacks worth {storedValue:0} deteriorate ({names}), {roofable.Count} roofable and {walls.Count} need a support wall",
                Cells = roofable.Select(ToCell).ToList(),
                Walls = walls.Select(ToCell).ToList(),
                Materials = materials,
                EffortTicks = roofable.Count * work.RoofCell + walls.Count * Work(ThingDefOf.Wall, stuff),
                Benefit = storedValue,
                Unsupported = walls.Count,
            };
        }
    }

    private static IEnumerable<RenovationProposal> RoomProposals(Map map, ColonyNeeds needs)
    {
        WorkSpec work = RoomSpecs.Work;
        ThingDef stuff = WallStuff(map);
        (ThingDef piece, ThingDef pieceStuff) = Decor(map);
        HashSet<IntVec3> interaction = SiteSearch.InteractionCells(map);
        foreach (Room room in map.regionGrid.AllRooms.ToList())
        {
            if (!room.ProperRoom || room.Role == null || room.Role == RoomRoleDefOf.None || room.Cells.EnumerableNullOrEmpty())
            {
                continue;
            }
            RoomSpec spec = RoomSpecs.For(room.Role.defName);
            if (spec == null)
            {
                continue;
            }
            List<IntVec3> cells = room.Cells.ToList();
            var unroofedCells = new List<IntVec3>();
            var filth = new List<Filth>();
            var beds = new HashSet<Building_Bed>();
            var residents = new HashSet<Pawn>();
            var free = new List<IntVec3>();
            foreach (IntVec3 cell in cells)
            {
                if (!map.roofGrid.Roofed(cell))
                {
                    unroofedCells.Add(cell);
                }
                List<Thing> things = cell.GetThingList(map);
                foreach (Thing thing in things)
                {
                    if (thing is Filth dirty)
                    {
                        filth.Add(dirty);
                    }
                    if (thing is Building_Bed bed && bed.def.building.bed_humanlike && !bed.Medical && !bed.ForPrisoners)
                    {
                        beds.Add(bed);
                    }
                }
                if (DecorCell(map, cell, interaction))
                {
                    free.Add(cell);
                }
            }
            int bedSlots = 0;
            foreach (Building_Bed bed in beds)
            {
                bedSlots += bed.SleepingSlotsCount;
                foreach (Pawn owner in bed.OwnersForReading)
                {
                    if (owner.Faction == Faction.OfPlayer)
                    {
                        residents.Add(owner);
                    }
                }
            }
            var gaps = new List<IntVec3>();
            var damaged = new List<IntVec3>();
            var border = new HashSet<IntVec3>();
            foreach (IntVec3 cell in cells)
            {
                foreach (IntVec3 step in GenAdj.CardinalDirections)
                {
                    IntVec3 next = cell + step;
                    if (!next.InBounds(map) || room.ContainsCell(next) || !border.Add(next))
                    {
                        continue;
                    }
                    Building edifice = next.GetEdifice(map);
                    if (edifice != null)
                    {
                        if (edifice.HitPoints < edifice.MaxHitPoints)
                        {
                            damaged.Add(next);
                        }
                        continue;
                    }
                    if (next.GetThingList(map).Any(thing => thing is Blueprint || thing is Frame))
                    {
                        continue;
                    }
                    gaps.Add(next);
                }
            }
            float wallWork = Work(ThingDefOf.Wall, stuff);
            float occupants = Math.Max(1f, residents.Count);
            float space = room.GetStat(RoomStatDefOf.Space);
            float impressiveness = room.GetStat(RoomStatDefOf.Impressiveness);
            float beauty = room.GetStat(RoomStatDefOf.Beauty);
            float cleanliness = room.GetStat(RoomStatDefOf.Cleanliness);
            int neededSlots = residents.Count == 0 ? 0 : Math.Max(residents.Count, Mathf.CeilToInt((float)residents.Count / Math.Max(1, spec.ResidentsPerBed)));
            int missingBeds = Math.Max(0, neededSlots - bedSlots);
            (float low, float high) = Comfortable(room, residents);
            bool uncomfortable = residents.Count > 0 && (room.Temperature < low || room.Temperature > high);
            string temperature = residents.Count == 0 ? "" : $", indoors {room.Temperature:0.#} C against {low:0.#} to {high:0.#} C";
            List<IntVec3> roofable = unroofedCells.Where(cell => Roofable(map, cell)).ToList();
            List<IntVec3> walls = gaps.Where(cell => Wallable(map, cell, stuff))
                .Concat(Pillars(map, unroofedCells.Where(cell => !RoofCollapseUtility.WithinRangeOfRoofHolder(cell, map) && !map.areaManager.NoRoof[cell]).ToList(), stuff))
                .Distinct().ToList();
            List<IntVec3> repairs = damaged.Where(cell => Outside(map, cell)).ToList();
            if (roofable.Count > 0 || walls.Count > 0 || repairs.Count > 0)
            {
                float damage = repairs.Sum(cell =>
                {
                    Building edifice = cell.GetEdifice(map);
                    return edifice == null ? 0f : wallWork * (1f - (float)edifice.HitPoints / edifice.MaxHitPoints);
                });
                var materials = new List<RenovationMaterial>();
                AddCost(materials, ThingDefOf.Wall, stuff, walls.Count);
                yield return new RenovationProposal
                {
                    Kind = RoofRoom,
                    TargetKind = "room",
                    TargetId = room.ID,
                    TargetRole = room.Role.defName,
                    TargetLabel = room.GetRoomRoleLabel(),
                    Reason = $"{unroofedCells.Count} of {cells.Count} cells unroofed ({roofable.Count} to roof), {walls.Count} walls to place, {repairs.Count} damaged outside the home area, {residents.Count} residents{temperature}{(uncomfortable ? " outside their range" : "")}",
                    Cells = roofable.Concat(repairs).Select(ToCell).ToList(),
                    Walls = walls.Select(ToCell).ToList(),
                    Materials = materials,
                    EffortTicks = roofable.Count * work.RoofCell + walls.Count * wallWork + damage,
                    Benefit = occupants,
                    Unsupported = walls.Count,
                };
            }
            bool cramped = space < spec.SpaceMin;
            (string side, List<IntVec3> strip) = Growth(map, room);
            if ((cramped || missingBeds > 0) && side != null && !Pending(map).Any(growth => growth.Room == room.ExtentsClose))
            {
                CellRect extents = room.ExtentsClose;
                int width = side is "north" or "south" ? extents.Width : extents.Height;
                int depth = strip.Count / Math.Max(1, width);
                var materials = new List<RenovationMaterial>();
                AddCost(materials, ThingDefOf.Wall, stuff, 2 * depth + width);
                yield return new RenovationProposal
                {
                    Kind = EnlargeRoom,
                    TargetKind = "room",
                    TargetId = room.ID,
                    TargetRole = room.Role.defName,
                    TargetLabel = room.GetRoomRoleLabel(),
                    Reason = $"space {space:0} ({Stage(RoomStatDefOf.Space, space)}) under {spec.Space}, {residents.Count} residents for {bedSlots} bed slots, {strip.Count} free cells to the {side}",
                    Cells = strip.Select(ToCell).ToList(),
                    Materials = materials,
                    EffortTicks = (2 * depth + width) * wallWork + strip.Count * work.RoofCell,
                    Benefit = occupants,
                };
            }
            if (room.Role == RoomRoleDefOf.Barracks && spec.SplitResidents > 0 && residents.Count > spec.SplitResidents && DividerCells(map, room, stuff).Count > 1)
            {
                CellRect extents = room.ExtentsClose;
                var materials = new List<RenovationMaterial>();
                AddCost(materials, ThingDefOf.Wall, stuff, extents.Height);
                AddCost(materials, ThingDefOf.Door, stuff, 1);
                yield return new RenovationProposal
                {
                    Kind = SplitBarracks,
                    TargetKind = "room",
                    TargetId = room.ID,
                    TargetRole = room.Role.defName,
                    TargetLabel = room.GetRoomRoleLabel(),
                    Reason = $"{residents.Count} colonists share one barracks over {spec.SplitResidents}; a divider wall and a door split it",
                    Cells = cells.Select(ToCell).ToList(),
                    Materials = materials,
                    EffortTicks = extents.Height * wallWork + Work(ThingDefOf.Door, stuff),
                    Benefit = residents.Count,
                };
            }
            List<IntVec3> mess = filth.Select(dirty => dirty.Position).Distinct().Where(cell => Outside(map, cell)).ToList();
            if (cleanliness < spec.CleanMin && mess.Count > 0)
            {
                yield return new RenovationProposal
                {
                    Kind = CleanRoom,
                    TargetKind = "room",
                    TargetId = room.ID,
                    TargetRole = room.Role.defName,
                    TargetLabel = room.GetRoomRoleLabel(),
                    Reason = $"cleanliness {cleanliness:0.00} ({Stage(RoomStatDefOf.Cleanliness, cleanliness)}) under {spec.Cleanliness}, {filth.Count} filth, {mess.Count} cells outside the home area",
                    Cells = mess.Select(ToCell).ToList(),
                    EffortTicks = filth.Where(dirty => mess.Contains(dirty.Position)).Sum(dirty => dirty.def.filth.cleaningWorkToReduceThickness * dirty.thickness),
                    Benefit = occupants,
                };
            }
            RenovationProposal floor = RoomFlooring.Propose(map, room, ColonyMindComponent.For(map), needs);
            if (floor != null)
            {
                yield return floor;
            }
            else if ((beauty < spec.BeautyMin || impressiveness < spec.ImpressMin) && piece != null && free.Count > 0)
            {
                var materials = new List<RenovationMaterial>();
                AddCost(materials, piece, pieceStuff, 1);
                yield return new RenovationProposal
                {
                    Kind = DecorateRoom,
                    TargetKind = "room",
                    TargetId = room.ID,
                    TargetRole = room.Role.defName,
                    TargetLabel = room.GetRoomRoleLabel(),
                    Reason = $"beauty {beauty:0.0} ({Stage(RoomStatDefOf.Beauty, beauty)}) under {spec.Beauty}, impressiveness {impressiveness:0} ({Stage(RoomStatDefOf.Impressiveness, impressiveness)}) under {spec.Impressiveness}, {free.Count} free cells for a {piece.label}",
                    Cells = free.Select(ToCell).ToList(),
                    Piece = piece.defName,
                    Stuff = pieceStuff?.defName,
                    Materials = materials,
                    EffortTicks = work.DecoratePiece,
                    Benefit = occupants,
                };
            }
        }
    }

    private static string Stage(RoomStatDef stat, float score)
    {
        return stat.GetScoreStage(score)?.label ?? "-";
    }

    private static (float low, float high) Comfortable(Room room, HashSet<Pawn> residents)
    {
        float low = float.MaxValue;
        float high = float.MinValue;
        foreach (Pawn resident in residents)
        {
            FloatRange range = resident.ComfortableTemperatureRange();
            low = Mathf.Min(low, range.min);
            high = Mathf.Max(high, range.max);
        }
        return (low, high);
    }

    private static (string side, List<IntVec3> cells) Growth(Map map, Room room)
    {
        CellRect extents = room.ExtentsClose;
        (string side, List<IntVec3> cells) best = (null, new List<IntVec3>());
        foreach ((string name, Rot4 side) in Sides)
        {
            var strip = new List<IntVec3>();
            int limit = side == Rot4.North || side == Rot4.South ? extents.Height : extents.Width;
            for (int step = 1; step <= limit; step++)
            {
                var row = new List<IntVec3>();
                if (side == Rot4.North || side == Rot4.South)
                {
                    int z = side == Rot4.North ? extents.maxZ + 1 + step : extents.minZ - 1 - step;
                    for (int x = extents.minX; x <= extents.maxX; x++)
                    {
                        row.Add(new IntVec3(x, 0, z));
                    }
                }
                else
                {
                    int x = side == Rot4.East ? extents.maxX + 1 + step : extents.minX - 1 - step;
                    for (int z = extents.minZ; z <= extents.maxZ; z++)
                    {
                        row.Add(new IntVec3(x, 0, z));
                    }
                }
                if (!row.All(cell => GrowthCell(map, cell)))
                {
                    break;
                }
                strip.AddRange(row);
            }
            if (strip.Count > best.cells.Count)
            {
                best = (name, strip);
            }
        }
        return best;
    }

    private static bool GrowthCell(Map map, IntVec3 cell)
    {
        if (!cell.InBounds(map) || cell.Fogged(map) || cell.InNoBuildEdgeArea(map) || !cell.Standable(map) || cell.GetTerrain(map).IsWater)
        {
            return false;
        }
        if (cell.GetEdifice(map) != null || map.zoneManager.ZoneAt(cell) != null)
        {
            return false;
        }
        if (cell.GetThingList(map).Any(thing => thing is Blueprint || thing is Frame || thing.def.category == ThingCategory.Item))
        {
            return false;
        }
        Room room = cell.GetRoom(map);
        return room == null || room.PsychologicallyOutdoors;
    }

    private static ThingDef WallStuff(Map map)
    {
        ThingDef best = null;
        int bestRank = StuffOrder.Length;
        int bestCount = 0;
        foreach (ThingDef def in DefDatabase<ThingDef>.AllDefsListForReading)
        {
            if (!def.IsStuff || !def.CountAsResource || !def.stuffProps.CanMake(ThingDefOf.Wall) || !def.stuffProps.CanMake(ThingDefOf.Door))
            {
                continue;
            }
            int rank = Array.FindIndex(StuffOrder, name => def.stuffProps.categories.Any(category => category.defName == name));
            rank = rank < 0 ? StuffOrder.Length : rank;
            int count = MapStock.Count(map, def);
            if (count <= 0 || rank > bestRank || (rank == bestRank && count <= bestCount))
            {
                continue;
            }
            best = def;
            bestRank = rank;
            bestCount = count;
        }
        return best ?? ThingDefOf.WoodLog;
    }

    private static float Work(ThingDef def, ThingDef stuff)
    {
        return def.GetStatValueAbstract(StatDefOf.WorkToBuild, stuff);
    }

    private static void AddCost(List<RenovationMaterial> materials, ThingDef def, ThingDef stuff, int count)
    {
        if (count <= 0)
        {
            return;
        }
        foreach (ThingDefCountClass cost in def.CostListAdjusted(stuff, false))
        {
            RenovationMaterial existing = materials.FirstOrDefault(material => material.Def == cost.thingDef.defName);
            if (existing != null)
            {
                existing.Count += cost.count * count;
                continue;
            }
            materials.Add(new RenovationMaterial { Def = cost.thingDef.defName, Count = cost.count * count });
        }
    }

    private static (string kind, int id, string role, string label) Target(ISlotGroupParent parent)
    {
        if (parent is Zone zone)
        {
            return ("zone", zone.ID, zone.GetType().Name, zone.label);
        }
        if (parent is Thing thing)
        {
            return ("building", thing.thingIDNumber, thing.def.defName, thing.LabelShort);
        }
        return (null, -1, null, null);
    }

    private static RenovationCell ToCell(IntVec3 cell)
    {
        return new RenovationCell(cell.x, cell.z);
    }
}
