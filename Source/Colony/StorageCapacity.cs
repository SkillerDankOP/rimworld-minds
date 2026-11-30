using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal interface ICapacityDomain
{
    string Key { get; }
    CapacityObservation Observe(ColonyMindComponent state, int now);
    List<CapacityProposal> Propose(ColonyMindComponent state, Pawn actor, CapacityObservation observed);
    bool Step(ColonyMindComponent state, CapacityExecution run, CapacityNode node, int now);
    bool Used(ColonyMindComponent state, CapacityExecution run, CapacityObservation observed);
    void Cancel(ColonyMindComponent state, CapacityExecution run);
    IEnumerable<WorkTypeDef> WorkNeeded(CapacityExecution run);
    int BaselineUnits(ColonyMindComponent state, CapacityProposal proposal);
    int Timeout => CapacityContract.Current.TimeoutTicks;
    bool Urgent(CapacityExecution run) => false;
    IEnumerable<int[]> Occupies(CapacityProposal proposal) => Enumerable.Empty<int[]>();
    IEnumerable<int> Binds(CapacityProposal proposal) => CapacityPlanner.Bound(proposal, true);
    IEnumerable<string> Measures(CapacityProposal proposal) => CapacityPlanner.Measured(proposal);
}

internal sealed class StorageCapacity : ICapacityDomain
{
    public string Key => "storage";
    private static CapacityContract Limits => CapacityContract.Current;
    public IEnumerable<int[]> Occupies(CapacityProposal proposal) => proposal.Cells;
    public IEnumerable<int> Binds(CapacityProposal proposal) => CapacityPlanner.Bound(proposal, false);
    public IEnumerable<string> Measures(CapacityProposal proposal) => Enumerable.Empty<string>();
    private static StorageSettings DefaultSettings()
    {
        var settings = new StorageSettings();
        settings.SetFromPreset(StorageSettingsPreset.DefaultStockpile);
        return settings;
    }

    internal static bool CanWork(Pawn pawn, WorkTypeDef work, int now)
    {
        PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn, false);
        return Authority.Able(pawn) && !pawn.Drafted && pawn.workSettings?.EverWork == true && !pawn.WorkTypeIsDisabled(work)
            && (pawn.workSettings.GetPriority(work) > 0 || mind != null && Priorities.Mine(pawn, mind, work, now));
    }

    public CapacityObservation Observe(ColonyMindComponent state, int now)
    {
        Rand.PushState();
        try { return ObserveCore(state, now); }
        finally { Rand.PopState(); }
    }

    private static CapacityObservation ObserveCore(ColonyMindComponent state, int now)
    {
        Map map = state.map;
        var result = new CapacityObservation { Tick = now };
        List<Pawn> haulers = ColonyNeeds.ColonistsOf(map).Where(p => CanWork(p, WorkTypeDefOf.Hauling, now)).ToList();
        if (haulers.Count == 0) { result.Blocker = "no_permitted_hauler"; return result; }
        List<SlotGroup> playerGroups = map.haulDestinationManager.AllGroupsListForReading
            .Where(g => g.parent is not Thing thing || thing.Faction == Faction.OfPlayer).ToList();
        List<SlotGroup> groups = playerGroups.Where(g => g.parent.HaulDestinationEnabled && g.Settings.Priority > StoragePriority.Unstored).ToList();
        if (playerGroups.Count > 0 && groups.Count == 0) { result.Blocker = "no_enabled_storage_policy"; return result; }
        var ownership = groups.Take(Limits.MaxGroups).ToDictionary(g => g, g => g.parent is IHaulDestination destination && Owned(state, destination));
        StorageSettings defaults = DefaultSettings();
        List<Thing> indexed = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver);
        result.Truncated = indexed.Count > Limits.MaxMapThings || groups.Count > Limits.MaxGroups;
        Dictionary<int, float> shelter = ShelterTargets(map, now);
        var items = indexed.Take(Limits.MaxMapThings).Where(t => t.Spawned && t.stackCount > 0 && (InColony(map, t.Position) || shelter.ContainsKey(t.thingIDNumber))
            && t.def.EverStorable(false) && !t.IsForbidden(Faction.OfPlayer) && !t.IsBurning()
            && (!StoreUtility.IsInValidStorage(t) || shelter.ContainsKey(t.thingIDNumber)) && defaults.AllowedToAccept(t)
            && haulers.Any(p => !t.IsForbidden(p) && p.CanReach(t, PathEndMode.ClosestTouch, Danger.Some)))
            .OrderByDescending(t => shelter.GetValueOrDefault(t.thingIDNumber)).ThenBy(t => t.thingIDNumber).Take(Limits.MaxItems + 1).ToList();
        result.Truncated |= items.Count > Limits.MaxItems;
        items = items.Take(Limits.MaxItems).ToList();
        var slots = new List<CapacitySlot>();
        var locations = new Dictionary<string, (IntVec3 cell, SlotGroup group)>();
        var things = items.ToDictionary(t => t.thingIDNumber);
        int cells = 0;
        foreach (SlotGroup group in groups.Take(Limits.MaxGroups))
        {
            foreach (IntVec3 cell in group.CellsList)
            {
                if (++cells > Limits.MaxStorageCells) { result.Truncated = true; break; }
                var stored = cell.GetThingList(map).Where(t => t.def.EverStorable(false)).ToList();
                int index = 0;
                foreach (Thing stack in stored.Where(t => t.stackCount < t.def.stackLimit))
                {
                    things[stack.thingIDNumber] = stack;
                    string key = cell + "/merge/" + index++;
                    slots.Add(new() { Id = key, Representative = stack.thingIDNumber, Count = stack.stackCount, Limit = stack.def.stackLimit });
                    locations[key] = (cell, group);
                }
                int vacant = Math.Max(0, cell.GetMaxItemsAllowedInCell(map) - stored.Count);
                for (int i = 0; i < vacant; i++)
                {
                    string key = cell + "/empty/" + i;
                    slots.Add(new() { Id = key });
                    locations[key] = (cell, group);
                }
            }
        }
        var eligible = new List<Thing>();
        foreach (Thing item in items)
        {
            if (groups.Count > 0 && !groups.Any(g => g.parent.Accepts(item))
                && groups.Any(g => !ownership.GetValueOrDefault(g)))
            { result.PolicyBlocked++; continue; }
            if (!shelter.ContainsKey(item.thingIDNumber) && StoreUtility.TryFindBestBetterNonSlotGroupStorageFor(item, null, map, StoragePriority.Unstored, Faction.OfPlayer, out _))
            { result.AwaitingHaul++; continue; }
            eligible.Add(item);
        }
        var cache = new Dictionary<(int, IntVec3), bool>();
        Dictionary<int, int> missing = CapacityAllocation.Missing(eligible.Select(t => new CapacityLoad { Id = t.thingIDNumber,
            Count = t.stackCount, StackLimit = Math.Max(1, t.def.stackLimit) }), slots,
            (id, key) =>
            {
                var destination = locations[key];
                if (!cache.TryGetValue((id, destination.cell), out bool accepted))
                {
                    accepted = destination.group.parent.Accepts(things[id]) && StoreUtility.IsGoodStoreCell(destination.cell, map, things[id], null, null)
                        && haulers.Any(p => !destination.cell.IsForbidden(p) && p.CanReach(destination.cell, PathEndMode.ClosestTouch, Danger.Some))
                        && (!shelter.ContainsKey(id) || Shelters(things[id], map, destination.cell, destination.group));
                    cache[(id, destination.cell)] = accepted;
                }
                return accepted;
            }, (a, b) => things[a].CanStackWith(things[b]));
        foreach (Thing item in eligible)
        {
            result.RequiredSlots += (int)Math.Ceiling(item.stackCount / (double)Math.Max(1, item.def.stackLimit));
            int left = missing[item.thingIDNumber];
            if (left == 0) result.AwaitingHaul++;
            else
            {
                result.Deficit += (int)Math.Ceiling(left / (double)Math.Max(1, item.def.stackLimit));
                result.Targets.Add(new() { Thing = item.thingIDNumber, Def = item.def.defName, Count = left,
                    Value = shelter.TryGetValue(item.thingIDNumber, out float loss) ? loss : null });
            }
        }
        return result;
    }

    internal static string Why(ColonyMindComponent state, Thing t, int now)
    {
        Map map = state.map;
        List<Pawn> haulers = ColonyNeeds.ColonistsOf(map).Where(p => CanWork(p, WorkTypeDefOf.Hauling, now)).ToList();
        if (!InColony(map, t.Position)) return "outside_colony";
        if (t.IsForbidden(Faction.OfPlayer)) return "forbidden";
        if (StoreUtility.IsInValidStorage(t) && !ShelterTargets(map, now).ContainsKey(t.thingIDNumber)) return "stored";
        if (!DefaultSettings().AllowedToAccept(t)) return "default_filter";
        if (!haulers.Any(p => !t.IsForbidden(p) && p.CanReach(t, PathEndMode.ClosestTouch, Danger.Some))) return "unreachable:" + haulers.Count;
        var groups = map.haulDestinationManager.AllGroupsListForReading.Where(g => (g.parent is not Thing thing || thing.Faction == Faction.OfPlayer)
            && g.parent.HaulDestinationEnabled && g.Settings.Priority > StoragePriority.Unstored).ToList();
        if (groups.Count > 0 && !groups.Any(g => g.parent.Accepts(t))) return "policy:" + string.Join(",", groups.Select(g => g.parent.ToString() + (Owned(state, (IHaulDestination)g.parent) ? "+" : "-")));
        return "eligible";
    }

    private static Dictionary<int, float> ShelterTargets(Map map, int now)
    {
        float least = PlannerWeights.Storage.ShelterMinLoss;
        return Shelter.Census(map, now).Rows.Where(r => r.Avoidable >= least).ToDictionary(r => r.Thing.thingIDNumber, r => r.Avoidable);
    }

    private static bool Shelters(Thing thing, Map map, IntVec3 cell, SlotGroup group)
    {
        if (!Shelter.Protects(thing, map, cell, false, PlannerWeights.Storage.ShelterCut)) return false;
        SlotGroup current = StoreUtility.GetSlotGroup(thing);
        return current == null || group.Settings.Priority > current.Settings.Priority;
    }

    internal static StoragePriority ShelterPriority(Map map, IEnumerable<CapacityTarget> targets)
    {
        StoragePriority highest = StoragePriority.Normal - 1;
        foreach (CapacityTarget target in targets.Where(t => t.Value.HasValue))
            if (CapabilityPlanner.FindThing(map, target.Thing) is Thing thing && StoreUtility.GetSlotGroup(thing) is SlotGroup group && group.Settings.Priority > highest)
                highest = group.Settings.Priority;
        return (StoragePriority)Math.Min((int)StoragePriority.Critical, Math.Max((int)StoragePriority.Normal, (int)highest + 1));
    }

    internal static string Urge(ColonyMindComponent state, int now)
    {
        ShelterCensus found = Shelter.Census(state.map, now);
        List<ShelterRow> wasting = found.Rows.Where(r => r.Avoidable >= PlannerWeights.Storage.ShelterMinLoss).ToList();
        ShelterRow worst = wasting.FirstOrDefault();
        if (worst == null) return null;
        Func<IntVec3, bool> held = SupplyPlanner.HostileGround(state.map);
        List<Thing> claimed = wasting.Select(r => r.Thing).Where(t => t.Spawned && t.IsForbidden(Faction.OfPlayer) && !held(t.Position)).ToList();
        foreach (Thing thing in claimed) thing.SetForbidden(false, false);
        if (CapacityPlanner.Active(state).Any(e => e.attempt.Capacity.Proposal.Domain == "storage")) return claimed.Count > 0 ? "Minds_DoClaim".Translate(claimed.Count).Resolve() : null;
        state.capacityState.NextScan = Math.Min(state.capacityState.NextScan, now);
        state.capacityState.DeficitSince["storage"] = Math.Min(state.capacityState.DeficitSince.GetValueOrDefault("storage", now), now - Limits.PersistenceTicks);
        return "Minds_DoProtect".Translate(found.Avoidable.ToString("0.0"), worst.Thing.LabelShort).Resolve();
    }

    internal static bool InColony(Map map, IntVec3 cell) => map.areaManager.Home.TrueCount > 0
        ? map.areaManager.Home[cell]
        : cell.InHorDistOf(BuildPlanner.Anchor(map), Limits.SiteRadius);

    internal static IHaulDestination Destination(Map map, string kind, int id) => kind == "zone"
        ? map.zoneManager.AllZones.OfType<Zone_Stockpile>().FirstOrDefault(z => z.ID == id)
        : CapabilityPlanner.FindThing(map, id) as Building_Storage;

    internal static string Binding(IHaulDestination destination)
    {
        StorageSettings settings = destination.GetStoreSettings();
        SlotGroup group = ((ISlotGroupParent)destination).GetSlotGroup();
        ThingFilter filter = settings.filter;
        var data = new
        {
            priority = (int)settings.Priority,
            defs = filter.AllowedThingDefs.Select(d => d.defName).OrderBy(n => n, StringComparer.Ordinal).ToArray(),
            special = DefDatabase<SpecialThingFilterDef>.AllDefsListForReading.OrderBy(d => d.defName, StringComparer.Ordinal).Select(d => new { d.defName, allowed = filter.Allows(d) }).ToArray(),
            hpMin = filter.AllowedHitPointsPercents.min, hpMax = filter.AllowedHitPointsPercents.max,
            qualityMin = (int)filter.AllowedQualityLevels.min, qualityMax = (int)filter.AllowedQualityLevels.max,
            mentalMin = filter.AllowedMentalBreakChance.min, mentalMax = filter.AllowedMentalBreakChance.max,
            cells = group.CellsList.OrderBy(c => c.x).ThenBy(c => c.z).Select(c => new[] { c.x, c.z }).ToArray(),
            name = destination is Zone_Stockpile zone ? zone.label : null,
            storageGroup = (destination as IStorageGroupMember)?.Group?.GetUniqueLoadID(),
            forbidden = destination is Thing thing && thing.IsForbidden(Faction.OfPlayer),
            faction = destination is Thing factioned ? factioned.Faction?.GetUniqueLoadID() : null,
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data))));
    }

    internal static bool Owned(ColonyMindComponent state, IHaulDestination destination)
    {
        string kind = destination is Zone_Stockpile ? "zone" : "building";
        int id = destination is Zone_Stockpile zone ? zone.ID : ((Thing)destination).thingIDNumber;
        return state.capacityState.Owned.Any(o => o.Id == id && o.Kind == kind && o.Binding == Binding(destination));
    }

    private static bool BasicCell(ColonyMindComponent state, Pawn worker, IntVec3 cell, bool building, CapacityExecution run = null)
    {
        Map map = state.map;
        if (!cell.InBounds(map) || cell.InNoBuildEdgeArea(map) || cell.Fogged(map) || !InColony(map, cell)
            || !cell.Standable(map) || cell.GetTerrain(map).IsWater || cell.GetEdifice(map) != null
            || (!building && cell.GetFirstItem(map) != null)
            || cell.GetThingList(map).Any(t => t is Blueprint or Frame or Plant) || cell.IsForbidden(worker)
            || BuildPlanner.Reserved(cell, state) || BuildPlanner.InteractionCells(map).Contains(cell) || CapacityPlanner.CellClaimed(state, cell, run)
            || !worker.CanReach(cell, PathEndMode.OnCell, Danger.Some)) return false;
        Zone zone = cell.GetZone(map);
        if (zone != null && (!building || zone is not Zone_Stockpile stockpile || !Owned(state, stockpile))) return false;
        if (GenAdj.CardinalDirections.Count(d => (cell + d).InBounds(map) && (cell + d).Standable(map)) < 3) return false;
        if (GenAdj.AdjacentCells.Any(d => (cell + d).InBounds(map) && (cell + d).GetEdifice(map) is Building_Door)) return false;
        return true;
    }

    public List<CapacityProposal> Propose(ColonyMindComponent state, Pawn actor, CapacityObservation observed)
    {
        Rand.PushState();
        try
        {
            List<CapacityProposal> found = ProposeCore(state, actor, observed, observed.Targets);
            if (found.Count > 0 || !observed.Targets.Any(t => t.Value.HasValue)) return found;
            string sheltered = observed.Blocker;
            List<CapacityTarget> homeless = observed.Targets.Where(t => !(CapabilityPlanner.FindThing(state.map, t.Thing) is Thing thing && StoreUtility.IsInValidStorage(thing)))
                .Select(t => new CapacityTarget { Thing = t.Thing, Def = t.Def, Count = t.Count }).ToList();
            found = homeless.Count > 0 ? ProposeCore(state, actor, observed, homeless) : found;
            if (found.Count == 0) observed.Blocker = "no_sheltered_site:" + sheltered;
            return found;
        }
        finally { Rand.PopState(); }
    }

    private static List<CapacityProposal> ProposeCore(ColonyMindComponent state, Pawn actor, CapacityObservation observed, List<CapacityTarget> targets)
    {
        Map map = state.map;
        var result = new List<CapacityProposal>();
        string why = null;
        IntVec3 anchor = CapabilityPlanner.FindThing(map, targets.First().Thing)?.Position ?? actor.Position;
        List<Thing> sheltered = targets.Where(t => t.Value.HasValue).Select(t => CapabilityPlanner.FindThing(map, t.Thing)).Where(t => t != null).ToList();
        float cut = PlannerWeights.Storage.ShelterCut;
        bool Guards(IntVec3 cell, bool shelf) => sheltered.All(t => Shelter.Protects(t, map, cell, shelf, cut));
        List<IntVec3> sites = GenRadial.RadialCellsAround(anchor, Limits.SiteRadius, true).Take(Limits.MaxSiteChecks)
            .Where(c => BasicCell(state, actor, c, false) && Guards(c, false)).OrderByDescending(c => c.Roofed(map)).ThenBy(c => SitePlan.StorageRank(map, c)).ThenBy(c => c.DistanceToSquared(anchor)).ToList();
        float scarcity = 1f + Limits.ScarcityWeight * observed.Deficit / Math.Max(1, sites.Count);
        foreach (Zone_Stockpile zone in map.zoneManager.AllZones.OfType<Zone_Stockpile>().Where(z => Owned(state, z)))
        {
            if (!targets.All(t => zone.Accepts(CapabilityPlanner.FindThing(map, t.Thing))))
            {
                var unused = zone.Cells.Where(c => c.GetItemCount(map) == 0 && Guards(c, false) && targets.Any(t => StoreUtility.IsGoodStoreCell(c, map,
                    CapabilityPlanner.FindThing(map, t.Thing), null, null))).Take(Limits.MaxAddedCells).ToList();
                if (unused.Count > 0)
                {
                    CapacityProposal configure = ZoneOffer("configure", unused, zone.ID, Binding(zone));
                    configure.Cost = Limits.ZoneCost * Limits.ReuseFactor;
                    result.Add(configure);
                }
                continue;
            }
            var selected = new List<IntVec3>();
            foreach (IntVec3 site in sites)
            {
                if (selected.Count >= Math.Min(Limits.MaxAddedCells, observed.Deficit)) break;
                if (GenAdj.CardinalDirections.Any(d => zone.ContainsCell(site + d) || selected.Contains(site + d))) selected.Add(site);
            }
            if (selected.Count > 0) result.Add(ZoneOffer("expand", selected, zone.ID, Binding(zone)));
        }
        List<IntVec3> fresh = sites.Take(Math.Min(Limits.MaxAddedCells, observed.Deficit)).ToList();
        if (fresh.Count > 0) result.Add(ZoneOffer("zone", fresh, -1, null));
        var builders = ColonyNeeds.ColonistsOf(map).Where(p => CanWork(p, WorkTypeDefOf.Construction, observed.Tick)).ToList();
        var gatherers = ColonyNeeds.ColonistsOf(map).Where(p => CanWork(p, WorkTypeDefOf.PlantCutting, observed.Tick)).ToList();
        var haulers = ColonyNeeds.ColonistsOf(map).Where(p => CanWork(p, WorkTypeDefOf.Hauling, observed.Tick)).ToList();
        var materialStock = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).Take(Limits.MaxMapThings)
            .Where(t => t.Spawned && !t.IsForbidden(Faction.OfPlayer) && !CapacityPlanner.ResourceClaimed(state, t.thingIDNumber)
                && haulers.Concat(builders).Any(p => CapabilityDiscovery.Access(p, t) == null)).ToList();
        Dictionary<ThingDef, int> committed = PendingMaterials(map);
        var storageDefs = DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.category == ThingCategory.Building
            && d.thingClass != null && typeof(Building_Storage).IsAssignableFrom(d.thingClass) && d.building?.maxItemsInCell > 1
            && d.blueprintDef != null && d.frameDef != null && BuildPlanner.Buildable(d) && d.passability != Traversability.Impassable)
            .OrderBy(d => d.defName, StringComparer.Ordinal).Take(Limits.MaxBuildingDefs).ToList();
        int sourceBudget = Limits.MaxSourceChecks;
        List<IntVec3> ranked = null;
        var sourceCache = new Dictionary<(string, int), CapacityProposal>();
        var harvestProducts = GenRadial.RadialCellsAround(anchor, Limits.SiteRadius, true).Take(Limits.MaxSiteChecks).Where(c => c.InBounds(map))
            .SelectMany(c => c.GetThingList(map)).OfType<Plant>()
            .Where(p => p.HarvestableNow && p.def.plant.harvestedThingDef != null && gatherers.Any(b => CapabilityDiscovery.Access(b, p) == null))
            .Select(p => p.def.plant.harvestedThingDef).ToHashSet();
        foreach (ThingDef def in storageDefs)
        {
            if (builders.Count == 0) { why ??= "no_builder"; continue; }
            if (def.researchPrerequisites?.Any(r => !r.IsFinished) == true) { why ??= "research_locked"; continue; }
            if (!builders.Any(p => p.skills?.GetSkill(SkillDefOf.Construction).Level >= def.constructionSkillPrerequisite
                && p.skills.GetSkill(SkillDefOf.Artistic).Level >= def.artisticSkillPrerequisite)) { why ??= "skill_locked"; continue; }
            if (def.comps?.Any(c => typeof(CompPowerTrader).IsAssignableFrom(c.compClass) || typeof(CompRefuelable).IsAssignableFrom(c.compClass)) == true) { why ??= "power_dependency"; continue; }
            if (targets.Any(t => def.building.fixedStorageSettings?.AllowedToAccept(CapabilityPlanner.FindThing(map, t.Thing)) == false)) { why ??= "fixed_filter_refuses"; continue; }
            ThingDef[] stuffOptions = def.MadeFromStuff ? materialStock.Select(t => t.def).Where(d => d.stuffProps?.CanMake(def) == true)
                .Distinct().OrderBy(d => d.defName, StringComparer.Ordinal).Take(Limits.MaxMaterialOptions).ToArray() : new ThingDef[] { null };
            if (def.MadeFromStuff && stuffOptions.Length == 0)
                stuffOptions = DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.stuffProps?.CanMake(def) == true)
                    .OrderByDescending(harvestProducts.Contains).ThenBy(d => d.defName, StringComparer.Ordinal).Take(Limits.MaxMaterialOptions).ToArray();
            foreach (ThingDef stuff in stuffOptions)
            {
                CapacityProposal offer = new() { Action = "construct", Targets = targets, Cost = Limits.ConstructionCost };
                var requirements = Costs(def, stuff);
                foreach (ThingDefCountClass requirement in requirements)
                {
                    int available = Math.Max(0, materialStock.Where(t => t.def == requirement.thingDef).Sum(t => t.stackCount) - committed.GetValueOrDefault(requirement.thingDef)
                        - CapacityPlanner.StockClaimed(state, requirement.thingDef));
                    if (available > 0) offer.Stock[requirement.thingDef.defName] = Math.Min(available, requirement.count);
                    if (available >= requirement.count) continue;
                    if (!harvestProducts.Contains(requirement.thingDef)) { offer.Blocker = "unsupported_material_source"; break; }
                    var key = (requirement.thingDef.defName, requirement.count - available);
                    if (!sourceCache.TryGetValue(key, out CapacityProposal sourcePlan))
                        sourceCache[key] = sourcePlan = sourceBudget-- > 0 ? Source(state, gatherers, requirement.thingDef, requirement.count - available, observed.Tick) : null;
                    if (sourcePlan == null) { offer.Blocker = "material_or_source_unavailable"; break; }
                    offer.Nodes.AddRange(sourcePlan.Nodes);
                    if (offer.Nodes.Count > Limits.MaxNodes - 2) { offer.Blocker = "prerequisite_budget"; break; }
                    offer.Cost += sourcePlan.Cost;
                }
                if (offer.Blocker != null) { why ??= offer.Blocker; continue; }
                bool found = false;
                ranked ??= SitePlan.Order(map, SiteLedger.Storage, GenRadial.RadialCellsAround(anchor, Limits.SiteRadius, true).Take(Limits.MaxSiteChecks)).ToList();
                foreach (IntVec3 cell in ranked)
                {
                    foreach (Rot4 rotation in def.rotatable ? new[] { Rot4.North, Rot4.East } : new[] { Rot4.North })
                    {
                        List<IntVec3> occupied = GenAdj.OccupiedRect(cell, rotation, def.size).Cells.ToList();
                        if (!builders.Any(builder => occupied.All(c => BasicCell(state, builder, c, true))) || !occupied.All(c => Guards(c, def.building.preventDeteriorationOnTop))
                            || !GenConstruct.CanPlaceBlueprintAt(def, cell, rotation, map, stuffDef: stuff).Accepted) continue;
                        offer.Cells = occupied.Select(c => new[] { c.x, c.z }).ToList();
                        int existing = occupied.Count(c => c.GetSlotGroup(map) != null);
                        offer.Gain = Math.Min(observed.Deficit, occupied.Count * def.building.maxItemsInCell - existing);
                        offer.Cost += requirements.Sum(c => c.count) * Limits.MaterialCost
                            + def.GetStatValueAbstract(StatDefOf.WorkToBuild, stuff) / Limits.EffortScaleTicks
                            + (occupied.Count - existing) * Limits.LandCost * scarcity + cell.DistanceTo(anchor) * Limits.TravelCost;
                        offer.Nodes.Add(new() { Id = "construct", Action = "construct", Product = def.defName, Stuff = stuff?.defName,
                            Cell = new[] { cell.x, cell.z }, Rotation = rotation.AsInt, Requires = offer.Nodes.Select(n => n.Id).ToList() });
                        offer.Nodes.Add(new() { Id = "use", Action = "use", Requires = new() { "construct" } });
                        result.Add(offer);
                        found = true;
                        break;
                    }
                    if (found) break;
                }
                if (!found) why ??= "no_site";
            }
        }
        if (result.Count == 0) observed.Blocker = why ?? (sites.Count == 0 ? "no_site" : "no_storage_definition");
        return result;

        CapacityProposal ZoneOffer(string action, List<IntVec3> cells, int zone, string binding) => new()
        {
            Action = action, Zone = zone, Ownership = binding, Targets = targets,
            Cells = cells.Select(c => new[] { c.x, c.z }).ToList(), Gain = cells.Count,
            Cost = Limits.ZoneCost * (action == "expand" ? Limits.ReuseFactor : 1f) + cells.Count * Limits.LandCost * scarcity + cells.Average(c => c.DistanceTo(anchor)) * Limits.TravelCost,
            Nodes = new() { new() { Id = "zone", Action = "zone" }, new() { Id = "use", Action = "use", Requires = new() { "zone" } } },
        };
    }

    private static CapacityProposal Source(ColonyMindComponent state, List<Pawn> workers, ThingDef product, int count, int now)
    {
        var plan = new CapacityProposal();
        int needed = count;
        foreach (Pawn worker in workers.Where(p => CanWork(p, WorkTypeDefOf.PlantCutting, now)).Take(1))
        {
            foreach (CapabilityProposal source in CapabilityDiscovery.Query(worker, product).Proposals.Where(p => p.Action == "harvest" && p.Availability == "ready").OrderBy(p => p.EffortTicks))
            {
                if (source.Target == null || plan.Nodes.Any(n => n.Target == source.Target) || CapacityPlanner.ResourceClaimed(state, source.Target.Value)) continue;
                if (!CanWork(worker, WorkTypeDefOf.PlantCutting, now)) continue;
                plan.Nodes.Add(new() { Id = "source/" + product.defName + "/" + source.Target, Action = "gather", Product = product.defName,
                    Count = source.Count, Target = source.Target });
                plan.Cost += (source.EffortTicks ?? Limits.EffortScaleTicks) / Limits.EffortScaleTicks;
                needed -= source.Count;
                if (needed <= 0) return plan;
                if (plan.Nodes.Count >= Limits.MaxNodes - 2) return null;
            }
        }
        return null;
    }

    public bool Step(ColonyMindComponent state, CapacityExecution run, CapacityNode node, int now)
    {
        Map map = state.map;
        if (node.Action == "zone")
        {
            Zone_Stockpile zone = run.Proposal.Zone < 0 ? null : Destination(map, "zone", run.Proposal.Zone) as Zone_Stockpile;
            Pawn actor = ColonyNeeds.ColonistsOf(map).FirstOrDefault(p => Authority.Able(p) && !p.Drafted);
            if (actor == null || run.Proposal.Zone >= 0 && (zone == null || !Owned(state, zone) || Binding(zone) != run.Proposal.Ownership)) return false;
            var cells = run.Proposal.Cells.Select(c => new IntVec3(c[0], 0, c[1])).ToList();
            if (run.Proposal.Action == "configure")
            {
                if (zone == null || !cells.All(c => zone.ContainsCell(c) && c.GetItemCount(map) == 0)) return false;
                foreach (string item in run.Proposal.Targets.Select(t => t.Def).Distinct()) zone.settings.filter.SetAllow(DefDatabase<ThingDef>.GetNamed(item), true);
                Raise(map, run, zone.settings);
                Bind(state, run, zone, "zone", zone.ID);
                return true;
            }
            if (!cells.All(c => BasicCell(state, actor, c, false, run))) return false;
            if (zone == null)
            {
                zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
                map.zoneManager.RegisterZone(zone);
                zone.settings.filter.SetDisallowAll();
                foreach (string def in run.Proposal.Targets.Select(t => t.Def).Distinct()) zone.settings.filter.SetAllow(DefDatabase<ThingDef>.GetNamed(def), true);
            }
            foreach (IntVec3 cell in cells) zone.AddCell(cell);
            Raise(map, run, zone.settings);
            Bind(state, run, zone, "zone", zone.ID);
            return true;
        }
        if (node.Action == "gather")
        {
            if (run.Stages.GetValueOrDefault(node.Id) == "issued")
                return CapabilityPlanner.FindThing(map, node.Target) is not Plant pending || !pending.Spawned || !pending.HarvestableNow;
            if (CapabilityPlanner.FindThing(map, node.Target) is not Plant plant || !plant.HarvestableNow) return false;
            if (plant.def.plant.harvestedThingDef?.defName != node.Product) return false;
            if (map.designationManager.DesignationOn(plant, DesignationDefOf.HarvestPlant) == null)
                map.designationManager.AddDesignation(new Designation(plant, DesignationDefOf.HarvestPlant));
            run.Bind(plant.thingIDNumber);
            run.Stages[node.Id] = "issued";
            return false;
        }
        if (node.Action == "construct")
        {
            IntVec3 cell = new(node.Cell[0], 0, node.Cell[1]);
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(node.Product);
            ThingDef stuff = node.Stuff == null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(node.Stuff);
            if (def == null || !cell.InBounds(map)) return false;
            if (run.Stages.GetValueOrDefault(node.Id) == "issued")
            {
                return run.DestinationKind == "building" && run.Destination == run.Construction;
            }
            var builders = ColonyNeeds.ColonistsOf(map).Where(p => CanWork(p, WorkTypeDefOf.Construction, now)).ToList();
            if (builders.Count == 0 || def.researchPrerequisites?.Any(r => !r.IsFinished) == true
                || !builders.Any(builder => run.Proposal.Cells.All(c => BasicCell(state, builder, new(c[0], 0, c[1]), true, run)))) return false;
            var costs = Costs(def, stuff);
            var materials = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).Take(Limits.MaxMapThings)
                .Where(t => t.Spawned && !CapacityPlanner.ResourceClaimed(state, t.thingIDNumber, run)
                    && builders.Any(p => CapabilityDiscovery.Access(p, t) == null)).ToList();
            Dictionary<ThingDef, int> committed = PendingMaterials(map);
            if (costs.Any(c => materials.Where(t => t.def == c.thingDef).Sum(t => t.stackCount) - committed.GetValueOrDefault(c.thingDef)
                - CapacityPlanner.StockClaimed(state, c.thingDef, run) < c.count)) return false;
            if (!GenConstruct.CanPlaceBlueprintAt(def, cell, new Rot4(node.Rotation), map, stuffDef: stuff).Accepted) return false;
            if (def.passability == Traversability.Impassable && !BuildPlanner.KeepsReach(map, GenAdj.OccupiedRect(cell, new Rot4(node.Rotation), def.size))) return false;
            Blueprint_Build blueprint = GenConstruct.PlaceBlueprintForBuild(def, cell, map, new Rot4(node.Rotation), Faction.OfPlayer, stuff);
            run.Bind(blueprint.thingIDNumber);
            run.Construction = blueprint.thingIDNumber;
            foreach (ThingDefCountClass cost in costs)
            {
                int left = cost.count;
                foreach (Thing material in materials.Where(t => t.def == cost.thingDef))
                {
                    run.Bind(material.thingIDNumber);
                    left -= material.stackCount;
                    if (left <= 0) break;
                }
            }
            run.Stages[node.Id] = "issued";
            return false;
        }
        return node.Action == "use";
    }

    private static void Bind(ColonyMindComponent state, CapacityExecution run, IHaulDestination destination, string kind, int id)
    {
        run.Destination = id;
        run.DestinationKind = kind;
        run.DestinationBinding = Binding(destination);
        CapacityOwnership owner = state.capacityState.Owned.FirstOrDefault(o => o.Kind == kind && o.Id == id);
        if (owner == null) state.capacityState.Owned.Add(owner = new() { Kind = kind, Id = id });
        owner.Binding = run.DestinationBinding;
    }

    internal static void BindBuilt(ColonyMindComponent state, CapacityExecution run, Building_Storage building)
    {
        if (!CapacityPlanner.MatchesConstruction(run, building)) return;
        building.GetStoreSettings().filter.SetDisallowAll();
        foreach (string item in run.Proposal.Targets.Select(t => t.Def).Distinct()) building.GetStoreSettings().filter.SetAllow(DefDatabase<ThingDef>.GetNamed(item), true);
        Raise(state.map, run, building.GetStoreSettings());
        Bind(state, run, building, "building", building.thingIDNumber);
    }

    private static void Raise(Map map, CapacityExecution run, StorageSettings settings)
    {
        if (!run.Proposal.Targets.Any(t => t.Value.HasValue)) return;
        StoragePriority wanted = ShelterPriority(map, run.Proposal.Targets);
        if (wanted > settings.Priority) settings.Priority = wanted;
    }

    private static List<ThingDefCountClass> Costs(ThingDef def, ThingDef stuff) => def.CostListAdjusted(stuff, false)
        .GroupBy(c => c.thingDef).Select(g => new ThingDefCountClass(g.Key, g.Sum(c => c.count))).ToList();

    private static Dictionary<ThingDef, int> PendingMaterials(Map map)
    {
        var result = new Dictionary<ThingDef, int>();
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint)
            .Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame)).Where(t => t.Faction == Faction.OfPlayer))
        {
            if (thing is not IConstructible constructible) continue;
            foreach (ThingDef def in constructible.TotalMaterialCost().Select(c => c.thingDef).Distinct())
                result[def] = result.GetValueOrDefault(def) + Math.Max(0, constructible.ThingCountNeeded(def));
        }
        return result;
    }

    public bool Used(ColonyMindComponent state, CapacityExecution run, CapacityObservation observed)
    {
        IHaulDestination destination = Destination(state.map, run.DestinationKind, run.Destination);
        if (destination == null || Binding(destination) != run.DestinationBinding) return false;
        run.StoredUnits = BaselineUnits(state, run.Proposal);
        run.ObservedDeficit = observed.Deficit;
        return !observed.Truncated && run.StoredUnits > run.BaselineStoredUnits && observed.Deficit < run.BaselineDeficit;
    }

    public void Cancel(ColonyMindComponent state, CapacityExecution run) { }

    public IEnumerable<WorkTypeDef> WorkNeeded(CapacityExecution run)
    {
        if (run.Proposal.Nodes.Any(n => n.Action == "construct")) yield return WorkTypeDefOf.Construction;
        if (run.Proposal.Nodes.Any(n => n.Action == "gather")) yield return WorkTypeDefOf.PlantCutting;
        yield return WorkTypeDefOf.Hauling;
    }

    public int BaselineUnits(ColonyMindComponent state, CapacityProposal proposal)
    {
        var defs = proposal.Targets.Select(t => t.Def).ToHashSet();
        return proposal.Cells.Select(c => new IntVec3(c[0], 0, c[1])).Where(c => c.InBounds(state.map))
            .Sum(c => c.GetThingList(state.map).Where(t => t.def.category == ThingCategory.Item && defs.Contains(t.def.defName)
                && StoreUtility.IsInValidStorage(t)).Sum(t => t.stackCount));
    }
}
