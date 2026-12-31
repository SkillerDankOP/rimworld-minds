using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal sealed class PowerCapacity : ICapacityDomain
{
    internal const string Domain = "power";
    internal const string Storage = "storage";
    public string Key => Domain;
    private static CapacityContract Limits => CapacityContract.Current;

    internal readonly record struct Balance(float Load, float Firm, float Intermittent, float Stored, float Night);

    internal static Balance Measure(Map map)
    {
        IEnumerable<Thing> all = map.listerBuildings.allBuildingsColonist.Cast<Thing>()
            .Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint)).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
            .Where(t => t.Faction == Faction.OfPlayer);
        float load = 0f, firm = 0f, varying = 0f, stored = 0f;
        float sun = Sun(map, out float night);
        foreach (Thing thing in all)
        {
            ThingDef def = thing.def.entityDefToBuild as ThingDef ?? thing.def;
            float draw = PowerGrid.Draw(def);
            if (draw > 0f) load += draw;
            else if (draw < 0f && PowerGrid.IsPlant(def) && (thing is Building || PowerGrid.Coming(map, thing))) (firm, varying) = PowerGrid.OutputOf(def) == PowerGrid.Output.Intermittent
                ? (firm, varying + Expected(map, def, sun)) : (firm + PowerGrid.FirmOutput(map, thing), varying);
            stored += def.GetCompProperties<CompProperties_Battery>()?.storedEnergyMax ?? 0f;
        }
        return new Balance(load, firm, varying, stored, night);
    }

    private static float Sun(Map map, out float night)
    {
        int abs = Find.TickManager.TicksAbs;
        float[] glow = Enumerable.Range(0, GenDate.HoursPerDay).Select(h => GenCelestial.CelestialSunGlow(map, abs + h * GenDate.TicksPerHour)).ToArray();
        night = glow.Count(g => g <= 0f) / (float)GenDate.HoursPerDay;
        return glow.Average();
    }

    internal static float Expected(Map map, ThingDef def, float sun)
    {
        float rated = -PowerGrid.Draw(def);
        return typeof(CompPowerPlantSolar).IsAssignableFrom(def.GetCompProperties<CompProperties_Power>()?.compClass) ? rated * sun : rated * Limits.Power.WindShare;
    }

    private static int Units(float watts) => (int)Math.Ceiling(Math.Max(0f, watts) / Limits.Power.UnitWatts);

    private static bool StorageShort(Balance b) => b.Intermittent > 0f && b.Stored < b.Load * b.Night;

    public CapacityObservation Observe(ColonyMindComponent state, int now)
    {
        var result = new CapacityObservation { Domain = Domain, Tick = now };
        Balance b = Measure(state.map);
        if (b.Load <= 0f) return result;
        float shortfall = b.Load * Limits.Power.Margin - b.Firm - b.Intermittent;
        result.RequiredSlots = Units(b.Load);
        result.Deficit = Units(shortfall) + (shortfall <= 0f && StorageShort(b) ? 1 : 0);
        if (result.Deficit > 0)
            result.Targets.Add(new() { Thing = 0, Def = shortfall > 0f ? Domain : Storage, Count = result.Deficit, Reason = shortfall > 0f ? "generation" : Storage, Value = Math.Max(shortfall, b.Load * b.Night) });
        return result;
    }

    public List<CapacityProposal> Propose(ColonyMindComponent state, Pawn actor, CapacityObservation observed)
    {
        Map map = state.map;
        var result = new List<CapacityProposal>();
        CapacityTarget target = observed.Targets.FirstOrDefault();
        if (target == null) return result;
        float sun = Sun(map, out _);
        float wanted = target.Value ?? 0f;
        IEnumerable<ThingDef> defs = target.Def == Storage
            ? PowerGrid.Batteries().Where(d => d.IsResearchFinished)
            : PowerGrid.Plants().Where(d => d.IsResearchFinished && PowerGrid.OutputOf(d) != PowerGrid.Output.Operated && (PowerGrid.OutputOf(d) != PowerGrid.Output.Fueled || PowerGrid.Fuelled(map, d)));
        ThingDef unaffordable = null;
        foreach (ThingDef def in defs.Take(Limits.MaxProductionOptions))
        {
            float output = target.Def == Storage ? def.GetCompProperties<CompProperties_Battery>()?.storedEnergyMax ?? 0f
                : PowerGrid.OutputOf(def) == PowerGrid.Output.Intermittent ? Expected(map, def, sun) : -PowerGrid.Draw(def);
            if (output <= 0f) continue;
            if (def.CostListAdjusted(null, false).Any(c => MapStock.Count(map, c.thingDef) < c.count))
            {
                observed.Blocker ??= "materials";
                unaffordable ??= def;
                continue;
            }
            IntVec3 site = PowerGrid.Site(map, state, def, now: Find.TickManager.TicksGame);
            if (!site.IsValid) { observed.Blocker ??= "no_site"; continue; }
            float value = def.CostListAdjusted(null, false).Sum(c => c.count * c.thingDef.BaseMarketValue);
            result.Add(new CapacityProposal
            {
                Domain = Domain, Action = "construct", Cells = new() { new[] { site.x, site.z } },
                Targets = new() { new() { Thing = 0, Def = def.defName, Count = Math.Max(1, Units(output)), Reason = target.Reason, Value = output } },
                Gain = Math.Max(0.01f, Math.Min(output, Math.Max(wanted, Limits.Power.UnitWatts)) / Limits.Power.UnitWatts),
                Cost = Limits.ConstructionCost + def.GetStatValueAbstract(StatDefOf.WorkToBuild) / Limits.EffortScaleTicks + value * Limits.MaterialCost,
                Nodes = new()
                {
                    new() { Id = "construct", Action = "construct", Product = def.defName, Cell = new[] { site.x, site.z }, Rotation = def.defaultPlacingRot.AsInt },
                    new() { Id = "use", Action = "use", Requires = new() { "construct" } },
                },
            });
        }
        if (result.Count == 0 && unaffordable != null)
            foreach (ThingDefCountClass cost in unaffordable.CostListAdjusted(null, false).Where(c => MapStock.Count(map, c.thingDef) < c.count))
                Acquisition.Want(map, new[] { cost.thingDef }, cost.count - MapStock.Count(map, cost.thingDef), Domain + ":" + unaffordable.defName);
        if (result.Count == 0) observed.Blocker ??= "no_power_source";
        return result.OrderByDescending(p => p.Gain / p.Cost).ThenBy(p => p.Targets[0].Def, StringComparer.Ordinal).ToList();
    }

    private static Thing Placed(ColonyMindComponent state, CapacityExecution run)
    {
        CapacityNode node = run.Proposal.Nodes.First(n => n.Action == "construct");
        IntVec3 cell = new(node.Cell[0], 0, node.Cell[1]);
        return cell.InBounds(state.map) ? cell.GetThingList(state.map).FirstOrDefault(t => t.Faction == Faction.OfPlayer && t.Position == cell
            && (t.def.defName == node.Product || (t.def.entityDefToBuild as ThingDef)?.defName == node.Product)) : null;
    }

    public bool Step(ColonyMindComponent state, CapacityExecution run, CapacityNode node, int now)
    {
        Thing placed = Placed(state, run);
        if (node.Action == "use") return placed is Building;
        if (run.Stages.GetValueOrDefault(node.Id) == "issued")
        {
            if (placed == null) run.Failure = "power_blueprint_lost";
            else if (placed is Building) { PowerGrid.Feed(state, placed.Position, CapacityPlanner.ActorOf(state, run), now); return true; }
            return false;
        }
        ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(node.Product);
        if (def == null || BuildService.Place(state, def, null, new IntVec3(node.Cell[0], 0, node.Cell[1]), new Rot4(node.Rotation), Domain, CapacityPlanner.ActorOf(state, run), now, run) == null)
        {
            run.Failure = "power_site_refused";
            return false;
        }
        run.Stages[node.Id] = "issued";
        return false;
    }

    public bool Used(ColonyMindComponent state, CapacityExecution run, CapacityObservation observed)
    {
        run.ObservedDeficit = observed.Deficit;
        return Placed(state, run) is Building;
    }

    public void Cancel(ColonyMindComponent state, CapacityExecution run)
    {
        if (Placed(state, run) is Thing placed && placed is Blueprint or Frame && !placed.Destroyed) placed.Destroy(DestroyMode.Cancel);
    }

    public IEnumerable<WorkTypeDef> WorkNeeded(CapacityExecution run)
    {
        yield return WorkTypeDefOf.Construction;
    }

    public int BaselineUnits(ColonyMindComponent state, CapacityProposal proposal) => 0;
}
