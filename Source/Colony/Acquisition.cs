using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal sealed class AcquisitionWant
{
    internal List<ThingDef> Alternatives;
    internal int Count;
    internal string Reason;
    internal int Tick;
}

internal sealed class Acquisition : ICapacityDomain
{
    internal const string Material = "material";
    internal const string Sow = "sow";
    internal const string TopUp = "topup";
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Map, List<AcquisitionWant>> wants = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Map, Tuple<int, CapacityObservation>> cache = new();

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Map, Dictionary<int, (IntVec3 cell, BuildableDef builds)>> sites = new();

    public string Key => "acquisition";
    private static CapacityContract Limits => CapacityContract.Current;
    private static AcquisitionLimits Bounds => Limits.Acquisition;
    public int Timeout => Bounds.TimeoutTicks;
    public bool Urgent(CapacityExecution run) => run?.Proposal?.Targets?.FirstOrDefault() is CapacityTarget target
        && (target.Kind == Sow || target.Kind == Material && target.Thing <= 0 && target.Value > 0f && target.Reason?.StartsWith(GarmentReason, StringComparison.Ordinal) == true);

    internal static void Want(Map map, IEnumerable<ThingDef> alternatives, int count, string reason)
    {
        if (map == null || count <= 0 || string.IsNullOrWhiteSpace(reason) || Limits?.Acquisition == null) return;
        List<ThingDef> defs = alternatives.Where(d => d != null).Distinct().Take(Bounds.MaxAlternatives).ToList();
        if (defs.Count == 0) return;
        List<AcquisitionWant> list = wants.GetValue(map, _ => new List<AcquisitionWant>());
        list.RemoveAll(w => w.Reason == reason);
        list.Add(new AcquisitionWant { Alternatives = defs, Count = count, Reason = reason, Tick = Find.TickManager.TicksGame });
        if (list.Count > Bounds.MaxDemands) list.RemoveAt(0);
    }

    internal const string GarmentReason = "garment:";

    internal static ThingDef Garment(string reason) => reason?.StartsWith(GarmentReason, StringComparison.Ordinal) == true
        && DefDatabase<ThingDef>.GetNamedSilentFail(reason.Substring(GarmentReason.Length)) is ThingDef def && def.IsApparel ? def : null;

    private static ThingDef Garment(CapacityTarget target) => target?.Kind == Material && target.Thing <= 0 ? Garment(target.Reason) : null;

    internal static IReadOnlyList<AcquisitionWant> Wants(Map map) => map != null && wants.TryGetValue(map, out List<AcquisitionWant> list) ? list : new List<AcquisitionWant>();

    internal static bool Ineffective(ColonyMindComponent state, string key) => state.capacityState.Ineffective.Contains(key);

    private static void Learn(ColonyMindComponent state, string key)
    {
        List<string> list = state.capacityState.Ineffective;
        if (list.Contains(key)) return;
        list.Add(key);
        while (list.Count > Bounds.MaxIneffective) list.RemoveAt(0);
    }

    internal static int Accessible(Map map, ThingDef def)
    {
        if (def == null) return 0;
        int count = 0;
        foreach (Thing thing in map.listerThings.ThingsOfDef(def))
        {
            if (thing.Spawned && thing.stackCount > 0 && !thing.IsForbidden(Faction.OfPlayer) && !thing.Position.Fogged(map) && map.reachability.CanReachColony(thing.Position))
                count += thing.stackCount;
        }
        foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned)
            if (pawn.carryTracker?.CarriedThing is Thing carried && carried.def == def) count += carried.stackCount;
        return count;
    }

    internal static int Held(Map map, ThingDef def)
    {
        if (def == null) return 0;
        int count = map.listerThings.ThingsOfDef(def).Where(t => t.Spawned).Sum(t => t.stackCount);
        foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned)
            if (pawn.carryTracker?.CarriedThing is Thing carried && carried.def == def) count += carried.stackCount;
        return count + Gear(map, def);
    }

    private static int Gear(Map map, ThingDef def) => def.IsWeapon || def.IsApparel
        ? map.mapPawns.FreeColonistsSpawned.Sum(p => (p.equipment?.AllEquipmentListForReading.Count(e => e.def == def) ?? 0) + (p.apparel?.WornApparel.Count(a => a.def == def) ?? 0))
        : 0;

    private static int Stocked(Map map, ThingDef def) => def == null ? 0 : Accessible(map, def) + Gear(map, def);

    internal static List<WorkTypeDef> WorkTypes(RecipeDef recipe)
    {
        CapabilityIndex.Ensure();
        if (recipe?.requiredGiverWorkType != null) return new() { recipe.requiredGiverWorkType };
        HashSet<ThingDef> users = CapabilityIndex.Users(recipe);
        return CapabilityIndex.WorkGivers.Where(w => w.workType != null && w.fixedBillGiverDefs?.Any(users.Contains) == true)
            .Select(w => w.workType).Distinct().OrderBy(w => w.defName, StringComparer.Ordinal).ToList();
    }

    internal static Pawn Negotiator(IEnumerable<Pawn> colonists) => colonists.Where(p => Authority.Able(p) && !p.Drafted && !p.WorkTagIsDisabled(WorkTags.Social)
            && p.health.capacities.CapableOf(PawnCapacityDefOf.Talking))
        .OrderByDescending(p => p.GetStatValue(StatDefOf.TradePriceImprovement)).ThenBy(p => p.thingIDNumber).FirstOrDefault();

    public CapacityObservation Observe(ColonyMindComponent state, int now)
    {
        int cadence = Limits.ProductionObserveTicks;
        if (cache.TryGetValue(state.map, out var cached) && now - cached.Item1 < cadence && now >= cached.Item1) return cached.Item2;
        CapacityObservation observed = ObserveCore(state, now);
        cache.AddOrUpdate(state.map, Tuple.Create(now, observed));
        return observed;
    }

    private static CapacityObservation ObserveCore(ColonyMindComponent state, int now)
    {
        Map map = state.map;
        var result = new CapacityObservation { Domain = "acquisition", Tick = now };
        result.Targets.AddRange(TopUps(state, now));
        ClimateState climate = null;
        List<ClimateOption> Crafts() => (climate ??= ClimatePreparedness.Current(state, ColonyNeeds.Compute(map), now)).Options.Where(o => o.Kind == "craft" && o.Def?.IsApparel == true).ToList();
        foreach (AcquisitionWant want in Wants(map).Where(w => now - w.Tick <= Bounds.WantTicks).GroupBy(w => w.Alternatives[0]).Select(g => g.MaxBy(w => w.Count)))
        {
            int have = want.Alternatives.Max(d => Accessible(map, d));
            ThingDef garment = Garment(want.Reason);
            if (garment == null && have >= want.Count || result.Targets.Any(t => t.Def == want.Alternatives[0].defName)
                || garment != null && Economy.Production.Open(map, garment, want.Alternatives[0].IsStuff ? want.Alternatives[0] : null) <= 0) continue;
            float? warmth = garment == null ? null : Crafts().Where(o => o.Def == garment).Select(o => o.Gain).DefaultIfEmpty(0f).Max();
            result.Targets.Add(new CapacityTarget { Kind = Material, Def = want.Alternatives[0].defName, Count = Math.Max(1, want.Count - have), Reason = want.Reason,
                Alternatives = want.Alternatives.Select(d => d.defName).ToList(), Builds = garment?.defName, Value = warmth > 0f ? warmth : null });
        }
        foreach (ClimateOption craft in Crafts().Where(o => o.Blocker == "no_bench" && o.Gain > 0f && o.Stuff != null).OrderByDescending(o => o.Gain))
        {
            if (result.Targets.Any(t => t.Builds == craft.Def.defName) || Economy.Production.Open(map, craft.Def, craft.Stuff) <= 0) continue;
            result.Targets.Add(new CapacityTarget { Kind = Material, Def = craft.Stuff.defName, Count = 1, Reason = GarmentReason + craft.Def.defName,
                Alternatives = new() { craft.Stuff.defName }, Builds = craft.Def.defName, Value = craft.Gain });
        }
        List<ThingDef> gatedCrops = GatedCrops(map).ToList();
        var keys = new HashSet<ThingDef>(gatedCrops.SelectMany(Sowing.Unlockers));
        if (keys.Count > 0)
            foreach (Thing key in SupplyPlanner.Claimable(map, BuildPlanner.Anchor(map)).Where(t => keys.Contains(t.def))) SupplyPlanner.TryReclaim(key);
        foreach (ThingDef crop in gatedCrops)
        {
            float gain = FoodSecurity.UnlockGain(map, crop);
            var target = new CapacityTarget { Kind = Sow, Def = crop.defName, Count = 1, Reason = "sow", Value = gain > 0f ? gain : null };
            if (gain > 0f) result.Targets.Insert(result.Targets.Count(t => t.Kind == Sow && t.Value > 0f), target);
            else result.Targets.Add(target);
        }
        if (result.Targets.Count < Bounds.MaxDemands)
            result.Targets.AddRange(Readiness.Gear(state, now, Math.Min(Bounds.MaxDemands - result.Targets.Count, Math.Max(1, Bounds.MaxDemands / 2)))
                .Where(t => Def(t.Def) is not ThingDef gear || Economy.Production.Open(map, gear, null) > 0));
        result.Targets = result.Targets.Select((t, i) => (t, i)).OrderByDescending(p => p.t.Value > 0f).ThenBy(p => p.i).Select(p => p.t).Take(Bounds.MaxDemands).ToList();
        result.RequiredSlots = result.Deficit = result.Targets.Count;
        return result;
    }

    private static IEnumerable<CapacityTarget> TopUps(ColonyMindComponent state, int now)
    {
        Map map = state.map;
        IReadOnlySet<int> paused = ConstructionCommitments.Paused(state, now);
        var constructions = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
            .Where(t => t.Spawned && t.Faction == Faction.OfPlayer && t is Blueprint_Build or Frame && t is IConstructible
                && !paused.Contains(t.thingIDNumber)).OrderBy(t => t.thingIDNumber).ToList();
        var needed = new Dictionary<ThingDef, int>();
        foreach (Thing thing in constructions)
            foreach (ThingDefCountClass cost in ((IConstructible)thing).TotalMaterialCost())
                needed[cost.thingDef] = needed.GetValueOrDefault(cost.thingDef) + Math.Max(0, ((IConstructible)thing).ThingCountNeeded(cost.thingDef));
        var have = needed.Keys.ToDictionary(d => d, d => Accessible(map, d));
        Dictionary<int, int> stalls = state.capacityState.Stalls;
        var live = new HashSet<int>(constructions.Select(t => t.thingIDNumber));
        Dictionary<int, (IntVec3 cell, BuildableDef builds)> known = sites.GetValue(map, _ => new Dictionary<int, (IntVec3, BuildableDef)>());
        var lineage = new Dictionary<(IntVec3, BuildableDef), int>();
        foreach (int gone in stalls.Keys.Where(id => !live.Contains(id)).ToList())
        {
            if (known.TryGetValue(gone, out var where)) lineage[where] = stalls[gone];
            stalls.Remove(gone);
            known.Remove(gone);
        }
        var emitted = new HashSet<ThingDef>();
        foreach (Thing thing in constructions)
        {
            var constructible = (IConstructible)thing;
            List<ThingDef> short_ = constructible.TotalMaterialCost().Select(c => c.thingDef)
                .Where(d => constructible.ThingCountNeeded(d) > 0 && needed[d] > have[d]).Distinct().ToList();
            if (short_.Count == 0) { stalls.Remove(thing.thingIDNumber); known.Remove(thing.thingIDNumber); continue; }
            if (!stalls.ContainsKey(thing.thingIDNumber) && stalls.Count < Bounds.MaxStalls)
            {
                stalls[thing.thingIDNumber] = lineage.TryGetValue((thing.Position, thing.def.entityDefToBuild), out int first) ? first : now;
                known[thing.thingIDNumber] = (thing.Position, thing.def.entityDefToBuild);
            }
            foreach (ThingDef def in short_.Where(emitted.Add))
            {
                yield return new CapacityTarget { Kind = Material, Def = def.defName, Count = needed[def] - have[def], Thing = thing.thingIDNumber, Reason = TopUp,
                    Builds = thing.def.entityDefToBuild?.defName, Site = new[] { thing.Position.x, thing.Position.z } };
            }
        }
    }

    internal static bool FieldCrop(ThingDef crop, Map map) => !crop.plant.cavePlant && BuildPlanner.Plantable(crop, map);

    internal static IEnumerable<ThingDef> Unlockable(Map map) => BuildPlanner.LockedCrops(map).Where(c => FieldCrop(c, map) && Sowing.Unlockers(c).Count > 0);

    internal static IEnumerable<ThingDef> GatedCrops(Map map)
    {
        List<ThingDef> gated = Unlockable(map).ToList();
        if (gated.Count == 0) return Enumerable.Empty<ThingDef>();
        float Value(ThingDef crop) => FoodSecurity.Yield(crop, 1f, 1f) / Math.Max(0.1f, BuildPlanner.CropDays(crop, 1f));
        bool InHand(ThingDef crop) => Sowing.Unlockers(crop).Any(u => Accessible(map, u) > 0);
        float open = BuildPlanner.FoodCrops(map).Select(Value).DefaultIfEmpty(0f).Max();
        return gated.Where(c => InHand(c) || Value(c) > open || FoodSecurity.UnlockGain(map, c) > 0f).OrderByDescending(c => FoodSecurity.UnlockGain(map, c))
            .ThenByDescending(InHand).ThenByDescending(Value).ThenBy(d => d.defName, StringComparer.Ordinal).Take(Math.Max(1, Bounds.MaxDemands / 2)).ToList();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Map, Dictionary<ThingDef, (float work, int tick)>> leads = new();

    internal static (float work, int tick)? Lead(Map map, ThingDef crop) =>
        leads.TryGetValue(map, out var known) && known.TryGetValue(crop, out var lead) ? lead : null;

    public List<CapacityProposal> Propose(ColonyMindComponent state, Pawn actor, CapacityObservation observed)
    {
        var result = new List<CapacityProposal>();
        if (observed?.Targets == null) return result;
        int now = Find.TickManager.TicksGame;
        var flying = CapacityPlanner.Active(state).Select(e => e.attempt.Capacity.Proposal).Where(p => p.Domain == Key).Select(p => p.Targets[0]).ToList();
        float floor = ColonyDecisionContract.Current.Execution.MinimumGain;
        foreach (CapacityTarget target in observed.Targets)
        {
            if (result.Count >= Limits.MaxProductionOptions) break;
            if (flying.Any(t => t.Kind == target.Kind && t.Def == target.Def)) { observed.Blocker ??= "target_in_flight@" + target.Def; continue; }
            var planner = new AcquisitionPlanner(state);
            ChainStep chain = Plan(planner, state.map, target);
            float worth = target.Value ?? (Garment(target) is ThingDef sought && Def(target.Def) is ThingDef stuff
                ? ClimatePreparedness.GarmentGain(ClimatePreparedness.Current(state, ColonyNeeds.Compute(state.map), now), state.map, sought, stuff, 0f) : 0f);
            if ((chain == null || chain.Size == 0) && worth > 0f)
            {
                planner = new AcquisitionPlanner(state) { Outbid = worth / floor / Math.Max(1f, Bounds.MaxCost) };
                chain = Plan(planner, state.map, target);
            }
            if (chain == null || chain.Size == 0)
            {
                observed.Blocker ??= (planner.Blocker ?? "no_chain") + "@" + target.Def;
                if (Gym.GymBoot.Active && Garment(target) is ThingDef lacking) Log.Message($"{MindsMod.Tag} garment {lacking.defName} day {now / (float)GenDate.TicksPerDay:0.00}: {planner.Blocker ?? "no_chain"}@{target.Def}");
                if (target.Reason == TopUp) Release(state, target, now);
                continue;
            }
            if (Garment(target) is ThingDef garment) target.Value = Due(state, target, garment, chain, now);
            if (target.Value is float value && value / (1f + chain.Total) < floor) { observed.Blocker ??= "gain_below_cost@" + target.Def; continue; }
            if (target.Kind == Sow && Def(target.Def) is ThingDef crop) leads.GetValue(state.map, _ => new Dictionary<ThingDef, (float, int)>())[crop] = (chain.Work, now);
            CapacityProposal proposal = Proposal(state.map, target, chain, planner.Reserved, floor);
            if (proposal != null) result.Add(proposal);
        }
        return result;
    }

    private static float? Due(ColonyMindComponent state, CapacityTarget target, ThingDef garment, ChainStep chain, int now)
    {
        ClimateState climate = ClimatePreparedness.Current(state, ColonyNeeds.Compute(state.map), now);
        ClimateOption craft = climate.Options.Where(o => o.Kind == "craft" && o.Def == garment).OrderByDescending(o => o.Gain).FirstOrDefault();
        float lead = chain.Lead;
        float landed = craft == null ? 0f : ClimatePreparedness.GainFrom(state, craft, lead, now);
        float worn = ClimatePreparedness.GarmentGain(climate, state.map, garment, chain.Stuff, lead);
        float value = Math.Max(target.Value ?? 0f, Math.Max(landed, worn));
        if (Gym.GymBoot.Active)
            Log.Message($"{MindsMod.Tag} garment {garment.defName} of {chain.Stuff?.defName ?? "-"} day {now / (float)GenDate.TicksPerDay:0.00}: lead {lead / GenDate.TicksPerDay:0.0} days, "
                + $"cold in {climate.Lead:0.0}, gain now {target.Value ?? 0f:0.00} landed {landed:0.00} worn {worn:0.00}, cost {chain.Total:0.0}");
        return value > 0f ? value : null;
    }

    internal static ChainStep Plan(AcquisitionPlanner planner, Map map, CapacityTarget target)
    {
        if (target.Kind == Sow)
        {
            ThingDef crop = DefDatabase<ThingDef>.GetNamedSilentFail(target.Def);
            return crop == null ? null : planner.Capability(crop, 0, PlantUtility.GrowthSeasonNow(map, crop));
        }
        ChainStep best = null;
        var start = planner.Save();
        var kept = start;
        ThingDef garment = target.Thing <= 0 ? Def(target.Builds) : null;
        RecipeDef tailor = garment == null ? null : CapabilityIndex.Recipes(garment).FirstOrDefault(r => r.AvailableNow);
        List<string> names = target.Alternatives ?? new List<string> { target.Def };
        if (garment != null && tailor != null) names = names.Concat(Obtainable(map, garment, tailor, names)).Distinct().ToList();
        foreach (string name in names)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(name);
            int whole = tailor?.ingredients.FirstOrDefault(i => i.filter.Allows(def)) is IngredientCount part ? part.CountRequiredOfFor(def, tailor) : 0;
            ChainStep step = def == null ? null : garment == null ? planner.Material(def, target.Count + Accessible(map, def), 0, new HashSet<ThingDef>())
                : whole <= 0 ? null : planner.Craft(garment, tailor, def, planner.Material(def, whole, 0, new HashSet<ThingDef>()));
            if (step != null && step.Size > 0 && (best == null || step.Total < best.Total)) { best = step; kept = planner.Save(); }
            planner.Load(start);
        }
        planner.Load(kept);
        return best;
    }

    private static readonly Dictionary<(ThingDef, RecipeDef), List<ThingDef>> stuffs = new();

    private static IEnumerable<string> Obtainable(Map map, ThingDef garment, RecipeDef tailor, List<string> suggested)
    {
        if (!stuffs.TryGetValue((garment, tailor), out List<ThingDef> all))
        {
            stuffs[(garment, tailor)] = all = DefDatabase<ThingDef>.AllDefsListForReading.Where(s => s.IsStuff && s.stuffProps.CanMake(garment)
                && tailor.fixedIngredientFilter?.Allows(s) != false && tailor.ingredients.Any(i => i.filter.Allows(s))).ToList();
        }
        float Warmth(ThingDef stuff) => garment.GetStatValueAbstract(StatDefOf.Insulation_Cold, stuff);
        List<ThingDef> asked = suggested.Select(Def).Where(d => d != null).ToList();
        float floor = asked.Count == 0 ? 0f : asked.Min(Warmth);
        var yields = new HashSet<ThingDef>();
        foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
        {
            if (pawn.RaceProps.leatherDef is ThingDef leather) yields.Add(leather);
            if (pawn.Faction == Faction.OfPlayer && pawn.TryGetComp<CompShearable>() is CompShearable shear && shear.Props.woolDef != null) yields.Add(shear.Props.woolDef);
        }
        foreach (Corpse corpse in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>())
            if (corpse.InnerPawn?.RaceProps.leatherDef is ThingDef leather) yields.Add(leather);
        foreach (Thing plant in map.listerThings.ThingsInGroup(ThingRequestGroup.HarvestablePlant))
            if (plant.def.plant?.harvestedThingDef is ThingDef crop) yields.Add(crop);
        return all.Where(s => Warmth(s) >= floor && (yields.Contains(s) || Accessible(map, s) > 0)).OrderByDescending(s => Accessible(map, s) > 0)
            .ThenByDescending(Warmth).ThenBy(s => s.defName, StringComparer.Ordinal).Take(Bounds.MaxAlternatives).Select(s => s.defName);
    }

    private static void Release(ColonyMindComponent state, CapacityTarget target, int now)
    {
        if (!state.capacityState.Stalls.TryGetValue(target.Thing, out int since) || now - since < Bounds.ReleaseTicks) return;
        Thing thing = CapabilityPlanner.FindThing(state.map, target.Thing);
        if (thing is not (Blueprint or Frame) || thing.Destroyed) return;
        ThingDef built = thing.def.entityDefToBuild as ThingDef;
        if (!state.placements.Any(p => p.def == built && p.cell == thing.Position)) { state.Skip("acquisition", "player_stall_kept", now); return; }
        state.capacityState.Stalls.Remove(target.Thing);
        WorkOpportunities.CensorTarget(state, thing, "acquisition_stall_released");
        thing.Destroy(DestroyMode.Cancel);
        state.Skip("acquisition", "stall_released", now);
    }

    private static CapacityProposal Proposal(Map map, CapacityTarget target, ChainStep chain, Dictionary<ThingDef, int> stock, float floor)
    {
        var nodes = new List<CapacityNode>();
        string Emit(ChainStep step)
        {
            var requires = step.Inputs.Select(Emit).Where(id => id != null).ToList();
            if (step.Action == null) return requires.Count == 1 ? requires[0] : null;
            var node = new CapacityNode { Id = $"{nodes.Count}/{step.Action}", Action = step.Action, Count = Math.Max(1, step.Count), Requires = requires };
            switch (step.Action)
            {
                case "construct":
                    node.Product = step.BenchDef.defName;
                    node.Stuff = step.Stuff?.defName;
                    node.Cell = new[] { step.Cell.x, step.Cell.z };
                    node.Rotation = step.Rotation.AsInt;
                    break;
                case "bill":
                    node.Product = step.Recipe.defName;
                    node.Target = step.Bench?.thingIDNumber ?? 0;
                    node.Measure = step.Measure.defName;
                    node.Stuff = step.Stuff?.defName;
                    break;
                case "unlock":
                    node.Product = step.Product.defName;
                    node.Measure = step.Measure.defName;
                    break;
                case "trade":
                    node.Product = step.Product.defName;
                    node.Target = step.Targets[0].thingIDNumber;
                    break;
                default:
                    node.Product = step.Product.defName;
                    if (step.Targets.Count > 0) node.Targets = step.Targets.Select(t => t.thingIDNumber).ToList();
                    break;
            }
            nodes.Add(node);
            return node.Id;
        }
        string root = Emit(chain);
        if (root == null || nodes.Count + 1 > Limits.MaxNodes) return null;
        nodes.Add(new CapacityNode { Id = "use", Action = "use", Requires = new() { root } });
        var cells = chain.All.SelectMany(s => s.Targets.Select(t => t.Position).Concat(s.Cell.IsValid ? new[] { s.Cell } : Array.Empty<IntVec3>())
                .Concat(s.Bench != null ? new[] { s.Bench.Position } : Array.Empty<IntVec3>()))
            .Distinct().Take(Limits.MaxAddedCells).Select(c => new[] { c.x, c.z }).ToList();
        if (cells.Count == 0)
        {
            IntVec3 anchor = target.Site != null ? new IntVec3(target.Site[0], 0, target.Site[1]) : BuildPlanner.Anchor(map);
            cells.Add(new[] { anchor.x, anchor.z });
        }
        return new CapacityProposal
        {
            Domain = "acquisition", Action = "acquire", Cells = cells, Nodes = nodes, Targets = new() { target },
            Gain = target.Value is float value ? value / floor : target.Reason == TopUp ? 3f : target.Kind == Material ? 2f : 1f, Cost = Math.Max(0.01f, chain.Total),
            Stock = stock.Where(p => p.Value > 0).ToDictionary(p => p.Key.defName, p => p.Value),
            LeadTicks = (int)Math.Min(int.MaxValue / 4f, chain.Lead),
        };
    }

    private static (ThingDef garment, ThingDef stuff, float value)? Reserve(CapacityExecution run)
    {
        if (Garment(run?.Proposal?.Targets?.FirstOrDefault()) is not ThingDef garment) return null;
        CapacityNode craft = run.Proposal.Nodes.FirstOrDefault(n => n.Action == "bill" && n.Measure == garment.defName);
        return Def(craft?.Stuff) is ThingDef stuff ? (garment, stuff, garment.GetStatValueAbstract(StatDefOf.MarketValue, stuff)) : null;
    }

    private static bool Cheaper(Bill_Production bill, (ThingDef garment, ThingDef stuff, float value) reserve) => bill.recipe.ProducedThingDef is ThingDef product
        && product != reserve.garment && bill.IsFixedOrAllowedIngredient(reserve.stuff)
        && product.GetStatValueAbstract(StatDefOf.MarketValue, product.MadeFromStuff ? reserve.stuff : null) < reserve.value;

    private static void Hold(ColonyMindComponent state, CapacityExecution run, bool release)
    {
        if (Reserve(run) is not { } reserve) return;
        var others = release ? CapacityPlanner.Active(state).Select(e => e.attempt.Capacity).Where(r => r != run).Select(Reserve).Where(r => r != null).Select(r => r.Value).ToList() : null;
        foreach (IBillGiver giver in state.map.listerBuildings.allBuildingsColonist.OfType<IBillGiver>().Where(g => g.BillStack != null))
        {
            foreach (Bill_Production bill in giver.BillStack.Bills.OfType<Bill_Production>())
            {
                if (bill.GetUniqueLoadID() == run.Bill || bill.PawnRestriction != null || state.Owned(bill) is not OwnedBill owned || !owned.Matches(bill) || bill.suspended != release || !Cheaper(bill, reserve)) continue;
                if (release && (owned.held >= 0 || others.Any(r => Cheaper(bill, r)))) continue;
                if (!release && Economy.Production.WorkOutstanding(state.map, bill)) continue;
                bill.suspended = !release;
                owned.Take(bill);
            }
        }
    }

    public bool Step(ColonyMindComponent state, CapacityExecution run, CapacityNode node, int now)
    {
        Map map = state.map;
        Hold(state, run, release: false);
        bool issued = run.Stages.GetValueOrDefault(node.Id) == "issued";
        if (!issued && Gym.GymBoot.Active && Garment(run.Proposal?.Targets?.FirstOrDefault()) is ThingDef worn)
            Log.Message($"{MindsMod.Tag} garment {worn.defName} day {now / (float)GenDate.TicksPerDay:0.00}: step {node.Id} {node.Product}x{node.Count}");
        switch (node.Action)
        {
            case "harvest":
            case "mine":
            case "deconstruct":
            case "hunt":
            case "animal":
                return Gather(state, run, node, issued);
            case "construct":
                return Construct(state, run, node, issued, now);
            case "bill":
                return Bill(state, run, node, issued);
            case "unlock":
                return Unlock(state, run, node, issued);
            case "sow":
                return Field(state, run, node, issued, now);
            case "trade":
                return Trade(state, run, node, issued);
            default:
                return node.Action == "use";
        }
    }

    private static ThingDef Def(string name) => name == null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(name);

    private static Dictionary<int, Thing> Lookup(Map map, IEnumerable<int> ids)
    {
        var wanted = new HashSet<int>(ids);
        var found = new Dictionary<int, Thing>();
        if (wanted.Count == 0) return found;
        foreach (Thing thing in map.listerThings.AllThings)
            if (wanted.Contains(thing.thingIDNumber)) found[thing.thingIDNumber] = thing;
        foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
            if (wanted.Contains(pawn.thingIDNumber)) found[pawn.thingIDNumber] = pawn;
        return found;
    }

    private static DesignationDef Designation(string action, Thing thing) => action switch
    {
        "harvest" => thing.def.plant?.harvestTag == "Standard" ? DesignationDefOf.HarvestPlant : DesignationDefOf.CutPlant,
        "mine" => DesignationDefOf.Mine,
        "deconstruct" => DesignationDefOf.Deconstruct,
        "hunt" => DesignationDefOf.Hunt,
        _ => null,
    };

    private static bool Open(Map map, string action, Thing thing) => action switch
    {
        "harvest" => thing is Plant plant && plant.Spawned && plant.HarvestableNow,
        "mine" => thing.Spawned,
        "deconstruct" => thing is Building building && building.Spawned && building.DeconstructibleBy(Faction.OfPlayer).Accepted,
        "hunt" => thing is Pawn pawn && pawn.Spawned && !pawn.Dead && pawn.Faction == null,
        "animal" => thing is Pawn pawn && pawn.Spawned && !pawn.Dead,
        _ => false,
    };

    private static bool Marked(Map map, string action, Thing thing)
    {
        DesignationDef def = Designation(action, thing);
        if (def == null) return true;
        return action == "mine" ? map.designationManager.DesignationAt(thing.Position, def) != null : map.designationManager.DesignationOn(thing, def) != null;
    }

    private static bool Gather(ColonyMindComponent state, CapacityExecution run, CapacityNode node, bool issued)
    {
        Map map = state.map;
        ThingDef product = Def(node.Product);
        if (product == null) { run.Failure = "unknown_product"; return false; }
        Dictionary<int, Thing> targets = Lookup(map, node.Targets ?? new List<int>());
        if (!issued)
        {
            run.Baselines[node.Id] = Held(map, product);
            int marked = 0;
            foreach (Thing thing in targets.Values.Where(t => Open(map, node.Action, t)
                && !(node.Action is "deconstruct" or "mine" && ClimatePreparedness.Opens(map, t.OccupiedRect().Cells.ToList()))))
            {
                DesignationDef def = Designation(node.Action, thing);
                if (def != null && !Marked(map, node.Action, thing))
                {
                    if (node.Action == "deconstruct" && thing.GetStatValue(StatDefOf.WorkToBuild) <= 0f) thing.Destroy(DestroyMode.Deconstruct);
                    else if (node.Action == "mine") map.designationManager.AddDesignation(new Designation(thing.Position, def));
                    else map.designationManager.AddDesignation(new Designation(thing, def));
                }
                run.Bind(thing.thingIDNumber);
                marked++;
            }
            if (marked == 0) { run.Failure = "source_lost"; return false; }
            run.Stages[node.Id] = "issued";
            return false;
        }
        int delivered = Math.Max(0, Held(map, product) - run.Baselines.GetValueOrDefault(node.Id));
        run.Delivered[node.Id] = Math.Max(run.Delivered.GetValueOrDefault(node.Id), delivered);
        if (delivered >= node.Count) return true;
        bool pending = targets.Values.Any(t => Open(map, node.Action, t) && Marked(map, node.Action, t));
        if (!pending) run.Failure = "source_exhausted";
        return false;
    }

    private static bool Construct(ColonyMindComponent state, CapacityExecution run, CapacityNode node, bool issued, int now)
    {
        Map map = state.map;
        ThingDef def = Def(node.Product);
        IntVec3 cell = new(node.Cell[0], 0, node.Cell[1]);
        if (def == null || !cell.InBounds(map)) { run.Failure = "unknown_construction"; return false; }
        if (issued)
            return CapabilityPlanner.FindThing(map, run.Construction) is Building built && built.def == def && built.Spawned && built.Faction == Faction.OfPlayer;
        var planner = new AcquisitionPlanner(state);
        if (planner.ExistingBench(new HashSet<ThingDef> { def }) is Building existing)
        {
            if (CapacityPlanner.ResourceClaimed(state, existing.thingIDNumber, run)) return false;
            run.Construction = existing.thingIDNumber;
            run.Bind(existing.thingIDNumber);
            return true;
        }
        if (planner.BenchPending(def) || planner.LegacySpacePending(def)) return false;
        ThingDef stuff = Def(node.Stuff);
        int pawnId = CapacityPlanner.ActorOf(state, run);
        Thing placed = def.GetStatValueAbstract(StatDefOf.WorkToBuild, stuff) <= 0f && stuff == null
            ? BuildService.Spawn(state, def, cell, new Rot4(node.Rotation), "acquisition", pawnId, now, run)
            : BuildService.Place(state, def, stuff, cell, new Rot4(node.Rotation), "acquisition", pawnId, now, run);
        if (placed == null) { run.Failure = "site_taken"; return false; }
        run.Stages[node.Id] = "issued";
        return placed is Building;
    }

    private static Thing BillBench(ColonyMindComponent state, CapacityExecution run, CapacityNode node) =>
        CapabilityPlanner.FindThing(state.map, node.Target.GetValueOrDefault() > 0 ? node.Target : run.Construction);

    private static bool Bill(ColonyMindComponent state, CapacityExecution run, CapacityNode node, bool issued)
    {
        Map map = state.map;
        RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail(node.Product);
        ThingDef measure = Def(node.Measure);
        if (recipe == null || measure == null) { run.Failure = "unknown_recipe"; return false; }
        if (BillBench(state, run, node) is not Building bench || bench is not IBillGiver giver || giver.BillStack == null) { run.Failure = "bench_lost"; return false; }
        Bill_Production bill = giver.BillStack.Bills.OfType<Bill_Production>().FirstOrDefault(b => b.GetUniqueLoadID() == run.Bill);
        if (!issued)
        {
            if (!recipe.AvailableNow) { run.Failure = "research_locked"; return false; }
            if (!giver.CurrentlyUsableForBills() || giver.BillStack.Count >= BillStack.MaxCount && Economy.Production.ObsoleteAtFullBench(state, giver) == null) return false;
            if (!recipe.AvailableOnNow(bench))
            {
                bool fed = recipe.ingredients.All(i => i.GetBaseCount() <= 0f || i.filter.AllowedThingDefs.Sum(d => Accessible(map, d)) >= i.GetBaseCount() * node.Count);
                if (fed) { Learn(state, "recipe:" + recipe.defName); run.Failure = "recipe_refused"; }
                return false;
            }
            void OnlyStuff(Bill_Production b)
            {
                if (Def(node.Stuff) is ThingDef stuff && recipe.ingredients.FirstOrDefault(i => i.filter.Allows(stuff)) is IngredientCount part)
                    foreach (ThingDef other in part.filter.AllowedThingDefs.Where(d => d != stuff && d.IsStuff).ToList()) b.ingredientFilter.SetAllow(other, false);
            }
            Bill_Production made = BillService.Counted(giver, recipe, Math.Min(node.Count, Limits.MaxBillCount), OnlyStuff, reclaim: true);
            if (made == null) { run.Failure = "bill_refused"; return false; }
            run.Bill = made.GetUniqueLoadID();
            run.Baselines[node.Id] = Held(map, measure);
            run.Stages[node.Id] = "issued";
            return false;
        }
        int delivered = Math.Max(0, Held(map, measure) - run.Baselines.GetValueOrDefault(node.Id));
        run.Delivered[node.Id] = Math.Max(run.Delivered.GetValueOrDefault(node.Id), delivered);
        bool finished = bill == null || bill.repeatCount <= 0;
        if (finished && run.Delivered[node.Id] > 0) return true;
        if (bill != null && Economy.Production.Held(state, bill))
        {
            if (run.Delivered[node.Id] > 0) return true;
            run.Failure = "need_met";
            return false;
        }
        if (bill == null) run.Failure = "bill_removed";
        else if (bill.suspended || bill.PawnRestriction != null) run.Failure = "bill_edited";
        return false;
    }

    private static bool Unlock(ColonyMindComponent state, CapacityExecution run, CapacityNode node, bool issued)
    {
        Map map = state.map;
        ThingDef item = Def(node.Product);
        ThingDef crop = Def(node.Measure);
        if (item == null || crop == null) { run.Failure = "unknown_unlock"; return false; }
        if (Sowing.Available(crop, map)) return true;
        Thing held = issued && run.Baselines.TryGetValue(node.Id, out int id) ? Lookup(map, new[] { id }).GetValueOrDefault(id) : null;
        if (issued)
        {
            if (held != null && !held.Destroyed)
            {
                if (map.mapPawns.FreeColonistsSpawned.Any(p => p.CurJob?.targetA.Thing == held || p.jobs.jobQueue.Any(q => q.job.targetA.Thing == held))) return false;
                run.Stages.Remove(node.Id);
                return false;
            }
            Learn(state, "unlock:" + item.defName + ":" + crop.defName);
            run.Failure = "unlock_ineffective";
            return false;
        }
        Thing bundle = map.listerThings.ThingsOfDef(item).Where(t => t.Spawned && !t.IsForbidden(Faction.OfPlayer) && !t.Position.Fogged(map))
            .OrderBy(t => t.Position.DistanceToSquared(BuildPlanner.Anchor(map))).FirstOrDefault();
        if (bundle == null) return false;
        Pawn user = ColonyNeeds.ColonistsOf(map).Where(p => Authority.Able(p) && p.Spawned && !p.Drafted && p.CurJob?.playerForced != true && p.CanReserveAndReach(bundle, PathEndMode.Touch, Danger.Some))
            .OrderBy(p => p.Position.DistanceToSquared(bundle.Position)).ThenBy(p => p.thingIDNumber).FirstOrDefault();
        if (user == null || !Sowing.Use(user, bundle, crop)) return false;
        run.Baselines[node.Id] = bundle.thingIDNumber;
        run.Bind(bundle.thingIDNumber);
        run.Stages[node.Id] = "issued";
        return false;
    }

    private static bool Field(ColonyMindComponent state, CapacityExecution run, CapacityNode node, bool issued, int now)
    {
        Map map = state.map;
        ThingDef crop = Def(node.Product);
        if (crop == null) { run.Failure = "unknown_crop"; return false; }
        if (Sowing.Sown(map, crop)) return true;
        if (issued)
        {
            if (!map.zoneManager.AllZones.OfType<Zone_Growing>().Any(z => z.GetPlantDefToGrow() == crop)) run.Failure = "field_lost";
            return false;
        }
        if (!Sowing.Available(crop, map)) { run.Failure = "still_gated"; return false; }
        if (!map.zoneManager.AllZones.OfType<Zone_Growing>().Any(z => z.GetPlantDefToGrow() == crop))
        {
            Zone_Growing zone = BuildPlanner.PlaceField(map, BuildPlanner.Anchor(map), state, now, CapacityPlanner.ActorOf(state, run), float.MaxValue, crop, out _);
            if (zone == null || zone.GetPlantDefToGrow() != crop)
            {
                Zone_Growing own = BuildPlanner.FallowField(map, state, crop);
                if (zone != null && zone.GetPlantDefToGrow() != crop) zone.Delete();
                if (own == null || !BuildPlanner.Restock(map, state, own, crop)) { run.Failure = "no_field"; return false; }
            }
        }
        run.Stages[node.Id] = "issued";
        return false;
    }

    private static bool Trade(ColonyMindComponent state, CapacityExecution run, CapacityNode node, bool issued)
    {
        Map map = state.map;
        ThingDef def = Def(node.Product);
        if (def == null) { run.Failure = "unknown_product"; return false; }
        if (issued)
        {
            int delivered = Math.Max(0, Held(map, def) - run.Baselines.GetValueOrDefault(node.Id));
            run.Delivered[node.Id] = delivered;
            return delivered >= node.Count;
        }
        if (Lookup(map, new[] { node.Target.GetValueOrDefault() }).GetValueOrDefault(node.Target.GetValueOrDefault()) is not Pawn trader || !trader.CanTradeNow)
        { run.Failure = "trader_left"; return false; }
        Pawn negotiator = Negotiator(ColonyNeeds.ColonistsOf(map).Where(p => p.Spawned));
        if (negotiator == null) { run.Failure = "no_negotiator"; return false; }
        if (!negotiator.Position.InHorDistOf(trader.Position, 3f))
        {
            if (negotiator.CurJobDef != JobDefOf.Goto && negotiator.CurJob?.playerForced != true)
                negotiator.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, trader.Position), JobTag.Misc);
            return false;
        }
        if (TradeSession.Active) return false;
        TradeSession.SetupWith(trader, negotiator, false);
        try
        {
            Tradeable tradeable = TradeSession.deal.AllTradeables.FirstOrDefault(t => t.ThingDef == def && t.CountHeldBy(Transactor.Trader) >= node.Count);
            if (tradeable == null || !tradeable.CanAdjustTo(-node.Count).Accepted) { run.Failure = "trader_out_of_stock"; return false; }
            tradeable.AdjustTo(-node.Count);
            TradeSession.deal.UpdateCurrencyCount();
            if (tradeable.ActionToDo != TradeAction.PlayerBuys || TradeSession.deal.CurrencyTradeable == null
                || TradeSession.deal.CurrencyTradeable.CountPostDealFor(Transactor.Colony) < 0) { run.Failure = "cannot_afford"; return false; }
            if (!PlayerForbiddance.RestrictPayment(TradeSession.deal.CurrencyTradeable))
            { run.Failure = "cannot_afford"; return false; }
            run.Baselines[node.Id] = Held(map, def);
            if (!TradeSession.deal.TryExecute(out bool traded) || !traded) { run.Failure = "trade_refused"; return false; }
        }
        finally
        {
            TradeSession.Close();
        }
        run.Stages[node.Id] = "issued";
        return false;
    }

    public bool Used(ColonyMindComponent state, CapacityExecution run, CapacityObservation observed)
    {
        Map map = state.map;
        CapacityTarget target = run.Proposal.Targets[0];
        if (target.Kind == Sow)
        {
            ThingDef crop = Def(target.Def);
            run.StoredUnits = crop != null && Sowing.Available(crop, map) ? 1 : 0;
            return run.StoredUnits > 0 && (!run.Proposal.Nodes.Any(n => n.Action == "sow") || Sowing.Sown(map, crop));
        }
        run.StoredUnits = BaselineUnits(state, run.Proposal);
        run.ObservedDeficit = observed?.Deficit ?? 0;
        if (Garment(target) is ThingDef made)
        {
            if (Gym.GymBoot.Active && run.Failure != null) Log.Message($"{MindsMod.Tag} garment {made.defName} plan failed: {run.Failure}");
            return run.StoredUnits > run.BaselineStoredUnits;
        }
        if (observed?.Truncated == true) return false;
        if (target.Thing > 0)
        {
            ThingDef def = Def(target.Def);
            IntVec3 site = target.Site == null ? IntVec3.Invalid : new IntVec3(target.Site[0], 0, target.Site[1]);
            List<Thing> standing = site.IsValid && site.InBounds(map) ? site.GetThingList(map).Where(t => t.Faction == Faction.OfPlayer && !t.Destroyed).ToList() : new List<Thing>();
            Thing thing = CapabilityPlanner.FindThing(map, target.Thing) as Thing
                ?? standing.FirstOrDefault(t => t is Blueprint_Build or Frame && t.def.entityDefToBuild?.defName == target.Builds);
            if (thing is IConstructible constructible && !thing.Destroyed) return constructible.ThingCountNeeded(def) <= Accessible(map, def);
            if (standing.Any(t => t.def.defName == target.Builds)) return true;
            run.Failure = "construction_lost";
            return false;
        }
        return run.StoredUnits - run.BaselineStoredUnits >= target.Count;
    }

    public void Cancel(ColonyMindComponent state, CapacityExecution run)
    {
        Map map = state.map;
        if (run?.Proposal?.Nodes == null) return;
        if (Gym.GymBoot.Active && Garment(run.Proposal.Targets?.FirstOrDefault()) is ThingDef worn)
            Log.Message($"{MindsMod.Tag} garment {worn.defName} day {Find.TickManager.TicksGame / (float)GenDate.TicksPerDay:0.00}: plan ended, {run.Failure ?? "no failure"}, delivered {string.Join(" ", run.Delivered.Select(p => p.Key + "=" + p.Value))}");
        Hold(state, run, release: true);
        var ids = run.Proposal.Nodes.Where(n => n.Targets != null).SelectMany(n => n.Targets).ToList();
        Dictionary<int, Thing> things = Lookup(map, ids);
        foreach (CapacityNode node in run.Proposal.Nodes.Where(n => n.Targets != null))
        {
            foreach (int id in node.Targets)
            {
                if (!things.TryGetValue(id, out Thing thing) || Designation(node.Action, thing) is not DesignationDef def) continue;
                if (node.Action == "mine") map.designationManager.TryRemoveDesignation(thing.Position, def);
                else if (map.designationManager.DesignationOn(thing, def) is Designation designation) map.designationManager.RemoveDesignation(designation);
            }
        }
        if (run.Bill == null) return;
        foreach (IBillGiver giver in map.listerBuildings.allBuildingsColonist.OfType<IBillGiver>().Where(g => g.BillStack != null))
        {
            Bill bill = giver.BillStack.Bills.FirstOrDefault(b => b.GetUniqueLoadID() == run.Bill);
            if (bill != null) giver.BillStack.Delete(bill);
        }
        run.Bill = null;
    }

    public IEnumerable<WorkTypeDef> WorkNeeded(CapacityExecution run)
    {
        var work = new List<WorkTypeDef>();
        foreach (CapacityNode node in run?.Proposal?.Nodes ?? new List<CapacityNode>())
        {
            if (run.Stages.GetValueOrDefault(node.Id) == "done") continue;
            switch (node.Action)
            {
                case "harvest": work.Add(WorkTypeDefOf.PlantCutting); break;
                case "mine": work.Add(WorkTypeDefOf.Mining); break;
                case "deconstruct": work.Add(WorkTypeDefOf.Construction); break;
                case "construct": if (Def(node.Product)?.GetStatValueAbstract(StatDefOf.WorkToBuild) > 0f) work.Add(WorkTypeDefOf.Construction); break;
                case "hunt": work.Add(WorkTypeDefOf.Hunting); break;
                case "animal": work.Add(WorkTypeDefOf.Handling); break;
                case "sow": work.Add(WorkTypeDefOf.Growing); break;
                case "bill":
                    RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail(node.Product);
                    if (recipe != null) work.AddRange(WorkTypes(recipe).Take(1));
                    break;
            }
        }
        work.Add(WorkTypeDefOf.Hauling);
        return work.Distinct();
    }

    public int BaselineUnits(ColonyMindComponent state, CapacityProposal proposal)
    {
        CapacityTarget target = proposal?.Targets?.FirstOrDefault();
        if (target == null || target.Kind == Sow) return 0;
        if (Garment(target) is ThingDef garment) return Held(state.map, garment);
        return (target.Alternatives ?? new List<string> { target.Def }).Select(Def).Where(d => d != null).Select(d => Stocked(state.map, d)).DefaultIfEmpty(0).Max();
    }
}
