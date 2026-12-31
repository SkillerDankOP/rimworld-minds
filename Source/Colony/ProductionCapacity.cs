using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class ProductionCapacity : ICapacityDomain
{
    private const string MealFamily = "meals";
    private const string MedicineFamily = "medicine";

    public string Key => "production";
    private static CapacityContract Limits => CapacityContract.Current;
    public bool Urgent(CapacityExecution run) => run?.Proposal?.Targets?.Any(t => t.Reason is MealFamily or MedicineFamily) == true;

    public CapacityObservation Observe(ColonyMindComponent state, int now)
    {
        int cadence = Limits?.ProductionObserveTicks ?? GenTicks.TickRareInterval;
        if (state.capacityState.productionObservation != null && now - state.capacityState.productionTick < cadence)
            return state.capacityState.productionObservation;
        CapacityObservation observed = ObserveCore(state, now);
        state.capacityState.productionObservation = observed;
        state.capacityState.productionTick = now;
        return observed;
    }

    private static CapacityObservation ObserveCore(ColonyMindComponent state, int now)
    {
        var result = new CapacityObservation { Domain = "production", Tick = now };
        ColonyNeeds needs = ColonyNeeds.Compute(state.map);
        List<Building> benches = Benches(state.map, out bool truncated);
        result.Truncated = truncated;
        var demand = new List<(string family, int units)>();
        if (needs.MealShortfall > 0) demand.Add((MealFamily, needs.MealShortfall));
        if (needs.MedicineShortfall > 0) demand.Add((MedicineFamily, needs.MedicineShortfall));
        foreach ((string family, int units) in demand)
        {
            ThingDef product = Product(benches, family);
            if (product == null) { result.Blocker ??= "no_production_bench:" + family; continue; }
            int slots = Slots(units, product);
            result.RequiredSlots += slots;
            result.Deficit += slots;
            result.Targets.Add(new() { Thing = 0, Def = product.defName, Count = units });
        }
        return result;
    }

    public List<CapacityProposal> Propose(ColonyMindComponent state, Pawn actor, CapacityObservation observed)
    {
        var result = new List<CapacityProposal>();
        if (observed?.Targets == null || observed.Targets.Count == 0 || Limits == null) return result;
        Map map = state.map;
        List<Building> benches = Benches(map, out _);
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        string why = null;
        foreach (CapacityTarget target in observed.Targets)
        {
            if (result.Count >= Limits.MaxProductionOptions) { why ??= "option_budget"; break; }
            string family = Family(DefDatabase<ThingDef>.GetNamedSilentFail(target.Def));
            if (family == null || target.Count <= 0) continue;
            foreach (Building bench in benches)
            {
                if (result.Count >= Limits.MaxProductionOptions) { why ??= "option_budget"; break; }
                if (bench is not IBillGiver giver) continue;
                if (bench.TryGetComp<CompPowerTrader>() is CompPowerTrader power && !power.PowerOn) { why ??= "missing_power"; continue; }
                if (bench.TryGetComp<CompRefuelable>() is CompRefuelable fuel && !fuel.HasFuel) { why ??= "missing_fuel"; continue; }
                if (!giver.CurrentlyUsableForBills()) { why ??= "bench_unusable"; continue; }
                if (giver.BillStack.Count >= BillStack.MaxCount) { why ??= "bill_stack_full"; continue; }
                CapacityProposal best = null;
                foreach (RecipeDef recipe in (bench.def.AllRecipes ?? new List<RecipeDef>()).Take(Limits.MaxRecipes))
                {
                    ThingDefCountClass made = recipe.products?.FirstOrDefault(p => p.thingDef != null && Family(p.thingDef) == family);
                    if (made == null) continue;
                    if (!recipe.AvailableNow || !recipe.AvailableOnNow(bench)) { why ??= "research_locked"; continue; }
                    if (colonists.Count == 0) { why ??= "no_colonist"; continue; }
                    if (!colonists.Any(recipe.PawnSatisfiesSkillRequirements)) { why ??= "missing_skill"; continue; }
                    List<WorkTypeDef> work = WorkTypes(recipe);
                    if (work.Count == 0) { why ??= "no_work_giver"; continue; }
                    if (!work.Any(w => colonists.Any(p => CanWork(p, w, observed.Tick)))) { why ??= "no_work_authority"; continue; }
                    bool billed = false, suspended = false;
                    foreach (Bill bill in giver.BillStack.Bills.Where(b => b.recipe == recipe))
                    {
                        if (bill.suspended) suspended = true;
                        else billed = true;
                    }
                    if (suspended) { why ??= "bill_suspended"; continue; }
                    if (billed && work.Any(w => colonists.Any(p => Enabled(p, w)))) { why ??= "already_billed"; continue; }
                    int repeat = Repeat(target.Count, made.count);
                    if (Missing(recipe, repeat, map)) { why ??= "missing_inputs"; continue; }
                    CapacityProposal offer = Offer(actor, bench, recipe, made, repeat, target.Count);
                    if (best == null || offer.Gain / offer.Cost > best.Gain / best.Cost) best = offer;
                }
                if (best != null) result.Add(best);
            }
        }
        if (result.Count == 0) observed.Blocker = why ?? "no_production_offer";
        return result;
    }

    public bool Step(ColonyMindComponent state, CapacityExecution run, CapacityNode node, int now)
    {
        if (node.Action != "bill") return node.Action == "use";
        Thing bench = Bench(state.map, node.Target.GetValueOrDefault());
        RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail(node.Product);
        if (bench is not IBillGiver giver || giver.BillStack == null || recipe == null) return false;
        if (!recipe.AvailableNow || !recipe.AvailableOnNow(bench) || !giver.CurrentlyUsableForBills()) return false;
        if (giver.BillStack.Bills.Any(b => b.recipe == recipe && !b.suspended)) return true;
        if (giver.BillStack.Bills.Any(b => b.recipe == recipe)) return false;
        Bill_Production bill = BillService.Counted(giver, recipe, Math.Min(node.Count, Limits.MaxBillCount), b => b.ingredientFilter.CopyAllowancesFrom(recipe.defaultIngredientFilter));
        if (bill == null) return false;
        run.Bill = bill.GetUniqueLoadID();
        return true;
    }

    public bool Used(ColonyMindComponent state, CapacityExecution run, CapacityObservation observed)
    {
        ThingDef product = Product(run.Proposal);
        if (product == null) return false;
        run.StoredUnits = MapStock.Count(state.map, product);
        run.ObservedDeficit = observed?.Deficit ?? 0;
        if (run.StoredUnits <= run.BaselineStoredUnits) return false;
        CapacityNode node = run.Proposal.Nodes.FirstOrDefault(n => n.Action == "bill");
        if (run.Bill != null && node != null && Bench(state.map, node.Target.GetValueOrDefault()) is IBillGiver giver && giver.BillStack != null)
        {
            Bill_Production bill = giver.BillStack.Bills.OfType<Bill_Production>().FirstOrDefault(b => b.GetUniqueLoadID() == run.Bill);
            if (bill != null && !Managed(bill, node)) return false;
        }
        return observed == null || !observed.Truncated;
    }

    public void Cancel(ColonyMindComponent state, CapacityExecution run)
    {
        if (run?.Bill == null || run.Proposal == null) return;
        CapacityNode node = run.Proposal.Nodes.FirstOrDefault(n => n.Action == "bill");
        if (Bench(state.map, node?.Target.GetValueOrDefault() ?? -1) is not IBillGiver giver || giver.BillStack == null) return;
        Bill_Production bill = giver.BillStack.Bills.OfType<Bill_Production>().FirstOrDefault(b => b.GetUniqueLoadID() == run.Bill);
        if (bill != null && Managed(bill, node)) giver.BillStack.Delete(bill);
        run.Bill = null;
    }

    public IEnumerable<WorkTypeDef> WorkNeeded(CapacityExecution run)
    {
        CapacityNode node = run?.Proposal?.Nodes?.FirstOrDefault(n => n.Action == "bill");
        RecipeDef recipe = node?.Product == null ? null : DefDatabase<RecipeDef>.GetNamedSilentFail(node.Product);
        if (recipe == null) yield break;
        foreach (WorkTypeDef work in WorkTypes(recipe).Take(1)) yield return work;
    }

    public int BaselineUnits(ColonyMindComponent state, CapacityProposal proposal)
    {
        ThingDef product = Product(proposal);
        return product == null ? 0 : MapStock.Count(state.map, product);
    }

    private static List<Building> Benches(Map map, out bool truncated)
    {
        List<Building> all = map.listerBuildings.allBuildingsColonist
            .Where(b => b is IBillGiver giver && giver.BillStack != null).OrderBy(b => b.thingIDNumber).ToList();
        int limit = Limits?.MaxBenches ?? all.Count;
        truncated = all.Count > limit;
        return all.Take(limit).ToList();
    }

    private static Thing Bench(Map map, int id) =>
        id <= 0 ? null : map.listerBuildings.allBuildingsColonist.FirstOrDefault(b => b.thingIDNumber == id);

    private static string Family(ThingDef def) =>
        def?.ingestible?.IsMeal == true ? MealFamily : def?.IsMedicine == true ? MedicineFamily : null;

    private static int Slots(int units, ThingDef product) => (int)Math.Ceiling(units / (double)Math.Max(1, product.stackLimit));

    private static int Repeat(int units, int per) =>
        Math.Clamp((int)Math.Ceiling(units / (double)Math.Max(1, per)), 1, Limits.MaxBillCount);

    private static ThingDef Product(List<Building> benches, string family)
    {
        foreach (Building bench in benches)
        {
            foreach (RecipeDef recipe in (bench.def.AllRecipes ?? new List<RecipeDef>()).Take(Limits.MaxRecipes))
            {
                if (!recipe.AvailableNow) continue;
                ThingDef made = recipe.products?.Select(p => p.thingDef).FirstOrDefault(d => d != null && Family(d) == family);
                if (made != null) return made;
            }
        }
        return null;
    }

    private static ThingDef Product(CapacityProposal proposal) => proposal?.Targets == null ? null
        : DefDatabase<ThingDef>.GetNamedSilentFail(proposal.Targets.Select(t => t.Def).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d)));

    private static List<WorkTypeDef> WorkTypes(RecipeDef recipe)
    {
        CapabilityIndex.Ensure();
        if (recipe?.requiredGiverWorkType != null) return new() { recipe.requiredGiverWorkType };
        return CapabilityIndex.WorkGivers.Where(w => w.workType != null && w.fixedBillGiverDefs != null
                && w.fixedBillGiverDefs.Any(d => d.recipes?.Contains(recipe) == true || recipe?.recipeUsers?.Contains(d) == true))
            .Select(w => w.workType).Distinct().OrderBy(w => w.defName, StringComparer.Ordinal).ToList();
    }

    private static bool Enabled(Pawn pawn, WorkTypeDef work) =>
        pawn.workSettings?.EverWork == true && !pawn.WorkTypeIsDisabled(work) && pawn.workSettings.GetPriority(work) > 0;

    private static bool CanWork(Pawn pawn, WorkTypeDef work, int now)
    {
        PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn, false);
        return mind != null && Authority.Able(pawn) && !pawn.Drafted && pawn.workSettings?.EverWork == true
            && !pawn.WorkTypeIsDisabled(work) && (pawn.workSettings.GetPriority(work) > 0 || Priorities.Mine(pawn, mind, work, now));
    }

    private static bool Missing(RecipeDef recipe, int repeat, Map map)
    {
        foreach (IngredientCount ingredient in recipe.ingredients)
        {
            int need = (int)Math.Ceiling(ingredient.GetBaseCount() * repeat);
            if (need <= 0) continue;
            if (ingredient.filter.AllowedThingDefs.Sum(d => MapStock.Count(map, d)) < need) return true;
        }
        return false;
    }

    private static CapacityProposal Offer(Pawn actor, Building bench, RecipeDef recipe, ThingDefCountClass made, int repeat, int wanted)
    {
        int units = Math.Min(wanted, repeat * Math.Max(1, made.count));
        var offer = new CapacityProposal
        {
            Domain = "production", Action = "produce", Gain = Slots(units, made.thingDef),
            Targets = new() { new() { Thing = 0, Def = made.thingDef.defName, Count = units, Reason = Family(made.thingDef) } },
            Cells = bench.OccupiedRect().Cells.OrderBy(c => c.x).ThenBy(c => c.z).Take(Limits.MaxAddedCells).Select(c => new[] { c.x, c.z }).ToList(),
            Cost = Limits.BillCost + repeat * recipe.workAmount / Limits.EffortScaleTicks
                + repeat * recipe.ingredients.Sum(i => i.GetBaseCount()) * Limits.MaterialCost
                + (actor == null ? 0f : actor.Position.DistanceTo(bench.Position)) * Limits.TravelCost,
        };
        offer.Nodes.Add(new() { Id = "bill", Action = "bill", Product = recipe.defName, Target = bench.thingIDNumber, Count = repeat });
        offer.Nodes.Add(new() { Id = "use", Action = "use", Requires = new() { "bill" } });
        return offer;
    }

    private static bool Managed(Bill_Production bill, CapacityNode node) => node != null && bill.recipe.defName == node.Product
        && bill.repeatMode == BillRepeatModeDefOf.RepeatCount && bill.repeatCount <= node.Count && !bill.suspended && bill.PawnRestriction == null;
}
