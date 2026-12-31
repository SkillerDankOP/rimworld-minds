using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal sealed class DiscoveryLimits
{
    public int MaxMapThings { get; set; }
    public int MaxProducts { get; set; }
    public int MaxRecipeChecks { get; set; }
    public int MaxBenches { get; set; }
    public int MaxIngredientStacks { get; set; }
    public int MaxIngredientSlots { get; set; }
    public int MaxPlacementChecks { get; set; }
    public int PlacementRadiusCells { get; set; }
    public int MaxHarvestTargets { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => MaxMapThings > 0 && MaxProducts > 0 && MaxRecipeChecks > 0 && MaxBenches > 0
        && MaxIngredientStacks > 0 && MaxIngredientSlots > 0 && MaxPlacementChecks > 0 && PlacementRadiusCells > 0 && MaxHarvestTargets > 0;
}

internal sealed class CapabilityRequirement
{
    public string Kind { get; set; }
    public string Target { get; set; }
    public bool Satisfied { get; set; }
    public bool Deferred { get; set; }
}

internal sealed class MaterialBinding
{
    public int Thing { get; set; }
    public string Def { get; set; }
    public int Count { get; set; }
}

internal sealed class CapabilityProposal
{
    internal const string Unmeasured = "unmeasured";
    public int Actor { get; set; }
    public string Action { get; set; }
    public string Product { get; set; }
    public int Count { get; set; } = 1;
    public string CountBasis { get; set; } = "declared";
    public int? Target { get; set; }
    public string Recipe { get; set; }
    public string Stuff { get; set; }
    public int[] Cell { get; set; }
    public int? Rotation { get; set; }
    public float? EffortTicks { get; set; }
    public Dictionary<string, float> Effects { get; set; } = new();
    public Dictionary<string, float> ObservationEffects { get; set; }
    public string EffectBasis { get; set; }
    public List<CapabilityRequirement> Requirements { get; set; } = new();
    public List<MaterialBinding> Ingredients { get; set; } = new();
    public string Availability => Requirements.All(r => r.Satisfied) ? "ready"
        : Requirements.Where(r => !r.Satisfied).All(r => r.Deferred) ? "future" : "blocked";

    internal bool IsUnmeasured => EffectBasis == Unmeasured;

    internal void Require(string kind, bool satisfied, bool deferred = false, string target = null)
    {
        Requirements.Add(new CapabilityRequirement { Kind = kind, Satisfied = satisfied, Deferred = deferred, Target = target });
    }
}

internal sealed class CapabilitySet
{
    public int Actor { get; set; }
    public bool Truncated { get; set; }
    public int ScannedThings { get; set; }
    public int RecipeChecks { get; set; }
    public int PlacementChecks { get; set; }
    public List<CapabilityProposal> Proposals { get; set; } = new();
    public string[] Coverage { get; set; } = { "stock", "use", "install", "harvest", "recipe" };
}

internal static class MaterialAllocation
{
    private const double Tolerance = 0.000001d;
    internal static bool Covers(IEnumerable<(int item, int kind, int count, int capacity)> claims,
        IReadOnlyList<Func<int, double>> requirements, bool mixing)
    {
        var rows = claims.ToList();
        if (!Fits(rows.Select(r => (r.item, r.count, r.capacity))))
        {
            return false;
        }
        if (rows.GroupBy(r => r.item).Any(g => g.Select(r => r.kind).Distinct().Count() != 1))
        {
            return false;
        }
        rows = rows.GroupBy(r => r.item).Select(g => (item: g.Key, kind: g.First().kind, count: g.Sum(r => r.count), capacity: g.First().capacity)).ToList();
        var remaining = rows.ToDictionary(r => r.item, r => r.count);
        foreach (Func<int, double> fraction in requirements)
        {
            IEnumerable<IGrouping<int, (int item, int kind, int count, int capacity)>> groups = rows.GroupBy(r => mixing ? 0 : r.kind);
            var group = groups.FirstOrDefault(g => g.Sum(r => remaining[r.item] * fraction(r.item)) >= 1d - Tolerance);
            if (group == null)
            {
                return false;
            }
            double needed = 1d;
            foreach (var row in group)
            {
                double value = fraction(row.item);
                if (!double.IsFinite(value) || value <= 0d)
                {
                    continue;
                }
                int take = Math.Min(remaining[row.item], (int)Math.Ceiling(Math.Max(0d, needed - Tolerance) / value));
                remaining[row.item] -= take;
                needed -= take * value;
            }
            if (needed > Tolerance)
            {
                return false;
            }
        }
        return true;
    }

    internal static bool Fits(IEnumerable<(int item, int count, int capacity)> claims)
    {
        var used = new Dictionary<int, (long count, int capacity)>();
        foreach ((int item, int count, int capacity) in claims)
        {
            if (count <= 0 || capacity < 0 || (used.TryGetValue(item, out var previous) && previous.capacity != capacity))
            {
                return false;
            }
            long total = count + previous.count;
            if (total > capacity)
            {
                return false;
            }
            used[item] = (total, capacity);
        }
        return true;
    }
}

internal static class CapabilityIndex
{
    private static int thingCount = -1;
    private static int recipeCount = -1;
    private static int workGiverCount = -1;
    private static Dictionary<ThingDef, List<RecipeDef>> recipes;
    private static Dictionary<StatDef, List<ThingDef>> effects = new();
    private static Dictionary<StatDef, List<ThingDef>> unmeasured = new();
    private static Dictionary<RecipeDef, HashSet<ThingDef>> users;
    internal static List<WorkGiverDef> WorkGivers { get; private set; }

    internal static void Ensure()
    {
        if (thingCount == DefDatabase<ThingDef>.AllDefsListForReading.Count && recipeCount == DefDatabase<RecipeDef>.AllDefsListForReading.Count
            && workGiverCount == DefDatabase<WorkGiverDef>.AllDefsListForReading.Count)
        {
            return;
        }
        recipes = new();
        users = new();
        effects.Clear();
        unmeasured.Clear();
        foreach (RecipeDef recipe in DefDatabase<RecipeDef>.AllDefsListForReading.OrderBy(r => r.defName, StringComparer.Ordinal))
        {
            foreach (ThingDef product in (recipe.products ?? new()).Select(p => p.thingDef).Where(p => p != null).Distinct())
            {
                if (!recipes.TryGetValue(product, out List<RecipeDef> list))
                {
                    recipes[product] = list = new();
                }
                list.Add(recipe);
            }
            users[recipe] = new HashSet<ThingDef>(recipe.recipeUsers ?? new());
        }
        foreach (ThingDef bench in DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.category == ThingCategory.Building))
        {
            foreach (RecipeDef recipe in bench.recipes ?? new())
            {
                if (!users.TryGetValue(recipe, out HashSet<ThingDef> list))
                {
                    users[recipe] = list = new();
                }
                list.Add(bench);
            }
        }
        WorkGivers = DefDatabase<WorkGiverDef>.AllDefsListForReading
            .Where(w => w.giverClass != null && typeof(WorkGiver_DoBill).IsAssignableFrom(w.giverClass)).ToList();
        thingCount = DefDatabase<ThingDef>.AllDefsListForReading.Count;
        recipeCount = DefDatabase<RecipeDef>.AllDefsListForReading.Count;
        workGiverCount = DefDatabase<WorkGiverDef>.AllDefsListForReading.Count;
    }

    internal static IEnumerable<RecipeDef> Recipes(ThingDef product)
    {
        Ensure();
        return recipes.TryGetValue(product, out List<RecipeDef> list) ? list : Enumerable.Empty<RecipeDef>();
    }

    internal static HashSet<ThingDef> Users(RecipeDef recipe) => users.TryGetValue(recipe, out HashSet<ThingDef> list) ? list : new();

    internal static List<ThingDef> Products(StatDef stat)
    {
        Ensure();
        if (!effects.TryGetValue(stat, out List<ThingDef> list))
        {
            effects[stat] = list = DefDatabase<ThingDef>.AllDefsListForReading
                .Where(d => d.category is ThingCategory.Item or ThingCategory.Building && Declares(d, stat))
                .OrderBy(d => d.defName, StringComparer.Ordinal).ToList();
        }
        return list;
    }

    internal static List<ThingDef> Undeclared(StatDef stat)
    {
        Ensure();
        if (!unmeasured.TryGetValue(stat, out List<ThingDef> list))
        {
            unmeasured[stat] = list = DefDatabase<ThingDef>.AllDefsListForReading
                .Where(d => (d.apparel != null || d.IsBed) && !Declares(d, stat))
                .OrderBy(d => d.defName, StringComparer.Ordinal).ToList();
        }
        return list;
    }

    internal static bool Declares(ThingDef product, StatDef stat)
    {
        if (product.statBases?.Any(s => s.stat == stat || stat.parts?.OfType<StatPart_Stuff>().Any(p => p.multiplierStat == s.stat) == true) == true)
        {
            return true;
        }
        return Declared(product, stat) || Staged(product, stat) != null;
    }

    internal static bool Declared(ThingDef product, StatDef stat)
    {
        return (product.comps ?? new()).Any(props => props != null
            && (Modifiers(props).Any(m => m?.stat == stat) || Names(props, stat)));
    }

    private static bool Names(CompProperties props, StatDef stat)
    {
        foreach (FieldInfo field in props.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            if (field.FieldType == typeof(StatDef) && field.GetValue(props) == stat)
            {
                return true;
            }
        }
        return false;
    }

    internal static HediffDef Staged(ThingDef product, StatDef stat)
    {
        foreach (CompProperties props in product.comps ?? new())
        {
            HediffDef hediff = props == null ? null : props.GetType().GetField("hediffDef", BindingFlags.Public | BindingFlags.Instance)?.GetValue(props) as HediffDef;
            if (hediff?.stages != null && hediff.stages.Any(stage => Declares(stage, stat)))
            {
                return hediff;
            }
        }
        return null;
    }

    internal static bool Declares(HediffStage stage, StatDef stat)
    {
        return stage.statFactors?.Any(f => f.stat == stat) == true || stage.statOffsets?.Any(o => o.stat == stat) == true;
    }

    private static IEnumerable<StatModifier> Modifiers(CompProperties props)
    {
        foreach (FieldInfo field in props.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            if (field.GetValue(props) is IEnumerable<StatModifier> list)
            {
                foreach (StatModifier modifier in list)
                {
                    yield return modifier;
                }
            }
        }
    }
}

internal sealed class CapabilityDiscovery
{
    private delegate bool IngredientPicker(List<Thing> available, Bill bill, List<ThingCount> chosen, IntVec3 root, bool sorted, List<IngredientCount> missing);
    private static readonly IngredientPicker pick = AccessTools.MethodDelegate<IngredientPicker>(
        AccessTools.Method(typeof(WorkGiver_DoBill), "TryFindBestBillIngredientsInSet"));
    private readonly Pawn pawn;
    private readonly DiscoveryLimits limits;
    private readonly List<Thing> items = new();
    private readonly Dictionary<ThingDef, List<Plant>> plantsByProduct = new();
    private readonly List<Building> structures = new();
    private readonly List<Building> benches;
    private readonly Dictionary<int, string> access = new();
    internal static bool ExactRecipes = System.Environment.GetEnvironmentVariable("MINDS_EXACT") == "1";
    private readonly Dictionary<RecipeDef, (Bill_Production bill, bool allowed, List<Thing> available, bool truncated)> billFor = new();
    private readonly CapabilitySet result;
    private readonly List<StatDef> effectStats;

    private CapabilityDiscovery(Pawn pawn, IEnumerable<ThingDef> products, List<StatDef> effectStats)
    {
        this.pawn = pawn;
        this.effectStats = effectStats;
        limits = ColonyDecisionContract.Current.Discovery;
        result = new CapabilitySet { Actor = pawn.thingIDNumber };
        var wanted = products.ToHashSet();
        var nearby = GenRadial.RadialCellsAround(pawn.Position, limits.PlacementRadiusCells, true).Take(limits.MaxPlacementChecks)
            .Where(c => c.InBounds(pawn.Map)).SelectMany(c => c.GetThingList(pawn.Map)).OfType<Plant>().Where(p => wanted.Contains(p.def.plant.harvestedThingDef));
        var seen = new HashSet<int>();
        foreach (Thing thing in wanted.Where(d => d.category == ThingCategory.Building).SelectMany(d => pawn.Map.listerThings.ThingsOfDef(d))
            .Concat(pawn.inventory?.innerContainer ?? Enumerable.Empty<Thing>())
            .Concat(nearby)
            .Concat(pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver))
            .Concat(pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.Plant)))
        {
            if (!seen.Add(thing.thingIDNumber)) continue;
            if (result.ScannedThings >= limits.MaxMapThings)
            {
                result.Truncated = true;
                break;
            }
            result.ScannedThings++;
            if (thing is Building building)
            {
                structures.Add(building);
            }
            else if (thing is Plant plant)
            {
                if (plant.def.plant?.harvestedThingDef is ThingDef product)
                {
                    if (!plantsByProduct.TryGetValue(product, out List<Plant> plants))
                    {
                        plantsByProduct[product] = plants = new();
                    }
                    plants.Add(plant);
                }
            }
            else
            {
                items.Add(thing);
            }
        }
        benches = pawn.Map.listerBuildings.allBuildingsColonist.Where(b => b is IBillGiver).Take(limits.MaxBenches + 1).ToList();
        if (benches.Count > limits.MaxBenches)
        {
            result.Truncated = true;
            benches.RemoveAt(limits.MaxBenches);
        }
    }

    internal static CapabilitySet Query(Pawn pawn, ThingDef product = null, StatDef stat = null)
        => QueryEffects(pawn, stat == null ? new() : new() { stat }, product);

    internal static CapabilitySet QueryEffects(Pawn pawn, List<StatDef> stats, ThingDef product = null, List<ThingDef> extra = null)
    {
        Rand.PushState();
        try
        {
            return QueryCore(pawn, product, stats, extra ?? new());
        }
        finally
        {
            Rand.PopState();
        }
    }

    private static CapabilitySet QueryCore(Pawn pawn, ThingDef product, List<StatDef> stats, List<ThingDef> extra)
    {
        StatDef stat = stats.FirstOrDefault();
        if (pawn?.Spawned != true || pawn.Dead || pawn.Downed || !pawn.RaceProps.Humanlike || pawn.Faction != Faction.OfPlayer || (product == null && stat == null && extra.Count == 0))
        {
            throw new ArgumentException("discovery requires an able spawned colonist and a product or stat");
        }
        CapabilityIndex.Ensure();
        List<ThingDef> products = product != null ? new() { product } : stats.SelectMany(CapabilityIndex.Products).Concat(extra).Distinct().ToList();
        products = products.OrderBy(d => pawn.Map.listerThings.ThingsOfDef(d).Count > 0 ? 0 : 1)
            .ThenBy(d => d.defName, StringComparer.Ordinal).ToList();
        var discovery = new CapabilityDiscovery(pawn, products.Take(ColonyDecisionContract.Current.Discovery.MaxProducts), stats);
        var present = discovery.items.Select(t => t.GetInnerIfMinified().def).Concat(discovery.structures.Select(b => b.def)).ToHashSet();
        var materials = discovery.items.Select(t => t.def).Distinct().ToList();
        products = products.OrderBy(d => present.Contains(d) ? 0 : 1)
            .ThenBy(d => CapabilityIndex.Recipes(d).Any(r => discovery.benches.Any(b => CapabilityIndex.Users(r).Contains(b.def))
                && r.ingredients.All(i => materials.Any(m => i.filter.Allows(m)))) ? 0 : 1)
            .ThenBy(d => d.defName, StringComparer.Ordinal).ToList();
        if (products.Count > discovery.limits.MaxProducts)
        {
            discovery.result.Truncated = true;
        }
        else if (product == null)
        {
            products = products.Concat(stats.SelectMany(CapabilityIndex.Undeclared)).Distinct().Take(discovery.limits.MaxProducts).ToList();
            discovery.result.Truncated |= products.Count == discovery.limits.MaxProducts;
        }
        foreach (ThingDef target in products.Take(discovery.limits.MaxProducts))
        {
            discovery.Stock(target, stat);
            discovery.Harvest(target, stat);
        }
        foreach (ThingDef target in products.Take(discovery.limits.MaxProducts))
        {
            foreach (RecipeDef recipe in CapabilityIndex.Recipes(target))
            {
                if (discovery.result.RecipeChecks >= discovery.limits.MaxRecipeChecks)
                {
                    discovery.result.Truncated = true;
                    break;
                }
                discovery.Recipe(target, recipe, stat);
            }
        }
        int cap = ColonyDecisionContract.Current.MaxCandidates;
        if (discovery.result.Proposals.Count > cap)
        {
            discovery.result.Truncated = true;
        }
        discovery.result.Proposals = discovery.result.Proposals.OrderBy(p => p.Availability == "ready" ? 0 : p.Availability == "future" ? 1 : 2)
            .ThenBy(p => p.EffortTicks ?? float.MaxValue).ThenBy(p => p.Product, StringComparer.Ordinal).Take(cap).ToList();
        return discovery.result;
    }

    internal static string Access(Pawn pawn, Thing thing, int count = 1)
    {
        if (count <= 0 || count > thing.stackCount)
        {
            return "insufficient_quantity";
        }
        if (pawn.inventory != null && thing.ParentHolder == pawn.inventory)
        {
            return null;
        }
        if (!thing.Spawned || thing.Map != pawn.Map || thing.Position.Fogged(pawn.Map))
        {
            return "not_visible";
        }
        if (thing.IsForbidden(pawn))
        {
            return "forbidden";
        }
        if (!pawn.CanReach(thing, PathEndMode.ClosestTouch, Danger.Some))
        {
            return "unreachable";
        }
        return pawn.CanReserve(thing, 1, count) ? null : "reserved";
    }

    private string Access(Thing thing)
    {
        if (!access.TryGetValue(thing.thingIDNumber, out string blocker))
        {
            access[thing.thingIDNumber] = blocker = Access(pawn, thing);
        }
        return blocker;
    }

    private CapabilityProposal Proposal(string action, ThingDef product, Thing target = null)
    {
        var proposal = new CapabilityProposal { Actor = pawn.thingIDNumber, Action = action, Product = product.defName, Target = target?.thingIDNumber };
        if (target != null)
        {
            string blocker = Access(target);
            proposal.Require(blocker ?? "access", blocker == null);
        }
        if (product.apparel != null)
        {
            proposal.Require("wearable", pawn.apparel != null && product.apparel.developmentalStageFilter.Has(pawn.DevelopmentalStage)
                && ApparelUtility.HasPartsToWear(pawn, product));
        }
        result.Proposals.Add(proposal);
        return proposal;
    }

    private void Stock(ThingDef product, StatDef stat)
    {
        foreach (Thing thing in items)
        {
            Thing inner = thing is MinifiedThing minified ? minified.InnerThing : thing;
            if (inner?.def != product)
            {
                continue;
            }
            CapabilityProposal proposal = Proposal(thing is MinifiedThing ? "install" : "stock", product, thing);
            proposal.Stuff = inner.Stuff?.defName;
            Effect(proposal, product, inner.Stuff, stat, inner);
            if (thing is MinifiedThing)
            {
                proposal.Require("construction", !pawn.WorkTypeIsDisabled(WorkTypeDefOf.Construction)
                    && pawn.skills.GetSkill(SkillDefOf.Construction).Level >= product.constructionSkillPrerequisite
                    && pawn.skills.GetSkill(SkillDefOf.Artistic).Level >= product.artisticSkillPrerequisite);
                Placement(proposal, product, inner.Stuff);
            }
        }
        foreach (Building building in structures.Where(b => b.def == product))
        {
            CapabilityProposal proposal = Proposal("use", product, building);
            proposal.Require("owned", building.Faction == Faction.OfPlayer);
            Effect(proposal, product, building.Stuff, stat, building);
        }
    }

    private void Harvest(ThingDef product, StatDef stat)
    {
        if (!plantsByProduct.TryGetValue(product, out List<Plant> plants)) return;
        IEnumerable<Plant> nearest = plants
            .OrderBy(p => p.HarvestableNow ? 0 : 1).ThenBy(p => p.Position.DistanceToSquared(pawn.Position)).ThenBy(p => p.thingIDNumber)
            .Take(limits.MaxHarvestTargets);
        foreach (Plant plant in nearest)
        {
            CapabilityProposal proposal = Proposal("harvest", product, plant);
            proposal.Require("mature", plant.HarvestableNow, true);
            proposal.Require("plant_work", !pawn.WorkTypeIsDisabled(WorkTypeDefOf.PlantCutting));
            proposal.Count = plant.HarvestableNow ? plant.YieldNow() : (int)plant.def.plant.harvestYield;
            proposal.CountBasis = "yield_estimate";
            proposal.Require("positive_yield", proposal.Count > 0);
            float speed = pawn.GetStatValue(StatDefOf.PlantWorkSpeed);
            float effort = speed > 0f ? plant.def.plant.harvestWork / speed : float.NaN;
            proposal.Require("known_effort", float.IsFinite(effort) && effort >= 0f);
            if (float.IsFinite(effort) && effort >= 0f)
            {
                proposal.EffortTicks = effort;
            }
            Effect(proposal, product, null, stat);
        }
    }

    private void Recipe(ThingDef product, RecipeDef recipe, StatDef stat)
    {
        HashSet<ThingDef> users = CapabilityIndex.Users(recipe);
        List<Building> tables = benches.Where(b => b is IBillGiver && users.Contains(b.def)).ToList();
        if (tables.Count == 0)
        {
            result.RecipeChecks++;
            CapabilityProposal future = Proposal("recipe", product);
            future.Recipe = recipe.defName;
            future.Count = recipe.products.First(p => p.thingDef == product).count;
            future.Require("bench", false, users.Count > 0, string.Join(",", users.Select(d => d.defName).OrderBy(s => s)));
            future.Require("research", recipe.AvailableNow, true);
            future.Require("skill", recipe.PawnSatisfiesSkillRequirements(pawn));
            future.Require("work_type", CapabilityIndex.WorkGivers.Any(w => w.fixedBillGiverDefs?.Any(users.Contains) == true
                && (recipe.requiredGiverWorkType == null || w.workType == recipe.requiredGiverWorkType) && w.workType != null && !pawn.WorkTypeIsDisabled(w.workType)));
            return;
        }
        foreach (Building table in tables)
        {
            if (result.RecipeChecks >= limits.MaxRecipeChecks)
            {
                result.Truncated = true;
                break;
            }
            result.RecipeChecks++;
            CapabilityProposal proposal = Proposal("recipe", product, table);
            proposal.Recipe = recipe.defName;
            proposal.Count = recipe.products.First(p => p.thingDef == product).count;
            proposal.Require("research", recipe.AvailableNow, true);
            proposal.Require("skill", recipe.PawnSatisfiesSkillRequirements(pawn));
            List<WorkTypeDef> work = CapabilityIndex.WorkGivers.Where(w => w.fixedBillGiverDefs?.Contains(table.def) == true
                && (recipe.requiredGiverWorkType == null || w.workType == recipe.requiredGiverWorkType)).Select(w => w.workType).Where(w => w != null).Distinct().ToList();
            proposal.Require("work_type", work.Any(w => !pawn.WorkTypeIsDisabled(w)), false, string.Join(",", work.Select(w => w.defName)));
            var giver = (IBillGiver)table;
            proposal.Require("bench_usable", giver.CurrentlyUsableForBills(), true);
            proposal.Require("bench_safe", !table.IsBurning());
            proposal.Require("interaction", !table.def.hasInteractionCell || (pawn.CanReach(table.InteractionCell, PathEndMode.OnCell, Danger.Some)
                && pawn.CanReserveSittableOrSpot(table.InteractionCell, table)));
            proposal.Require("bill_capacity", giver.BillStack.Count < BillStack.MaxCount, true);
            proposal.Require("recipe_worker", recipe.AvailableOnNow(table));
            if (recipe.ingredients.Count > limits.MaxIngredientSlots)
            {
                proposal.Require("ingredient_slot_budget", false);
                result.Truncated = true;
                continue;
            }
            if (ExactRecipes || !billFor.TryGetValue(recipe, out (Bill_Production bill, bool allowed, List<Thing> available, bool truncated) shared))
            {
                var made = new Bill_Production { recipe = recipe, ingredientFilter = new ThingFilter(), billStack = new BillStack(giver) };
                made.ingredientFilter.CopyAllowancesFrom(recipe.defaultIngredientFilter);
                List<Thing> found = items.Where(t => t is not MinifiedThing && made.IsFixedOrAllowedIngredient(t) && Access(t) == null)
                    .Take(limits.MaxIngredientStacks + 1).ToList();
                bool cut = found.Count > limits.MaxIngredientStacks;
                if (cut) found.RemoveAt(limits.MaxIngredientStacks);
                billFor[recipe] = shared = (made, made.PawnAllowedToStartAnew(pawn), found, cut);
            }
            Bill_Production bill = shared.bill;
            proposal.Require("pawn_recipe", shared.allowed);
            List<Thing> available = new List<Thing>(shared.available);
            if (shared.truncated)
            {
                result.Truncated = true;
            }
            var chosen = new List<ThingCount>();
            var missing = new List<IngredientCount>();
            bool enough = pick(available, bill, chosen, table.Position, false, missing);
            Dictionary<int, Thing> selected = chosen.Select(c => c.Thing).Distinct().ToDictionary(t => t.thingIDNumber);
            var requirements = recipe.ingredients.Where(i => i.GetBaseCount() > 0f).Select(ingredient => new Func<int, double>(id =>
            {
                Thing thing = selected[id];
                if (!ingredient.filter.Allows(thing) || !bill.IsFixedOrAllowedIngredient(thing))
                {
                    return 0d;
                }
                int required = ingredient.CountRequiredOfFor(thing.def, recipe, bill);
                return required > 0 ? 1d / required : 0d;
            })).ToList();
            bool fits = !enough || MaterialAllocation.Covers(chosen.Select(c => (c.Thing.thingIDNumber, (int)c.Thing.def.shortHash, c.Count, c.Thing.stackCount)), requirements, recipe.allowMixingIngredients);
            proposal.Require("ingredients", enough, true, string.Join("; ", missing.Select(i => i.SummaryFor(recipe))));
            proposal.Require("exclusive_ingredients", fits);
            proposal.Require("ingredient_reservations", chosen.All(c => Access(pawn, c.Thing, c.Count) == null));
            if (enough && fits)
            {
                proposal.Ingredients = chosen.Select(c => new MaterialBinding { Thing = c.Thing.thingIDNumber, Def = c.Thing.def.defName, Count = c.Count }).ToList();
            }
            ThingDef[] stuffs = chosen.Select(c => c.Thing.def).Where(d => d.stuffProps?.CanMake(product) == true).Distinct().ToArray();
            proposal.Require("bound_stuff", !product.MadeFromStuff || stuffs.Length == 1, true);
            ThingDef stuff = stuffs.Length == 1 ? stuffs[0] : null;
            proposal.Stuff = stuff?.defName;
            if (!product.MadeFromStuff || stuff != null)
            {
                Effect(proposal, product, stuff, stat);
                float speed = recipe.workSpeedStat == null ? 1f : pawn.GetStatValue(recipe.workSpeedStat);
                proposal.Require("work_speed", float.IsFinite(speed) && speed > 0f);
                if (float.IsFinite(speed) && speed > 0f)
                {
                    float effort = recipe.WorkAmountForStuff(stuff) / speed;
                    proposal.Require("known_effort", float.IsFinite(effort) && effort >= 0f);
                    if (float.IsFinite(effort) && effort >= 0f)
                    {
                        proposal.EffortTicks = effort;
                    }
                }
            }
        }
    }

    private void Placement(CapabilityProposal proposal, ThingDef product, ThingDef stuff)
    {
        foreach (IntVec3 cell in GenRadial.RadialCellsAround(pawn.Position, limits.PlacementRadiusCells, true))
        {
            foreach (Rot4 rot in new[] { Rot4.South, Rot4.North, Rot4.East, Rot4.West })
            {
                if (result.PlacementChecks >= limits.MaxPlacementChecks)
                {
                    result.Truncated = true;
                    proposal.Require("placement_budget", false);
                    return;
                }
                result.PlacementChecks++;
                if (cell.InBounds(pawn.Map) && !cell.Fogged(pawn.Map)
                    && pawn.CanReach(cell, PathEndMode.OnCell, Danger.Some)
                    && BuildService.Placeable(pawn.Map, product, cell, rot, stuff))
                {
                    proposal.Cell = new[] { cell.x, cell.z };
                    proposal.Rotation = rot.AsInt;
                    return;
                }
            }
        }
        proposal.Require("placement", false, true);
    }

    private void Effect(CapabilityProposal proposal, ThingDef product, ThingDef stuff, StatDef stat, Thing thing = null)
    {
        if (effectStats.Count == 0)
        {
            return;
        }
        bool declared = false;
        foreach (StatDef effect in effectStats)
        {
            if (CapabilityIndex.Declares(product, effect))
            {
                declared = true;
                Value(proposal, product, effect, stuff, thing, thing == null ? "definition_estimate" : "current_instance");
            }
            else if (CapabilityIndex.Declared(product, effect))
            {
                declared = true;
                Value(proposal, product, effect, stuff, thing, "comp_declared");
            }
            else if (CapabilityIndex.Staged(product, effect) is HediffDef hediff)
            {
                declared = true;
                HediffStage stage = hediff.stages.First(s => CapabilityIndex.Declares(s, effect));
                float factor = stage.statFactors?.Where(f => f.stat == effect).Sum(f => f.value) ?? 0f;
                float offset = stage.statOffsets?.Where(o => o.stat == effect).Sum(o => o.value) ?? 0f;
                proposal.Effects[effect.defName] = product.GetStatValueAbstract(effect, stuff) * (factor > 0f ? factor : 1f) + offset;
                proposal.EffectBasis = "hediff_stage_estimate";
            }
        }
        if (declared)
        {
            return;
        }
        proposal.EffectBasis = CapabilityProposal.Unmeasured;
        proposal.Require("effect_unmeasured", true);
    }

    private static void Value(CapabilityProposal proposal, ThingDef product, StatDef effect, ThingDef stuff, Thing thing, string basis)
    {
        float value = thing == null ? product.GetStatValueAbstract(effect, stuff) : thing.GetStatValue(effect);
        if (float.IsFinite(value))
        {
            proposal.Effects[effect.defName] = value;
            proposal.EffectBasis = basis;
        }
        else
        {
            proposal.Require("known_effect", false);
        }
    }
}
