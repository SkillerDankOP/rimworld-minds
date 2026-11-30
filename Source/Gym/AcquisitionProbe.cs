using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using Verse;
using WaylithMinds.Colony;

namespace WaylithMinds.Gym;

internal static class AcquisitionProbe
{
    private static string scenario;
    private static ThingDef crop;
    private static ThingDef product;
    private static ThingDef bed;
    private static int construction = -1;
    private static IntVec3 site = IntVec3.Invalid;
    private static int fixturePlants;
    private static int naturalPlants;
    private static readonly List<string> removed = new();

    internal static Dictionary<string, object> Plan(Map map, JsonObject args)
    {
        ColonyMindComponent state = ColonyMindComponent.For(map);
        string cropName = args["crop"]?.GetValue<string>();
        string defName = args["def"]?.GetValue<string>();
        int count = args["count"]?.GetValue<int>() ?? 1;
        var target = cropName != null
            ? new CapacityTarget { Kind = Acquisition.Sow, Def = cropName, Count = 1, Reason = "probe" }
            : new CapacityTarget { Kind = Acquisition.Material, Def = defName, Count = count, Reason = "probe" };
        int things = map.listerThings.AllThings.Count;
        int designations = map.designationManager.AllDesignations.Count;
        int bills = map.listerBuildings.allBuildingsColonist.OfType<IBillGiver>().Sum(g => g.BillStack?.Count ?? 0);
        object random = AccessTools.Property(typeof(Rand), "StateCompressed").GetValue(null);
        var planner = new AcquisitionPlanner(state);
        ChainStep chain;
        Rand.PushState();
        try { chain = Acquisition.Plan(planner, map, target); }
        finally { Rand.PopState(); }
        bool mutated = map.listerThings.AllThings.Count != things || map.designationManager.AllDesignations.Count != designations
            || map.listerBuildings.allBuildingsColonist.OfType<IBillGiver>().Sum(g => g.BillStack?.Count ?? 0) != bills
            || !Equals(random, AccessTools.Property(typeof(Rand), "StateCompressed").GetValue(null));
        return new Dictionary<string, object>
        {
            ["target"] = JsonSerializer.SerializeToNode(target, ColonyDecisionContract.Json),
            ["feasible"] = chain != null && chain.Size > 0,
            ["blocker"] = planner.Blocker,
            ["expansions"] = planner.Expansions,
            ["cost"] = chain == null ? null : Math.Round(chain.Total, 3),
            ["chain"] = chain == null ? null : Describe(chain),
            ["mutated"] = mutated,
        };
    }

    private static Dictionary<string, object> Describe(ChainStep step) => new()
    {
        ["action"] = step.Action ?? "stock",
        ["product"] = step.Product?.defName ?? step.Recipe?.defName ?? step.BenchDef?.defName,
        ["measure"] = step.Measure?.defName,
        ["count"] = step.Count,
        ["targets"] = step.Targets.Select(t => t.def.defName).GroupBy(d => d).ToDictionary(g => g.Key, g => g.Count()),
        ["bench"] = step.Bench?.def.defName ?? step.BenchDef?.defName,
        ["cost"] = Math.Round(step.Cost, 3),
        ["inputs"] = step.Inputs.Select(Describe).ToList(),
    };

    internal static Dictionary<string, object> Run(Map map, JsonObject args)
    {
        string name = args["case"].GetValue<string>();
        string action = args["action"]?.GetValue<string>() ?? "setup";
        ColonyMindComponent state = ColonyMindComponent.For(map);
        if (action == "setup")
        {
            if (name == "seed") SetupSeed(map);
            else if (name == "cloth_bed") SetupBed(map);
            else if (name == "gear") SetupGear(map, args["points"]?.GetValue<float>() ?? 0f);
            else throw new ArgumentException("unknown acquisition scenario");
            scenario = name;
        }
        else if (action != "sample") throw new ArgumentException("unknown acquisition probe action");
        return Sample(map, state);
    }

    private static Thing Spawn(Map map, ThingDef def, IntVec3 cell, int count)
    {
        Thing thing = ThingMaker.MakeThing(def);
        thing.stackCount = Math.Min(count, def.stackLimit);
        return GenSpawn.Spawn(thing, cell, map);
    }

    private static IEnumerable<IntVec3> Ground(Map map, IntVec3 anchor, int radius) => GenRadial.RadialCellsAround(anchor, radius, true)
        .Where(c => c.InBounds(map) && !c.Fogged(map) && c.Standable(map) && c.GetEdifice(map) == null && c.GetPlant(map) == null && c.GetFirstItem(map) == null
            && map.zoneManager.ZoneAt(c) == null && !BuildPlanner.HasConstruction(map, c) && c.GetFertility(map) > 0.5f);

    private static void WildPlants(Map map, ThingDef plant, int needed)
    {
        IntVec3 anchor = BuildPlanner.Anchor(map);
        List<Plant> natural = map.listerThings.ThingsOfDef(plant).OfType<Plant>().Where(p => !p.sown && p.HarvestableNow && !p.Position.Fogged(map)
            && map.zoneManager.ZoneAt(p.Position) == null && map.reachability.CanReachColony(p.Position)).ToList();
        naturalPlants = natural.Count;
        int have = natural.Sum(p => p.YieldNow());
        fixturePlants = 0;
        foreach (IntVec3 cell in Ground(map, anchor, 30).Skip(40))
        {
            if (have >= needed) break;
            var spawned = (Plant)GenSpawn.Spawn(ThingMaker.MakeThing(plant), cell, map);
            spawned.Growth = 1f;
            have += spawned.YieldNow();
            fixturePlants++;
        }
    }

    private static void SetupSeed(Map map)
    {
        removed.Clear();
        List<ThingDef> gated = BuildPlanner.LockedCrops(map);
        foreach (ThingDef locked in gated)
            foreach (ThingDef unlocker in Sowing.Unlockers(locked))
                foreach (Thing thing in map.listerThings.ThingsOfDef(unlocker).ToList()) { removed.Add(thing.def.defName); thing.Destroy(); }
        crop = gated.Where(c => c.plant.harvestedThingDef != null)
            .OrderByDescending(c => map.listerThings.ThingsOfDef(c).OfType<Plant>().Count(p => !p.sown && p.HarvestableNow))
            .ThenBy(c => c.defName, StringComparer.Ordinal).FirstOrDefault()
            ?? throw new InvalidOperationException("no gated crop on this map; the probe needs a mod that gates sowing");
        product = crop.plant.harvestedThingDef;
        int needed = Sowing.Unlockers(crop).SelectMany(CapabilityIndex.Recipes).SelectMany(r => r.ingredients).Select(i => (int)i.GetBaseCount()).DefaultIfEmpty(20).Max() + 5;
        WildPlants(map, crop, needed);
        ColonyMindComponent state = ColonyMindComponent.For(map);
        state.capacityState.NextScan = Find.TickManager.TicksGame;
    }

    private static void SetupBed(Map map)
    {
        removed.Clear();
        foreach (Thing thing in map.listerThings.ThingsOfDef(ThingDefOf.Cloth).ToList()) { removed.Add(thing.def.defName); thing.Destroy(); }
        ThingDef template = ThingDefOf.Bed;
        bed = DefDatabase<ThingDef>.GetNamedSilentFail("MindsClothBed");
        if (bed == null)
        {
            bed = CapabilityProbe.Clone(template, "MindsClothBed");
            bed.costList = new List<ThingDefCountClass> { new(ThingDefOf.Cloth, 25) };
            bed.blueprintDef = CapabilityProbe.Clone(template.blueprintDef, "MindsClothBedBlueprint");
            bed.frameDef = CapabilityProbe.Clone(template.frameDef, "MindsClothBedFrame");
            bed.blueprintDef.entityDefToBuild = bed;
            bed.frameDef.entityDefToBuild = bed;
            AccessTools.Field(typeof(BuildableDef), "cachedCostListAdjusted")?.SetValue(bed, null);
        }
        ThingDef cotton = DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.plant?.harvestedThingDef == ThingDefOf.Cloth && d.plant.Sowable)
            .OrderBy(d => d.defName, StringComparer.Ordinal).First();
        crop = cotton;
        product = ThingDefOf.Cloth;
        WildPlants(map, cotton, 30);
        IntVec3 anchor = BuildPlanner.Anchor(map);
        int wood = bed.CostStuffCount + 10;
        if (Acquisition.Accessible(map, ThingDefOf.WoodLog) < wood) Spawn(map, ThingDefOf.WoodLog, Ground(map, anchor, 12).First(), wood);
        ColonyMindComponent state = ColonyMindComponent.For(map);
        foreach (IntVec3 cell in Ground(map, anchor, 20))
        {
            if (!GenConstruct.CanPlaceBlueprintAt(bed, cell, Rot4.North, map, stuffDef: ThingDefOf.WoodLog).Accepted
                || !GenAdj.OccupiedRect(cell, Rot4.North, bed.size).Cells.All(c => BuildPlanner.BuildCell(map, c, null, state))) continue;
            Blueprint_Build blueprint = GenConstruct.PlaceBlueprintForBuild(bed, cell, map, Rot4.North, Faction.OfPlayer, ThingDefOf.WoodLog);
            construction = blueprint.thingIDNumber;
            site = cell;
            break;
        }
        if (construction < 0) throw new InvalidOperationException("no site for the cloth bed");
        state.capacityState.NextScan = Find.TickManager.TicksGame;
    }

    private static void SetupGear(Map map, float points)
    {
        removed.Clear();
        crop = null;
        product = null;
        bed = null;
        site = IntVec3.Invalid;
        CapabilityIndex.Ensure();
        foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned)
            foreach (ThingWithComps held in pawn.equipment?.AllEquipmentListForReading.ToList() ?? new List<ThingWithComps>())
            { removed.Add(held.def.defName); pawn.equipment.DestroyEquipment(held); }
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon).ToList()) { removed.Add(thing.def.defName); thing.Destroy(); }
        var makers = DefDatabase<ThingDef>.AllDefsListForReading.Where(Readiness.Models).SelectMany(CapabilityIndex.Recipes).SelectMany(CapabilityIndex.Users).ToHashSet();
        foreach (Building bench in map.listerBuildings.allBuildingsColonist.Where(b => makers.Contains(b.def)).ToList()) { removed.Add(bench.def.defName); bench.Destroy(); }
        IntVec3 anchor = BuildPlanner.Anchor(map);
        foreach (IntVec3 cell in Ground(map, anchor, 12).Take(3)) Spawn(map, ThingDefOf.WoodLog, cell, ThingDefOf.WoodLog.stackLimit);
        ColonyMindComponent state = ColonyMindComponent.For(map);
        state.readinessPeakPoints = Math.Max(state.readinessPeakPoints, points);
        state.capacityState.NextScan = Find.TickManager.TicksGame;
    }

    private static Dictionary<string, object> Gear(Map map, ColonyMindComponent state)
    {
        ReadinessSnapshot snapshot = Readiness.Snapshot(map);
        var makers = DefDatabase<ThingDef>.AllDefsListForReading.Where(Readiness.Models).SelectMany(CapabilityIndex.Recipes).SelectMany(CapabilityIndex.Users).ToHashSet();
        var equips = (state.journal?.Decisions ?? new()).Where(d => d.Scope == "capability").SelectMany(d => d.Attempts)
            .Where(a => a.Execution?.Proposal?.Product is string def && Readiness.Models(DefDatabase<ThingDef>.GetNamedSilentFail(def)))
            .Select(a => new Dictionary<string, object>
            {
                ["product"] = a.Execution.Proposal.Product, ["action"] = a.Execution.Proposal.Action, ["state"] = a.State, ["reason"] = a.Reason,
                ["before"] = a.Execution.BaselineObservation?.GetValueOrDefault("readiness"), ["after"] = a.Observed?.GetValueOrDefault("readiness"),
            }).ToList();
        return new Dictionary<string, object>
        {
            ["readiness"] = Math.Round(snapshot.Readiness, 4), ["threat"] = Math.Round(snapshot.Threat, 3), ["capacity"] = Math.Round(snapshot.Capacity, 3),
            ["armed"] = map.mapPawns.FreeColonistsSpawned.Select(p => p.equipment?.Primary?.def.defName).Where(d => d != null).ToList(),
            ["benches"] = map.listerBuildings.allBuildingsColonist.Where(b => makers.Contains(b.def)).Select(b => b.def.defName).ToList(),
            ["targets"] = JsonSerializer.SerializeToNode(Readiness.Gear(state, Find.TickManager.TicksGame, 8), ColonyDecisionContract.Json),
            ["equips"] = equips,
        };
    }

    private static Dictionary<string, object> Sample(Map map, ColonyMindComponent state)
    {
        var attempts = (state.journal?.Decisions ?? new()).Where(d => d.Scope == "capacity")
            .SelectMany(d => d.Attempts.Where(a => a.Capacity?.Proposal?.Domain == "acquisition").Select(a => new Dictionary<string, object>
            {
                ["decision"] = d.Id, ["state"] = a.State, ["reason"] = a.Reason, ["tick"] = a.Tick, ["updated"] = a.UpdatedTick,
                ["target"] = JsonSerializer.SerializeToNode(a.Capacity.Proposal.Targets[0], ColonyDecisionContract.Json),
                ["nodes"] = a.Capacity.Proposal.Nodes.Select(n => new Dictionary<string, object>
                {
                    ["id"] = n.Id, ["action"] = n.Action, ["product"] = n.Product, ["measure"] = n.Measure, ["count"] = n.Count,
                    ["targets"] = n.Targets?.Count ?? 0, ["stage"] = a.Capacity.Stages.GetValueOrDefault(n.Id),
                    ["delivered"] = a.Capacity.Delivered.GetValueOrDefault(n.Id),
                }).ToList(),
                ["failure"] = a.Capacity.Failure, ["stored"] = a.Capacity.StoredUnits, ["baseline"] = a.Capacity.BaselineStoredUnits,
            })).ToList();
        Thing built = site.IsValid ? site.GetThingList(map).FirstOrDefault(t => t.def == bed || t.def.entityDefToBuild == bed) : null;
        return new Dictionary<string, object>
        {
            ["case"] = scenario, ["tick"] = Find.TickManager.TicksGame,
            ["crop"] = crop?.defName, ["product"] = product?.defName,
            ["crop_available"] = crop != null && Sowing.Available(crop, map), ["crop_gated"] = crop != null && Sowing.Gated(crop, map),
            ["sown"] = crop == null ? 0 : map.listerThings.ThingsOfDef(crop).OfType<Plant>().Count(p => p.sown),
            ["product_held"] = Acquisition.Held(map, product),
            ["unlockers_held"] = crop == null ? 0 : Sowing.Unlockers(crop).Sum(u => Acquisition.Held(map, u)),
            ["fixture_plants"] = fixturePlants, ["natural_plants"] = naturalPlants, ["removed"] = removed.GroupBy(r => r).ToDictionary(g => g.Key, g => g.Count()),
            ["bed"] = built == null ? null : new Dictionary<string, object>
            {
                ["kind"] = built is Blueprint ? "blueprint" : built is Frame ? "frame" : "building",
                ["cloth_needed"] = built is IConstructible c ? c.ThingCountNeeded(ThingDefOf.Cloth) : 0,
            },
            ["stalls"] = state.capacityState.Stalls.ToDictionary(p => p.Key.ToString(), p => p.Value),
            ["ineffective"] = state.capacityState.Ineffective.ToList(),
            ["observation"] = JsonSerializer.SerializeToNode(state.capacityState.Observation, ColonyDecisionContract.Json),
            ["last_skip"] = state.lastSkip,
            ["skips"] = state.skips.Where(p => p.Key.StartsWith("capacity", StringComparison.Ordinal) || p.Key.StartsWith("acquisition", StringComparison.Ordinal))
                .ToDictionary(p => p.Key, p => p.Value),
            ["attempts"] = attempts,
            ["gear"] = scenario == "gear" ? Gear(map, state) : null,
        };
    }
}
