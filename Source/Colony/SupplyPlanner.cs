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
            if (!thing.Spawned || thing is Corpse || thing.def.category != ThingCategory.Item
                || !thing.IsForbidden(Faction.OfPlayer) || PlayerForbiddance.Protected(thing))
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
        return Claimable(map, anchor, anyFood).Count(TryReclaim);
    }

    internal static bool TryReclaim(Thing thing)
    {
        if (thing == null || thing.Destroyed || !thing.IsForbidden(Faction.OfPlayer) || PlayerForbiddance.Protected(thing)) return false;
        thing.SetForbidden(false, false);
        return !thing.IsForbidden(Faction.OfPlayer);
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

    internal sealed record ChopPlan(List<Plant> Trees, Pawn Cutter, bool Routed, int Spared, float Price, float Gain, int Pending);

    internal static int PendingWood(Map map, List<Pawn> colonists)
    {
        HashSet<Thing> queued = Queued(colonists);
        return WoodTrees(map).Where(tree => Marked(map, tree) || queued.Contains(tree)).Sum(tree => tree.YieldNow());
    }

    internal static bool WoodSource(Map map, IntVec3 anchor, List<Pawn> colonists, int wood, int wanted)
    {
        return PlanChop(map, anchor, colonists, wood, wanted).Trees.Count > 0;
    }

    internal static ChopPlan PlanChop(Map map, IntVec3 anchor, List<Pawn> colonists, int wood, int wanted)
    {
        HashSet<Thing> queued = Queued(colonists);
        int pending = 0;
        int pendingTrees = 0;
        var candidates = new List<Plant>();
        foreach (Plant tree in WoodTrees(map))
        {
            if (Marked(map, tree) || queued.Contains(tree))
            {
                pending += tree.YieldNow();
                pendingTrees++;
            }
            else if (tree.YieldNow() > 0)
            {
                candidates.Add(tree);
            }
        }
        List<Pawn> cutters = PawnPick.Ranked(colonists, WorkTypeDefOf.PlantCutting, anchor).ToList();
        Pawn cutter = cutters.OrderBy(TreeCost.Self).FirstOrDefault();
        var plan = new List<Plant>();
        if (cutter == null || wanted <= 0)
        {
            return new ChopPlan(plan, cutter, false, 0, 0f, 0f, pending);
        }
        bool routed = cutters.Any(other => TreeCost.Self(other) > TreeCost.Self(cutter));
        float logValue = PlannerWeights.Supply.LogMoodDays * Math.Clamp((wanted - wood - pending) / (float)wanted, 0f, 1f);
        float radius = PlannerWeights.Build.RoomSearchRadius;
        int near = candidates.Count(t => t.Position.InHorDistOf(anchor, radius));
        int spared = 0;
        float price = 0f;
        float gain = 0f;
        foreach (Plant tree in candidates.OrderByDescending(t => near == 0 || t.Position.InHorDistOf(anchor, radius)).ThenByDescending(t => t.YieldNow()).ThenBy(t => t.Position.DistanceToSquared(anchor)))
        {
            if (pending >= wanted - wood)
            {
                break;
            }
            if (!Customs.CustomsGate.MayFell(cutter, tree, anchor))
            {
                continue;
            }
            float cost = TreeCost.MoodDays(colonists, map, cutter, pendingTrees + plan.Count);
            if (tree.YieldNow() * logValue < cost)
            {
                if (spared++ == 0)
                {
                    (price, gain) = (cost, tree.YieldNow() * logValue);
                }
                continue;
            }
            plan.Add(tree);
            pending += tree.YieldNow();
        }
        return new ChopPlan(plan, cutter, routed, spared, price, gain, pending);
    }

    internal static ChopPlan Chop(Map map, IntVec3 anchor, List<Pawn> colonists, int wood, int wanted)
    {
        ChopPlan plan = PlanChop(map, anchor, colonists, wood, wanted);
        if (plan.Trees.Count == 0)
        {
            return plan;
        }
        if (plan.Routed)
        {
            Job job = JobMaker.MakeJob(JobDefOf.Harvest);
            foreach (Plant tree in plan.Trees)
            {
                job.AddQueuedTarget(TargetIndex.A, tree);
            }
            plan.Cutter.jobs.jobQueue.EnqueueLast(job, JobTag.Misc);
            return plan;
        }
        foreach (Plant tree in plan.Trees)
        {
            map.designationManager.AddDesignation(new Designation(tree, DesignationDefOf.HarvestPlant));
        }
        return plan;
    }

    private static IEnumerable<Plant> WoodTrees(Map map)
    {
        return map.listerThings.ThingsInGroup(ThingRequestGroup.Plant).OfType<Plant>()
            .Where(tree => tree.def.plant.IsTree && tree.def.plant.harvestedThingDef == ThingDefOf.WoodLog && !tree.DestroyedOrNull() && !tree.Position.Fogged(map) && !tree.IsForbidden(Faction.OfPlayer));
    }

    private static bool Marked(Map map, Plant tree)
    {
        return map.designationManager.DesignationOn(tree, DesignationDefOf.HarvestPlant) != null || map.designationManager.DesignationOn(tree, DesignationDefOf.CutPlant) != null;
    }

    private static HashSet<Thing> Queued(List<Pawn> colonists)
    {
        var queued = new HashSet<Thing>();
        foreach (Pawn pawn in colonists)
        {
            IEnumerable<Job> jobs = (pawn.jobs?.jobQueue?.Select(entry => entry.job) ?? Enumerable.Empty<Job>()).Append(pawn.CurJob);
            foreach (Job job in jobs.Where(job => job?.def == JobDefOf.Harvest))
            {
                queued.UnionWith((job.targetQueueA ?? new List<LocalTargetInfo>()).Append(job.targetA).Where(target => target.HasThing).Select(target => target.Thing));
            }
        }
        return queued;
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
        if (needs.Wood >= PlannerWeights.Build.StoneWoodFloor && !needs.TreesSpared || needs.StoneWanted <= 0)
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
        if (needs.Wood >= PlannerWeights.Build.StoneWoodFloor && !needs.TreesSpared || needs.StoneWanted <= 0)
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
            BillService.Ensure(table, recipe, BillRepeatModeDefOf.TargetCount, needs.StoneWanted, needs.StoneWanted, true, false, Concerns.Stone, worker, state, out bool made);
            if (made)
            {
                return 1;
            }
        }
        return 0;
    }
}
