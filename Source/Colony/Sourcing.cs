using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace WaylithMinds.Colony;

internal enum SourceKind
{
    Stock,
    Plants,
    Animals,
    Mining,
    Salvage,
    Crafting,
    Trade,
}

internal sealed class Source
{
    internal SourceKind Kind;
    internal string Description;
    internal float Yield;
    internal float EffortTicks;
    internal float FutureYield;
    internal float BlockedYield;
    internal string Availability = "estimate";
    internal List<string> Things = new();
    internal List<IntVec3> Cells = new();
    internal Dictionary<string, object> Detail = new();

    internal float PerEffort => Score(Yield, EffortTicks);

    internal static float Score(float yield, float effortTicks)
    {
        return yield <= 0f ? 0f : yield / Mathf.Max(effortTicks, 1f);
    }
}

internal static class Sourcing
{
    private const float DeconstructWorkMin = 20f;
    private const float DeconstructWorkMax = 3000f;

    internal sealed class Found
    {
        internal ThingDef Thing;
        internal List<Source> Sources = new();
        internal SortedDictionary<string, int> Counts = new();
        internal bool Truncated;
    }

    internal static Found Find(ThingDef thing, Map map)
    {
        Rand.PushState();
        try
        {
            return FindCore(thing, map);
        }
        finally
        {
            Rand.PopState();
        }
    }

    private static Found FindCore(ThingDef thing, Map map)
    {
        var found = new Found { Thing = thing };
        var colony = new Colony(map);
        AddStock(found, thing, map, colony);
        AddPlants(found, thing, map, colony);
        AddAnimals(found, thing, map, colony);
        AddMining(found, thing, map, colony);
        AddSalvage(found, thing, map, colony);
        AddCrafting(found, thing, map, colony);
        AddTrade(found, thing);
        found.Sources = Rank(found.Sources);
        return found;
    }

    internal static List<Source> Rank(IEnumerable<Source> sources)
    {
        return sources.OrderByDescending(source => source.PerEffort)
            .ThenByDescending(source => source.Yield)
            .ThenBy(source => (int)source.Kind)
            .ToList();
    }

    private static void AddStock(Found found, ThingDef thing, Map map, Colony colony)
    {
        int forbidden = 0;
        int unreachable = 0;
        int stored = 0;
        float yield = 0f;
        float effort = 0f;
        float blocked = 0f;
        var things = new List<string>();
        var cells = new List<IntVec3>();
        foreach (Thing stack in map.listerThings.ThingsOfDef(thing))
        {
            if (!stack.Spawned || stack.stackCount <= 0 || stack.def.category != ThingCategory.Item)
            {
                continue;
            }
            bool available = colony.Pawns.Any(pawn => CapabilityDiscovery.Access(pawn, stack) == null);
            if (available)
            {
                yield += stack.stackCount;
                effort += colony.Travel(stack.Position);
            }
            else
            {
                blocked += stack.stackCount;
            }
            forbidden += stack.IsForbidden(Faction.OfPlayer) ? 1 : 0;
            unreachable += map.reachability.CanReachColony(stack.Position) ? 0 : 1;
            stored += map.haulDestinationManager.SlotGroupAt(stack.Position) != null ? 1 : 0;
            things.Add(stack.thingIDNumber.ToString());
            cells.Add(stack.Position);
        }
        found.Counts["stock_stacks"] = things.Count;
        if (things.Count == 0)
        {
            return;
        }
        found.Sources.Add(new Source
        {
            Kind = SourceKind.Stock,
            Yield = yield,
            BlockedYield = blocked,
            Availability = yield > 0f ? "ready" : "blocked",
            EffortTicks = effort,
            Description = $"stock: {yield:0} {thing.label} in {things.Count} stacks, {forbidden} forbidden, {unreachable} unreachable, {stored} in storage",
            Things = things,
            Cells = cells,
            Detail = new Dictionary<string, object>
            {
                ["stacks"] = things.Count,
                ["forbidden"] = forbidden,
                ["unreachable"] = unreachable,
                ["in_storage"] = stored,
            },
        });
    }

    private static void AddPlants(Found found, ThingDef thing, Map map, Colony colony)
    {
        float speed = colony.WorkSpeed(StatDefOf.PlantWorkSpeed);
        int wild = 0;
        int ready = 0;
        float yield = 0f;
        float effort = 0f;
        float future = 0f;
        float blocked = 0f;
        var things = new List<string>();
        var cells = new List<IntVec3>();
        var defs = new SortedSet<string>();
        foreach (Thing item in map.listerThings.ThingsInGroup(ThingRequestGroup.Plant))
        {
            if (item is not Plant plant || plant.def.plant == null || plant.def.plant.harvestedThingDef != thing
                || plant.IsCrop || plant.Position.Fogged(map))
            {
                continue;
            }
            wild++;
            bool accessible = colony.Pawns.Any(pawn => !pawn.WorkTypeIsDisabled(WorkTypeDefOf.PlantCutting) && CapabilityDiscovery.Access(pawn, plant) == null);
            if (!accessible)
            {
                blocked += plant.def.plant.harvestYield;
            }
            else if (plant.HarvestableNow)
            {
                ready++;
                yield += plant.YieldNow();
                effort += (plant.def.plant.harvestWork + colony.Travel(plant.Position)) / speed;
            }
            else
            {
                future += plant.def.plant.harvestYield;
            }
            things.Add(plant.def.defName);
            cells.Add(plant.Position);
            defs.Add(plant.def.defName);
        }
        found.Counts["wild_plants"] = wild;
        if (wild > 0)
        {
            found.Sources.Add(new Source
            {
                Kind = SourceKind.Plants,
                Yield = yield,
                FutureYield = future,
                BlockedYield = blocked,
                Availability = yield > 0f ? "ready" : future > 0f ? "future" : "blocked",
                EffortTicks = effort,
                Description = $"plants: {wild} wild {string.Join(", ", defs)} on the map, {ready} harvestable now, {yield:0} {thing.label} in them",
                Things = things,
                Cells = cells,
                Detail = new Dictionary<string, object>
                {
                    ["wild"] = true,
                    ["plants"] = wild,
                    ["harvestable_now"] = ready,
                    ["plant_defs"] = defs.ToList(),
                },
            });
        }
        AddCrops(found, thing, map, colony, speed);
    }

    private static void AddCrops(Found found, ThingDef thing, Map map, Colony colony, float speed)
    {
        int crops = 0;
        foreach (ThingDef crop in DefDatabase<ThingDef>.AllDefsListForReading)
        {
            if (crop.plant == null || !crop.plant.Sowable || crop.plant.harvestedThingDef != thing)
            {
                continue;
            }
            crops++;
            bool season = PlantUtility.GrowthSeasonNow(map, crop);
            bool research = crop.IsResearchFinished;
            bool gated = Sowing.Gated(crop, map);
            int cells = SowableCells(map, crop, colony, out float fertility);
            float perCell = crop.plant.harvestYield;
            string researchText = research
                ? "done"
                : string.Join(", ", (crop.researchPrerequisites ?? new List<ResearchProjectDef>()).Select(project => project.defName));
            found.Sources.Add(new Source
            {
                Kind = SourceKind.Plants,
                Yield = 0f,
                FutureYield = season && research && !gated ? perCell * cells : 0f,
                Availability = gated ? "blocked" : "future",
                EffortTicks = (crop.plant.sowWork + crop.plant.harvestWork) * cells / speed,
                Description = $"plants: sow {crop.label} on {cells} cells at {perCell:0.#} each, growing season {(season ? "open" : "closed")}, fertility {fertility:0.00}, research {researchText}, sow skill {colony.SkillLevel(SkillDefOf.Plants)}{(gated ? ", sowing refused until unlocked by " + string.Join(", ", Sowing.Unlockers(crop).Select(u => u.defName)) : "")}",
                Things = new List<string> { crop.defName },
                Detail = new Dictionary<string, object>
                {
                    ["wild"] = false,
                    ["crop"] = crop.defName,
                    ["cells"] = cells,
                    ["per_cell"] = perCell,
                    ["growing_season"] = season,
                    ["fertility"] = Math.Round(fertility, 2),
                    ["research_done"] = research,
                    ["sow_gated"] = gated,
                    ["unlockers"] = Sowing.Unlockers(crop).Select(u => u.defName).ToList(),
                    ["research"] = (crop.researchPrerequisites ?? new List<ResearchProjectDef>()).Select(project => project.defName).ToList(),
                    ["sow_skill"] = colony.SkillLevel(SkillDefOf.Plants),
                    ["sow_min_skill"] = crop.plant.sowMinSkill,
                    ["grow_days"] = crop.plant.growDays,
                    ["min_growth_temperature"] = crop.plant.minGrowthTemperature,
                },
            });
        }
        found.Counts["crop_defs"] = crops;
    }

    private static int SowableCells(Map map, ThingDef crop, Colony colony, out float fertility)
    {
        fertility = 0f;
        int cells = 0;
        float sum = 0f;
        foreach (IntVec3 cell in colony.SowableCells(map))
        {
            if (cell.GetTemperature(map) <= crop.plant.minGrowthTemperature
                || !PlantUtility.SnowAllowsPlanting(cell, map) || !PlantUtility.SandAllowsPlanting(cell, map))
            {
                continue;
            }
            cells++;
            sum += map.fertilityGrid.FertilityAt(cell);
        }
        fertility = cells > 0 ? sum / cells : 0f;
        return cells;
    }

    private static void AddAnimals(Found found, ThingDef thing, Map map, Colony colony)
    {
        Dictionary<ThingDef, List<Pawn>> byRace = map.mapPawns.AllPawnsSpawned
            .Where(pawn => pawn.RaceProps.Animal && !pawn.Dead && !pawn.Position.Fogged(map))
            .GroupBy(pawn => pawn.def)
            .ToDictionary(group => group.Key, group => group.ToList());
        int races = 0;
        foreach (ThingDef race in DefDatabase<ThingDef>.AllDefsListForReading)
        {
            if (race.race == null || !race.race.Animal)
            {
                continue;
            }
            CompProperties_Shearable shear = race.GetCompProperties<CompProperties_Shearable>();
            CompProperties_Milkable milk = race.GetCompProperties<CompProperties_Milkable>();
            bool meat = race.race.meatDef == thing;
            bool leather = race.race.leatherDef == thing;
            bool wool = shear != null && shear.woolDef == thing;
            bool milked = milk != null && milk.milkDef == thing;
            if (!(meat || leather || wool || milked) || !byRace.TryGetValue(race, out List<Pawn> pawns))
            {
                continue;
            }
            races++;
            int wild = pawns.Count(pawn => pawn.Faction == null);
            int tame = pawns.Count(pawn => pawn.Faction == Faction.OfPlayer);
            int ready = 0;
            float yield = 0f;
            float effort = 0f;
            var things = new List<string>();
            var cells = new List<IntVec3>();
            foreach (Pawn animal in pawns)
            {
                bool owned = animal.Faction == Faction.OfPlayer;
                float produced = 0f;
                if (meat)
                {
                    produced += animal.GetStatValue(StatDefOf.MeatAmount);
                }
                if (leather)
                {
                    produced += animal.GetStatValue(StatDefOf.LeatherAmount);
                }
                if (wool && owned)
                {
                    CompShearable comp = animal.TryGetComp<CompShearable>();
                    if (comp != null && comp.ActiveAndFull)
                    {
                        ready++;
                        produced += comp.Props.woolAmount;
                    }
                }
                if (milked && owned)
                {
                    CompMilkable comp = animal.TryGetComp<CompMilkable>();
                    if (comp != null && comp.ActiveAndFull)
                    {
                        ready++;
                        produced += comp.Props.milkAmount;
                    }
                }
                if (produced <= 0f)
                {
                    continue;
                }
                yield += produced;
                effort += colony.Travel(animal.Position);
                if (!owned)
                {
                    effort += colony.Travel(animal.Position);
                }
                things.Add(animal.thingIDNumber.ToString());
                cells.Add(animal.Position);
            }
            bool canTame = wild == 0 || pawns.Any(pawn => pawn.Faction == null && TameUtility.CanTame(pawn));
            found.Sources.Add(new Source
            {
                Kind = SourceKind.Animals,
                Yield = yield,
                EffortTicks = effort,
                Description = $"animals: {wild} wild and {tame} tame {race.label}, {yield:0} {thing.label}, {ready} ready to gather, hunt skill {colony.SkillLevel(SkillDefOf.Shooting)} with {(colony.RangedWeapon() ? "a gun" : "no gun")}, tame skill {colony.SkillLevel(SkillDefOf.Animals)}, handling {(colony.CanWork(WorkTypeDefOf.Handling) ? "worked" : "off")}",
                Things = things,
                Cells = cells,
                Detail = new Dictionary<string, object>
                {
                    ["race"] = race.defName,
                    ["wild"] = wild,
                    ["tame"] = tame,
                    ["ready"] = ready,
                    ["products"] = Products(meat, leather, wool, milked),
                    ["hunt_skill"] = colony.SkillLevel(SkillDefOf.Shooting),
                    ["ranged_weapon"] = colony.RangedWeapon(),
                    ["tame_skill"] = colony.SkillLevel(SkillDefOf.Animals),
                    ["can_tame"] = canTame,
                    ["wildness"] = Math.Round(race.GetStatValueAbstract(StatDefOf.Wildness), 2),
                    ["handling"] = colony.CanWork(WorkTypeDefOf.Handling),
                },
            });
        }
        found.Counts["animal_races"] = races;
    }

    private static List<string> Products(bool meat, bool leather, bool wool, bool milked)
    {
        var products = new List<string>();
        if (meat)
        {
            products.Add("meat");
        }
        if (leather)
        {
            products.Add("leather");
        }
        if (wool)
        {
            products.Add("wool");
        }
        if (milked)
        {
            products.Add("milk");
        }
        return products;
    }

    private static void AddMining(Found found, ThingDef thing, Map map, Colony colony)
    {
        float speed = colony.WorkSpeed(StatDefOf.MiningSpeed);
        int cells = 0;
        int fogged = 0;
        int unreachable = 0;
        float yield = 0f;
        float effort = 0f;
        var things = new List<string>();
        var positions = new List<IntVec3>();
        IEnumerable<Thing> mineables = DefDatabase<ThingDef>.AllDefsListForReading
            .Where(def => def.building != null && def.building.mineableThing == thing)
            .SelectMany(def => map.listerThings.ThingsOfDef(def));
        foreach (Mineable mineable in mineables.OfType<Mineable>())
        {
            if (mineable.Position.Fogged(map))
            {
                fogged++;
                continue;
            }
            if (!map.reachability.CanReachColony(mineable.Position))
            {
                unreachable++;
                continue;
            }
            int count = mineable.def.size.x * mineable.def.size.z;
            cells += count;
            yield += Mathf.Max(1, mineable.def.building.EffectiveMineableYield) * mineable.def.building.mineableDropChance * count;
            effort += (mineable.MaxHitPoints * count / speed) + colony.Travel(mineable.Position);
            things.Add(mineable.def.defName);
            positions.Add(mineable.Position);
        }
        found.Counts["mineable"] = cells + fogged + unreachable;
        if (cells == 0)
        {
            return;
        }
        found.Sources.Add(new Source
        {
            Kind = SourceKind.Mining,
            Yield = yield,
            EffortTicks = effort,
            Description = $"mining: {cells} unfogged reachable cells of {string.Join(", ", things.Distinct())}, {yield:0} {thing.label}, {fogged} fogged and {unreachable} unreachable skipped",
            Things = things,
            Cells = positions,
            Detail = new Dictionary<string, object>
            {
                ["cells"] = cells,
                ["fogged"] = fogged,
                ["unreachable"] = unreachable,
                ["mining_skill"] = colony.SkillLevel(SkillDefOf.Mining),
            },
        });
    }

    private static void AddSalvage(Found found, ThingDef thing, Map map, Colony colony)
    {
        float speed = colony.WorkSpeed(StatDefOf.ConstructionSpeed);
        int buildings = 0;
        float yield = 0f;
        float effort = 0f;
        var things = new List<string>();
        var cells = new List<IntVec3>();
        var defs = new SortedSet<string>();
        foreach (Building building in map.listerBuildings.allBuildingsNonColonist)
        {
            if (building.def.building == null || !building.def.building.IsDeconstructible || building.Position.Fogged(map))
            {
                continue;
            }
            int refund = Refund(building, thing);
            if (refund <= 0)
            {
                continue;
            }
            buildings++;
            yield += refund;
            float work = Mathf.Clamp(building.GetStatValue(StatDefOf.WorkToBuild), DeconstructWorkMin, DeconstructWorkMax);
            effort += (work + colony.Travel(building.Position)) / speed;
            things.Add(building.def.defName);
            cells.Add(building.Position);
            defs.Add(building.def.defName);
        }
        found.Counts["salvage"] = buildings;
        if (buildings == 0)
        {
            return;
        }
        found.Sources.Add(new Source
        {
            Kind = SourceKind.Salvage,
            Yield = yield,
            EffortTicks = effort,
            Description = $"salvage: {buildings} non-player buildings ({string.Join(", ", defs)}) refund {yield:0} {thing.label} when deconstructed",
            Things = things,
            Cells = cells,
            Detail = new Dictionary<string, object>
            {
                ["buildings"] = buildings,
                ["defs"] = defs.ToList(),
                ["construction_skill"] = colony.SkillLevel(SkillDefOf.Construction),
            },
        });
    }

    private static int Refund(Building building, ThingDef thing)
    {
        int refund = 0;
        foreach (ThingDefCountClass cost in building.def.CostListAdjusted(building.Stuff))
        {
            if (cost.thingDef != thing)
            {
                continue;
            }
            refund += Mathf.Min(GenMath.RoundRandom(cost.count * building.def.resourcesFractionWhenDeconstructed), cost.count);
        }
        return refund;
    }

    private static void AddCrafting(Found found, ThingDef thing, Map map, Colony colony)
    {
        var discoveries = colony.Pawns.Where(p => !p.Downed).Select(p => CapabilityDiscovery.Query(p, thing)).ToList();
        found.Truncated |= discoveries.Any(d => d.Truncated);
        var proposals = discoveries.SelectMany(d => d.Proposals)
            .Where(p => p.Action == "recipe").GroupBy(p => p.Recipe);
        found.Counts["recipes"] = CapabilityIndex.Recipes(thing).Count();
        foreach (var group in proposals)
        {
            CapabilityProposal proposal = group.OrderBy(p => p.Availability == "ready" ? 0 : p.Availability == "future" ? 1 : 2)
                .ThenBy(p => p.EffortTicks ?? float.MaxValue).First();
            RecipeDef recipe = DefDatabase<RecipeDef>.GetNamed(proposal.Recipe);
            string blockers = string.Join(", ", proposal.Requirements.Where(r => !r.Satisfied).Select(r => r.Kind));
            found.Sources.Add(new Source
            {
                Kind = SourceKind.Crafting,
                Yield = proposal.Availability == "ready" ? proposal.Count : 0f,
                FutureYield = proposal.Availability == "future" ? proposal.Count : 0f,
                BlockedYield = proposal.Availability == "blocked" ? proposal.Count : 0f,
                Availability = proposal.Availability,
                EffortTicks = proposal.EffortTicks ?? 0f,
                Description = $"crafting: {recipe.label}, {proposal.Availability} for pawn {proposal.Actor}; requirements {blockers}",
                Things = new List<string> { recipe.defName },
                Detail = new Dictionary<string, object>
                {
                    ["recipe"] = recipe.defName,
                    ["bench_built"] = proposal.Target.HasValue,
                    ["benches"] = CapabilityIndex.Users(recipe).Select(def => def.defName).ToList(),
                    ["ingredients"] = proposal.Ingredients,
                    ["requirements"] = proposal.Requirements,
                    ["work_skill"] = recipe.workSkill?.defName,
                },
            });
        }
    }

    private static void AddTrade(Found found, ThingDef thing)
    {
        var kinds = DefDatabase<TraderKindDef>.AllDefsListForReading.Where(kind => kind.WillTrade(thing)).ToList();
        found.Counts["trader_kinds"] = kinds.Count;
        if (kinds.Count == 0)
        {
            return;
        }
        bool orbital = kinds.Any(kind => kind.orbital);
        bool neighbour = Verse.Find.FactionManager.AllFactionsVisible.Any(faction => !faction.IsPlayer && !faction.HostileTo(Faction.OfPlayer) && faction.def.humanlikeFaction);
        found.Sources.Add(new Source
        {
            Kind = SourceKind.Trade,
            Yield = 0f,
            EffortTicks = 0f,
            Description = $"trade: {kinds.Count} trader kinds stock {thing.label} ({string.Join(", ", kinds.Select(kind => kind.defName))}), {(orbital ? "orbital traders reach the colony" : "no orbital trader")}, {(neighbour ? "a friendly faction can visit" : "no friendly faction")}",
            Things = kinds.Select(kind => kind.defName).ToList(),
            Detail = new Dictionary<string, object>
            {
                ["kinds"] = kinds.Select(kind => kind.defName).ToList(),
                ["orbital"] = orbital,
                ["neighbour"] = neighbour,
            },
        });
    }

    private sealed class Colony
    {
        private readonly List<Pawn> pawns;
        internal IEnumerable<Pawn> Pawns => pawns;
        private readonly IntVec3 anchor;
        private readonly float ticksPerCell;
        private List<IntVec3> sowable;

        private const float SowSearchRadius = 30f;

        internal Colony(Map map)
        {
            pawns = ColonyNeeds.ColonistsOf(map);
            anchor = BuildPlanner.Anchor(map);
            float speed = 0f;
            foreach (Pawn pawn in pawns)
            {
                speed = Mathf.Max(speed, pawn.GetStatValue(StatDefOf.MoveSpeed));
            }
            ticksPerCell = speed > 0.1f ? 60f / speed : 60f;
        }

        internal float Travel(IntVec3 cell)
        {
            return 2f * cell.DistanceTo(anchor) * ticksPerCell;
        }

        internal List<IntVec3> SowableCells(Map map)
        {
            if (sowable != null)
            {
                return sowable;
            }
            sowable = new List<IntVec3>();
            Area_Home home = map.areaManager?.Home;
            IEnumerable<IntVec3> cells = home != null && home.ActiveCells.Any()
                ? home.ActiveCells
                : GenRadial.RadialCellsAround(anchor, SowSearchRadius, true).Where(cell => cell.InBounds(map));
            foreach (IntVec3 cell in cells)
            {
                if (cell.Fogged(map) || cell.Roofed(map) || cell.GetPlant(map) != null || map.fertilityGrid.FertilityAt(cell) <= 0f)
                {
                    continue;
                }
                sowable.Add(cell);
            }
            return sowable;
        }

        internal int SkillLevel(SkillDef skill)
        {
            int level = 0;
            foreach (Pawn pawn in pawns)
            {
                level = Mathf.Max(level, pawn.skills?.GetSkill(skill)?.Level ?? 0);
            }
            return level;
        }

        internal float WorkSpeed(StatDef stat)
        {
            float speed = 0f;
            foreach (Pawn pawn in pawns)
            {
                speed = Mathf.Max(speed, pawn.GetStatValue(stat));
            }
            return speed > 0.1f ? speed : 1f;
        }

        internal bool RangedWeapon()
        {
            return pawns.Any(pawn => pawn.equipment?.Primary?.def.IsRangedWeapon == true);
        }

        internal bool CanWork(WorkTypeDef work)
        {
            return work != null && pawns.Any(pawn => !pawn.WorkTypeIsDisabled(work));
        }
    }
}
