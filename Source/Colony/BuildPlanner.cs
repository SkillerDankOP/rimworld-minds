using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using WaylithMinds.Minds;

namespace WaylithMinds.Colony;

internal static class BuildPlanner
{
    internal const string Barracks = "barracks";
    internal const string WishRoom = "room";
    internal const string Growing = "growing";
    internal const string StockpileKind = "stockpile";
    internal const string DumpKind = "dump";

    internal static readonly string[] WishTargets = { "bed", "room", "stockpile", "growing", "wall", "door", "table", "chair", "stove" };


    private const float GrowingDayFraction = 0.55f;

    internal static IntVec3 Anchor(Map map)
    {
        IntVec3 anchor = CombatState.For(map)?.PlayerSafePoint() ?? IntVec3.Invalid;
        return anchor.IsValid && anchor.InBounds(map) ? anchor : map.Center;
    }

    internal static int PlaceStockpile(Map map, IntVec3 anchor, ColonyMindComponent state, int now, int pawnId)
    {
        int size = PlannerWeights.Build.StockpileSize;
        anchor = SitePlan.Core(map);
        float Travel(CellRect candidate) => SitePlan.StorageRank(map, candidate.CenterCell);
        if (!TryFindBestRect(map, anchor, size, size, PlannerWeights.Build.SearchRadius, c => StockpileCell(map, c, state),
                rect => rect.Cells.Any(cell => RoofCollapseUtility.WithinRangeOfRoofHolder(cell, map)), Travel, out CellRect rect)
            && !TryFindBestRect(map, anchor, size, size, PlannerWeights.Build.SearchRadius, c => StockpileCell(map, c, state), null, Travel, out rect))
        {
            return 0;
        }
        var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(zone);
        foreach (IntVec3 cell in rect)
        {
            zone.AddCell(cell);
        }
        state.Record(StockpileKind, null, null, rect.CenterCell, Rot4.North, now, zone.ID, pawnId);
        return zone.CellCount;
    }

    internal static bool HasDump(Map map, ColonyMindComponent state)
    {
        var zones = new HashSet<int>(map.zoneManager.AllZones.Select(zone => zone.ID));
        return state.placements.Any(placement => placement.kind == DumpKind && zones.Contains(placement.zoneId));
    }

    internal static int PlaceDump(Map map, IntVec3 anchor, ColonyMindComponent state, int now, int pawnId)
    {
        BuildWeights weights = PlannerWeights.Build;
        float away = weights.DumpDistance;
        anchor = SitePlan.Core(map);
        bool Far(CellRect rect) => rect.Cells.All(cell => !cell.InHorDistOf(anchor, away) && !SitePlan.Growth(map, cell) && state.rooms.All(room => room.rect.ClosestCellTo(cell).DistanceTo(cell) >= away));
        if (!TryFindNearestRect(map, anchor, weights.DumpSize, weights.DumpSize, weights.RoomSearchRadius, c => StockpileCell(map, c, state), Far, out CellRect rect))
        {
            return 0;
        }
        var zone = new Zone_Stockpile(StorageSettingsPreset.CorpseStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(zone);
        zone.settings.filter.SetDisallowAll();
        zone.settings.filter.SetAllow(ThingCategoryDefOf.CorpsesHumanlike, true);
        foreach (IntVec3 cell in rect)
        {
            zone.AddCell(cell);
        }
        state.Record(DumpKind, null, null, rect.CenterCell, Rot4.North, now, zone.ID, pawnId);
        return zone.CellCount;
    }

    internal static bool FreeBedSlot(Map map, ColonyMindComponent state)
    {
        return state.rooms.Where(room => room.role == Barracks).Any(room => room.bedSlots.Any(slot => SlotFree(map, slot, room.bedRot)));
    }


    internal static (int beds, PlannedRoom barracks) Shelter(Map map, IntVec3 anchor, ColonyNeeds needs, ColonyMindComponent state, int now, int pawnId)
    {
        int wanted = needs.BedsNeeded;
        if (wanted <= 0)
        {
            return (0, null);
        }
        int placed = 0;
        foreach (PlannedRoom planned in state.rooms.Where(room => room.role == Barracks))
        {
            foreach (IntVec3 slot in planned.bedSlots)
            {
                if (placed >= wanted || !SlotFree(map, slot, planned.bedRot))
                {
                    continue;
                }
                (ThingDef bed, ThingDef bedStuff) = BedFor(map, needs);
                if (bed != null && TryPlace(map, bed, slot, planned.bedRot, bedStuff, "bed", state, now, pawnId))
                {
                    placed++;
                }
            }
        }
        if (placed >= wanted)
        {
            return (placed, null);
        }
        PlannedRoom barracks = RoomPlanner.PlanRoom(map, anchor, needs, Barracks, state, now, pawnId, wanted - placed);
        return (placed + (barracks?.bedSlots.Count ?? 0), barracks);
    }

    private static (ThingDef bed, ThingDef stuff) BedFor(Map map, ColonyNeeds needs)
    {
        foreach (ThingDef bed in RoomPlanner.Beds(false).Where(def => def.IsResearchFinished && def.size == ThingDefOf.Bed.size))
        {
            ThingDef stuff = bed.MadeFromStuff
                ? new[] { ThingDefOf.WoodLog, ThingDefOf.Steel, needs.StoneStuff }.FirstOrDefault(s => s?.stuffProps != null && s.stuffProps.CanMake(bed) && Affordable(needs, bed, s))
                : null;
            if (!bed.MadeFromStuff ? Affordable(needs, bed, null) : stuff != null)
            {
                return (bed, stuff);
            }
        }
        ThingDef wanted = RoomPlanner.Beds(false).FirstOrDefault(def => def.IsResearchFinished && def.size == ThingDefOf.Bed.size);
        foreach (ThingDefCountClass cost in wanted?.CostList?.Where(c => needs.Available(c.thingDef) < c.count) ?? Enumerable.Empty<ThingDefCountClass>())
        {
            Acquisition.Want(map, new[] { cost.thingDef }, cost.count - Math.Max(0, needs.Available(cost.thingDef)), "bed:" + wanted.defName);
        }
        return (null, null);
    }

    internal static PlannedRoom PlanEnclosure(Map map, IntVec3 anchor, int width, int height, ThingDef stuff, string role, ColonyMindComponent state, int now, int pawnId,
        out int placedWalls, out bool placedDoor, bool roomSite = false, Func<CellRect, IntVec3, bool> accepts = null)
    {
        placedWalls = 0;
        placedDoor = false;
        CellRect rect;
        IntVec3 door;
        if (stuff == null || (SitePlan.Enabled ? !SitePlan.RoomSite(map, state, role, width, height, stuff, accepts, out rect, out door)
                : !LegacySite(map, anchor, width, height, stuff, state, roomSite, accepts, out rect, out door)))
        {
            return null;
        }
        Rot4 inward = Rot4.FromIntVec3(SitePlan.Inward(rect, door) - door);
        var planned = new PlannedRoom { role = role, rect = rect, door = door, bedRot = inward, tick = now, pawnId = pawnId };
        placedDoor = TryPlace(map, ThingDefOf.Door, door, Rot4.North, stuff, "door", state, now, pawnId);
        if (!placedDoor)
        {
            return null;
        }
        state.rooms.Add(planned);
        foreach (IntVec3 cell in rect.ContractedBy(1).Cells.Where(cell => SitePlan.Rock(map, cell) && map.designationManager.DesignationAt(cell, DesignationDefOf.Mine) == null))
        {
            map.designationManager.AddDesignation(new Designation(cell, DesignationDefOf.Mine));
            state.Record("carve", cell.GetEdifice(map).def, null, cell, Rot4.North, now, -1, pawnId);
        }
        placedWalls = rect.EdgeCells.Count(cell => cell != door && !SitePlan.HasWall(map, cell) && TryPlace(map, ThingDefOf.Wall, cell, Rot4.North, stuff, "wall", state, now, pawnId));
        return planned;
    }

    internal static float CropDays(ThingDef plant, float fertility)
    {
        float factor = Mathf.Max(0.2f, PlantUtility.GrowthRateFactorFor_Fertility(plant, fertility));
        return plant.plant.growDays / GrowingDayFraction / factor;
    }

    internal static IEnumerable<ThingDef> FoodCrops(Map map, bool indoors = false)
    {
        return DefDatabase<ThingDef>.AllDefsListForReading.Where(def => def.plant != null && def.plant.purpose == PlantPurpose.Food && def.plant.harvestedThingDef?.ingestible?.HumanEdible == true
            && ColonyNeeds.IsFood(def.plant.harvestedThingDef) && (indoors || !def.plant.cavePlant) && Sowable(def, map));
    }

    internal static List<ThingDef> LockedCrops(Map map)
    {
        return CropDefs().Where(def => def.plant.sowTags.Contains("Ground") && Sowing.Gated(def, map)).ToList();
    }

    private static IEnumerable<ThingDef> CropDefs()
    {
        return DefDatabase<ThingDef>.AllDefsListForReading.Where(def => def.plant != null && def.plant.purpose == PlantPurpose.Food && def.plant.harvestedThingDef?.ingestible?.HumanEdible == true
            && ColonyNeeds.IsFood(def.plant.harvestedThingDef));
    }

    internal static float GrowthFloor(Map map)
    {
        return FoodCrops(map).Select(def => def.plant.minGrowthTemperature).DefaultIfEmpty(0f).Min();
    }

    internal static ThingDef ChooseCrop(Map map, float daysLeft, float fertility, bool fast, bool indoors = false)
    {
        List<ThingDef> fitting = FoodCrops(map, indoors).Where(def => CropDays(def, fertility) <= daysLeft).ToList();
        if (fitting.Count == 0)
        {
            return null;
        }
        return fast
            ? fitting.OrderBy(def => CropDays(def, fertility)).ThenBy(def => def.defName, StringComparer.Ordinal).First()
            : fitting.OrderByDescending(def => FoodSecurity.Yield(def, 1f, 1f) / CropDays(def, fertility)).ThenBy(def => def.defName, StringComparer.Ordinal).First();
    }

    private static IEnumerable<(PlannedPlacement placement, Zone_Growing zone)> OwnFields(Map map, ColonyMindComponent state)
    {
        foreach (PlannedPlacement placement in state.placements.Where(p => p.kind == Growing && p.zoneId >= 0))
        {
            if (map.zoneManager.AllZones.FirstOrDefault(z => z.ID == placement.zoneId) is Zone_Growing zone)
            {
                yield return (placement, zone);
            }
        }
    }

    internal static bool Restock(Map map, ColonyMindComponent state, Zone_Growing zone, ThingDef faster)
    {
        PlannedPlacement placement = OwnFields(map, state).FirstOrDefault(pair => pair.zone == zone).placement;
        if (placement == null || zone.GetPlantDefToGrow() == faster || !PlantUtility.CanSowOnGrower(faster, zone))
        {
            return false;
        }
        zone.SetPlantDefToGrow(faster);
        placement.def = faster;
        return true;
    }

    internal static Zone_Growing PlaceField(Map map, IntVec3 anchor, ColonyMindComponent state, int now, int pawnId, float daysLeft, ThingDef crop, out bool groundless)
    {
        groundless = !FieldGround(map, anchor, state, crop, out CellRect rect, out float fertility);
        if (groundless)
        {
            state.fieldBlockedTick = now;
            return null;
        }
        ThingDef plant = crop != null && CropDays(crop, fertility) <= daysLeft ? crop : ChooseCrop(map, daysLeft, fertility, false);
        if (plant == null || !PlantUtility.GrowthSeasonNow(map, plant))
        {
            state.fieldBlockedTick = now;
            return null;
        }
        var zone = new Zone_Growing(map.zoneManager);
        map.zoneManager.RegisterZone(zone);
        foreach (IntVec3 cell in rect)
        {
            zone.AddCell(cell);
        }
        if (!PlantUtility.CanSowOnGrower(plant, zone))
        {
            zone.Delete();
            state.fieldBlockedTick = now;
            return null;
        }
        zone.SetPlantDefToGrow(plant);
        state.Record(Growing, plant, null, rect.CenterCell, Rot4.North, now, zone.ID, pawnId);
        return zone;
    }

    private static bool FieldGround(Map map, IntVec3 anchor, ColonyMindComponent state, ThingDef crop, out CellRect rect, out float fertility)
    {
        float least = crop?.plant?.fertilityMin ?? FoodCrops(map).Select(def => def.plant.fertilityMin).DefaultIfEmpty(0.5f).Min();
        BuildWeights weights = PlannerWeights.Build;
        anchor = SitePlan.Core(map);
        return TryFindFertileRect(map, anchor, least, state, weights.GrowingSize, weights.SearchRadius, out rect, out fertility)
            || TryFindFertileRect(map, anchor, least, state, weights.MinFieldSize, weights.FieldSearchRadius, out rect, out fertility);
    }

    internal static string Wish(Map map, IntVec3 anchor, ColonyNeeds needs, string target, ColonyMindComponent state, int now, int pawnId)
    {
        bool placed = target switch
        {
            WishRoom => PlanRoom(map, anchor, needs, state, now, pawnId),
            StockpileKind => PlaceStockpile(map, anchor, state, now, pawnId) > 0,
            Growing => PlaceField(map, anchor, state, now, pawnId, needs.GrowDaysLeft, null, out _) != null,
            "wall" => PlaceWallLine(map, anchor, needs, state, now, pawnId),
            "door" => PlaceExtraDoor(map, anchor, state, now, pawnId),
            _ => PlaceFurniture(map, anchor, needs, target, state, now, pawnId),
        };
        return placed ? ColonyMindComponent.PlanKindLabel(target) : null;
    }

    private static bool PlaceFurniture(Map map, IntVec3 anchor, ColonyNeeds needs, string target, ColonyMindComponent state, int now, int pawnId)
    {
        IEnumerable<ThingDef> options = target switch
        {
            "bed" => RoomPlanner.Beds(false),
            "table" => RoomPlanner.Tables(),
            "chair" => RoomPlanner.Chairs(),
            "stove" => RoomPlanner.CookingBenches(map),
            _ => Enumerable.Empty<ThingDef>(),
        };
        foreach (ThingDef def in options.Where(def => def.IsResearchFinished && Buildable(def)))
        {
            ThingDef stuff = null;
            if (def.MadeFromStuff)
            {
                stuff = new[] { ThingDefOf.WoodLog, ThingDefOf.Steel, needs.StoneStuff }
                    .FirstOrDefault(s => s?.stuffProps != null && s.stuffProps.CanMake(def) && Affordable(needs, def, s));
                if (stuff == null)
                {
                    continue;
                }
            }
            else if (!Affordable(needs, def, null))
            {
                continue;
            }
            string role = target switch { "bed" => Barracks, "stove" => RoomPlanner.Kitchen, _ => RoomPlanner.Dining };
            var piece = new List<RoomPlanner.Piece> { new() { Def = def, Stuff = stuff, Count = 1 } };
            if (SitePlan.Enabled && state.rooms.Where(room => room.role == role && RoomPlanner.Built(map, room)).Any(room => RoomPlanner.AddToRoom(map, room, piece, state, now, pawnId) > 0))
            {
                return true;
            }
            Rot4 rot = def.defaultPlacingRot;
            foreach (IntVec3 cell in SitePlan.OutdoorCells(map, role))
            {
                if (GenAdj.OccupiedRect(cell, rot, def.size).All(c => FurnitureCell(map, c, state)) && TryPlace(map, def, cell, rot, stuff, target, state, now, pawnId))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool PlaceWallLine(Map map, IntVec3 anchor, ColonyNeeds needs, ColonyMindComponent state, int now, int pawnId)
    {
        int length = PlannerWeights.Build.WishWallLength;
        ThingDef stuff = WallStuff(needs, length, 0);
        if (needs.Available(stuff) < length * Cost(ThingDefOf.Wall, stuff)
            || !TryFindNearestRect(map, SitePlan.Core(map), length, 1, PlannerWeights.Build.SearchRadius, c => BuildCell(map, c, stuff, state) && !SitePlan.Growth(map, c), null, out CellRect rect))
        {
            return false;
        }
        return rect.Cells.Count(cell => TryPlace(map, ThingDefOf.Wall, cell, Rot4.North, stuff, "wall", state, now, pawnId)) > 0;
    }

    private static bool PlaceExtraDoor(Map map, IntVec3 anchor, ColonyMindComponent state, int now, int pawnId)
    {
        foreach (PlannedRoom planned in Enumerable.Reverse(state.rooms))
        {
            CellRect rect = planned.rect;
            foreach (IntVec3 cell in rect.EdgeCells.OrderBy(c => c.DistanceToSquared(anchor)))
            {
                bool corner = (cell.x == rect.minX || cell.x == rect.maxX) && (cell.z == rect.minZ || cell.z == rect.maxZ);
                IntVec3 outside = cell + (cell.z == rect.maxZ ? IntVec3.North : cell.z == rect.minZ ? IntVec3.South : cell.x == rect.minX ? IntVec3.West : IntVec3.East);
                if (corner || cell == planned.door || !outside.InBounds(map) || !outside.Standable(map) || HasConstruction(map, outside))
                {
                    continue;
                }
                if (cell.GetThingList(map).FirstOrDefault(t => t is Blueprint_Build && t.def.entityDefToBuild == ThingDefOf.Wall && t.Faction == Faction.OfPlayer) is not Blueprint_Build wall)
                {
                    continue;
                }
                ThingDef stuff = wall.stuffToUse;
                wall.Destroy(DestroyMode.Cancel);
                if (TryPlace(map, ThingDefOf.Door, cell, Rot4.North, stuff, "door", state, now, pawnId))
                {
                    return true;
                }
                GenConstruct.PlaceBlueprintForBuild(ThingDefOf.Wall, cell, map, Rot4.North, Faction.OfPlayer, stuff);
            }
        }
        return false;
    }

    private static bool PlanRoom(Map map, IntVec3 anchor, ColonyNeeds needs, ColonyMindComponent state, int now, int pawnId)
    {
        int side = WithWalls(PlannerWeights.Build.WishRoomInterior);
        int walls = Perimeter(side, side);
        ThingDef stuff = SitePlan.WallStuffOrder(map, new[] { WallStuff(needs, walls, 0) }).FirstOrDefault(s => needs.Available(s) >= (walls - 1) * Cost(ThingDefOf.Wall, s) + Cost(ThingDefOf.Door, s))
            ?? WallStuff(needs, walls, 0);
        if (needs.Available(stuff) < (walls - 1) * Cost(ThingDefOf.Wall, stuff) + Cost(ThingDefOf.Door, stuff))
        {
            return false;
        }
        return PlanEnclosure(map, anchor, side, side, stuff, WishRoom, state, now, pawnId, out _, out _) != null;
    }

    internal static int WithWalls(int interior)
    {
        return interior + 2;
    }

    internal static int Perimeter(int width, int height)
    {
        return 2 * (width + height) - 4;
    }

    private static bool Affordable(ColonyNeeds needs, ThingDef def, ThingDef stuff)
    {
        return def.CostListAdjusted(stuff, false).All(cost => needs.Available(cost.thingDef) >= cost.count);
    }

    private static bool FurnitureCell(Map map, IntVec3 cell, ColonyMindComponent state)
    {
        return cell.InBounds(map) && !cell.InNoBuildEdgeArea(map) && !cell.Fogged(map) && cell.Standable(map) && cell.GetEdifice(map) == null
            && map.zoneManager.ZoneAt(cell) == null && !HasConstruction(map, cell) && cell.GetFirstItem(map) == null && !IsTree(map, cell)
            && !Reserved(cell, state) && !cell.GetTerrain(map).IsWater;
    }

    private static bool TryFindFertileRect(Map map, IntVec3 anchor, float minFertility, ColonyMindComponent state, int size, float radius, out CellRect best, out float meanFertility)
    {
        best = default;
        meanFertility = 1f;
        float bestScore = float.MinValue;
        BuildWeights weights = PlannerWeights.Build;
        Predicate<IntVec3> usable = Memo(map, cell => GrowCell(map, cell, minFertility, state));
        int count = GenRadial.NumCellsInRadius(radius);
        for (int i = 0; i < count; i++)
        {
            IntVec3 center = anchor + GenRadial.RadialPattern[i];
            CellRect rect = RectAround(center, size, size);
            if (!rect.InBounds(map))
            {
                continue;
            }
            float fertility = 0f;
            int trees = 0;
            bool ok = true;
            foreach (IntVec3 cell in rect)
            {
                if (!usable(cell))
                {
                    ok = false;
                    break;
                }
                float f = cell.GetFertility(map);
                fertility += f;
                trees += IsTree(map, cell) ? 1 : 0;
            }
            if (!ok)
            {
                continue;
            }
            float score = fertility / rect.Area * weights.FertilityScore - center.DistanceTo(anchor) * weights.DistancePenalty - trees * weights.TreePenalty;
            if (score > bestScore)
            {
                bestScore = score;
                best = rect;
                meanFertility = fertility / rect.Area;
            }
        }
        return bestScore > float.MinValue;
    }

    private static bool Sowable(ThingDef plant, Map map)
    {
        return plant.plant != null && plant.plant.Sowable && plant.plant.sowTags.Contains("Ground") && Command_SetPlantToGrow.IsPlantAvailable(plant, map) && Plantable(plant, map);
    }

    private static readonly Dictionary<(int map, ThingDef plant), (bool ok, int tick)> plantable = new();

    internal static bool Plantable(ThingDef plant, Map map)
    {
        int now = Find.TickManager.TicksGame;
        if (plantable.TryGetValue((map.uniqueID, plant), out var known) && now - known.tick < GenDate.TicksPerDay && now >= known.tick) return known.ok;
        bool ok = map.AllCells.Any(c => plant.CanEverPlantAt(c, map, out _, canWipePlantsExceptTree: true, writeNoReason: true).Accepted);
        if (plantable.Count > 4096) plantable.Clear();
        plantable[(map.uniqueID, plant)] = (ok, now);
        return ok;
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

    private static bool TryFindNearestRect(Map map, IntVec3 anchor, int width, int height, float radius, Predicate<IntVec3> predicate, Func<CellRect, bool> rectOk, out CellRect found)
    {
        Predicate<IntVec3> cellOk = Memo(map, predicate);
        int count = GenRadial.NumCellsInRadius(radius);
        for (int i = 0; i < count; i++)
        {
            CellRect rect = RectAround(anchor + GenRadial.RadialPattern[i], width, height);
            if (!rect.InBounds(map))
            {
                continue;
            }
            bool ok = true;
            foreach (IntVec3 cell in rect)
            {
                if (!cellOk(cell))
                {
                    ok = false;
                    break;
                }
            }
            if (ok && (rectOk == null || rectOk(rect)))
            {
                found = rect;
                return true;
            }
        }
        found = default;
        return false;
    }

    private static bool TryFindBestRect(Map map, IntVec3 anchor, int width, int height, float radius, Predicate<IntVec3> predicate, Func<CellRect, bool> rectOk,
        Func<CellRect, float> cost, out CellRect found)
    {
        Predicate<IntVec3> cellOk = Memo(map, predicate);
        int count = GenRadial.NumCellsInRadius(radius);
        int limit = Math.Max(1, PlannerWeights.Site.CandidateLimit);
        float best = float.MaxValue;
        found = default;
        for (int i = 0, seen = 0; i < count && seen < limit; i++)
        {
            CellRect rect = RectAround(anchor + GenRadial.RadialPattern[i], width, height);
            if (!rect.InBounds(map) || rect.Cells.Any(cell => !cellOk(cell)) || (rectOk != null && !rectOk(rect)))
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

    private static CellRect RectAround(IntVec3 center, int width, int height)
    {
        return new CellRect(center.x - width / 2, center.z - height / 2, width, height);
    }

    private static bool LegacySite(Map map, IntVec3 anchor, int width, int height, ThingDef stuff, ColonyMindComponent state, bool roomSite,
        Func<CellRect, IntVec3, bool> accepts, out CellRect rect, out IntVec3 door)
    {
        IntVec3 chosen = IntVec3.Invalid;
        bool Fits(CellRect candidate)
        {
            bool towardAnchor = anchor.z >= candidate.CenterCell.z;
            foreach (bool north in new[] { towardAnchor, !towardAnchor })
            {
                IntVec3 cell = new IntVec3(candidate.ContractedBy(1).CenterCell.x, 0, north ? candidate.maxZ : candidate.minZ);
                IntVec3 outside = cell + (north ? IntVec3.North : IntVec3.South);
                if (outside.InBounds(map) && (outside.Standable(map) || TreeOnly(map, outside)) && !Reserved(outside, state) && !HasConstruction(map, outside)
                    && !Seals(map, candidate, outside) && (accepts == null || accepts(candidate, cell)))
                {
                    chosen = cell;
                    return true;
                }
            }
            return false;
        }
        foreach (bool site in roomSite ? new[] { true } : new[] { false, true })
        {
            float radius = site ? PlannerWeights.Build.RoomSearchRadius : PlannerWeights.Build.SearchRadius;
            if (TryFindNearestRect(map, anchor, width, height, radius, c => BuildCell(map, c, stuff, state, site), Fits, out rect))
            {
                door = chosen;
                return true;
            }
        }
        rect = default;
        door = IntVec3.Invalid;
        return false;
    }

    internal static bool Seals(Map map, CellRect rect, IntVec3 outside)
    {
        int budget = Math.Max(SealBudgetFloor, rect.Area * SealBudgetPerCell);
        var open = new HashSet<IntVec3>();
        bool Passable(IntVec3 cell) => cell.InBounds(map) && !rect.Contains(cell) && cell.Walkable(map)
            && !cell.GetThingList(map).Any(thing => thing is Blueprint or Frame && thing.def.entityDefToBuild is ThingDef { passability: Traversability.Impassable });
        var starts = new List<IntVec3> { outside };
        starts.AddRange(rect.ExpandedBy(1).EdgeCells.Where(Passable));
        foreach (IntVec3 start in starts)
        {
            if (open.Contains(start) || !Passable(start))
            {
                continue;
            }
            var seen = new HashSet<IntVec3> { start };
            var frontier = new Queue<IntVec3>();
            frontier.Enqueue(start);
            bool escaped = false;
            while (frontier.Count > 0 && !escaped)
            {
                IntVec3 cell = frontier.Dequeue();
                foreach (IntVec3 next in GenAdj.CardinalDirections.Select(d => cell + d))
                {
                    if (seen.Contains(next) || !Passable(next))
                    {
                        continue;
                    }
                    if (open.Contains(next) || seen.Count >= budget)
                    {
                        escaped = true;
                        break;
                    }
                    seen.Add(next);
                    frontier.Enqueue(next);
                }
            }
            if (!escaped)
            {
                return true;
            }
            open.UnionWith(seen);
        }
        return false;
    }

    private const int SealBudgetFloor = 256;
    private const int SealBudgetPerCell = 4;
    private const int ReachBudget = 4096;

    internal static bool Blocked(Map map, IntVec3 cell)
    {
        if (!cell.InBounds(map) || !cell.Walkable(map))
        {
            return true;
        }
        List<Thing> things = cell.GetThingList(map);
        for (int i = 0; i < things.Count; i++)
        {
            if (things[i] is Blueprint or Frame && things[i].def.entityDefToBuild is ThingDef { passability: Traversability.Impassable })
            {
                return true;
            }
        }
        return false;
    }

    internal static bool KeepsReach(Map map, CellRect footprint, ICollection<IntVec3> extra = null)
    {
        bool Closed(IntVec3 cell) => footprint.Contains(cell) || (extra != null && extra.Contains(cell)) || Blocked(map, cell);
        var label = new Dictionary<IntVec3, int>();
        var parent = new List<int>();
        int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
        var frontier = new Queue<IntVec3>();
        foreach (IntVec3 cell in footprint.ExpandedBy(1).EdgeCells)
        {
            bool cardinal = footprint.Cells.Any(inside => inside.AdjacentToCardinal(cell));
            if (cardinal && !Closed(cell) && !label.ContainsKey(cell))
            {
                label[cell] = parent.Count;
                parent.Add(parent.Count);
                frontier.Enqueue(cell);
            }
        }
        int sets = parent.Count;
        int seen = 0;
        while (sets > 1 && frontier.Count > 0 && seen++ < ReachBudget)
        {
            IntVec3 cell = frontier.Dequeue();
            foreach (IntVec3 step in GenAdj.CardinalDirections)
            {
                IntVec3 next = cell + step;
                if (Closed(next))
                {
                    continue;
                }
                if (!label.TryGetValue(next, out int other))
                {
                    label[next] = label[cell];
                    frontier.Enqueue(next);
                    continue;
                }
                int a = Find(label[cell]);
                int b = Find(other);
                if (a != b)
                {
                    parent[a] = b;
                    sets--;
                }
            }
        }
        return sets <= 1;
    }

    private static bool SlotFree(Map map, IntVec3 slot, Rot4 rot)
    {
        foreach (IntVec3 cell in GenAdj.OccupiedRect(slot, rot, ThingDefOf.Bed.size))
        {
            if (!cell.InBounds(map))
            {
                return false;
            }
            foreach (Thing thing in cell.GetThingList(map))
            {
                if (thing.def.IsBed || ((thing is Blueprint || thing is Frame) && ColonyNeeds.BuildsBed(thing.def.entityDefToBuild)))
                {
                    return false;
                }
            }
        }
        return true;
    }

    internal const string Unplaceable = "unplaceable";

    internal static string Refusal(Map map, ThingDef def, IntVec3 cell, Rot4 rot, ThingDef stuff)
    {
        if (!GenConstruct.CanPlaceBlueprintAt(def, cell, rot, map, stuffDef: stuff).Accepted)
        {
            return Unplaceable;
        }
        if (def.passability == Traversability.Impassable && !KeepsReach(map, GenAdj.OccupiedRect(cell, rot, def.size)))
        {
            return "cuts_reach";
        }
        if (GenAdj.OccupiedRect(cell, rot, def.size).Cells.Any(c => c.GetThingList(map)
                .Any(thing => thing is Blueprint or Frame && thing.Faction == Faction.OfPlayer && GenSpawn.SpawningWipes(def.blueprintDef, thing.def))))
        {
            return "wipes_planned";
        }
        return null;
    }

    internal static bool TryPlace(Map map, ThingDef def, IntVec3 cell, Rot4 rot, ThingDef stuff, string kind, ColonyMindComponent state, int now, int pawnId)
    {
        string refusal = Refusal(map, def, cell, rot, stuff);
        if (refusal != null)
        {
            if (refusal != Unplaceable)
            {
                state.Skip(kind, refusal, now);
            }
            return false;
        }
        GenSpawn.WipeExistingThings(cell, rot, def.blueprintDef, map, DestroyMode.Deconstruct);
        GenConstruct.PlaceBlueprintForBuild(def, cell, map, rot, Faction.OfPlayer, stuff);
        state.Record(kind, def, stuff, cell, rot, now, -1, pawnId);
        return true;
    }

    internal static Thing Spawn(Map map, ThingDef def, IntVec3 cell, Rot4 rot, string kind, ColonyMindComponent state, int now, int pawnId)
    {
        if (def.GetStatValueAbstract(StatDefOf.WorkToBuild) > 0f || !GenConstruct.CanPlaceBlueprintAt(def, cell, rot, map).Accepted)
        {
            return null;
        }
        Thing thing = ThingMaker.MakeThing(def);
        thing.SetFactionDirect(Faction.OfPlayer);
        Thing spawned = GenSpawn.Spawn(thing, cell, map, rot);
        state.Record(kind, def, null, cell, rot, now, -1, pawnId);
        return spawned;
    }

    internal static ThingDef WallStuff(ColonyNeeds needs, int walls, int bedWood)
    {
        var options = new List<(ThingDef stuff, int stock)>();
        if (needs.StoneStuff != null)
        {
            options.Add((needs.StoneStuff, needs.Available(needs.StoneStuff)));
        }
        options.Add((ThingDefOf.WoodLog, needs.Available(ThingDefOf.WoodLog) - bedWood));
        options.Add((ThingDefOf.Steel, needs.Available(ThingDefOf.Steel)));
        options.RemoveAll(o => o.stuff.stuffProps == null || !o.stuff.stuffProps.CanMake(ThingDefOf.Wall) || !o.stuff.stuffProps.CanMake(ThingDefOf.Door));
        foreach ((ThingDef stuff, int stock) in options)
        {
            if (stock >= walls * Cost(ThingDefOf.Wall, stuff) + Cost(ThingDefOf.Door, stuff))
            {
                return stuff;
            }
        }
        return options.Count > 0 ? options.MaxBy(o => o.stock).stuff : ThingDefOf.WoodLog;
    }

    internal static int Cost(ThingDef def, ThingDef stuff)
    {
        return def.CostListAdjusted(stuff, false).Where(c => c.thingDef == stuff).Sum(c => c.count);
    }

    internal static bool Buildable(ThingDef def)
    {
        return def.GetStatValueAbstract(StatDefOf.WorkToBuild) >= PlannerWeights.Build.MinWorkToBuild;
    }

    private static bool StockpileCell(Map map, IntVec3 cell, ColonyMindComponent state)
    {
        return ZoneCell(map, cell, state) && cell.Standable(map) && !cell.GetTerrain(map).IsWater && !IsTree(map, cell);
    }

    private static bool GrowCell(Map map, IntVec3 cell, float minFertility, ColonyMindComponent state)
    {
        return ZoneCell(map, cell, state) && !cell.Roofed(map) && cell.GetFertility(map) >= minFertility && cell.GetFirstItem(map) == null && (!SitePlan.Enabled || !SitePlan.Block(map).ExpandedBy(1).Contains(cell));
    }

    private static bool ZoneCell(Map map, IntVec3 cell, ColonyMindComponent state)
    {
        return Designator_ZoneAdd.IsZoneableCell(cell, map).Accepted && map.zoneManager.ZoneAt(cell) == null && cell.GetEdifice(map) == null && !HasConstruction(map, cell) && !Reserved(cell, state);
    }

    internal static bool BuildCell(Map map, IntVec3 cell, ThingDef wallStuff, ColonyMindComponent state, bool roomSite = false)
    {
        return cell.InBounds(map) && !cell.InNoBuildEdgeArea(map) && !cell.Fogged(map) && (cell.Standable(map) || (roomSite && TreeOnly(map, cell))) && cell.GetEdifice(map) == null
            && map.zoneManager.ZoneAt(cell) == null && !HasConstruction(map, cell) && (roomSite || (cell.GetFirstItem(map) == null && !IsTree(map, cell)))
            && !Reserved(cell, state) && !cell.GetTerrain(map).IsWater && !InteractionCells(map).Contains(cell) && GenConstruct.CanBuildOnTerrain(ThingDefOf.Wall, cell, map, Rot4.North, null, wallStuff);
    }

    private static Map interactionMap;
    private static int interactionTick = -1;
    private static readonly HashSet<IntVec3> interactionCells = new();

    internal static HashSet<IntVec3> InteractionCells(Map map)
    {
        int now = Find.TickManager.TicksGame;
        if (map == interactionMap && now == interactionTick)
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

    private static bool IsTree(Map map, IntVec3 cell)
    {
        return cell.GetPlant(map)?.def.plant.IsTree == true;
    }

    private static bool TreeOnly(Map map, IntVec3 cell)
    {
        return IsTree(map, cell) && cell.Walkable(map) && cell.GetThingList(map).All(thing => thing is Plant || thing.def.passability == Traversability.Standable);
    }

    internal static bool HasConstruction(Map map, IntVec3 cell)
    {
        List<Thing> things = cell.GetThingList(map);
        for (int i = 0; i < things.Count; i++)
        {
            if (things[i] is Blueprint || things[i] is Frame)
            {
                return true;
            }
        }
        return false;
    }

    internal static bool Reserved(IntVec3 cell, ColonyMindComponent state)
    {
        foreach (PlannedRoom planned in state.rooms)
        {
            if (SitePlan.Enabled ? planned.rect.Contains(cell) || SitePlan.Outward(planned.rect, planned.door) == cell : planned.rect.ExpandedBy(1).Contains(cell))
            {
                return true;
            }
        }
        return false;
    }
}
