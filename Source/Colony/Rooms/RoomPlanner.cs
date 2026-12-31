using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace WaylithMinds.Colony;

internal static partial class RoomPlanner
{
    internal const string Kitchen = "kitchen";
    internal const string Dining = "dining";
    internal const string Hospital = "hospital";
    internal const string Workshop = "workshop";
    internal const string Greenhouse = "greenhouse";
    internal const string Recreation = "recreation";
    internal const string Worship = "worship";
    internal const string Bedroom = "bedroom";
    internal const string CookFire = "cookfire";
    private const string Furniture = "furniture";

    private static readonly string[] BenchOrder = { Workshop, Dining };
    private static readonly string[] BenchFallback = { BuildPlanner.Barracks, Kitchen, Hospital };

    private static readonly Dictionary<string, string> RoleDefs = new()
    {
        [Kitchen] = "Kitchen",
        [Dining] = "DiningRoom",
        [Hospital] = "Hospital",
        [Workshop] = "Workshop",
        [Recreation] = "RecRoom",
        [Worship] = "WorshipRoom",
        [Bedroom] = "Bedroom",
    };

    internal sealed class Piece
    {
        internal ThingDef Def;
        internal ThingDef Stuff;
        internal int Count;
        internal bool Optional;
        internal bool Reserve;
    }

    internal readonly struct Spot
    {
        internal readonly ThingDef Def;
        internal readonly ThingDef Stuff;
        internal readonly IntVec3 Cell;
        internal readonly Rot4 Rot;
        internal readonly bool Reserve;

        internal Spot(ThingDef def, ThingDef stuff, IntVec3 cell, Rot4 rot, bool reserve = false)
        {
            Def = def;
            Stuff = stuff;
            Cell = cell;
            Rot = rot;
            Reserve = reserve;
        }
    }

    internal sealed class Design
    {
        internal string Role;
        internal int Width;
        internal int Depth;
        internal List<Piece> Pieces = new();
        internal int StockCells;
        internal ThingDef WallStuff;
        internal int Beds => Pieces.Where(piece => piece.Def.IsBed).Sum(piece => piece.Count * BedUtility.GetSleepingSlotsCount(piece.Def.size));
    }

    internal sealed class Budget
    {
        private readonly ColonyNeeds needs;
        private readonly Dictionary<ThingDef, float> spent = new();
        internal float Share = 1f;

        internal Budget(ColonyNeeds needs, float share = 1f)
        {
            this.needs = needs;
            Share = share;
        }

        internal bool TryTake(params (ThingDef def, ThingDef stuff, int count)[] items)
        {
            if (!CanTake(items))
            {
                return false;
            }
            foreach ((ThingDef def, ThingDef stuff, int count) in items)
            {
                foreach (ThingDefCountClass cost in def.CostListAdjusted(stuff, false))
                {
                    spent[cost.thingDef] = spent.GetValueOrDefault(cost.thingDef) + cost.count * count * Share;
                }
            }
            return true;
        }

        internal bool CanTake(params (ThingDef def, ThingDef stuff, int count)[] items)
        {
            var wanted = new Dictionary<ThingDef, int>();
            foreach ((ThingDef def, ThingDef stuff, int count) in items)
            {
                if (def.MadeFromStuff && stuff == null)
                {
                    return false;
                }
                foreach (ThingDefCountClass cost in def.CostListAdjusted(stuff, false))
                {
                    wanted[cost.thingDef] = wanted.GetValueOrDefault(cost.thingDef) + cost.count * count;
                }
            }
            return !wanted.Any(pair => needs.Available(pair.Key) - spent.GetValueOrDefault(pair.Key) < pair.Value * Share);
        }
    }

    private static bool bound;
    private static ThingDef butcherSpot;
    private static ThingDef campfire;
    private static List<ThingDef> recreation;
    private static List<ThingDef> furniture;
    private static int defsSeen = -1;
    private static List<ThingDef> lamps;
    private static List<ThingDef> basins;

    private static readonly List<ThingDef> lampDefs = new();
    private static readonly List<ThingDef> basinDefs = new();

    internal static void Bind()
    {
        if (bound)
        {
            return;
        }
        butcherSpot = DefDatabase<ThingDef>.GetNamedSilentFail("ButcherSpot");
        campfire = DefDatabase<ThingDef>.GetNamedSilentFail("Campfire");
        furniture = DefDatabase<ThingDef>.AllDefsListForReading
            .Where(def => def != null && Building(def) && def.blueprintDef != null && def.frameDef != null && BuildPlanner.Buildable(def))
            .OrderBy(def => def.costStuffCount + (def.costList?.Sum(cost => cost.count) ?? 0)).ThenBy(def => def.defName, StringComparer.Ordinal).ToList();
        PowerGrid.Bind();
        Discover(lampDefs, def => Building(def) && def.comps != null && def.comps.OfType<CompProperties_Glower>().Any());
        Discover(basinDefs, def => Building(def) && typeof(Building_PlantGrower).IsAssignableFrom(def.thingClass));
        recreation = DefDatabase<JoyGiverDef>.AllDefsListForReading
            .Where(joy => joy.countsForRecRoom && joy.thingDefs != null)
            .SelectMany(joy => joy.thingDefs)
            .Where(def => def.BuildableByPlayer && def.size == IntVec2.One)
            .Distinct()
            .OrderBy(def => def.costStuffCount + (def.costList?.Sum(cost => cost.count) ?? 0))
            .ToList();
        bound = true;
    }

    internal static void Discover(List<ThingDef> into, Func<ThingDef, bool> fits)
    {
        into.AddRange(DefDatabase<ThingDef>.AllDefsListForReading
            .Where(def => def != null && def.IsResearchFinished && fits(def))
            .OrderBy(def => def.costStuffCount + (def.costList?.Sum(cost => cost.count) ?? 0))
            .ThenBy(def => def.defName, StringComparer.Ordinal));
    }

    internal static bool Building(ThingDef def)
    {
        return def.category == ThingCategory.Building && def.BuildableByPlayer && def.GetStatValueAbstract(StatDefOf.WorkToBuild) > 0f;
    }

    private static bool Worktable(ThingDef def)
    {
        return Building(def) && def.building?.workTableRoomRole != null;
    }

    private static bool HasPowerComp(ThingDef def)
    {
        return def.comps != null && def.comps.OfType<CompProperties_Power>().Any(power => power.PowerConsumption > 0f);
    }

    internal static bool ButcherRecipe(RecipeDef recipe)
    {
        return recipe.specialProducts?.Contains(SpecialProductType.Butchery) == true && recipe.workSkill == SkillDefOf.Cooking;
    }

    internal static PlannedRoom Planned(ColonyMindComponent state, string role)
    {
        string key = RoleKey(role);
        return state.rooms.FirstOrDefault(room => room.role == key);
    }

    internal static string RoleKey(string role)
    {
        if (role == null || RoleDefs.ContainsKey(role))
        {
            return role;
        }
        foreach (KeyValuePair<string, string> pair in RoleDefs)
        {
            if (pair.Value == role)
            {
                return pair.Key;
            }
        }
        return role == "Barracks" ? BuildPlanner.Barracks : role;
    }

    internal static string RoleDefName(string role)
    {
        string key = RoleKey(role);
        return RoleDefs.TryGetValue(key, out string name) ? name : key == BuildPlanner.Barracks ? "Barracks" : key == SettlementPlanner.Storeroom ? "Storeroom" : null;
    }

    internal static bool KnownRole(string role)
    {
        string key = RoleKey(role);
        return RoleDefs.ContainsKey(key) || key == BuildPlanner.Barracks;
    }

    internal static bool HasRoom(Map map, ColonyMindComponent state, string role)
    {
        if (Planned(state, role) != null)
        {
            return true;
        }
        RoomRoleDef def = RoleDefs.TryGetValue(RoleKey(role), out string name) ? DefDatabase<RoomRoleDef>.GetNamedSilentFail(name) : null;
        return def != null && map.regionGrid.AllRooms.Any(room => room.ProperRoom && !room.PsychologicallyOutdoors && room.Role == def);
    }

    internal static bool Built(Map map, PlannedRoom room)
    {
        foreach (IntVec3 cell in room.rect.EdgeCells)
        {
            Building edifice = cell.GetEdifice(map);
            if (edifice == null || edifice is Frame)
            {
                return false;
            }
        }
        return true;
    }

    internal static IEnumerable<PlannedRoom> BenchRooms(Map map, ColonyMindComponent state)
    {
        foreach (string role in BenchOrder)
        {
            PlannedRoom room = Planned(state, role);
            if (room != null && Built(map, room))
            {
                yield return room;
            }
        }
        if (Planned(state, Workshop) != null || Planned(state, Dining) != null)
        {
            yield break;
        }
        foreach (string role in BenchFallback)
        {
            PlannedRoom room = Planned(state, role);
            if (room != null && Built(map, room))
            {
                yield return room;
            }
        }
    }

    internal static bool UnderConstruction(Map map, PlannedRoom room)
    {
        return room.rect.EdgeCells.Any(cell => BuildPlanner.HasConstruction(map, cell));
    }

    internal static int RoomsBuilding(Map map, ColonyMindComponent state, int now)
    {
        int stale = (int)(PlannerWeights.Build.StaleRoomDays * GenDate.TicksPerDay);
        return state.rooms.Count(room => now - room.tick < stale && UnderConstruction(map, room));
    }

    internal static PlannedRoom PlanRoom(Map map, IntVec3 anchor, ColonyNeeds needs, string role, ColonyMindComponent state, int now, int pawnId, int count = 0, int atOnce = 1)
    {
        Bind();
        string key = RoleKey(role);
        if (key != BuildPlanner.Barracks && ColdShelter.AtRisk(map))
        {
            state.Skip("room:" + key, "shelter_first", now);
            return null;
        }
        int limit = Math.Max(1, atOnce);
        List<PlannedRoom> sameRole = state.rooms.Where(room => room.role == key).ToList();
        List<PlannedRoom> unfinished = sameRole.Where(room => !Built(map, room)).ToList();
        int staleAfter = (int)(PlannerWeights.Build.StaleRoomDays * GenDate.TicksPerDay);
        List<PlannedRoom> stale = key == Bedroom
            ? unfinished.Where(room => now - room.tick >= staleAfter && !UnderConstruction(map, room)).ToList()
            : new List<PlannedRoom>();
        if (unfinished.Count - stale.Count >= limit || unfinished.Count - limit >= limit)
        {
            state.Skip("room:" + key, "one_unbuilt", now);
            return null;
        }
        if (key == Bedroom)
        {
            int sleepers = needs.Colonists.Count(p => BuildOrder.SleepKind(p) != BuildOrder.Private);
            int promised = sameRole.Where(room => !stale.Contains(room))
                .Sum(room => BedroomSlotsInProgress(map, room, unfinished.Contains(room), needs.PausedConstruction)) + FreeBedroomSlots(map, unfinished);
            if (promised >= sleepers)
            {
                state.Skip("room:" + key, "beds_pending", now);
                return null;
            }
        }
        Design design = DesignFor(key, map, needs, out string why, count);
        PlannedRoom placed = design == null ? null : Place(map, design, state, now, pawnId, stale);
        if (placed == null)
        {
            state.Skip("room:" + key, why ?? "no_site", now);
        }
        return placed;
    }

    internal static int FreeBedroomSlots(Map map, List<PlannedRoom> unfinished = null) => map.listerBuildings.AllBuildingsColonistOfClass<Building_Bed>()
        .Where(bed => bed.Spawned && !bed.Medical && !bed.ForPrisoners && bed.def.building.bed_humanlike && bed.OwnersForReading.Count == 0 && RoomFacts.Enclosed(bed.GetRoom())
            && bed.GetRoom().Role == RoomRoleDefOf.Bedroom && unfinished?.Any(room => room.rect.Contains(bed.Position)) != true).Sum(bed => bed.SleepingSlotsCount);

    private static int BedroomSlotsInProgress(Map map, PlannedRoom room, bool enclosurePending, IReadOnlySet<int> paused)
    {
        int slots = 0;
        foreach (Thing thing in room.bedSlots.SelectMany(cell => cell.GetThingList(map)).Distinct())
        {
            if (thing.Faction != Faction.OfPlayer) continue;
            if (thing is Building_Bed { Medical: false, ForPrisoners: false } bed && enclosurePending)
                slots += Math.Max(0, bed.SleepingSlotsCount - bed.OwnersForReading.Count(p => BuildOrder.SleepKind(p) == BuildOrder.Private));
            else if (thing is Blueprint or Frame && thing.def.entityDefToBuild is ThingDef def && ColonyNeeds.BuildsBed(def)
                && paused?.Contains(thing.thingIDNumber) != true)
                slots += BedUtility.GetSleepingSlotsCount(def.Size);
        }
        return slots;
    }

    internal static Design DesignFor(string role, Map map, ColonyNeeds needs, out string why, int count = 0)
    {
        Bind();
        why = null;
        foreach ((bool full, float share) in new[] { (true, 1f), (true, StockShare), (true, StockShare * StockShare), (false, StockShare) })
        {
            var budget = new Budget(needs, share);
            Design design = Compose(role, map, needs, budget, full, out why, count);
            if (design == null)
            {
                continue;
            }
            ThingDef heat = ClimatePreparedness.HeatFor(map, needs.Colonists, Cells(design), design.Pieces.Select(piece => piece.Def));
            if (heat != null)
            {
                design.Pieces.Add(new Piece { Def = heat, Count = 1, Reserve = true });
            }
            List<Spot> spots = Size(design);
            if (spots == null)
            {
                why = "no_layout";
                continue;
            }
            int walls = BuildPlanner.Perimeter(BuildPlanner.WithWalls(design.Width), BuildPlanner.WithWalls(design.Depth));
            design.WallStuff = SitePlan.WallStuffOrder(map, new[] { needs.StoneStuff, ThingDefOf.WoodLog, ThingDefOf.Steel })
                .FirstOrDefault(stuff => stuff?.stuffProps != null && stuff.stuffProps.CanMake(ThingDefOf.Wall) && stuff.stuffProps.CanMake(ThingDefOf.Door)
                    && budget.TryTake((ThingDefOf.Wall, stuff, walls - 1), (ThingDefOf.Door, stuff, 1)));
            if (design.WallStuff != null)
            {
                return design;
            }
            why = $"no wall stuff for {walls} walls";
        }
        return null;
    }

    internal static bool CanStart(Map map, ColonyMindComponent state, int now)
    {
        return !ColdShelter.AtRisk(map) && RoomsBuilding(map, state, now) < PlannerWeights.Build.RoomsBuildingAtOnce;
    }

    internal static bool HasRecreation(Map map)
    {
        Bind();
        return recreation.Any(def => map.listerBuildings.ColonistsHaveBuilding(def)
            || map.listerThings.ThingsOfDef(def.blueprintDef).Concat(map.listerThings.ThingsOfDef(def.frameDef)).Any(thing => thing.Faction == Faction.OfPlayer));
    }

    internal static string PlaceRecreation(Map map, IntVec3 anchor, ColonyNeeds needs, ColonyMindComponent state, int now, int pawnId)
    {
        Bind();
        Piece joy = Pick(recreation, 1, new Budget(needs), needs);
        if (joy == null)
        {
            return null;
        }
        foreach (PlannedRoom room in state.rooms.Where(room => (room.role == BuildPlanner.Barracks || room.role == Dining) && Built(map, room)))
        {
            if (AddToRoom(map, room, new List<Piece> { joy }, state, now, pawnId) > 0)
            {
                return joy.Def.label;
            }
        }
        foreach (IntVec3 cell in SitePlan.OutdoorCells(map, Recreation))
        {
            if (BuildPlanner.BuildCell(map, cell, null, state) && !BuildPlanner.HasConstruction(map, cell)
                && BuildService.Place(state, joy.Def, joy.Stuff, cell, joy.Def.defaultPlacingRot, Furniture, pawnId, now) != null)
            {
                return joy.Def.label;
            }
        }
        return null;
    }

    internal static List<Building_WorkTable> Stoves(Map map)
    {
        Bind();
        ColonyMindComponent state = ColonyMindComponent.For(map);
        return map.listerBuildings.AllBuildingsColonistOfClass<Building_WorkTable>()
            .Where(table => (table.def != campfire || state?.placements.Any(p => (p.kind == CookFire || p.kind == Furniture) && p.cell == table.Position) == true)
                && (table.def.AllRecipes.Any(MealRecipe) || Butchery(table.def) != null))
            .ToList();
    }

    private static RecipeDef Butchery(ThingDef bench)
    {
        return bench.AllRecipes.FirstOrDefault(recipe => ButcherRecipe(recipe) && recipe.AvailableNow);
    }

    internal static string CookingSpot(Map map, IntVec3 anchor, ColonyNeeds needs, ColonyMindComponent state, int now, int pawnId)
    {
        Bind();
        if (campfire == null || butcherSpot == null || !new Budget(needs).CanTake((campfire, null, 1)))
        {
            return null;
        }
        foreach (IntVec3 cell in SitePlan.OutdoorCells(map, Kitchen))
        {
            IntVec3 beside = cell + IntVec3.East * 2;
            if (!new[] { cell, beside, cell + IntVec3.South, beside + IntVec3.South }.All(c => BuildPlanner.BuildCell(map, c, null, state))
                || BuildService.Place(state, campfire, null, cell, Rot4.North, CookFire, pawnId, now) == null)
            {
                continue;
            }
            BuildService.Spawn(state, butcherSpot, beside, Rot4.North, CookFire, pawnId, now);
            return campfire.label;
        }
        return null;
    }

    private static bool MealRecipe(RecipeDef recipe)
    {
        return recipe.ProducedThingDef?.ingestible?.IsMeal == true && recipe.AvailableNow;
    }

    private static float Effort(RecipeDef recipe) => recipe.workAmount >= 0f || recipe.products.NullOrEmpty() ? recipe.workAmount
        : recipe.WorkAmountForStuff(GenStuff.DefaultStuffFor(recipe.products[0].thingDef));

    internal static bool Cooks(Building_WorkTable table)
    {
        return table.def.AllRecipes.Any(MealRecipe);
    }

    internal static bool CookFirePending(Map map)
    {
        Bind();
        return campfire != null && map.listerThings.ThingsOfDef(campfire.blueprintDef).Concat(map.listerThings.ThingsOfDef(campfire.frameDef)).Any(thing => thing.Faction == Faction.OfPlayer);
    }

    internal static bool HasMealBill(Building_WorkTable table)
    {
        bool cooks = table.def.AllRecipes.Any(MealRecipe);
        RecipeDef butcher = Butchery(table.def);
        return (!cooks || Billed(table, MealRecipe)) && (butcher == null || Billed(table, recipe => recipe == butcher));
    }

    private static bool Billed(Building_WorkTable table, Predicate<RecipeDef> wanted) => table.billStack.Bills.Any(bill => wanted(bill.recipe) && !BillService.Spent(bill));

    internal static Building ColdestStove(Map map, out float fuel)
    {
        Bind();
        fuel = 1f;
        Building coldest = null;
        List<Thing> stock = null;
        foreach (Building building in map.listerBuildings.allBuildingsColonist)
        {
            if (building is not Building_WorkTable table || table.BillStack.Count == 0 || table.TryGetComp<CompRefuelable>() is not CompRefuelable refuelable)
            {
                continue;
            }
            if (!refuelable.allowAutoRefuel || refuelable.IsFull || !refuelable.ShouldAutoRefuelNowIgnoringFuelPct || table.Fogged() || table.IsForbidden(Faction.OfPlayer))
            {
                continue;
            }
            stock ??= map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).Where(thing => thing.Spawned && !thing.IsForbidden(Faction.OfPlayer)).ToList();
            if (refuelable.FuelPercentOfTarget < fuel && stock.Any(thing => refuelable.Props.fuelFilter.Allows(thing)))
            {
                fuel = refuelable.FuelPercentOfTarget;
                coldest = building;
            }
        }
        return coldest;
    }

    internal static (Building_WorkTable fire, Building_WorkTable stove) Stopgap(Map map, List<Building_WorkTable> stoves)
    {
        Bind();
        Building_WorkTable fire = stoves.FirstOrDefault(table => table.def == campfire && map.designationManager.DesignationOn(table, DesignationDefOf.Deconstruct) == null
            && !ClimatePreparedness.Depends(map, table));
        Building_WorkTable stove = fire == null ? null : stoves.FirstOrDefault(table => table.def != campfire && Cooks(table) && table.billStack.Bills.Any(bill => MealRecipe(bill.recipe) && !bill.suspended)
            && table.TryGetComp<CompRefuelable>()?.HasFuel != false && table.TryGetComp<CompPowerTrader>()?.PowerOn != false);
        return stove == null ? (null, null) : (fire, stove);
    }

    internal static string RetireStopgap(Map map, List<Building_WorkTable> stoves)
    {
        (Building_WorkTable fire, Building_WorkTable stove) = Stopgap(map, stoves);
        if (fire == null)
        {
            return null;
        }
        map.designationManager.AddDesignation(new Designation(fire, DesignationDefOf.Deconstruct));
        return "Minds_DoRetireFire".Translate(fire.LabelShort, stove.LabelShort).Resolve();
    }

    internal static bool HasApparelBill(Map map)
    {
        return map.listerBuildings.allBuildingsColonist.OfType<IBillGiver>().Any(giver => giver.BillStack != null && giver.BillStack.Bills.Any(bill => bill.recipe.ProducedThingDef?.apparel != null));
    }

    internal static List<Building_Bed> UnmarkedHospitalBeds(Map map, ColonyMindComponent state)
    {
        return Rooms(state, Hospital).SelectMany(hospital => ThingsInside(map, hospital)).OfType<Building_Bed>()
            .Where(bed => Infirmary.CanMark(state, bed))
            .ToList();
    }

    internal static int MarkMedical(Map map, ColonyMindComponent state, int now)
    {
        return UnmarkedHospitalBeds(map, state).Count(bed => Infirmary.MarkMedical(state, bed, now));
    }

    internal static (int created, string label) KitchenBills(Map map, ColonyNeeds needs, Pawn owner, ColonyMindComponent state)
    {
        Bind();
        int created = 0;
        string label = null;
        int colonists = needs.Colonists.Count;
        foreach (Building_WorkTable table in Stoves(map))
        {
            RecipeDef meal = table.def.AllRecipes.Where(recipe => MealRecipe(recipe) && needs.Colonists.Any(recipe.PawnSatisfiesSkillRequirements))
                .OrderBy(Effort).ThenBy(recipe => recipe.defName, StringComparer.Ordinal).FirstOrDefault();
            if (meal != null && !Billed(table, MealRecipe))
            {
                Bill_Production bill = BillService.Ensure(table, meal, BillRepeatModeDefOf.TargetCount, needs.MealsWanted, colonists * PlannerWeights.Supply.MealsUnpausePerColonist,
                    true, false, Concerns.Meals, owner, state, out bool made);
                if (made)
                {
                    AllowRawFood(bill, needs);
                    created++;
                    label = meal.label;
                }
            }
            RecipeDef butcher = Butchery(table.def);
            if (butcher != null && !Billed(table, recipe => recipe == butcher))
            {
                BillService.Ensure(table, butcher, BillRepeatModeDefOf.Forever, 0, 0, false, false, Concerns.Meals, owner, state, out bool made);
                if (made)
                {
                    created++;
                    label ??= butcher.label;
                }
            }
        }
        return (created, label);
    }

    internal static int OpenMealBills(Map map, ColonyNeeds needs, ColonyMindComponent state)
    {
        int opened = 0;
        foreach (Building_WorkTable table in Stoves(map))
        {
            foreach (Bill_Production bill in table.billStack.Bills.OfType<Bill_Production>().Where(bill => MealRecipe(bill.recipe)))
            {
                OwnedBill owned = state.Owned(bill);
                if (owned != null && owned.Matches(bill) && AllowRawFood(bill, needs) > 0)
                {
                    opened++;
                }
            }
        }
        return opened;
    }

    private static int AllowRawFood(Bill_Production bill, ColonyNeeds needs)
    {
        if (bill == null)
        {
            return 0;
        }
        bill.ingredientSearchRadius = PlannerWeights.Supply.MealSearchRadius;
        int opened = 0;
        foreach (ThingDef def in needs.Items.Keys)
        {
            if (ColonyNeeds.IsRawFood(def) && (bill.recipe.fixedIngredientFilter == null || bill.recipe.fixedIngredientFilter.Allows(def)) && !bill.ingredientFilter.Allows(def))
            {
                bill.ingredientFilter.SetAllow(def, true);
                opened++;
            }
        }
        return opened;
    }


    private static IntVec3 PlaceInside(Map map, PlannedRoom room, ThingDef def, string kind, ColonyMindComponent state, int now, int pawnId)
    {
        CellRect interior = room.rect.ContractedBy(1);
        foreach (IntVec3 cell in interior.Cells.OrderBy(cell => cell.DistanceToSquared(interior.CenterCell)))
        {
            if (cell.GetEdifice(map) == null && BuildService.Place(state, def, null, cell, def.defaultPlacingRot, kind, pawnId, now) != null)
            {
                return cell;
            }
        }
        return IntVec3.Invalid;
    }

    internal static void Discover()
    {
        List<ThingDef> all = DefDatabase<ThingDef>.AllDefsListForReading;
        if (defsSeen == all.Count)
        {
            return;
        }
        float rich = TerrainDefOf.SoilRich.fertility;
        lamps = all.Where(def => def.category == ThingCategory.Building && def.blueprintDef != null && def.frameDef != null && BuildPlanner.Buildable(def)
            && def.comps != null && def.comps.Any(comp => comp.compClass != null && typeof(CompPowerTrader).IsAssignableFrom(comp.compClass))
            && def.comps.OfType<CompProperties_Glower>().Any(glow => glow.glowRadius >= PlannerWeights.Build.GreenhouseLampRadius))
            .OrderByDescending(def => def.comps.OfType<CompProperties_Glower>().Max(glow => glow.glowRadius))
            .ThenBy(def => def.CostListAdjusted(null, false).Sum(cost => cost.count)).ThenBy(def => def.defName, StringComparer.Ordinal).ToList();
        basins = all.Where(def => def.category == ThingCategory.Building && def.thingClass != null && typeof(Building_PlantGrower).IsAssignableFrom(def.thingClass)
            && def.fertility >= rich && def.blueprintDef != null && def.frameDef != null && BuildPlanner.Buildable(def))
            .OrderByDescending(def => def.fertility).ThenBy(def => def.defName, StringComparer.Ordinal).ToList();
        PowerGrid.Discover(all);
        defsSeen = all.Count;
    }

    private static IEnumerable<ThingDef> StuffOptions(ThingDef def, ColonyNeeds needs)
    {
        if (!def.MadeFromStuff && def.costStuffCount <= 0)
        {
            return new ThingDef[] { null };
        }
        List<ThingDef> options = new[] { ThingDefOf.WoodLog, ThingDefOf.Steel, needs.StoneStuff }
            .Where(stuff => stuff?.stuffProps != null && stuff.stuffProps.CanMake(def)).ToList();
        return options.Count > 0 || def.MadeFromStuff ? options : new ThingDef[] { null };
    }

    private const float StockShare = 0.35f;

    private static int MaxSide =>Mathf.FloorToInt(RoofCollapseUtility.RoofMaxSupportDistance) * 2;

    private static bool Powered(Map map)
    {
        return map.powerNetManager.AllNetsListForReading.Any(net => net.CurrentEnergyGainRate() > 0f);
    }

    private static int Cost(ThingDef def)
    {
        return def.costStuffCount + (def.costList?.Sum(cost => cost.count) ?? 0);
    }

    private static float Stat(ThingDef def, StatDef stat)
    {
        return def.GetStatValueAbstract(stat, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
    }

    internal static IEnumerable<ThingDef> Beds(bool medical)
    {
        Bind();
        return furniture.Where(def => def.IsBed && def.building.bed_humanlike && def.building.bed_maxBodySize >= 1f && def.size.x == 1 && !HasPowerComp(def)
                && (!medical || def.building.bed_canBeMedical))
            .OrderByDescending(def => medical ? Stat(def, StatDefOf.ImmunityGainSpeedFactor) + Stat(def, StatDefOf.MedicalTendQualityOffset) : Stat(def, StatDefOf.BedRestEffectiveness) + Stat(def, StatDefOf.Comfort))
            .ThenBy(Cost);
    }

    private static IEnumerable<ThingDef> DoubleBeds()
    {
        Bind();
        return furniture.Where(def => def.IsBed && def.building.bed_humanlike && def.building.bed_maxBodySize >= 1f && BedUtility.GetSleepingSlotsCount(def.size) == 2 && !HasPowerComp(def))
            .OrderByDescending(def => Stat(def, StatDefOf.BedRestEffectiveness) + Stat(def, StatDefOf.Comfort)).ThenBy(Cost);
    }

    internal static float BarracksRelief(Pawn pawn)
    {
        Thought_Memory memory = pawn.needs?.mood?.thoughts?.memories?.GetFirstMemoryOfDef(ThoughtDefOf.SleptInBarracks);
        List<ThoughtStage> bedroom = ThoughtDefOf.SleptInBedroom?.stages;
        if (memory == null || bedroom.NullOrEmpty() || memory.CurStage == null) return 0f;
        float now = memory.MoodOffset();
        float barracks = memory.CurStage.baseMoodEffect;
        float then = bedroom[Math.Clamp(memory.CurStageIndex, 0, bedroom.Count - 1)]?.baseMoodEffect ?? 0f;
        float after = barracks != 0f ? now * then / barracks : then;
        return float.IsFinite(after) ? Math.Max(0f, after - now) : 0f;
    }

    internal static float BarracksCost(Map map, List<Pawn> colonists)
    {
        float margin = ObjectiveModel.PawnObjectives.FirstOrDefault(o => o.Value == "mood")?.Margin ?? 0f;
        if (colonists.Count == 0 || !(margin > 0f)) return 0f;
        return BarracksSleepers(map, colonists).Sum(BarracksRelief) / colonists.Count / 100f / margin;
    }

    private static List<Pawn> BarracksSleepers(Map map, List<Pawn> colonists) => colonists
        .Where(p => p.ownership?.OwnedBed is Building_Bed bed && bed.Spawned && bed.Map == map && !bed.Medical && bed.GetRoom()?.Role == RoomRoleDefOf.Barracks)
        .OrderByDescending(BarracksRelief).ToList();

    internal static Pawn Partner(Pawn pawn, List<Pawn> among)
    {
        Pawn partner = LovePartnerRelationUtility.ExistingMostLikedLovePartner(pawn, false);
        return partner != null && among.Contains(partner) && BedUtility.WillingToShareBed(pawn, partner) ? partner : null;
    }

    internal static int NextBedroomSize(Map map, List<Pawn> colonists)
    {
        List<Pawn> sleepers = BarracksSleepers(map, colonists).Where(p => BarracksRelief(p) > 0f).ToList();
        return sleepers.Count > 0 && Partner(sleepers[0], sleepers) != null && DoubleBeds().Any(def => def.IsResearchFinished) ? 2 : 1;
    }

    internal static int Rehouse(Map map, List<Pawn> colonists)
    {
        List<Pawn> unsheltered = colonists.Where(p => BuildOrder.SleepKind(p) is BuildOrder.Tent or BuildOrder.Open).ToList();
        List<Pawn> shared = colonists.Where(p => BuildOrder.SleepKind(p) == BuildOrder.Shared).OrderByDescending(BarracksRelief).ToList();
        List<Pawn> sleepers = unsheltered.Concat(shared).ToList();
        if (sleepers.Count == 0) return 0;
        int moved = 0;
        foreach (Building_Bed bed in map.listerBuildings.AllBuildingsColonistOfClass<Building_Bed>().OrderByDescending(b => b.GetRoom()?.Role == RoomRoleDefOf.Bedroom).ToList())
        {
            if (sleepers.Count == 0) break;
            Room room = bed.GetRoom();
            bool bedroom = room?.Role == RoomRoleDefOf.Bedroom;
            if (!bed.Spawned || bed.Medical || bed.ForPrisoners || !bed.def.building.bed_humanlike || bed.OwnersForReading.Count > 0 || !RoomFacts.Enclosed(room) || !ColdShelter.Warm(room)
                || !bedroom && !sleepers.Any(unsheltered.Contains)) continue;
            List<Pawn> takers = bedroom ? sleepers : sleepers.Where(unsheltered.Contains).ToList();
            int slots = bed.SleepingSlotsCount;
            Pawn first = SettlementChoices.Sleeper(takers, slots, !bedroom, p => Partner(p, sleepers));
            if (first == null) continue;
            Pawn companion = slots >= 2 ? Partner(first, sleepers) : null;
            foreach (Pawn pawn in companion == null ? new[] { first } : new[] { first, companion })
            {
                if (!Sleep.CanClaim(pawn, bed) || !pawn.ownership.ClaimBedIfNonMedical(bed)) continue;
                sleepers.Remove(pawn);
                moved++;
            }
        }
        return moved;
    }

    internal static IEnumerable<ThingDef> Tables()
    {
        Bind();
        return furniture.Where(def => def.surfaceType == SurfaceType.Eat && !def.IsBed && def.passability != Traversability.Impassable && !HasPowerComp(def))
            .OrderBy(def => (float)Math.Max(1, Cost(def)) / (2 * (def.size.x + def.size.z))).ThenBy(def => def.defName, StringComparer.Ordinal);
    }

    internal static IEnumerable<ThingDef> Chairs()
    {
        Bind();
        return furniture.Where(def => def.building?.isSittable == true && def.size == IntVec2.One && def.surfaceType == SurfaceType.None && def.passability != Traversability.Impassable)
            .OrderBy(Cost).ThenByDescending(def => Stat(def, StatDefOf.Comfort));
    }

    internal static IEnumerable<ThingDef> CookingBenches(Map map)
    {
        Bind();
        bool powered = Powered(map);
        return furniture.Where(def => def.thingClass != null && typeof(Building_WorkTable).IsAssignableFrom(def.thingClass) && def.AllRecipes.Any(MealRecipe) && (powered || !HasPowerComp(def)))
            .OrderBy(def => !Worktable(def)).ThenBy(def => HasPowerComp(def) != powered).ThenBy(Cost);
    }

    private static IEnumerable<ThingDef> ButcherBenches(Map map)
    {
        bool powered = Powered(map);
        return furniture.Where(def => Worktable(def) && def.AllRecipes.Any(ButcherRecipe) && (powered || !HasPowerComp(def))).OrderBy(Cost);
    }

    private static Piece Pick(IEnumerable<ThingDef> ranked, int count, Budget budget, ColonyNeeds needs, bool optional = false)
    {
        foreach (ThingDef def in ranked.Where(def => def.IsResearchFinished))
        {
            if (!BuildService.HasWillingBuilder(def, needs.Colonists)) continue;
            foreach (ThingDef stuff in StuffOptions(def, needs))
            {
                if (budget.TryTake((def, stuff, count)))
                {
                    return new Piece { Def = def, Stuff = stuff, Count = count, Optional = optional };
                }
            }
        }
        return null;
    }

    private static IEnumerable<(Func<ThingDef, bool> product, int units)> Wanted(ColonyNeeds needs)
    {
        if (needs.WarmShortfall > 0)
        {
            static float Warmth(ThingDef def) => def.GetStatValueAbstract(StatDefOf.Insulation_Cold, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
            static bool Warm(ThingDef def) => def.apparel != null && def.apparel.CoversBodyPartGroup(BodyPartGroupDefOf.Torso) && Warmth(def) > 0f;
            float best = DefDatabase<RecipeDef>.AllDefsListForReading.Where(recipe => recipe.AvailableNow && recipe.ProducedThingDef is ThingDef made && Warm(made))
                .Select(recipe => Warmth(recipe.ProducedThingDef)).DefaultIfEmpty(0f).Max();
            float bar = Math.Min(needs.ColdGap, best * 0.999f);
            yield return (def => Warm(def) && Warmth(def) >= bar, needs.WarmShortfall);
        }
        if (needs.ApparelShortfall > 0)
        {
            yield return (def => def.apparel != null && def.apparel.CoversBodyPartGroup(BodyPartGroupDefOf.Torso), needs.ApparelShortfall);
        }
        if (needs.MedicineShortfall > 0)
        {
            yield return (def => def.IsMedicine, needs.MedicineShortfall);
        }
    }

    private static bool Stocked(RecipeDef recipe, ColonyNeeds needs)
    {
        return recipe.ingredients.Count > 0 && recipe.ingredients.All(ingredient => ingredient.filter.AllowedThingDefs.Any(def => needs.Available(def) > 0));
    }

    private static List<ThingDef> Pending(Map map)
    {
        return map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
            .Where(thing => thing.Faction == Faction.OfPlayer).Select(thing => thing.def.entityDefToBuild as ThingDef).Where(def => def != null).ToList();
    }

    internal static (ThingDef bench, int units) BenchDemand(Map map, ColonyNeeds needs, bool pending = true)
    {
        Bind();
        List<ThingDef> standing = map.listerBuildings.allBuildingsColonist.Where(building => building is IBillGiver).Select(building => building.def)
            .Concat(pending ? Pending(map) : new List<ThingDef>())
            .Where(def => def.AllRecipes?.Count > 0).Distinct().ToList();
        bool powered = Powered(map);
        ThingDef bench = null;
        int units = 0;
        foreach ((Func<ThingDef, bool> product, int wanted) in Wanted(needs))
        {
            List<RecipeDef> recipes = DefDatabase<RecipeDef>.AllDefsListForReading.Where(recipe => recipe.AvailableNow && recipe.ProducedThingDef != null && product(recipe.ProducedThingDef)
                && Stocked(recipe, needs) && needs.Colonists.Any(recipe.PawnSatisfiesSkillRequirements)).ToList();
            if (recipes.Count == 0 || standing.Any(def => def.AllRecipes.Any(recipes.Contains)))
            {
                continue;
            }
            ThingDef option = furniture.FirstOrDefault(def => def.IsResearchFinished && Worktable(def) && (powered || !HasPowerComp(def)) && def.AllRecipes.Any(recipes.Contains));
            if (option == null)
            {
                continue;
            }
            bench ??= option;
            units += wanted;
        }
        return (bench, units);
    }

    internal static string RoleOf(ThingDef bench)
    {
        string key = bench?.building?.workTableRoomRole == null ? null : RoleKey(bench.building.workTableRoomRole.defName);
        return key != null && RoleDefs.ContainsKey(key) ? key : Workshop;
    }

    internal static int MedicalBedsWanted(ColonyNeeds needs, int patients)
    {
        BuildWeights weights = PlannerWeights.Build;
        return Math.Max(patients, Math.Max(weights.MinMedicalBeds, Mathf.CeilToInt((float)needs.Colonists.Count / Math.Max(1, weights.ColonistsPerMedicalBed))));
    }

    internal static int MedicalBedsShort(Map map, ColonyMindComponent state, ColonyNeeds needs, int patients, bool pending = true)
    {
        int have = map.listerBuildings.AllBuildingsColonistOfClass<Building_Bed>().Count(bed => bed.Medical && bed.def.building.bed_humanlike
            && (Infirmary.Proper(bed) || Rooms(state, Hospital).Any(room => room.rect.Contains(bed.Position))));
        foreach (PlannedRoom hospital in Rooms(state, Hospital))
        {
            have += ThingsInside(map, hospital).Count(thing => (thing is Building_Bed bed && !bed.Medical && bed.def.building.bed_canBeMedical)
                || (pending && thing is Blueprint or Frame && thing.def.entityDefToBuild is ThingDef { IsBed: true }));
        }
        return Math.Max(0, MedicalBedsWanted(needs, patients) - have);
    }

    internal static int SeatsShort(Map map, ColonyNeeds needs, bool pending = true)
    {
        Bind();
        var eat = new HashSet<IntVec3>();
        var seats = new List<IntVec3>();
        IEnumerable<Thing> planned = pending
            ? map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
            : Enumerable.Empty<Thing>();
        foreach (Thing thing in map.listerBuildings.allBuildingsColonist.Cast<Thing>().Concat(planned))
        {
            ThingDef def = thing.def.entityDefToBuild as ThingDef ?? thing.def;
            if (thing.Faction != Faction.OfPlayer || def.category != ThingCategory.Building)
            {
                continue;
            }
            if (def.surfaceType == SurfaceType.Eat)
            {
                eat.AddRange(GenAdj.OccupiedRect(thing.Position, thing.Rotation, def.size).Cells);
            }
            else if (def.building?.isSittable == true && def.size == IntVec2.One)
            {
                seats.Add(thing.Position);
            }
        }
        int seated = seats.Count(cell => GenAdj.CardinalDirections.Any(step => eat.Contains(cell + step)));
        return Math.Max(0, needs.Colonists.Count - seated);
    }

    private static Design Compose(string role, Map map, ColonyNeeds needs, Budget budget, bool full, out string why, int count = 0)
    {
        string[] reason = { null };
        Design design = Compose(role, map, needs, budget, full, reason, count);
        why = reason[0];
        return design;
    }

    private static Design Compose(string role, Map map, ColonyNeeds needs, Budget budget, bool full, string[] reason, int count)
    {
        int colonists = Math.Max(1, needs.Colonists.Count);
        var design = new Design { Role = role };
        Piece Need(Piece piece, string missing)
        {
            if (piece == null)
            {
                reason[0] ??= missing;
            }
            return piece;
        }
        switch (role)
        {
            case Kitchen:
            {
                Piece stove = Need(Pick(CookingBenches(map), 1, budget, needs), "no_cooking_bench");
                if (stove == null)
                {
                    return null;
                }
                design.Pieces.Add(stove);
                Piece butcher = full ? Pick(ButcherBenches(map), 1, budget, needs, optional: true) : null;
                if (butcher != null)
                {
                    design.Pieces.Add(butcher);
                }
                design.StockCells = full ? needs.Colonists.Count * PlannerWeights.Build.RawFoodCellsPerColonist : 0;
                return design;
            }
            case Dining:
            {
                int seats = full ? Math.Max(1, count > 0 ? count : colonists) : Math.Min(2, colonists);
                ThingDef tableDef = Tables().FirstOrDefault(def => def.IsResearchFinished && StuffOptions(def, needs).Any(stuff => budget.CanTake((def, stuff, 1))));
                int tables = tableDef == null ? 0 : Mathf.CeilToInt((float)seats / (2 * (tableDef.size.x + tableDef.size.z)));
                Piece table = Need(tableDef == null ? null : Pick(new[] { tableDef }, Math.Max(1, tables), budget, needs), "no_table");
                Piece chairs = table == null ? null : Need(Pick(Chairs(), seats, budget, needs), "no_chair");
                if (chairs == null)
                {
                    return null;
                }
                design.Pieces.Add(table);
                design.Pieces.Add(chairs);
                return design;
            }
            case Hospital:
            case Bedroom:
            case BuildPlanner.Barracks:
            {
                int beds = role == Bedroom || !full ? 1
                    : count > 0 ? count
                    : role == Hospital ? MedicalBedsWanted(needs, 0)
                    : Math.Max(1, Math.Min(needs.Colonists.Count, needs.BedsNeeded));
                Piece bed = Need(Pick(role == Bedroom && count == 2 ? DoubleBeds() : Beds(role == Hospital), beds, budget, needs), "no_bed");
                if (bed == null)
                {
                    return null;
                }
                design.Pieces.Add(bed);
                return design;
            }
            case Recreation:
            case Worship:
            {
                Piece joy = Need(Pick(recreation, 1, budget, needs), "no_recreation");
                if (joy == null)
                {
                    return null;
                }
                design.Pieces.Add(joy);
                return design;
            }
            default:
            {
                ThingDef bench = BenchDemand(map, needs).bench;
                IEnumerable<ThingDef> options = bench != null ? new[] { bench }
                    : furniture.Where(def => Worktable(def) && RoleOf(def) == role && !map.listerBuildings.ColonistsHaveBuilding(def) && (Powered(map) || !HasPowerComp(def)));
                Piece piece = Need(Pick(options, 1, budget, needs), "no_bench");
                if (piece == null)
                {
                    return null;
                }
                design.Pieces.Add(piece);
                return design;
            }
        }
    }

    private static int Cells(Design design)
    {
        return 1 + design.StockCells + design.Pieces.Sum(piece => piece.Count * (piece.Def.size.x * piece.Def.size.z + (piece.Def.hasInteractionCell ? 1 : 0)));
    }

    private static List<Spot> Size(Design design)
    {
        string spec = RoleDefName(design.Role);
        int furniture = Cells(design) - 1 - design.StockCells;
        int need = Math.Max(Cells(design), spec == null ? 0 : SettlementLayout.InteriorFor(spec, furniture));
        int side = MaxSide;
        var sizes = new List<(int w, int d)>();
        for (int w = 3; w <= side; w++)
        {
            for (int d = 3; d <= side; d++)
            {
                if (w * d >= need)
                {
                    sizes.Add((w, d));
                }
            }
        }
        foreach ((int w, int d) in sizes.OrderBy(size => size.w * size.d).ThenBy(size => Math.Abs(size.w - size.d)).ThenByDescending(size => size.w).Take(48))
        {
            var interior = new CellRect(0, 0, w, d);
            List<Spot> spots = Layout(interior, new IntVec3(interior.CenterCell.x, 0, interior.minZ), design.Pieces, new HashSet<IntVec3>(), new HashSet<IntVec3>(), new HashSet<IntVec3>(),
                design.StockCells);
            if (spots != null)
            {
                design.Width = w;
                design.Depth = d;
                return spots;
            }
        }
        return null;
    }

    internal static List<Spot> Layout(CellRect interior, IntVec3 entry, IReadOnlyList<Piece> pieces, HashSet<IntVec3> taken, HashSet<IntVec3> keep, HashSet<IntVec3> eat, int stockCells,
        Predicate<Spot> allowed = null)
    {
        var spots = new List<Spot>();
        var used = new HashSet<IntVec3>(taken);
        var open = new HashSet<IntVec3>(keep) { entry };
        var bodies = new List<CellRect>();
        var eats = new HashSet<IntVec3>(eat);
        Rot4 back = entry.z == interior.minZ ? Rot4.North : entry.z == interior.maxZ ? Rot4.South : entry.x == interior.minX ? Rot4.East : Rot4.West;
        Rot4 cross = back == Rot4.East || back == Rot4.West ? Rot4.North : Rot4.East;
        List<IntVec3> order = interior.Cells.OrderByDescending(cell => cell.DistanceToSquared(entry)).ThenBy(cell => cell.x).ThenBy(cell => cell.z).ToList();
        foreach (Piece piece in pieces.OrderBy(piece => piece.Def.building?.isSittable == true).ThenByDescending(piece => piece.Def.size.x * piece.Def.size.z))
        {
            ThingDef def = piece.Def;
            bool seat = def.building?.isSittable == true;
            Rot4[] rots = def.IsBed ? new[] { back } : !def.rotatable ? new[] { def.defaultPlacingRot } : new[] { back, back.Opposite, cross, cross.Opposite };
            for (int copy = 0; copy < piece.Count; copy++)
            {
                bool placed = false;
                foreach (IntVec3 cell in order)
                {
                    if (seat && !GenAdj.CardinalDirections.Any(step => eats.Contains(cell + step)))
                    {
                        continue;
                    }
                    foreach (Rot4 rot in rots)
                    {
                        CellRect body = GenAdj.OccupiedRect(cell, rot, def.size);
                        if (!body.Cells.All(c => interior.Contains(c) && !used.Contains(c) && !open.Contains(c)))
                        {
                            continue;
                        }
                        IntVec3 work = def.hasInteractionCell ? ThingUtility.InteractionCell(def.interactionCellOffset, cell, rot) : IntVec3.Invalid;
                        if (work.IsValid && (!interior.Contains(work) || used.Contains(work) || body.Contains(work)))
                        {
                            continue;
                        }
                        var spot = new Spot(def, piece.Stuff, cell, rot, piece.Reserve);
                        if (allowed != null && !allowed(spot)) continue;
                        used.AddRange(body.Cells);
                        bool added = work.IsValid && open.Add(work);
                        bodies.Add(body);
                        if (Connected(interior, entry, used, bodies))
                        {
                            spots.Add(spot);
                            if (def.surfaceType == SurfaceType.Eat)
                            {
                                eats.AddRange(body.Cells);
                            }
                            placed = true;
                            break;
                        }
                        bodies.RemoveAt(bodies.Count - 1);
                        used.RemoveWhere(body.Contains);
                        if (added)
                        {
                            open.Remove(work);
                        }
                    }
                    if (placed)
                    {
                        break;
                    }
                }
                if (!placed && !piece.Optional)
                {
                    return null;
                }
            }
        }
        return interior.Cells.Count(cell => !used.Contains(cell) && !open.Contains(cell)) >= stockCells ? spots : null;
    }

    private static bool Connected(CellRect interior, IntVec3 entry, HashSet<IntVec3> used, List<CellRect> bodies)
    {
        if (used.Contains(entry))
        {
            return false;
        }
        var reached = new HashSet<IntVec3> { entry };
        var frontier = new Queue<IntVec3>();
        frontier.Enqueue(entry);
        while (frontier.Count > 0)
        {
            IntVec3 cell = frontier.Dequeue();
            foreach (IntVec3 step in GenAdj.CardinalDirections)
            {
                IntVec3 next = cell + step;
                if (interior.Contains(next) && !used.Contains(next) && reached.Add(next))
                {
                    frontier.Enqueue(next);
                }
            }
        }
        return reached.Count == interior.Area - interior.Cells.Count(used.Contains)
            && bodies.All(body => body.ExpandedBy(1).EdgeCells.Any(edge => reached.Contains(edge) && body.Cells.Any(inside => inside.AdjacentToCardinal(edge))));
    }

    private static IntVec3 Entry(CellRect rect, IntVec3 door)
    {
        return SitePlan.Inward(rect, door);
    }

    private static (HashSet<IntVec3> taken, HashSet<IntVec3> keep, HashSet<IntVec3> eat) Occupancy(Map map, CellRect interior)
    {
        var taken = new HashSet<IntVec3>();
        var keep = new HashSet<IntVec3>(SiteSearch.InteractionCells(map).Where(interior.Contains));
        var eat = new HashSet<IntVec3>();
        foreach (IntVec3 cell in interior)
        {
            foreach (Thing thing in cell.GetThingList(map))
            {
                ThingDef def = thing.def.entityDefToBuild as ThingDef ?? thing.def;
                if (def.category != ThingCategory.Building || def.IsFrame || (thing is not Verse.Building && thing is not Blueprint && thing is not Frame)
                    || (thing is Mineable && def.building?.isNaturalRock == true))
                {
                    continue;
                }
                taken.Add(cell);
                if (def.surfaceType == SurfaceType.Eat)
                {
                    eat.Add(cell);
                }
            }
        }
        return (taken, keep, eat);
    }

    private static PlannedRoom Place(Map map, Design design, ColonyMindComponent state, int now, int pawnId, List<PlannedRoom> stale)
    {
        List<Spot> spots = null;
        bool Accepts(CellRect rect, IntVec3 door)
        {
            if (stale.Any(room => rect.Overlaps(room.rect) || rect.Contains(SitePlan.Outward(room.rect, room.door))
                || room.rect.Contains(SitePlan.Outward(rect, door)))) return false;
            CellRect interior = rect.ContractedBy(1);
            (HashSet<IntVec3> taken, HashSet<IntVec3> keep, HashSet<IntVec3> eat) = Occupancy(map, interior);
            spots = Layout(interior, Entry(rect, door), design.Pieces, taken, keep, eat, design.StockCells);
            return spots != null;
        }
        bool Close(CellRect rect, IntVec3 door) => Infirmary.Near(state, rect) && Accepts(rect, door);
        PlannedRoom planned = design.Role == Hospital
            ? BuildPlanner.PlanEnclosure(map, BuildPlanner.WithWalls(design.Width), BuildPlanner.WithWalls(design.Depth), design.WallStuff, design.Role, state, now, pawnId, out _, out _, accepts: Close)
            : null;
        planned ??= BuildPlanner.PlanEnclosure(map, BuildPlanner.WithWalls(design.Width), BuildPlanner.WithWalls(design.Depth), design.WallStuff, design.Role, state, now,
            pawnId, out _, out _, accepts: Accepts);
        if (planned == null)
        {
            return null;
        }
        Build(map, planned, spots, state, now, pawnId);
        if (design.StockCells > 0)
        {
            PlaceRawStockpile(map, planned, design.StockCells, state, now, pawnId);
        }
        return planned;
    }

    private static int Build(Map map, PlannedRoom room, List<Spot> spots, ColonyMindComponent state, int now, int pawnId)
    {
        int placed = 0;
        foreach (Spot spot in spots)
        {
            if (spot.Def.IsBed && GenAdj.OccupiedRect(spot.Cell, spot.Rot, spot.Def.size).Cells.Any(cell => SitePlan.Rock(map, cell)))
            {
                room.bedSlots.Add(spot.Cell);
                room.bedRot = spot.Rot;
                continue;
            }
            if (spot.Reserve || BuildService.Place(state, spot.Def, spot.Stuff, spot.Cell, spot.Rot, spot.Def.IsBed ? "bed" : Furniture, pawnId, now) == null)
            {
                continue;
            }
            placed++;
            if (spot.Def.IsBed)
            {
                room.bedSlots.Add(spot.Cell);
                room.bedRot = spot.Rot;
            }
        }
        return placed;
    }

    internal static int AddToRoom(Map map, PlannedRoom room, List<Piece> pieces, ColonyMindComponent state, int now, int pawnId)
    {
        List<Spot> spots = RoomFurniture(map, room, pieces);
        return spots == null ? 0 : Build(map, room, spots, state, now, pawnId);
    }

    internal static List<Spot> RoomFurniture(Map map, PlannedRoom room, List<Piece> pieces, Predicate<Spot> allowed = null)
    {
        CellRect interior = room.rect.ContractedBy(1);
        (HashSet<IntVec3> taken, HashSet<IntVec3> keep, HashSet<IntVec3> eat) = Occupancy(map, interior);
        var all = pieces.ToList();
        ThingDef heat = ClimatePreparedness.HeatFor(map, ColonyNeeds.ColonistsOf(map), interior.Area,
            ThingsInside(map, room).Select(thing => thing.def.entityDefToBuild as ThingDef ?? thing.def).Concat(pieces.Select(piece => piece.Def)));
        if (heat != null)
        {
            all.Add(new Piece { Def = heat, Count = 1, Reserve = true });
        }
        return Layout(interior, Entry(room.rect, room.door), all, taken, keep, eat, 0, allowed);
    }

    internal static bool StoveAffordable(Map map, ColonyNeeds needs)
    {
        Bind();
        return Pick(CookingBenches(map), 1, new Budget(needs), needs) != null;
    }

    internal static ThingDef PlaceStove(Map map, PlannedRoom room, ColonyNeeds needs, ColonyMindComponent state, int now, int pawnId)
    {
        Bind();
        Piece stove = Pick(CookingBenches(map), 1, new Budget(needs), needs);
        return stove != null && AddToRoom(map, room, new List<Piece> { stove }, state, now, pawnId) > 0 ? stove.Def : null;
    }

    internal static string ServeBench(Map map, ColonyNeeds needs, ColonyMindComponent state, bool canStart, int now, int pawnId)
    {
        (ThingDef bench, int units) = BenchDemand(map, needs);
        if (bench == null || units <= 0)
        {
            return null;
        }
        string role = RoleOf(bench);
        Piece piece = Pick(new[] { bench }, 1, new Budget(needs, StockShare), needs);
        if (piece == null)
        {
            return null;
        }
        if (Rooms(state, role).Any(room => AddToRoom(map, room, new List<Piece> { piece }, state, now, pawnId) > 0))
        {
            return bench.label;
        }
        return canStart && PlanRoom(map, BuildPlanner.Anchor(map), needs, role, state, now, pawnId) != null ? bench.label : null;
    }

    private static IEnumerable<PlannedRoom> Rooms(ColonyMindComponent state, string role)
    {
        string key = RoleKey(role);
        return state.rooms.Where(room => room.role == key).ToList();
    }

    internal static int ServeMedicalBeds(Map map, ColonyNeeds needs, ColonyMindComponent state, int patients, bool canStart, int now, int pawnId)
    {
        int missing = MedicalBedsShort(map, state, needs, patients);
        if (missing <= 0)
        {
            return 0;
        }
        Piece bed = Pick(Beds(true), missing, new Budget(needs, StockShare), needs, optional: true);
        if (bed == null)
        {
            return 0;
        }
        foreach (PlannedRoom room in Rooms(state, Hospital))
        {
            int placed = AddToRoom(map, room, new List<Piece> { bed }, state, now, pawnId);
            if (placed > 0)
            {
                return placed;
            }
        }
        PlannedRoom planned = canStart ? PlanRoom(map, BuildPlanner.Anchor(map), needs, Hospital, state, now, pawnId, missing) : null;
        return planned?.bedSlots.Count ?? 0;
    }

    internal static int ServeSeats(Map map, ColonyNeeds needs, ColonyMindComponent state, bool canStart, int now, int pawnId)
    {
        int missing = SeatsShort(map, needs);
        if (missing <= 0)
        {
            return 0;
        }
        var budget = new Budget(needs, StockShare);
        Piece chairs = Pick(Chairs(), missing, budget, needs, optional: true);
        if (chairs == null)
        {
            return 0;
        }
        ThingDef tableDef = Tables().FirstOrDefault(def => def.IsResearchFinished);
        Piece table = tableDef == null ? null : Pick(new[] { tableDef }, 1, budget, needs);
        foreach (PlannedRoom room in Rooms(state, Dining))
        {
            int placed = AddToRoom(map, room, new List<Piece> { chairs }, state, now, pawnId);
            if (placed == 0 && table != null)
            {
                placed = AddToRoom(map, room, new List<Piece> { table, chairs }, state, now, pawnId);
            }
            if (placed > 0)
            {
                return placed;
            }
        }
        return canStart && PlanRoom(map, BuildPlanner.Anchor(map), needs, Dining, state, now, pawnId, missing) != null ? missing : 0;
    }

    private static void PlaceRawStockpile(Map map, PlannedRoom room, int cells, ColonyMindComponent state, int now, int pawnId)
    {
        CellRect interior = room.rect.ContractedBy(1);
        IntVec3 inside = Entry(room.rect, room.door);
        HashSet<IntVec3> keep = SiteSearch.InteractionCells(map);
        List<IntVec3> free = interior.Cells.OrderByDescending(cell => cell.DistanceToSquared(inside))
            .Where(cell => cell != inside && !keep.Contains(cell) && map.zoneManager.ZoneAt(cell) == null && !BuildPlanner.HasConstruction(map, cell) && cell.GetEdifice(map) == null)
            .Take(cells).ToList();
        void RawFood(StorageSettings settings)
        {
            ZoneService.Allow(settings, DefDatabase<ThingDef>.AllDefsListForReading.Where(def => def.category == ThingCategory.Item && !def.IsCorpse && ColonyNeeds.IsRawFood(def)
                && def.ingestible.preferability is FoodPreferability.RawBad or FoodPreferability.RawTasty), true);
            settings.Priority = StoragePriority.Important;
        }
        ZoneService.Stockpile(state, StorageSettingsPreset.DefaultStockpile, free, RawFood, BuildPlanner.StockpileKind, interior.CenterCell, pawnId, now);
    }

    internal static IEnumerable<Thing> ThingsInside(Map map, PlannedRoom room)
    {
        foreach (IntVec3 cell in room.rect.ContractedBy(1))
        {
            List<Thing> things = cell.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                if (things[i].Position == cell && things[i].Faction == Faction.OfPlayer)
                {
                    yield return things[i];
                }
            }
        }
    }
}
