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
        anchor = SettlementPlanner.Anchor(map, SettlementPlanner.Storeroom, SitePlan.Core(map));
        float Travel(CellRect candidate) => SitePlan.StorageRank(map, candidate.CenterCell);
        int limit = Math.Max(1, PlannerWeights.Site.CandidateLimit);
        bool Home(CellRect candidate) => SettlementPlanner.District(map, SettlementPlanner.Storeroom) is not CellRect home || home.Contains(candidate.CenterCell);
        bool Held(CellRect candidate) => candidate.Cells.Any(cell => RoofCollapseUtility.WithinRangeOfRoofHolder(cell, map));
        if (!SiteSearch.BestRect(map, anchor, size, size, PlannerWeights.Build.SearchRadius, c => StockpileCell(map, c, state), r => Home(r) && Held(r), Travel, limit, out CellRect rect)
            && !SiteSearch.BestRect(map, anchor, size, size, PlannerWeights.Build.SearchRadius, c => StockpileCell(map, c, state), Home, Travel, limit, out rect)
            && !SiteSearch.BestRect(map, anchor, size, size, PlannerWeights.Build.SearchRadius, c => StockpileCell(map, c, state), Held, Travel, limit, out rect)
            && !SiteSearch.BestRect(map, anchor, size, size, PlannerWeights.Build.SearchRadius, c => StockpileCell(map, c, state), null, Travel, limit, out rect))
        {
            return 0;
        }
        SettlementPlanner.Placed(state, SettlementPlanner.Storeroom, rect, now);
        return ZoneService.Stockpile(state, StorageSettingsPreset.DefaultStockpile, rect, null, StockpileKind, rect.CenterCell, pawnId, now)?.CellCount ?? 0;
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
        if (!SiteSearch.NearestRect(map, anchor, weights.DumpSize, weights.DumpSize, weights.RoomSearchRadius, c => StockpileCell(map, c, state), Far, out CellRect rect))
        {
            return 0;
        }
        void Corpses(StorageSettings settings)
        {
            settings.filter.SetDisallowAll();
            settings.filter.SetAllow(ThingCategoryDefOf.CorpsesHumanlike, true);
        }
        return ZoneService.Stockpile(state, StorageSettingsPreset.CorpseStockpile, rect, Corpses, DumpKind, rect.CenterCell, pawnId, now)?.CellCount ?? 0;
    }

    internal static bool FreeBedSlot(Map map, ColonyMindComponent state)
    {
        return state.rooms.Where(room => room.role == Barracks).Any(room => room.bedSlots.Any(slot => SlotFree(map, slot, room.bedRot)));
    }


    internal static (int beds, PlannedRoom barracks) Shelter(Map map, IntVec3 anchor, ColonyNeeds needs, ColonyMindComponent state, int now, int pawnId, int want = -1)
    {
        int wanted = want >= 0 ? want : needs.BedsNeeded;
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
                if (bed != null && BuildService.Place(state, bed, bedStuff, slot, planned.bedRot, "bed", pawnId, now) != null)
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

    internal static (ThingDef bed, ThingDef stuff) BedFor(Map map, ColonyNeeds needs)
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

    internal static PlannedRoom PlanEnclosure(Map map, int width, int height, ThingDef stuff, string role, ColonyMindComponent state, int now, int pawnId,
        out int placedWalls, out bool placedDoor, Func<CellRect, IntVec3, bool> accepts = null)
    {
        placedWalls = 0;
        placedDoor = false;
        if (stuff == null || !SitePlan.RoomSite(map, state, role, width, height, stuff, accepts, out CellRect rect, out IntVec3 door, out IntVec3 entranceRock))
        {
            return null;
        }
        Rot4 inward = Rot4.FromIntVec3(SitePlan.Inward(rect, door) - door);
        var planned = new PlannedRoom { role = role, rect = rect, door = door, bedRot = inward, tick = now, pawnId = pawnId };
        placedDoor = SiteSurvey.Ruin(map, door) || BuildService.Place(state, ThingDefOf.Door, stuff, door, Rot4.North, "door", pawnId, now) != null;
        if (!placedDoor)
        {
            return null;
        }
        state.rooms.Add(planned);
        SettlementPlanner.Adopt(state, rect, now, pawnId);
        IEnumerable<IntVec3> excavation = rect.ContractedBy(1).Cells.Where(cell => SitePlan.Rock(map, cell));
        if (entranceRock.IsValid)
        {
            excavation = excavation.Prepend(entranceRock);
        }
        foreach (IntVec3 cell in excavation)
        {
            if (map.designationManager.DesignationAt(cell, DesignationDefOf.Mine) != null
                || map.designationManager.DesignationAt(cell, DesignationDefOf.MineVein) != null)
            {
                continue;
            }
            map.designationManager.AddDesignation(new Designation(cell, DesignationDefOf.Mine));
            state.Record("carve", cell.GetEdifice(map).def, null, cell, Rot4.North, now, -1, pawnId);
        }
        placedWalls = rect.EdgeCells.Count(cell => cell != door && !SitePlan.HasWall(map, cell) && BuildService.Place(state, ThingDefOf.Wall, stuff, cell, Rot4.North, "wall", pawnId, now) != null);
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

    internal static bool Fallow(Zone_Growing zone) => zone.allowSow && !zone.Cells.Any(cell => cell.GetPlant(zone.Map) is Plant plant
        && !plant.Blighted && (plant.sown || plant.def == zone.GetPlantDefToGrow()));

    internal static Zone_Growing FallowField(Map map, ColonyMindComponent state, ThingDef crop) => OwnFields(map, state)
        .FirstOrDefault(pair => pair.placement.def == pair.zone.GetPlantDefToGrow() && pair.placement.def != crop
            && Fallow(pair.zone) && PlantUtility.CanSowOnGrower(crop, pair.zone)).zone;

    internal static bool Restock(Map map, ColonyMindComponent state, Zone_Growing zone, ThingDef replacement)
    {
        PlannedPlacement placement = OwnFields(map, state).FirstOrDefault(pair => pair.zone == zone).placement;
        if (placement == null || placement.def != zone.GetPlantDefToGrow() || placement.def == replacement || !Fallow(zone)
            || !Sowing.Available(replacement, map) || !PlantUtility.CanSowOnGrower(replacement, zone))
        {
            return false;
        }
        zone.SetPlantDefToGrow(replacement);
        placement.def = replacement;
        return true;
    }

    internal static Zone_Growing PlaceField(Map map, IntVec3 anchor, ColonyMindComponent state, int now, int pawnId, float daysLeft, ThingDef crop, out bool groundless)
    {
        groundless = !FieldGround(map, anchor, state, crop, out CellRect rect, out float fertility);
        if (groundless)
        {
            state.cooldowns.Mark(Cooldowns.FieldBlocked, now);
            return null;
        }
        ThingDef plant = crop != null && CropDays(crop, fertility) <= daysLeft ? crop : ChooseCrop(map, daysLeft, fertility, false);
        if (plant == null || !PlantUtility.GrowthSeasonNow(map, plant))
        {
            state.cooldowns.Mark(Cooldowns.FieldBlocked, now);
            return null;
        }
        Zone_Growing zone = ZoneService.Field(state, rect, plant, Growing, rect.CenterCell, pawnId, now);
        if (zone == null)
        {
            state.cooldowns.Mark(Cooldowns.FieldBlocked, now);
        }
        else
        {
            SettlementPlanner.Placed(state, SettlementPlan.Fields, rect, now);
        }
        return zone;
    }

    private static bool FieldGround(Map map, IntVec3 anchor, ColonyMindComponent state, ThingDef crop, out CellRect rect, out float fertility)
    {
        float least = crop?.plant?.fertilityMin ?? FoodCrops(map).Select(def => def.plant.fertilityMin).DefaultIfEmpty(0.5f).Min();
        BuildWeights weights = PlannerWeights.Build;
        IntVec3 district = SettlementPlanner.Anchor(map, SettlementPlan.Fields, SitePlan.Core(map));
        foreach (int size in new[] { weights.GrowingSize, weights.MinFieldSize })
        {
            if (SettlementPlanner.District(map, SettlementPlan.Fields) is CellRect fields
                && FertileRect(map, district, least, state, size, Math.Max(fields.Width, fields.Height), out rect, out fertility, fields.Contains))
            {
                return true;
            }
            foreach (bool anyDistrict in new[] { false, true })
            {
                foreach (IntVec3 from in new[] { district, SitePlan.Core(map) }.Distinct())
                {
                    if (FertileRect(map, from, least, state, size, size == weights.GrowingSize ? weights.SearchRadius : weights.FieldSearchRadius, out rect, out fertility, null, anyDistrict))
                    {
                        return true;
                    }
                }
            }
        }
        rect = default;
        fertility = 1f;
        return false;
    }

    private static bool FertileRect(Map map, IntVec3 anchor, float minFertility, ColonyMindComponent state, int size, float radius, out CellRect best, out float meanFertility,
        Predicate<IntVec3> within = null, bool anyDistrict = false)
    {
        BuildWeights weights = PlannerWeights.Build;
        float Fertility(CellRect rect)
        {
            float total = 0f;
            foreach (IntVec3 cell in rect)
            {
                total += cell.GetFertility(map);
            }
            return total;
        }
        float Score(CellRect rect) => Fertility(rect) / rect.Area * weights.FertilityScore - rect.CenterCell.DistanceTo(anchor) * weights.DistancePenalty
            - rect.Cells.Count(cell => IsTree(map, cell)) * weights.TreePenalty;
        bool found = SiteSearch.BestRect(map, anchor, size, size, radius, cell => GrowCell(map, cell, minFertility, state, anyDistrict) && (within == null || within(cell)), null, rect => -Score(rect),
            int.MaxValue, out best);
        meanFertility = found ? Fertility(best) / best.Area : 1f;
        return found;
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
            if (state.rooms.Where(room => room.role == role && RoomPlanner.Built(map, room)).Any(room => RoomPlanner.AddToRoom(map, room, piece, state, now, pawnId) > 0))
            {
                return true;
            }
            Rot4 rot = def.defaultPlacingRot;
            foreach (IntVec3 cell in SitePlan.OutdoorCells(map, role))
            {
                if (GenAdj.OccupiedRect(cell, rot, def.size).All(c => FurnitureCell(map, c, state)) && BuildService.Place(state, def, stuff, cell, rot, target, pawnId, now) != null)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool PlaceWallLine(Map map, IntVec3 anchor, ColonyNeeds needs, ColonyMindComponent state, int now, int pawnId)
    {
        return SettlementPlanner.AdvanceLine(state, now, out _);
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
                if (BuildService.Check(state, ThingDefOf.Door, stuff, cell, Rot4.North, "door", now, wall) != null)
                {
                    continue;
                }
                wall.Destroy(DestroyMode.Cancel);
                if (BuildService.Place(state, ThingDefOf.Door, stuff, cell, Rot4.North, "door", pawnId, now) != null)
                {
                    return true;
                }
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
        return PlanEnclosure(map, side, side, stuff, WishRoom, state, now, pawnId, out _, out _) != null;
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
            && !SiteSearch.Reserved(cell, state) && !cell.GetTerrain(map).IsWater;
    }

    private static bool Sowable(ThingDef plant, Map map)
    {
        return plant.plant != null && plant.plant.Sowable && plant.plant.sowTags.Contains("Ground") && Command_SetPlantToGrow.IsPlantAvailable(plant, map) && Plantable(plant, map);
    }

    private static readonly Dictionary<(int map, ThingDef plant), (bool ok, int tick)> plantable = new();

    static BuildPlanner() => GameReset.Register(plantable.Clear);

    internal static bool Plantable(ThingDef plant, Map map)
    {
        int now = Find.TickManager.TicksGame;
        if (plantable.TryGetValue((map.uniqueID, plant), out var known) && now - known.tick < GenDate.TicksPerDay && now >= known.tick) return known.ok;
        bool ok = map.AllCells.Any(c => plant.CanEverPlantAt(c, map, out _, canWipePlantsExceptTree: true, writeNoReason: true).Accepted);
        if (plantable.Count > 4096) plantable.Clear();
        plantable[(map.uniqueID, plant)] = (ok, now);
        return ok;
    }

    internal static bool SlotFree(Map map, IntVec3 slot, Rot4 rot)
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
        return ZoneCell(map, cell, state) && cell.Standable(map) && !cell.GetTerrain(map).IsWater && !IsTree(map, cell) && !SettlementPlanner.Reserved(map, SettlementPlanner.Storeroom, cell);
    }

    internal static Dictionary<string, int> FieldBlockers(Map map, CellRect rect, ColonyMindComponent state)
    {
        float least = FoodCrops(map).Select(def => def.plant.fertilityMin).DefaultIfEmpty(0.5f).Min();
        var counts = new Dictionary<string, int>();
        void Count(string key) => counts[key] = counts.GetValueOrDefault(key) + 1;
        foreach (IntVec3 cell in rect.ClipInsideMap(map))
        {
            if (!Designator_ZoneAdd.IsZoneableCell(cell, map).Accepted) Count("unzoneable");
            else if (map.zoneManager.ZoneAt(cell) != null) Count("zoned");
            else if (cell.GetEdifice(map) != null || HasConstruction(map, cell)) Count("built");
            else if (SiteSearch.Reserved(cell, state)) Count("room");
            else if (SettlementPlanner.Reserved(map, SettlementPlan.Fields, cell)) Count("district");
            else if (cell.Roofed(map)) Count("roofed");
            else if (cell.GetFertility(map) < least) Count("infertile");
            else if (cell.GetFirstItem(map) != null) Count("item");
            else if (SitePlan.Block(map).ExpandedBy(1).Contains(cell)) Count("block");
            else Count("ok");
        }
        return counts;
    }

    private static bool GrowCell(Map map, IntVec3 cell, float minFertility, ColonyMindComponent state, bool anyDistrict = false)
    {
        return ZoneCell(map, cell, state) && (anyDistrict || !SettlementPlanner.Reserved(map, SettlementPlan.Fields, cell)) && !cell.Roofed(map) && cell.GetFertility(map) >= minFertility && cell.GetFirstItem(map) == null && !SitePlan.Block(map).ExpandedBy(1).Contains(cell);
    }

    private static bool ZoneCell(Map map, IntVec3 cell, ColonyMindComponent state)
    {
        return Designator_ZoneAdd.IsZoneableCell(cell, map).Accepted && map.zoneManager.ZoneAt(cell) == null && cell.GetEdifice(map) == null && !HasConstruction(map, cell) && !SiteSearch.Reserved(cell, state);
    }

    internal static bool BuildCell(Map map, IntVec3 cell, ThingDef wallStuff, ColonyMindComponent state, bool roomSite = false)
    {
        return cell.InBounds(map) && !cell.InNoBuildEdgeArea(map) && !cell.Fogged(map) && (cell.Standable(map) || (roomSite && TreeOnly(map, cell))) && cell.GetEdifice(map) == null
            && map.zoneManager.ZoneAt(cell) == null && !HasConstruction(map, cell) && (roomSite || (cell.GetFirstItem(map) == null && !IsTree(map, cell)))
            && !SiteSearch.Reserved(cell, state) && !cell.GetTerrain(map).IsWater && !SiteSearch.InteractionCells(map).Contains(cell) && GenConstruct.CanBuildOnTerrain(ThingDefOf.Wall, cell, map, Rot4.North, null, wallStuff);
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
}
