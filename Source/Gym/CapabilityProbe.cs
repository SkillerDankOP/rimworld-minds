using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Colony;

namespace WaylithMinds.Gym;

internal static class CapabilityProbe
{
    internal static Dictionary<string, object> Run(Map map)
    {
        CapabilityIndex.Ensure();
        var recipe = new RecipeDef
        {
            defName = "MindsProbeAllocation", label = "allocation probe", workAmount = 40,
            workSkill = SkillDefOf.Crafting, allowMixingIngredients = true,
            skillRequirements = new() { new SkillRequirement { skill = SkillDefOf.Crafting, minLevel = 5 } },
        };
        ThingDef benchDef = CapabilityIndex.WorkGivers.SelectMany(w => w.fixedBillGiverDefs ?? new())
            .Where(d => d.category == ThingCategory.Building && d.building != null && !d.MadeFromStuff
                && d.recipes?.Any() == true && d.comps.All(c => c.compClass != typeof(CompPowerTrader) && c.compClass != typeof(CompRefuelable)))
            .OrderBy(d => d.defName, StringComparer.Ordinal).FirstOrDefault();
        benchDef ??= CapabilityIndex.WorkGivers.SelectMany(w => w.fixedBillGiverDefs ?? new())
            .Where(d => d.category == ThingCategory.Building && d.building != null
                && d.comps.All(c => c.compClass != typeof(CompPowerTrader) && c.compClass != typeof(CompRefuelable)))
            .OrderBy(d => d.defName, StringComparer.Ordinal).First();
        WorkTypeDef work = CapabilityIndex.WorkGivers.First(w => w.fixedBillGiverDefs?.Contains(benchDef) == true).workType;
        Pawn actor = map.mapPawns.FreeColonists.First(p => !p.Downed && !p.WorkTypeIsDisabled(work) && !p.WorkTypeIsDisabled(WorkTypeDefOf.Construction));
        Pawn other = map.mapPawns.FreeColonists.First(p => p != actor && !p.Downed);
        ThingDef template = DefDatabase<ThingDef>.AllDefsListForReading.First(d => d.apparel != null && d.MadeFromStuff
            && CapabilityIndex.Declares(d, StatDefOf.Insulation_Cold) && d.apparel.developmentalStageFilter.Has(actor.DevelopmentalStage)
            && ApparelUtility.HasPartsToWear(actor, d) && ThingDefOf.Cloth.stuffProps.CanMake(d));
        CapabilityIndex.Products(StatDefOf.Insulation_Cold);
        ThingDef material = Clone(ThingDefOf.Cloth, "MindsProbeFabric");
        ThingDef product = Clone(template, "MindsProbeGarment");
        product.statBases = template.statBases.Select(s => new StatModifier { stat = s.stat, value = s.value }).ToList();
        var filter = new ThingFilter();
        filter.SetAllow(material, true);
        IngredientCount Ingredient()
        {
            var ingredient = new IngredientCount { filter = filter };
            ingredient.SetBaseCount(4);
            return ingredient;
        }
        recipe.products = new() { new ThingDefCountClass(product, 1) };
        recipe.ingredients = new() { Ingredient(), Ingredient() };
        recipe.fixedIngredientFilter = filter;
        recipe.defaultIngredientFilter = filter;
        recipe.recipeUsers = new() { benchDef };
        Register(recipe);
        int skill = actor.skills.GetSkill(SkillDefOf.Crafting).Level;
        actor.skills.GetSkill(SkillDefOf.Crafting).Level = 20;
        var cases = new Dictionary<string, object>();
        var problems = new List<string>();
        var created = new List<Thing>();
        try
        {
            CapabilityProposal Check(string name, Func<CapabilityProposal, bool> expected)
            {
                CapabilitySet found = CapabilityDiscovery.Query(actor, product);
                CapabilityProposal proposal = found.Proposals.First(p => p.Recipe == recipe.defName);
                cases[name] = System.Text.Json.JsonSerializer.SerializeToNode(found, ColonyDecisionContract.Json);
                if (!expected(proposal))
                {
                    problems.Add(name);
                }
                return proposal;
            }
            bool Missing(CapabilityProposal p, string kind) => p.Requirements.Any(r => r.Kind == kind && !r.Satisfied);
            Check("missing_bench", p => p.Availability == "future" && Missing(p, "bench"));
            IntVec3 center = Site(map, actor.Position);
            Building bench = (Building)ThingMaker.MakeThing(benchDef, benchDef.MadeFromStuff ? ThingDefOf.WoodLog : null);
            bench.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(bench, center, map, Rot4.North);
            created.Add(bench);
            map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
            Check("missing_ingredients", p => p.Availability == "future" && Missing(p, "ingredients"));
            Thing stock = ThingMaker.MakeThing(material);
            stock.stackCount = 6;
            GenSpawn.Spawn(stock, Site(map, center), map);
            created.Add(stock);
            Check("overlapping_ingredients", p => p.Availability == "blocked" && Missing(p, "exclusive_ingredients"));
            stock.stackCount = 8;
            Check("enough_ingredients", p => p.Availability == "ready" && p.Ingredients.Sum(i => i.Count) == 8 && p.Stuff == material.defName);
            stock.SetForbidden(true, false);
            Check("forbidden_ingredients", p => p.Availability != "ready" && Missing(p, "ingredients"));
            stock.SetForbidden(false, false);
            Job reservation = JobMaker.MakeJob(JobDefOf.HaulToCell, stock);
            if (!map.reservationManager.Reserve(other, reservation, stock))
            {
                problems.Add("reservation_setup");
            }
            Check("reserved_ingredients", p => p.Availability != "ready" && Missing(p, "ingredients"));
            map.reservationManager.Release(stock, other, reservation);
            actor.skills.GetSkill(SkillDefOf.Crafting).Level = 0;
            Check("insufficient_skill", p => p.Availability == "blocked" && Missing(p, "skill"));
            actor.skills.GetSkill(SkillDefOf.Crafting).Level = 20;
            var walls = new List<Thing>();
            foreach (IntVec3 cell in GenAdj.CellsAdjacent8Way(new TargetInfo(stock)))
            {
                Thing wall = ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.WoodLog);
                GenSpawn.Spawn(wall, cell, map);
                walls.Add(wall);
                created.Add(wall);
            }
            map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
            Check("unreachable_ingredients", p => p.Availability != "ready" && Missing(p, "ingredients"));
            foreach (Thing wall in walls)
            {
                wall.Destroy();
            }
            map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
            Check("available_again", p => p.Availability == "ready");
            Thing garment = ThingMaker.MakeThing(product, material);
            GenSpawn.Spawn(garment, Site(map, stock.Position), map);
            created.Add(garment);
            Thing bed = ThingMaker.MakeThing(ThingDefOf.Bed, ThingDefOf.WoodLog);
            bed.SetFaction(Faction.OfPlayer);
            MinifiedThing packed = bed.MakeMinified();
            GenSpawn.Spawn(packed, Site(map, garment.Position), map);
            created.Add(packed);
            CapabilitySet installations = CapabilityDiscovery.Query(actor, ThingDefOf.Bed, StatDefOf.BedRestEffectiveness);
            CapabilityProposal installation = installations.Proposals.First(p => p.Target == packed.thingIDNumber);
            if (installation.Availability != "ready" || installation.Cell == null || !installation.Rotation.HasValue
                || !GenConstruct.CanPlaceBlueprintAt(ThingDefOf.Bed, new IntVec3(installation.Cell[0], 0, installation.Cell[1]), new Rot4(installation.Rotation.Value), map).Accepted)
            {
                problems.Add("minified_installation_binding");
            }
            cases["minified_installation"] = System.Text.Json.JsonSerializer.SerializeToNode(installations, ColonyDecisionContract.Json);
            int things = map.listerThings.AllThings.Count;
            int bills = ((IBillGiver)bench).BillStack.Count;
            FieldInfo billId = AccessTools.Field(typeof(UniqueIDsManager), "nextBillID");
            object nextBill = billId.GetValue(Find.UniqueIDsManager);
            PropertyInfo randState = AccessTools.Property(typeof(Rand), "StateCompressed");
            object random = randState.GetValue(null);
            CapabilitySet byStat = CapabilityDiscovery.Query(actor, stat: StatDefOf.Insulation_Cold);
            if (!byStat.Proposals.Any(p => p.Product == product.defName && p.Target == garment.thingIDNumber && p.Availability == "ready"))
            {
                problems.Add("unseen_stat_product");
            }
            CapabilityDiscovery.Query(actor, product);
            CapabilityDiscovery.Query(actor, ThingDefOf.WoodLog);
            Sourcing.Find(ThingDefOf.WoodLog, map);
            if (map.listerThings.AllThings.Count != things || ((IBillGiver)bench).BillStack.Count != bills
                || !Equals(nextBill, billId.GetValue(Find.UniqueIDsManager)) || !Equals(random, randState.GetValue(null)))
            {
                problems.Add("discovery_mutated_world");
            }
            cases["by_stat"] = System.Text.Json.JsonSerializer.SerializeToNode(byStat, ColonyDecisionContract.Json);
            ThingDef bare = Clone(template, "MindsProbeUnmeasured");
            bare.statBases = new();
            bare.comps = new();
            Thing bareThing = ThingMaker.MakeThing(bare, material);
            GenSpawn.Spawn(bareThing, Site(map, garment.Position), map);
            created.Add(bareThing);
            CapabilitySet undeclared = CapabilityDiscovery.Query(actor, bare, StatDefOf.Insulation_Cold);
            CapabilityProposal unmeasured = undeclared.Proposals.First(p => p.Target == bareThing.thingIDNumber);
            if (unmeasured.Availability != "ready" || !unmeasured.IsUnmeasured || unmeasured.Effects.Count != 0
                || !unmeasured.Requirements.Any(r => r.Kind == "effect_unmeasured" && r.Satisfied))
            {
                problems.Add("unmeasured_item_blocked");
            }
            cases["unmeasured"] = System.Text.Json.JsonSerializer.SerializeToNode(undeclared, ColonyDecisionContract.Json);
            if (!CapabilityDiscovery.Query(actor, stat: StatDefOf.Insulation_Cold).Proposals.Any(p => p.Product == bare.defName))
            {
                problems.Add("unmeasured_missing_from_stat_query");
            }
            return new Dictionary<string, object> { ["cases"] = cases, ["problems"] = problems, ["product"] = product.defName, ["material"] = material.defName };
        }
        finally
        {
            actor.skills.GetSkill(SkillDefOf.Crafting).Level = skill;
            foreach (Thing thing in created.Where(t => !t.Destroyed))
            {
                thing.Destroy();
            }
        }
    }

    internal static ThingDef Clone(ThingDef template, string name)
    {
        ThingDef existing = DefDatabase<ThingDef>.GetNamedSilentFail(name);
        if (existing != null) return existing;
        var clone = (ThingDef)AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(template, null);
        clone.defName = name;
        clone.shortHash = 0;
        Register(clone);
        return clone;
    }

    internal static void Register<T>(T def) where T : Def, new()
    {
        var hashes = (Dictionary<Type, HashSet<ushort>>)AccessTools.Field(typeof(ShortHashGiver), "takenHashesPerDeftype").GetValue(null);
        AccessTools.Method(typeof(ShortHashGiver), "GiveShortHash").Invoke(null, new object[] { def, typeof(T), hashes[typeof(T)] });
        DefDatabase<T>.Add(def);
        DefDatabase<T>.InitializeShortHashDictionary();
    }

    private static IntVec3 Site(Map map, IntVec3 anchor)
    {
        foreach (IntVec3 cell in GenRadial.RadialCellsAround(anchor, 30, true))
        {
            CellRect rect = CellRect.CenteredOn(cell, 7, 7);
            if (rect.InBounds(map) && rect.Cells.All(c => c.Standable(map) && !c.Fogged(map) && c.GetEdifice(map) == null
                && !c.GetThingList(map).Any(t => t.def.category is ThingCategory.Item or ThingCategory.Pawn)))
            {
                return cell;
            }
        }
        throw new InvalidOperationException("no clear site for capability probe");
    }
}
