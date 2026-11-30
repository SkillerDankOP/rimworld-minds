using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal static class SupplyPlanner
{
    internal static List<Thing> Claimable(Map map, IntVec3 anchor, bool anyFood = false)
    {
        float radius = PlannerWeights.Supply.ClaimRadius;
        Area_Home home = map.areaManager?.Home;
        var claimable = new List<Thing>();
        Func<IntVec3, bool> held = HostileGround(map);
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver))
        {
            if (!thing.Spawned || thing is Corpse || thing.def.category != ThingCategory.Item || !thing.IsForbidden(Faction.OfPlayer))
            {
                continue;
            }
            IntVec3 cell = thing.Position;
            if (!cell.Fogged(map) && (cell.InHorDistOf(anchor, radius) || (home != null && home[cell]) || (anyFood && ColonyNeeds.IsFood(thing.def))) && !held(cell))
            {
                claimable.Add(thing);
            }
        }
        return claimable;
    }

    internal static Func<IntVec3, bool> HostileGround(Map map)
    {
        float margin = PlannerWeights.Threat.TerritoryMarginCells;
        float roam = PlannerWeights.Threat.RoamCells;
        var held = new List<(IntVec3 centre, float radius)>();
        foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
        {
            if (pawn.Dead || pawn.Downed || !pawn.HostileTo(Faction.OfPlayer))
            {
                continue;
            }
            held.Add((pawn.Position, roam));
            if (pawn.mindState?.duty is PawnDuty duty && duty.focus.IsValid && duty.radius > 0f)
            {
                held.Add((duty.focus.Cell, duty.radius + margin));
            }
        }
        foreach (Building building in map.listerBuildings.allBuildingsNonColonist)
        {
            if (building.Spawned && building.Faction != null && building.Faction.HostileTo(Faction.OfPlayer))
            {
                held.Add((building.Position, roam));
            }
        }
        return cell => held.Any(h => cell.InHorDistOf(h.centre, h.radius));
    }

    internal static List<Corpse> CorpsesNear(Map map, IntVec3 anchor)
    {
        float radius = PlannerWeights.Supply.ClaimRadius;
        Area_Home home = map.areaManager?.Home;
        return map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>()
            .Where(corpse => corpse.Spawned && corpse.InnerPawn?.RaceProps?.Humanlike == true && !corpse.Position.Fogged(map)
                && (corpse.Position.InHorDistOf(anchor, radius) || (home != null && home[corpse.Position])))
            .ToList();
    }

    internal static int Claim(Map map, IntVec3 anchor, bool anyFood)
    {
        List<Thing> claimable = Claimable(map, anchor, anyFood);
        foreach (Thing thing in claimable)
        {
            thing.SetForbidden(false, false);
        }
        return claimable.Count;
    }

    internal static (int bills, string label) Craft(Map map, ColonyNeeds needs, Pawn crafter, ColonyMindComponent state)
    {
        if (needs.MedicineShortfall <= 0)
        {
            return (0, null);
        }
        List<Building_WorkTable> benches = map.listerBuildings.AllBuildingsColonistOfClass<Building_WorkTable>()
            .Where(table => table.Faction == Faction.OfPlayer && table.billStack != null).ToList();
        if (benches.Count == 0)
        {
            return (0, null);
        }
        RecipeDef medicine = MedicineRecipe(benches, needs);
        if (medicine != null)
        {
            return Bill(benches, medicine, needs.MedicineShortfall, crafter, state);
        }
        return (0, null);
    }

    private static RecipeDef MedicineRecipe(List<Building_WorkTable> benches, ColonyNeeds needs)
    {
        return DefDatabase<RecipeDef>.AllDefsListForReading
            .Where(recipe => recipe.ProducedThingDef?.IsMedicine == true && Fits(recipe, benches, needs))
            .OrderBy(recipe => recipe.ProducedThingDef.defName, StringComparer.Ordinal).FirstOrDefault();
    }

    private static bool Fits(RecipeDef recipe, List<Building_WorkTable> benches, ColonyNeeds needs)
    {
        return recipe.AvailableNow && recipe.ingredients.Count > 0
            && recipe.ingredients.All(ingredient => ingredient.filter.AnyAllowedDef != null && needs.Available(ingredient.filter.AnyAllowedDef) > 0)
            && benches.Any(table => recipe.AvailableOnNow(table) && !table.billStack.Bills.Any(bill => bill.recipe == recipe));
    }

    private static (int bills, string label) Bill(List<Building_WorkTable> benches, RecipeDef recipe, int target, Pawn crafter, ColonyMindComponent state)
    {
        Building_WorkTable table = benches.FirstOrDefault(candidate => recipe.AvailableOnNow(candidate)
            && !candidate.billStack.Bills.Any(bill => bill.recipe == recipe));
        if (table == null)
        {
            return (0, null);
        }
        RoomPlanner.Ensure(table, recipe, BillRepeatModeDefOf.TargetCount, Math.Max(1, target), Math.Max(1, target), true, false, Concerns.Craft, crafter, state, out bool made);
        return made ? (1, recipe.ProducedThingDef.label) : (0, null);
    }

    internal static Thing ArmSelf(Pawn pawn)
    {
        if (pawn.equipment == null || WorkGiver_HunterHunt.HasHuntingWeapon(pawn) || pawn.CurJobDef == JobDefOf.Equip || !pawn.Spawned || pawn.Downed || pawn.Drafted
            || pawn.jobs.jobQueue.Any(queued => queued.job.def == JobDefOf.Equip))
        {
            return null;
        }
        Thing weapon = pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon)
            .Where(t => Hunts(t) && t.Spawned && !t.IsForbidden(pawn) && EquipmentUtility.CanEquip(t, pawn) && pawn.CanReserveAndReach(t, PathEndMode.ClosestTouch, Danger.Deadly))
            .OrderByDescending(t => t.def.Verbs.FirstOrDefault()?.range ?? 0f)
            .ThenBy(t => t.Position.DistanceToSquared(pawn.Position))
            .FirstOrDefault();
        return weapon != null && pawn.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Equip, weapon), JobTag.Misc, requestQueueing: true) ? weapon : null;
    }

    internal static bool Hunts(Thing weapon)
    {
        Verb verb = weapon.def.IsRangedWeapon ? weapon.TryGetComp<CompEquippable>()?.PrimaryVerb : null;
        return verb != null && verb.HarmsHealth() && !verb.UsesExplosiveProjectiles();
    }

    internal static int PendingWood(Map map, IntVec3 anchor)
    {
        int pending = 0;
        foreach (Designation designation in map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.HarvestPlant).Concat(map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.CutPlant)))
        {
            if (designation.target.Thing is Plant tree && tree.def.plant.IsTree && tree.def.plant.harvestedThingDef == ThingDefOf.WoodLog)
            {
                pending += tree.YieldNow();
            }
        }
        return pending;
    }

    internal static bool WoodSource(Map map)
    {
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Plant))
        {
            if (thing is Plant tree && tree.def.plant.IsTree && tree.def.plant.harvestedThingDef == ThingDefOf.WoodLog
                && !tree.Position.Fogged(map) && !tree.DestroyedOrNull() && !tree.IsForbidden(Faction.OfPlayer) && tree.YieldNow() > 0)
            {
                return true;
            }
        }
        return false;
    }

    internal static int Chop(Map map, IntVec3 anchor, int wood)
    {
        float radius = PlannerWeights.Build.RoomSearchRadius;
        int pending = 0;
        var candidates = new List<Plant>();
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Plant))
        {
            if (thing is not Plant tree || !tree.def.plant.IsTree || tree.def.plant.harvestedThingDef != ThingDefOf.WoodLog || tree.Position.Fogged(map) || tree.IsForbidden(Faction.OfPlayer))
            {
                continue;
            }
            if (map.designationManager.DesignationOn(tree, DesignationDefOf.HarvestPlant) != null || map.designationManager.DesignationOn(tree, DesignationDefOf.CutPlant) != null)
            {
                pending += tree.YieldNow();
            }
            else if (tree.YieldNow() > 0)
            {
                candidates.Add(tree);
            }
        }
        int marked = 0;
        int near = candidates.Count(t => t.Position.InHorDistOf(anchor, radius));
        foreach (Plant tree in candidates.OrderBy(t => t.Position.DistanceToSquared(anchor)).Take(near > 0 ? near : candidates.Count))
        {
            if (pending >= wood)
            {
                break;
            }
            map.designationManager.AddDesignation(new Designation(tree, DesignationDefOf.HarvestPlant));
            pending += tree.YieldNow();
            marked++;
        }
        return marked;
    }

    private static readonly Dictionary<ThingDef, (RecipeDef recipe, int blocks)> blockRecipes = new();

    internal static (RecipeDef recipe, int blocks) BlockRecipe(ThingDef chunk)
    {
        if (chunk == null)
        {
            return (null, 0);
        }
        if (!blockRecipes.TryGetValue(chunk, out (RecipeDef recipe, int blocks) found))
        {
            RecipeDef recipe = DefDatabase<RecipeDef>.AllDefsListForReading.Where(candidate => candidate.products?.Count == 1
                    && candidate.ProducedThingDef?.thingCategories?.Contains(ThingCategoryDefOf.StoneBlocks) == true && candidate.fixedIngredientFilter?.Allows(chunk) == true)
                .OrderBy(candidate => candidate.defName, StringComparer.Ordinal).FirstOrDefault();
            found = (recipe, recipe?.products[0].count ?? 0);
            blockRecipes[chunk] = found;
        }
        return found.recipe?.AvailableNow == true ? found : (null, 0);
    }

    private static float RockBlocks(Mineable rock)
    {
        BuildingProperties building = rock.def.building;
        return building.mineableDropChance * building.EffectiveMineableYield * BlockRecipe(building.mineableThing).blocks;
    }

    private static List<Building_WorkTable> StoneBenches(Map map)
    {
        return map.listerBuildings.AllBuildingsColonistOfClass<Building_WorkTable>()
            .Where(table => table.billStack != null && DefDatabase<RecipeDef>.AllDefsListForReading.Any(recipe => recipe.products?.Count == 1
                && recipe.ProducedThingDef?.thingCategories?.Contains(ThingCategoryDefOf.StoneBlocks) == true && recipe.AvailableNow && recipe.AvailableOnNow(table)))
            .ToList();
    }

    private static bool StoneBilled(List<Building_WorkTable> benches)
    {
        return benches.Any(table => table.billStack.Bills.Any(bill => !bill.suspended && bill.recipe.ProducedThingDef?.thingCategories?.Contains(ThingCategoryDefOf.StoneBlocks) == true));
    }

    private static float PendingBlocks(Map map)
    {
        float pending = map.listerThings.ThingsInGroup(ThingRequestGroup.Chunk)
            .Where(chunk => chunk.Spawned && !chunk.IsForbidden(Faction.OfPlayer)).Sum(chunk => (float)BlockRecipe(chunk.def).blocks * chunk.stackCount);
        foreach (Designation designation in map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.Mine))
        {
            if (designation.target.Cell.GetEdifice(map) is Mineable rock)
            {
                pending += RockBlocks(rock);
            }
        }
        return pending;
    }

    private static IEnumerable<Mineable> MinableRock(Map map, IntVec3 anchor)
    {
        int count = GenRadial.NumCellsInRadius(PlannerWeights.Build.RoomSearchRadius);
        var cells = new List<IntVec3>();
        for (int i = 0; i < count; i++)
        {
            IntVec3 cell = anchor + GenRadial.RadialPattern[i];
            if (cell.InBounds(map) && !cell.Fogged(map) && cell.GetEdifice(map) is Mineable rock && RockBlocks(rock) > 0f
                && map.designationManager.DesignationOn(rock, DesignationDefOf.Mine) == null)
            {
                cells.Add(cell);
            }
        }
        foreach (IntVec3 cell in SitePlan.Order(map, SiteLedger.Storage, cells))
        {
            if (cell.GetEdifice(map) is Mineable rock && SitePlan.MineAllowed(map, cell) && !ClimatePreparedness.Opens(map, new[] { rock.Position }))
            {
                yield return rock;
            }
        }
    }

    internal static bool StoneActionable(Map map, ColonyNeeds needs, IntVec3 anchor)
    {
        if (needs.Wood >= PlannerWeights.Build.StoneWoodFloor || needs.StoneWanted <= 0)
        {
            return false;
        }
        List<Building_WorkTable> benches = StoneBenches(map);
        if (benches.Count == 0)
        {
            return false;
        }
        return !StoneBilled(benches) || PendingBlocks(map) < needs.StoneWanted && MinableRock(map, anchor).Any();
    }

    internal static int Mine(Map map, IntVec3 anchor, int wanted)
    {
        float pending = PendingBlocks(map);
        int marked = 0;
        foreach (Mineable rock in MinableRock(map, anchor).ToList())
        {
            if (pending >= wanted)
            {
                break;
            }
            map.designationManager.AddDesignation(new Designation(rock, DesignationDefOf.Mine));
            pending += RockBlocks(rock);
            marked++;
        }
        return marked;
    }

    internal static int Stonecut(Map map, ColonyNeeds needs, Pawn worker, ColonyMindComponent state)
    {
        if (needs.Wood >= PlannerWeights.Build.StoneWoodFloor || needs.StoneWanted <= 0)
        {
            return 0;
        }
        List<Building_WorkTable> benches = StoneBenches(map);
        if (StoneBilled(benches))
        {
            return 0;
        }
        IntVec3 anchor = BuildPlanner.Anchor(map);
        ThingDef chunk = map.listerThings.ThingsInGroup(ThingRequestGroup.Chunk).Where(thing => thing.Spawned && !thing.IsForbidden(Faction.OfPlayer) && BlockRecipe(thing.def).recipe != null)
            .GroupBy(thing => thing.def).OrderByDescending(group => group.Sum(thing => thing.stackCount)).ThenBy(group => group.Key.defName, StringComparer.Ordinal).FirstOrDefault()?.Key
            ?? MinableRock(map, anchor).FirstOrDefault()?.def.building.mineableThing;
        RecipeDef recipe = BlockRecipe(chunk).recipe;
        if (recipe == null)
        {
            return 0;
        }
        foreach (Building_WorkTable table in benches.Where(table => recipe.AvailableOnNow(table)))
        {
            RoomPlanner.Ensure(table, recipe, BillRepeatModeDefOf.TargetCount, needs.StoneWanted, needs.StoneWanted, true, false, Concerns.Stone, worker, state, out bool made);
            if (made)
            {
                return 1;
            }
        }
        return 0;
    }
}
