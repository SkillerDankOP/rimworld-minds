using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal sealed class ChainStep
{
    internal string Action;
    internal ThingDef Product;
    internal int Count;
    internal readonly List<Thing> Targets = new();
    internal Thing Bench;
    internal ThingDef BenchDef;
    internal ThingDef Stuff;
    internal IntVec3 Cell = IntVec3.Invalid;
    internal Rot4 Rotation = Rot4.North;
    internal RecipeDef Recipe;
    internal ThingDef Measure;
    internal float Cost;
    internal float Ticks;
    internal float Wait;
    internal readonly List<ChainStep> Inputs = new();

    internal float Total => Cost + Inputs.Sum(i => i.Total);
    internal float Work => Ticks + Inputs.Sum(i => i.Work);
    internal float Waits => Wait + Inputs.Sum(i => i.Waits);
    internal float Lead => Work / Math.Max(0.01f, PlannerWeights.Supply.WorkShare) + Waits;
    internal int Size => (Action == null ? 0 : 1) + Inputs.Sum(i => i.Size);
    internal int Constructs => (Action == "construct" ? 1 : 0) + Inputs.Sum(i => i.Constructs);
    internal IEnumerable<ChainStep> All => Inputs.SelectMany(i => i.All).Prepend(this);
}

internal sealed class AcquisitionPlanner
{
    private readonly Map map;
    private readonly ColonyMindComponent state;
    private readonly List<Pawn> colonists;
    private readonly IntVec3 anchor;
    private readonly CapacityContract limits;
    private readonly AcquisitionLimits bounds;
    private readonly HashSet<int> used = new();
    private Dictionary<ThingDef, int> reserved = new();
    private int expansions;
    private readonly List<string> blockers = new();
    private readonly Dictionary<ThingDef, int> claimed = new();
    private HashSet<IntVec3> sited = new();
    private readonly Dictionary<int, bool> billSpace = new();
    private readonly Dictionary<int, bool> pendingBillSpace = new();
    internal string Blocker => blockers.Count == 0 ? null : string.Join(";", blockers);
    internal int Expansions => expansions;
    internal Dictionary<ThingDef, int> Reserved => reserved;

    internal (Dictionary<ThingDef, int> reserved, HashSet<int> used, HashSet<IntVec3> sited) Save() => (new(reserved), new(used), sited);

    internal void Load((Dictionary<ThingDef, int> reserved, HashSet<int> used, HashSet<IntVec3> sited) saved)
    {
        reserved = new Dictionary<ThingDef, int>(saved.reserved);
        used.Clear();
        used.UnionWith(saved.used);
        sited = saved.sited;
    }

    private int Unclaimed(ThingDef def)
    {
        if (!claimed.TryGetValue(def, out int taken)) claimed[def] = taken = CapacityPlanner.StockClaimed(state, def, null, Outbid);
        return Math.Max(0, Acquisition.Accessible(map, def) - taken - reserved.GetValueOrDefault(def));
    }

    internal AcquisitionPlanner(ColonyMindComponent state)
    {
        this.state = state;
        map = state.map;
        colonists = ColonyNeeds.ColonistsOf(map).Where(p => Authority.Able(p) && p.Spawned && p.workSettings?.EverWork == true).ToList();
        anchor = BuildPlanner.Anchor(map);
        limits = CapacityContract.Current;
        bounds = limits.Acquisition;
    }

    private void Block(string reason)
    {
        if (blockers.Count < bounds.MaxAlternatives && !blockers.Contains(reason)) blockers.Add(reason);
    }

    internal ChainStep Material(ThingDef def, int count, int depth, HashSet<ThingDef> visiting)
    {
        if (def == null || count <= 0) return new ChainStep();
        if (++expansions > bounds.MaxExpansions) { Block("expansion_budget"); return null; }
        int take = Math.Min(Unclaimed(def), count);
        reserved[def] = reserved.GetValueOrDefault(def) + take;
        int need = count - take;
        if (need <= 0) return new ChainStep();
        if (depth >= bounds.MaxDepth) { Block("depth_budget:" + def.defName); return null; }
        if (!visiting.Add(def)) { Block("cycle:" + def.defName); return null; }
        try
        {
            ChainStep best = null;
            Dictionary<ThingDef, int> bestReserved = null;
            HashSet<int> bestUsed = null;
            HashSet<IntVec3> bestSited = null;
            foreach (Func<ChainStep> option in Options(def, need, depth, visiting))
            {
                var keepReserved = new Dictionary<ThingDef, int>(reserved);
                var keepUsed = new HashSet<int>(used);
                var keepSited = sited;
                ChainStep step = option();
                if (step != null && step.Total <= bounds.MaxCost && step.Constructs <= 1 && step.Size < limits.MaxNodes
                    && (best == null || step.Total < best.Total))
                {
                    best = step;
                    bestReserved = new Dictionary<ThingDef, int>(reserved);
                    bestUsed = new HashSet<int>(used);
                    bestSited = sited;
                }
                reserved = keepReserved;
                used.Clear();
                used.UnionWith(keepUsed);
                sited = keepSited;
            }
            if (best == null) { Block("no_source:" + def.defName); return null; }
            reserved = bestReserved;
            used.Clear();
            used.UnionWith(bestUsed);
            sited = bestSited;
            return best;
        }
        finally
        {
            visiting.Remove(def);
        }
    }

    private IEnumerable<Func<ChainStep>> Options(ThingDef def, int need, int depth, HashSet<ThingDef> visiting)
    {
        yield return () => Harvest(def, need);
        yield return () => Mine(def, need);
        yield return () => Salvage(def, need);
        yield return () => Hunt(def, need, depth, visiting);
        yield return () => Gather(def, need);
        yield return () => Grow(def, need);
        foreach (RecipeDef recipe in CapabilityIndex.Recipes(def).Take(limits.MaxRecipes))
            yield return () => Recipe(def, recipe, need, depth, visiting);
        yield return () => Trade(def, need);
    }

    internal ChainStep Capability(ThingDef crop, int depth, bool sow)
    {
        ChainStep unlock = null;
        if (!Sowing.Available(crop, map))
        {
            foreach (ThingDef item in Sowing.Unlockers(crop))
            {
                if (Acquisition.Ineffective(state, "unlock:" + item.defName + ":" + crop.defName)) continue;
                var keepReserved = new Dictionary<ThingDef, int>(reserved);
                var keepUsed = new HashSet<int>(used);
                var keepSited = sited;
                ChainStep input = Material(item, 1, depth + 1, new HashSet<ThingDef>());
                if (input != null && colonists.Count > 0)
                {
                    var step = new ChainStep { Action = "unlock", Product = item, Measure = crop, Count = 1, Cost = bounds.UnlockCost };
                    step.Inputs.Add(input);
                    if (unlock == null || step.Total < unlock.Total) { unlock = step; continue; }
                }
                reserved = keepReserved;
                used.Clear();
                used.UnionWith(keepUsed);
                sited = keepSited;
            }
            if (unlock == null) { Block("no_unlocker:" + crop.defName); return null; }
        }
        if (!sow) return unlock;
        if (!HasGrower(crop))
        {
            Block("no_grower");
            return unlock;
        }
        var field = new ChainStep { Action = "sow", Product = crop, Count = 1, Cost = bounds.SowCost };
        if (unlock != null) field.Inputs.Add(unlock);
        return field;
    }

    private bool HasGrower(ThingDef crop) => colonists.Any(p => !p.WorkTypeIsDisabled(WorkTypeDefOf.Growing)
        && p.skills?.GetSkill(SkillDefOf.Plants)?.Level >= crop.plant.sowMinSkill);

    private bool Can(WorkTypeDef work) => work != null && colonists.Any(p => !p.WorkTypeIsDisabled(work));

    private static int indexed = -1;
    private static readonly Dictionary<ThingDef, List<ThingDef>> plantsOf = new();
    private static readonly Dictionary<ThingDef, List<ThingDef>> rocksOf = new();

    private static List<ThingDef> Producers(ThingDef def, bool plant)
    {
        if (indexed != DefDatabase<ThingDef>.AllDefsListForReading.Count)
        {
            plantsOf.Clear();
            rocksOf.Clear();
            foreach (ThingDef source in DefDatabase<ThingDef>.AllDefsListForReading)
            {
                ThingDef made = source.plant?.harvestedThingDef ?? (source.mineable ? source.building?.mineableThing : null);
                if (made == null) continue;
                Dictionary<ThingDef, List<ThingDef>> into = source.plant != null ? plantsOf : rocksOf;
                if (!into.TryGetValue(made, out List<ThingDef> list)) into[made] = list = new List<ThingDef>();
                list.Add(source);
            }
            indexed = DefDatabase<ThingDef>.AllDefsListForReading.Count;
        }
        return (plant ? plantsOf : rocksOf).TryGetValue(def, out List<ThingDef> found) ? found : new List<ThingDef>();
    }

    private float Factor(WorkTypeDef work, StatDef stat) =>
        Mathf.Clamp01(colonists.Where(p => !p.WorkTypeIsDisabled(work)).Select(p => p.GetStatValue(stat)).DefaultIfEmpty(0f).Max());

    private float Speed(StatDef stat) => Math.Max(0.1f, colonists.Select(p => p.GetStatValue(stat)).DefaultIfEmpty(1f).Max());

    private float Travel(IntVec3 cell) => 2f * cell.DistanceTo(anchor) * 60f / Math.Max(0.1f, colonists.Select(p => p.GetStatValue(StatDefOf.MoveSpeed)).DefaultIfEmpty(1f).Max());

    internal float Outbid;

    private bool Free(Thing thing) => !used.Contains(thing.thingIDNumber) && !CapacityPlanner.ResourceClaimed(state, thing.thingIDNumber, null, Outbid);

    private bool Reachable(Thing thing, PathEndMode mode) => colonists.Any(p => p.CanReach(thing, mode, Danger.Some));

    private ChainStep Targeted(string action, ThingDef product, int count, IEnumerable<(Thing thing, int yield, float work)> candidates, float unit, PathEndMode mode)
    {
        var step = new ChainStep { Action = action, Product = product, Count = count, Cost = unit };
        int sum = 0;
        foreach ((Thing thing, int yield, float work) in candidates.OrderBy(c => c.thing.Position.DistanceToSquared(anchor)).ThenBy(c => c.thing.thingIDNumber).Take(bounds.MaxTargets * 4))
        {
            if (sum >= count || step.Targets.Count >= bounds.MaxTargets) break;
            if (yield <= 0 || !Free(thing) || !Reachable(thing, mode)) continue;
            step.Targets.Add(thing);
            used.Add(thing.thingIDNumber);
            sum += yield;
            step.Cost += (work + Travel(thing.Position)) / limits.EffortScaleTicks;
            step.Ticks += work + Travel(thing.Position);
        }
        if (step.Targets.Count == 0) return null;
        if (sum < count) { Block($"{action}_short:{product.defName}"); return null; }
        return step;
    }

    private ChainStep Harvest(ThingDef def, int need)
    {
        if (!Can(WorkTypeDefOf.PlantCutting)) return null;
        float speed = Speed(StatDefOf.PlantWorkSpeed);
        float factor = Factor(WorkTypeDefOf.PlantCutting, StatDefOf.PlantHarvestYield);
        IEnumerable<(Thing, int, float)> plants = Producers(def, plant: true).SelectMany(d => map.listerThings.ThingsOfDef(d)).OfType<Plant>()
            .Where(p => p.Spawned && p.def.plant?.harvestedThingDef == def && p.HarvestableNow && !p.Position.Fogged(map) && !p.IsForbidden(Faction.OfPlayer)
                && map.zoneManager.ZoneAt(p.Position) is not Zone_Growing && map.designationManager.AllDesignationsOn(p).All(d => d.def != DesignationDefOf.HarvestPlant && d.def != DesignationDefOf.CutPlant))
            .Select(p => ((Thing)p, Mathf.FloorToInt(p.YieldNow() * factor), p.def.plant.harvestWork / speed));
        return Targeted("harvest", def, need, plants, bounds.HarvestCost, PathEndMode.Touch);
    }

    private ChainStep Mine(ThingDef def, int need)
    {
        if (!Can(WorkTypeDefOf.Mining)) return null;
        float speed = Speed(StatDefOf.MiningSpeed);
        float factor = Factor(WorkTypeDefOf.Mining, StatDefOf.MiningYield);
        IEnumerable<(Thing, int, float)> rocks = Producers(def, plant: false).SelectMany(d => map.listerThings.ThingsOfDef(d))
            .Where(t => t.Spawned && !t.Position.Fogged(map) && map.designationManager.DesignationAt(t.Position, DesignationDefOf.Mine) == null
                && map.designationManager.DesignationAt(t.Position, DesignationDefOf.MineVein) == null && SitePlan.MineAllowed(map, t.Position))
            .Select(t => (t, Mathf.FloorToInt(Math.Max(1, t.def.building.EffectiveMineableYield) * t.def.building.mineableDropChance * factor), t.MaxHitPoints / speed));
        return Targeted("mine", def, need, rocks, bounds.HarvestCost, PathEndMode.Touch);
    }

    private ChainStep Salvage(ThingDef def, int need)
    {
        if (!Can(WorkTypeDefOf.Construction)) return null;
        float speed = Speed(StatDefOf.ConstructionSpeed);
        IEnumerable<(Thing, int, float)> ruins = map.listerBuildings.allBuildingsNonColonist
            .Where(b => b.Spawned && !b.Position.Fogged(map) && b.DeconstructibleBy(Faction.OfPlayer).Accepted
                && map.designationManager.DesignationOn(b, DesignationDefOf.Deconstruct) == null && map.designationManager.DesignationOn(b, DesignationDefOf.Uninstall) == null)
            .Select(b => ((Thing)b, Refund(b, def), Mathf.Clamp(b.GetStatValue(StatDefOf.WorkToBuild), 20f, 3000f) / speed));
        return Targeted("deconstruct", def, need, ruins.Where(r => r.Item2 > 0), bounds.HarvestCost, PathEndMode.Touch);
    }

    internal static int Refund(Building building, ThingDef def) => building.def.CostListAdjusted(building.Stuff)
        .Where(c => c.thingDef == def).Sum(c => Math.Min(Mathf.FloorToInt(c.count * building.def.resourcesFractionWhenDeconstructed), c.count));

    private RecipeDef Butcher(ThingDef corpse) => DefDatabase<RecipeDef>.AllDefsListForReading.Where(r => r.specialProducts?.Contains(SpecialProductType.Butchery) == true
            && r.fixedIngredientFilter?.Allows(corpse) == true && r.AvailableNow && !Acquisition.Ineffective(state, "recipe:" + r.defName))
        .OrderBy(r => r.workAmount).ThenBy(r => r.defName, StringComparer.Ordinal).FirstOrDefault();

    internal ChainStep Craft(ThingDef product, RecipeDef recipe, ThingDef stuff, ChainStep material)
    {
        if (material == null || recipe == null) return null;
        ChainStep step = Bill(product, recipe, 1, 0, new HashSet<ThingDef>(), material);
        if (step != null) step.Stuff = stuff;
        return step;
    }

    private ChainStep Hunt(ThingDef def, int need, int depth, HashSet<ThingDef> visiting)
    {
        StatDef Amount(Pawn p) => p.RaceProps.meatDef == def ? StatDefOf.MeatAmount : StatDefOf.LeatherAmount;
        var corpses = new List<Corpse>();
        int stocked = 0;
        foreach (Corpse corpse in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>()
            .Where(c => c.Spawned && c.InnerPawn != null && (c.InnerPawn.RaceProps.meatDef == def || c.InnerPawn.RaceProps.leatherDef == def) && c.GetRotStage() == RotStage.Fresh
                && !c.IsForbidden(Faction.OfPlayer) && !c.Position.Fogged(map) && Free(c) && Reachable(c, PathEndMode.ClosestTouch))
            .OrderBy(c => c.Position.DistanceToSquared(anchor)).ThenBy(c => c.thingIDNumber))
        {
            if (stocked >= need || corpses.Count >= bounds.MaxTargets) break;
            int yield = (int)corpse.InnerPawn.GetStatValue(Amount(corpse.InnerPawn));
            if (yield <= 0 || corpses.Count > 0 && Butcher(corpses[0].def)?.fixedIngredientFilter.Allows(corpse.def) != true) continue;
            corpses.Add(corpse);
            used.Add(corpse.thingIDNumber);
            stocked += yield;
        }
        if (corpses.Count > 0 && stocked >= need && Butcher(corpses[0].def) is RecipeDef carve) return Bill(def, carve, corpses.Count, depth, visiting, new ChainStep());
        if (!colonists.Any(p => !p.WorkTypeIsDisabled(WorkTypeDefOf.Hunting) && WorkGiver_HunterHunt.HasHuntingWeapon(p))) return null;
        List<Pawn> prey = map.mapPawns.AllPawnsSpawned
            .Where(p => p.RaceProps.Animal && p.Faction == null && !p.Dead && !p.Downed && !p.InMentalState && !p.Position.Fogged(map)
                && (p.RaceProps.meatDef == def || p.RaceProps.leatherDef == def) && p.RaceProps.corpseDef != null).ToList();
        if (prey.Count == 0) return null;
        var (risk, effort) = FoodSecurity.HuntEstimates(colonists, map);
        if (risk == null) return null;
        need -= stocked;
        ChainStep best = null;
        foreach (IGrouping<ThingDef, Pawn> race in prey
            .Where(p => map.designationManager.DesignationOn(p, DesignationDefOf.Hunt) != null || risk(p) <= FoodSecurity.SafeHuntLoss)
            .GroupBy(p => p.def).OrderBy(g => g.Key.defName, StringComparer.Ordinal))
        {
            ThingDef corpse = race.Key.race.corpseDef;
            RecipeDef butcher = Butcher(corpse);
            if (butcher == null) continue;
            int carcasses = corpses.Count(c => butcher.fixedIngredientFilter.Allows(c.def));
            int short_ = need + corpses.Where(c => !butcher.fixedIngredientFilter.Allows(c.def)).Sum(c => (int)c.InnerPawn.GetStatValue(Amount(c.InnerPawn)));
            StatDef amount = race.Key.race.meatDef == def ? StatDefOf.MeatAmount : StatDefOf.LeatherAmount;
            var keepReserved = new Dictionary<ThingDef, int>(reserved);
            var keepUsed = new HashSet<int>(used);
            var keepSited = sited;
            ChainStep hunt = Targeted("hunt", corpse, short_, race.Select(p => ((Thing)p, (int)p.GetStatValue(amount), effort(p))), bounds.HuntCost, PathEndMode.Touch);
            if (hunt != null)
            {
                hunt.Count = hunt.Targets.Count;
                ChainStep bill = Bill(def, butcher, hunt.Targets.Count + carcasses, depth, visiting, hunt);
                if (bill != null && (best == null || bill.Total < best.Total)) { best = bill; continue; }
            }
            reserved = keepReserved;
            used.Clear();
            used.UnionWith(keepUsed);
            sited = keepSited;
        }
        return best;
    }

    private ChainStep Gather(ThingDef def, int need)
    {
        if (!Can(WorkTypeDefOf.Handling)) return null;
        IEnumerable<(Thing, int, float)> animals = map.mapPawns.SpawnedColonyAnimals.Where(p => !p.Dead && !p.Downed).Select(p =>
        {
            int yield = 0;
            if (p.TryGetComp<CompShearable>() is CompShearable shear && shear.Props.woolDef == def && (shear.ActiveAndFull || shear.Fullness > 0f)) yield += shear.Props.woolAmount;
            if (p.TryGetComp<CompMilkable>() is CompMilkable milk && milk.Props.milkDef == def && milk.ActiveAndFull) yield += milk.Props.milkAmount;
            return ((Thing)p, yield, 400f);
        });
        ChainStep step = Targeted("animal", def, need, animals, bounds.HarvestCost, PathEndMode.Touch);
        if (step != null)
            step.Wait = step.Targets.OfType<Pawn>().Select(p => p.TryGetComp<CompShearable>() is CompShearable shear && shear.Props.woolDef == def && !shear.ActiveAndFull
                ? (1f - shear.Fullness) * shear.Props.shearIntervalDays * GenDate.TicksPerDay : 0f).DefaultIfEmpty(0f).Max();
        return step;
    }

    private ChainStep Grow(ThingDef def, int need)
    {
        if (!Can(WorkTypeDefOf.Growing)) return null;
        ChainStep best = null;
        foreach (ThingDef crop in DefDatabase<ThingDef>.AllDefsListForReading.Where(c => c.plant?.harvestedThingDef == def && c.plant.Sowable && c.plant.harvestYield > 0f
            && Sowing.Available(c, map) && Acquisition.FieldCrop(c, map) && HasGrower(c)))
        {
            float ripe = FoodSecurity.RipeDays(map, crop);
            if (ripe >= float.MaxValue / 2f) continue;
            float each = crop.plant.harvestYield * (crop.plant.harvestYieldAffectedByDifficulty ? Find.Storyteller.difficulty.cropYieldFactor : 1f);
            int plants = (int)Math.Ceiling(need / Math.Max(0.01f, each));
            float work = plants * (crop.plant.sowWork + crop.plant.harvestWork) / Speed(StatDefOf.PlantWorkSpeed);
            var step = new ChainStep { Action = "sow", Product = crop, Count = 1, Cost = bounds.SowCost + work / limits.EffortScaleTicks, Ticks = work, Wait = ripe * GenDate.TicksPerDay };
            if (best == null || step.Lead < best.Lead) best = step;
        }
        return best;
    }

    private ChainStep Recipe(ThingDef def, RecipeDef recipe, int need, int depth, HashSet<ThingDef> visiting)
    {
        if (!recipe.AvailableNow || Acquisition.Ineffective(state, "recipe:" + recipe.defName)) return null;
        int per = recipe.products?.Where(p => p.thingDef == def).Sum(p => p.count) ?? 0;
        if (per <= 0) return null;
        int iterations = (int)Math.Ceiling(need / (double)per);
        if (iterations > limits.MaxBillCount) return null;
        return Bill(def, recipe, iterations, depth, visiting, null);
    }

    private ChainStep Bill(ThingDef measure, RecipeDef recipe, int iterations, int depth, HashSet<ThingDef> visiting, ChainStep feed)
    {
        if (!colonists.Any(recipe.PawnSatisfiesSkillRequirements)) { Block("skill:" + recipe.defName); return null; }
        List<WorkTypeDef> work = Acquisition.WorkTypes(recipe);
        if (!work.Any(Can)) { Block("work:" + recipe.defName); return null; }
        float effort = recipe.workAmount >= 0f || recipe.products.NullOrEmpty() ? Math.Max(0f, recipe.workAmount)
            : recipe.WorkAmountForStuff(GenStuff.DefaultStuffFor(recipe.products[0].thingDef));
        var step = new ChainStep { Action = "bill", Recipe = recipe, Count = iterations, Measure = measure,
            Cost = limits.BillCost + iterations * effort / limits.EffortScaleTicks, Ticks = iterations * effort };
        HashSet<ThingDef> users = CapabilityIndex.Users(recipe);
        step.Bench = ExistingBench(users);
        if (step.Bench == null)
        {
            ChainStep bench = Bench(users, depth, visiting);
            if (bench == null) { Block("no_bench:" + recipe.defName); return null; }
            step.Inputs.Add(bench);
        }
        if (feed != null) step.Inputs.Add(feed);
        else
        {
            foreach (IngredientCount ingredient in recipe.ingredients.Where(i => i.GetBaseCount() > 0f))
            {
                ChainStep input = Ingredient(recipe, ingredient, iterations, depth, visiting);
                if (input == null) return null;
                step.Inputs.Add(input);
            }
        }
        return step;
    }

    internal Building ExistingBench(HashSet<ThingDef> users) => map.listerBuildings.allBuildingsColonist
        .Where(b => users.Contains(b.def) && b is IBillGiver g && g.BillStack != null && g.CurrentlyUsableForBills()
            && !b.IsBurning() && !b.IsForbidden(Faction.OfPlayer) && Reachable(b, PathEndMode.InteractionCell) && HasBillSpace(b, g))
        .OrderByDescending(b => Sheltered(BuildService.Footprint(map, b.def, b.Position, b.Rotation)))
        .ThenBy(b => b.Position.DistanceToSquared(anchor)).ThenBy(b => b.thingIDNumber).FirstOrDefault();

    private bool HasBillSpace(Building bench, IBillGiver giver)
    {
        if (giver.BillStack.Count < BillStack.MaxCount) return true;
        if (!billSpace.TryGetValue(bench.thingIDNumber, out bool free))
            billSpace[bench.thingIDNumber] = free = Economy.Production.ObsoleteAtFullBench(state, giver) != null;
        return free;
    }

    private ChainStep Ingredient(RecipeDef recipe, IngredientCount ingredient, int iterations, int depth, HashSet<ThingDef> visiting)
    {
        IEnumerable<ThingDef> allowed = ingredient.IsFixedIngredient ? new[] { ingredient.FixedIngredient }
            : ingredient.filter.AllowedThingDefs.Where(d => recipe.fixedIngredientFilter?.Allows(d) != false && recipe.defaultIngredientFilter?.Allows(d) != false);
        ChainStep best = null;
        Dictionary<ThingDef, int> bestReserved = null;
        HashSet<int> bestUsed = null;
        HashSet<IntVec3> bestSited = null;
        foreach (ThingDef candidate in allowed.OrderByDescending(d => Acquisition.Accessible(map, d)).ThenBy(d => d.BaseMarketValue).ThenBy(d => d.defName, StringComparer.Ordinal).Take(bounds.MaxAlternatives))
        {
            var keepReserved = new Dictionary<ThingDef, int>(reserved);
            var keepUsed = new HashSet<int>(used);
            var keepSited = sited;
            ChainStep input = Material(candidate, ingredient.CountRequiredOfFor(candidate, recipe) * iterations, depth + 1, visiting);
            if (input != null && (best == null || input.Total < best.Total))
            {
                best = input;
                bestReserved = new Dictionary<ThingDef, int>(reserved);
                bestUsed = new HashSet<int>(used);
                bestSited = sited;
            }
            reserved = keepReserved;
            used.Clear();
            used.UnionWith(keepUsed);
            sited = keepSited;
        }
        if (best == null) return null;
        reserved = bestReserved;
        used.Clear();
        used.UnionWith(bestUsed);
        sited = bestSited;
        return best;
    }

    private ChainStep Bench(HashSet<ThingDef> users, int depth, HashSet<ThingDef> visiting)
    {
        string Unbuildable(ThingDef d)
        {
            float work = d.GetStatValueAbstract(StatDefOf.WorkToBuild);
            if (!d.BuildableByPlayer) return "not_buildable";
            if (!d.IsResearchFinished) return "research";
            if (d.comps.Any(c => c is CompProperties_Power or CompProperties_Refuelable)) return "power_or_fuel";
            if (work <= 0f ? !d.CostList.NullOrEmpty() : !BuildPlanner.Buildable(d) || !Can(WorkTypeDefOf.Construction)) return "construction";
            return null;
        }
        foreach (ThingDef def in users.OrderBy(d => d.GetStatValueAbstract(StatDefOf.WorkToBuild) + (d.CostList?.Sum(c => c.count) ?? 0)).ThenBy(d => d.defName, StringComparer.Ordinal))
        {
            if (Unbuildable(def) is string why) { Block($"bench_{why}:{def.defName}"); continue; }
            if (BenchPending(def)) { Block("bench_pending:" + def.defName); continue; }
            if (LegacySpacePending(def)) { Block("bench_slot_pending:" + def.defName); continue; }
            IEnumerable<ThingDef> stuffs = def.MadeFromStuff
                ? GenStuff.AllowedStuffsFor(def).Where(s => s.IsStuff && s.stuffProps.CanMake(def))
                    .OrderByDescending(s => Acquisition.Accessible(map, s)).ThenBy(s => s.BaseMarketValue).ThenBy(s => s.defName, StringComparer.Ordinal).Take(bounds.MaxAlternatives)
                : new ThingDef[] { null };
            foreach (ThingDef stuff in stuffs)
            {
                var keepSited = sited;
                if (!Site(def, stuff, out IntVec3 cell, out Rot4 rot)) { Block("no_site:" + def.defName); break; }
                var keepReserved = new Dictionary<ThingDef, int>(reserved);
                var keepUsed = new HashSet<int>(used);
                var step = new ChainStep { Action = "construct", BenchDef = def, Stuff = stuff, Cell = cell, Rotation = rot,
                    Cost = limits.ConstructionCost + def.GetStatValueAbstract(StatDefOf.WorkToBuild, stuff) / limits.EffortScaleTicks,
                    Ticks = def.GetStatValueAbstract(StatDefOf.WorkToBuild, stuff) };
                bool fed = true;
                foreach (ThingDefCountClass cost in def.CostListAdjusted(stuff, false))
                {
                    ChainStep input = Material(cost.thingDef, cost.count, depth + 1, visiting);
                    if (input == null) { fed = false; break; }
                    step.Inputs.Add(input);
                }
                if (fed) return step;
                reserved = keepReserved;
                used.Clear();
                used.UnionWith(keepUsed);
                sited = keepSited;
            }
        }
        return null;
    }

    internal bool BenchPending(ThingDef def) => new[] { ThingRequestGroup.Blueprint, ThingRequestGroup.BuildingFrame }
        .SelectMany(map.listerThings.ThingsInGroup).Any(t => t.Faction == Faction.OfPlayer && t.def.entityDefToBuild == def
            && !t.IsForbidden(Faction.OfPlayer) && Reachable(t, PathEndMode.Touch));

    internal bool LegacySpacePending(ThingDef def)
    {
        foreach (Building bench in map.listerThings.ThingsOfDef(def).OfType<Building>())
        {
            if (bench.Faction != Faction.OfPlayer || bench is not IBillGiver giver || giver.BillStack == null || giver.BillStack.Count < BillStack.MaxCount
                || !giver.CurrentlyUsableForBills() || bench.IsForbidden(Faction.OfPlayer) || bench.IsBurning() || !Reachable(bench, PathEndMode.InteractionCell)) continue;
            if (!pendingBillSpace.TryGetValue(bench.thingIDNumber, out bool pending))
                pendingBillSpace[bench.thingIDNumber] = pending = Economy.Production.LegacyBillSlotPending(state, giver);
            if (pending) return true;
        }
        return false;
    }

    private bool Sheltered(IEnumerable<IntVec3> cells) => cells.All(c => c.InBounds(map) && c.Roofed(map) && RoomFacts.Enclosed(c.GetRoom(map)));

    private bool Site(ThingDef def, ThingDef stuff, out IntVec3 found, out Rot4 rotation)
    {
        found = IntVec3.Invalid;
        rotation = Rot4.North;
        string role = RoomPlanner.RoleOf(def);
        foreach (PlannedRoom room in state.rooms.Where(r => r.role == role && r.rect.CenterCell.InHorDistOf(anchor, limits.SiteRadius)
            && RoomPlanner.Built(map, r)).OrderBy(r => r.rect.CenterCell.DistanceToSquared(anchor)).Take(bounds.MaxAlternatives))
        {
            Room live = room.rect.CenterCell.GetRoom(map);
            if (!RoomFacts.Enclosed(live) || live.Role != RoomRoleDefOf.None && live.Role?.defName != "Room"
                && RoomPlanner.RoleKey(live.Role?.defName) != role) continue;
            bool Fits(RoomPlanner.Spot spot)
            {
                if (spot.Reserve) return true;
                var footprint = BuildService.Footprint(map, def, spot.Cell, spot.Rot).ToList();
                return Sheltered(footprint) && footprint.All(c => RoomFacts.RoomOf(map, c) == live && SiteFree(c) && map.zoneManager.ZoneAt(c) == null)
                    && GenAdj.OccupiedRect(spot.Cell, spot.Rot, def.size).Cells.All(c => c.GetFirstItem(map) == null)
                    && BuildService.Placeable(map, def, spot.Cell, spot.Rot, stuff)
                    && colonists.Any(p => def.hasInteractionCell ? p.CanReach(footprint[^1], PathEndMode.OnCell, Danger.Some)
                        : p.CanReach(spot.Cell, PathEndMode.Touch, Danger.Some));
            }
            var pieces = new List<RoomPlanner.Piece> { new() { Def = def, Stuff = stuff, Count = 1 } };
            List<RoomPlanner.Spot> spots = RoomPlanner.RoomFurniture(map, room, pieces, Fits);
            if (spots == null) continue;
            RoomPlanner.Spot spot = spots.First(s => !s.Reserve);
            ReserveSite(BuildService.Footprint(map, def, spot.Cell, spot.Rot));
            found = spot.Cell;
            rotation = spot.Rot;
            return true;
        }
        foreach ((IntVec3 cell, _, _, _) in SiteSearch.Footprints(map, SiteSearch.Radial(map, anchor, limits.SiteRadius, limits.MaxSiteChecks), def,
            new[] { Rot4.North }, r => r.Cells.All(c => BuildPlanner.BuildCell(map, c, null, state) && SiteFree(c) && CompatibleRoom(c, role)),
            u => u.InBounds(map) && u.Standable(map) && SiteFree(u) && CompatibleRoom(u, role)
                && colonists.Any(p => p.CanReach(u, PathEndMode.OnCell, Danger.Some)),
            stuff, reach: c => colonists.Any(p => p.CanReach(c, PathEndMode.Touch, Danger.Some))))
        {
            ReserveSite(BuildService.Footprint(map, def, cell, Rot4.North));
            found = cell;
            return true;
        }
        return false;
    }

    private bool SiteFree(IntVec3 cell) => !BuildPlanner.HasConstruction(map, cell) && !CapacityPlanner.CellClaimed(state, cell) && !sited.Contains(cell);

    private void ReserveSite(IEnumerable<IntVec3> cells)
    {
        sited = new HashSet<IntVec3>(sited);
        sited.UnionWith(cells);
    }

    private bool CompatibleRoom(IntVec3 cell, string role)
    {
        Room room = cell.GetRoom(map);
        return !RoomFacts.Enclosed(room) || RoomPlanner.RoleKey(room.Role?.defName) == role;
    }

    private ChainStep Trade(ThingDef def, int need)
    {
        if (!def.tradeability.TraderCanSell()) return null;
        Pawn negotiator = Acquisition.Negotiator(colonists);
        if (negotiator == null) return null;
        int silver = map.resourceCounter.Silver;
        foreach (Pawn trader in map.mapPawns.AllPawnsSpawned.Where(p => p.trader != null && p.CanTradeNow && !p.HostileTo(Faction.OfPlayer) && Free(p))
            .OrderBy(p => p.Position.DistanceToSquared(anchor)).ThenBy(p => p.thingIDNumber))
        {
            int stocked = trader.Goods.Where(t => t.def == def).Sum(t => t.stackCount);
            float price = def.BaseMarketValue * need * 1.5f;
            if (stocked < need || price > silver || !negotiator.CanReach(trader, PathEndMode.Touch, Danger.Some)) continue;
            used.Add(trader.thingIDNumber);
            var step = new ChainStep { Action = "trade", Product = def, Count = need, Cost = bounds.TradeCost + need * limits.MaterialCost + Travel(trader.Position) / limits.EffortScaleTicks,
                Ticks = Travel(trader.Position) };
            step.Targets.Add(trader);
            return step;
        }
        return null;
    }
}
