using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal sealed class InstallCapacity : ICapacityDomain
{
    internal const string Domain = "install";
    public string Key => Domain;
    private static CapacityContract Limits => CapacityContract.Current;

    public IEnumerable<int[]> Occupies(CapacityProposal proposal)
    {
        CapacityNode node = proposal.Nodes.FirstOrDefault(n => n.Action == "install");
        ThingDef def = node == null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(node.Product);
        if (def == null || node.Cell?.Length != 2) return proposal.Cells;
        return GenAdj.OccupiedRect(new IntVec3(node.Cell[0], 0, node.Cell[1]), new Rot4(node.Rotation), def.size).Cells.Select(c => new[] { c.x, c.z }).ToList();
    }

    public IEnumerable<string> Measures(CapacityProposal proposal) => Enumerable.Empty<string>();

    internal static string Use(ThingDef def)
    {
        if (def == null || def.category != ThingCategory.Building) return null;
        if (def.thingClass != null && typeof(Building_Storage).IsAssignableFrom(def.thingClass)) return "storage";
        if (def.IsBed) return "bed";
        if (def.AllRecipes.Count > 0 || def.thingClass != null && typeof(Building_WorkTable).IsAssignableFrom(def.thingClass)) return "bench";
        if (def.building?.joyKind != null) return "recreation";
        if (def.comps?.Count > 0) return "function";
        if (def.thingClass != null && def.thingClass != typeof(Building)) return "function";
        return def.GetStatValueAbstract(StatDefOf.Beauty) > 0f ? "beauty" : null;
    }

    private static bool Owned(Map map, Thing thing) => thing.Spawned && !thing.Position.Fogged(map)
        && (StorageCapacity.InColony(map, thing.Position) || thing.Position.InHorDistOf(BuildPlanner.Anchor(map), PlannerWeights.Supply.ClaimRadius));

    internal static float Value(ColonyMindComponent state, MinifiedThing packed, string use)
    {
        Thing inner = packed.InnerThing;
        float value = inner.MarketValue;
        ColonyNeeds needs = state.View(Find.TickManager.TicksGame)?.Needs;
        bool needed = use switch
        {
            "bed" => needs?.BedsNeeded > 0,
            "storage" => Shelter.Census(state.map, Find.TickManager.TicksGame).Avoidable >= PlannerWeights.Storage.ShelterMinLoss,
            _ => false,
        };
        return value * (needed ? 2f : 1f);
    }

    public CapacityObservation Observe(ColonyMindComponent state, int now)
    {
        Map map = state.map;
        var result = new CapacityObservation { Domain = Domain, Tick = now };
        List<Pawn> builders = ColonyNeeds.ColonistsOf(map).Where(p => StorageCapacity.CanWork(p, WorkTypeDefOf.Construction, now)).ToList();
        if (builders.Count == 0) { result.Blocker = "no_permitted_builder"; return result; }
        foreach (MinifiedThing packed in map.listerThings.ThingsInGroup(ThingRequestGroup.MinifiedThing).OfType<MinifiedThing>().Take(Limits.MaxItems))
        {
            string use = packed.InnerThing == null ? null : Use(packed.InnerThing.def);
            if (use == null || !Owned(map, packed) || CapacityPlanner.ResourceClaimed(state, packed.thingIDNumber)
                || InstallBlueprintUtility.ExistingBlueprintFor(packed) != null
                || !builders.Any(p => p.CanReach(packed, PathEndMode.ClosestTouch, Danger.Some))) continue;
            result.RequiredSlots++;
            result.Deficit++;
            result.Targets.Add(new() { Thing = packed.thingIDNumber, Def = packed.InnerThing.def.defName, Count = 1, Reason = use, Value = Value(state, packed, use) });
        }
        result.Targets = result.Targets.OrderByDescending(t => t.Value).ThenBy(t => t.Thing).ToList();
        return result;
    }

    public List<CapacityProposal> Propose(ColonyMindComponent state, Pawn actor, CapacityObservation observed)
    {
        Map map = state.map;
        var result = new List<CapacityProposal>();
        IntVec3 anchor = BuildPlanner.Anchor(map);
        HashSet<IntVec3> interaction = BuildPlanner.InteractionCells(map);
        foreach (CapacityTarget target in observed.Targets.Take(Limits.MaxProductionOptions))
        {
            if (CapabilityPlanner.FindThing(map, target.Thing) is not MinifiedThing packed || packed.InnerThing == null) continue;
            ThingDef def = packed.InnerThing.def;
            if (!actor.CanReach(packed, PathEndMode.ClosestTouch, Danger.Some)) { observed.Blocker ??= "unreachable"; continue; }
            if (actor.skills?.GetSkill(SkillDefOf.Construction).Level < def.constructionSkillPrerequisite) { observed.Blocker ??= "skill_locked"; continue; }
            bool exposed = def.useHitPoints && def.CanEverDeteriorate;
            var cells = GenRadial.RadialCellsAround(anchor, Limits.SiteRadius, true).Take(Limits.MaxSiteChecks)
                .Where(c => c.InBounds(map) && StorageCapacity.InColony(map, c)).OrderByDescending(c => exposed && c.Roofed(map)).ThenBy(c => c.DistanceToSquared(anchor));
            foreach (IntVec3 cell in cells)
            {
                Rot4 rotation = Rot4.North;
                CellRect rect = GenAdj.OccupiedRect(cell, rotation, def.size);
                if (rect.Cells.Any(c => !c.InBounds(map) || c.Fogged(map) || c.GetZone(map) is Zone_Growing || c.GetEdifice(map) != null || interaction.Contains(c)
                    || BuildPlanner.Reserved(c, state) || CapacityPlanner.CellClaimed(state, c) || c.GetThingList(map).Any(t => t is Blueprint or Frame))) continue;
                if (def.hasInteractionCell && !ThingUtility.InteractionCellWhenAt(def, cell, rotation, map).Standable(map)) continue;
                if (!GenConstruct.CanPlaceBlueprintAt(def, cell, rotation, map, thingToIgnore: packed).Accepted) continue;
                if (!actor.CanReach(cell, PathEndMode.Touch, Danger.Some)) continue;
                result.Add(new CapacityProposal
                {
                    Domain = Domain, Action = "install", Targets = new() { target },
                    Cells = new() { new[] { cell.x, cell.z } },
                    Gain = 1f + (target.Value ?? 0f) / PlannerWeights.Storage.InstallValueScale,
                    Cost = Limits.ConstructionCost + cell.DistanceTo(packed.Position) * Limits.TravelCost,
                    Nodes = new()
                    {
                        new() { Id = "install", Action = "install", Product = def.defName, Target = packed.thingIDNumber, Cell = new[] { cell.x, cell.z }, Rotation = rotation.AsInt },
                        new() { Id = "use", Action = "use", Requires = new() { "install" } },
                    },
                });
                break;
            }
        }
        if (result.Count == 0) observed.Blocker ??= "no_site";
        return result;
    }

    public bool Step(ColonyMindComponent state, CapacityExecution run, CapacityNode node, int now)
    {
        if (node.Action != "install") return node.Action == "use";
        Map map = state.map;
        IntVec3 cell = new(node.Cell[0], 0, node.Cell[1]);
        if (Installed(state, run)) return true;
        if (run.Stages.GetValueOrDefault(node.Id) == "issued")
        {
            if (!run.Resources.Select(id => CapabilityPlanner.FindThing(map, id)).OfType<Blueprint_Install>().Any(b => !b.Destroyed)) run.Failure = "install_blueprint_lost";
            return false;
        }
        if (CapabilityPlanner.FindThing(map, node.Target) is not MinifiedThing packed || packed.InnerThing == null)
        {
            run.Failure = "packed_building_lost";
            return false;
        }
        if (packed.IsForbidden(Faction.OfPlayer)) packed.SetForbidden(false, false);
        if (!GenConstruct.CanPlaceBlueprintAt(packed.InnerThing.def, cell, new Rot4(node.Rotation), map, thingToIgnore: packed).Accepted) return false;
        Blueprint_Install blueprint = GenConstruct.PlaceBlueprintForInstall(packed, cell, map, new Rot4(node.Rotation), Faction.OfPlayer);
        run.Bind(packed.thingIDNumber);
        run.Bind(blueprint.thingIDNumber);
        run.Stages[node.Id] = "issued";
        return false;
    }

    private static bool Installed(ColonyMindComponent state, CapacityExecution run)
    {
        CapacityNode node = run.Proposal.Nodes.FirstOrDefault(n => n.Action == "install");
        if (node == null) return false;
        IntVec3 cell = new(node.Cell[0], 0, node.Cell[1]);
        return cell.InBounds(state.map) && cell.GetThingList(state.map).OfType<Building>()
            .Any(b => b.def.defName == node.Product && b.Position == cell && b.Faction == Faction.OfPlayer);
    }

    public bool Used(ColonyMindComponent state, CapacityExecution run, CapacityObservation observed)
    {
        run.ObservedDeficit = observed.Deficit;
        return Installed(state, run);
    }

    public void Cancel(ColonyMindComponent state, CapacityExecution run)
    {
        if (Installed(state, run)) return;
        foreach (Blueprint_Install blueprint in run.Resources.Select(id => CapabilityPlanner.FindThing(state.map, id)).OfType<Blueprint_Install>().ToList())
            if (!blueprint.Destroyed) blueprint.Destroy(DestroyMode.Cancel);
    }

    public IEnumerable<WorkTypeDef> WorkNeeded(CapacityExecution run)
    {
        yield return WorkTypeDefOf.Construction;
    }

    public int BaselineUnits(ColonyMindComponent state, CapacityProposal proposal) => 0;
}
