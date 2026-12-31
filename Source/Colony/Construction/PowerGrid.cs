using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal static class PowerGrid
{
    internal const string Generator = "generator";
    internal const string Conduit = "conduit";

    private static ThingDef generator;
    private static ThingDef conduit;
    private static List<ThingDef> powerPlants;

    private static readonly List<ThingDef> generatorDefs = new();
    private static readonly List<ThingDef> conduitDefs = new();

    internal static void Bind()
    {
        generator = DefDatabase<ThingDef>.GetNamedSilentFail("WoodFiredGenerator");
        conduit = DefDatabase<ThingDef>.GetNamedSilentFail("PowerConduit");
        RoomPlanner.Discover(generatorDefs, def => RoomPlanner.Building(def) && def.comps != null && def.comps.OfType<CompProperties_Power>().Any(power => power.PowerConsumption < 0f));
        RoomPlanner.Discover(conduitDefs, def => RoomPlanner.Building(def) && def.comps != null && def.comps.OfType<CompProperties_Power>().Any(power => power.transmitsPower));
        generator = generatorDefs.FirstOrDefault() ?? generator;
        conduit = conduitDefs.FirstOrDefault() ?? conduit;
    }

    internal static void Discover(List<ThingDef> all)
    {
        powerPlants = all.Where(def => def.category == ThingCategory.Building && def.blueprintDef != null && def.frameDef != null && BuildPlanner.Buildable(def) && PowerPlant(def))
            .OrderBy(def => def.CostListAdjusted(null, false).Sum(cost => cost.count)).ThenBy(def => def.defName, StringComparer.Ordinal).ToList();
    }

    internal enum Output { Continuous, Fueled, Intermittent, Operated }

    private static readonly Dictionary<ThingDef, Output> outputs = new();

    internal static Output OutputOf(ThingDef def)
    {
        if (outputs.TryGetValue(def, out Output known))
        {
            return known;
        }
        Type plant = def.comps?.OfType<CompProperties_Power>().Select(power => power.compClass).FirstOrDefault(type => type != null && typeof(CompPowerPlant).IsAssignableFrom(type));
        System.Reflection.MethodInfo desired = plant?.GetProperty("DesiredPowerOutput", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.NonPublic)?.GetGetMethod(true);
        bool varies = desired != null && desired.DeclaringType != typeof(CompPowerPlant);
        Output output = Operated(def) || varies && def.hasInteractionCell ? Output.Operated
            : varies ? Output.Intermittent
            : def.GetCompProperties<CompProperties_Refuelable>() != null ? Output.Fueled
            : Output.Continuous;
        return outputs[def] = output;
    }

    private static bool Operated(ThingDef def)
    {
        if (DefDatabase<JoyGiverDef>.AllDefsListForReading.Any(joy => joy.thingDefs?.Contains(def) == true))
        {
            return true;
        }
        foreach (WorkGiverDef giver in DefDatabase<WorkGiverDef>.AllDefsListForReading)
        {
            try
            {
                if (giver.Worker is WorkGiver_Scanner scanner && scanner.PotentialWorkThingRequest.singleDef == def)
                {
                    return true;
                }
            }
            catch (Exception)
            {
            }
        }
        return false;
    }

    private static float Firm(Map map, Thing thing)
    {
        ThingDef def = thing.def.entityDefToBuild as ThingDef ?? thing.def;
        float draw = Draw(def);
        if (draw >= 0f)
        {
            return -draw;
        }
        switch (OutputOf(def))
        {
            case Output.Continuous:
                return -draw;
            case Output.Fueled:
                CompRefuelable fuel = thing.TryGetComp<CompRefuelable>();
                return fuel?.HasFuel == true || Fuelled(map, def) && fuel?.allowAutoRefuel != false ? -draw : 0f;
            default:
                return 0f;
        }
    }

    internal static bool IsPlant(ThingDef def) => PowerPlant(def);

    internal static float FirmOutput(Map map, Thing thing) => Firm(map, thing);

    internal static List<ThingDef> Plants()
    {
        RoomPlanner.Bind();
        RoomPlanner.Discover();
        return powerPlants;
    }

    internal static IEnumerable<ThingDef> Batteries() => DefDatabase<ThingDef>.AllDefsListForReading
        .Where(def => def.category == ThingCategory.Building && def.blueprintDef != null && BuildPlanner.Buildable(def) && def.GetCompProperties<CompProperties_Battery>() != null)
        .OrderBy(def => def.defName, StringComparer.Ordinal);

    internal static IntVec3 Site(Map map, ColonyMindComponent state, ThingDef def, int now)
    {
        int checks = 0;
        foreach (IntVec3 cell in SitePlan.OutdoorCells(map, Generator, deep: true).Concat(SitePlan.OutdoorCells(map, Generator)))
        {
            if (++checks > CapacityContract.Current.MaxSiteChecks) break;
            if (cell.Fogged(map) || !cell.Standable(map) || BuildPlanner.HasConstruction(map, cell) || state.rooms.Any(room => room.rect.ExpandedBy(1).Contains(cell))) continue;
            CellRect footprint = GenAdj.OccupiedRect(cell, def.defaultPlacingRot, def.size);
            if (typeof(CompPowerPlantSolar).IsAssignableFrom(def.GetCompProperties<CompProperties_Power>()?.compClass) && footprint.Cells.Any(c => !c.InBounds(map) || c.Roofed(map))) continue;
            if (footprint.Cells.Any(c => !SiteSearch.Free(state, c)) || BuildService.Refusal(map, def, cell, def.defaultPlacingRot, null) != null) continue;
            return cell;
        }
        return IntVec3.Invalid;
    }

    internal static int Feed(ColonyMindComponent state, IntVec3 plant, int actor, int now)
    {
        Map map = state.map;
        ColonyNeeds needs = state.View(now)?.Needs;
        Building consumer = map.listerBuildings.allBuildingsColonist.Where(b => b.TryGetComp<CompPowerTrader>() is CompPowerTrader trader && trader.Props.PowerConsumption > 0f
                && trader.PowerNet?.HasActivePowerSource != true)
            .OrderBy(b => b.Position.DistanceToSquared(plant)).ThenBy(b => b.thingIDNumber).FirstOrDefault();
        return consumer == null || needs == null ? 0 : Route(map, consumer.Position, state, new RoomPlanner.Budget(needs), now, actor);
    }

    internal static int Importance(Thing thing, ShelterAssessment cold, int now)
    {
        if (RoomFacts.Of(thing) != null && RoomFacts.RoomOf(thing) is Room room && room.ContainedBeds.Any(b => b.OwnersForReading.Count > 0)
            && cold != null && cold.Deadline >= 0 && cold.DaysLeft(now) <= 1f) return 3;
        if (thing is Building_Bed || thing.def.building?.isMealSource == true || thing.TryGetComp<CompFacility>() != null && RoomFacts.RoomOf(thing)?.Role == RoomRoleDefOf.Hospital) return 2;
        if (thing is Building_WorkTable || thing is Building_ResearchBench || RoomFacts.Of(thing) != null || thing is Building_TempControl) return 1;
        return 0;
    }

    internal static (List<Thing> off, List<Thing> on) Balance(ColonyMindComponent state, int now)
    {
        Map map = state.map;
        var off = new List<Thing>();
        var on = new List<Thing>();
        ShelterAssessment cold = ColdShelter.Of(map);
        foreach (PowerNet net in map.powerNetManager.AllNetsListForReading.Where(n => n.powerComps.Any(c => c.parent.Faction == Faction.OfPlayer)))
        {
            float gain = net.CurrentEnergyGainRate() / CompPower.WattsToWattDaysPerTick;
            if (gain < 0f && net.CurrentStoredEnergy() <= 0f)
            {
                foreach (CompPowerTrader comp in net.powerComps.Where(c => c.PowerOn && c.Props.PowerConsumption > 0f && c.parent.TryGetComp<CompFlickable>() != null)
                    .OrderBy(c => Importance(c.parent, cold, now)).ThenByDescending(c => c.Props.PowerConsumption).ThenBy(c => c.parent.thingIDNumber))
                {
                    if (gain >= 0f) break;
                    off.Add(comp.parent);
                    gain += comp.Props.PowerConsumption;
                }
            }
            else if (gain > 0f)
            {
                foreach (CompPowerTrader comp in net.powerComps.Where(c => state.shelter.shed.Contains(c.parent.thingIDNumber))
                    .OrderByDescending(c => Importance(c.parent, cold, now)).ThenBy(c => c.Props.PowerConsumption).ThenBy(c => c.parent.thingIDNumber))
                {
                    if (gain < comp.Props.PowerConsumption) break;
                    on.Add(comp.parent);
                    gain -= comp.Props.PowerConsumption;
                }
            }
        }
        return (off, on);
    }

    internal static void Switch(ColonyMindComponent state, int now)
    {
        if (!state.cooldowns.Ready(Cooldowns.PowerShed, now, CapacityContract.Current.Power.ShedTicks)) return;
        state.shelter.shed.RemoveAll(id => !state.map.listerBuildings.allBuildingsColonist.Any(b => b.thingIDNumber == id));
        (List<Thing> off, List<Thing> on) = Balance(state, now);
        if (off.Count + on.Count == 0) return;
        Pawn actor = PawnPick.Best(ColonyNeeds.ColonistsOf(state.map), WorkTypeDefOf.Construction);
        if (actor == null) return;
        state.cooldowns.Mark(Cooldowns.PowerShed, now);
        foreach (Thing thing in off)
        {
            thing.TryGetComp<CompFlickable>().SwitchIsOn = false;
            state.shelter.shed.Add(thing.thingIDNumber);
        }
        foreach (Thing thing in on)
        {
            thing.TryGetComp<CompFlickable>().SwitchIsOn = true;
            state.shelter.shed.Remove(thing.thingIDNumber);
        }
        string phrase = off.Count > 0
            ? "Minds_DoShedPower".Translate(string.Join(", ", off.Select(t => t.LabelShort))).Resolve()
            : "Minds_DoRestorePower".Translate(string.Join(", ", on.Select(t => t.LabelShort))).Resolve();
        DecisionRecord.Write(actor, PowerCapacity.Domain, phrase, "Minds_ShedReason".Translate().Resolve());
    }

    internal static bool Fuelled(Map map, ThingDef def)
    {
        return def.GetCompProperties<CompProperties_Refuelable>()?.fuelFilter?.AllowedThingDefs.Any(fuel => MapStock.Count(map, fuel) > 0) == true;
    }

    private static bool Firm(Map map, ThingDef def)
    {
        Output output = OutputOf(def);
        return output == Output.Continuous || output == Output.Fueled && Fuelled(map, def);
    }

    internal static bool Coming(Map map, Thing thing) => thing is Frame || thing is Blueprint_Build blueprint && (blueprint.def.entityDefToBuild as ThingDef)?.CostListAdjusted(blueprint.stuffToUse, false)
        .All(cost => MapStock.Count(map, cost.thingDef) >= cost.count) == true;

    private static float Supply(Map map)
    {
        IEnumerable<Thing> pending = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
            .Where(thing => thing.Faction == Faction.OfPlayer && (PowerGrid.Draw(thing.def.entityDefToBuild as ThingDef) >= 0f || Coming(map, thing)));
        return map.listerBuildings.allBuildingsColonist.Concat(pending).Sum(thing => Firm(map, thing));
    }

    private static float Stored(Map map)
    {
        return map.listerBuildings.allBuildingsColonist.Select(building => building.TryGetComp<CompPowerBattery>()).Where(battery => battery != null).Sum(battery => battery.StoredEnergy);
    }

    internal static ThingDef PowerPlantFor(Map map, float draw, out bool supplied, float days = 0f)
    {
        RoomPlanner.Bind();
        RoomPlanner.Discover();
        float supply = Supply(map);
        supplied = supply >= draw || days > 0f && supply + Stored(map) / days >= draw;
        return supplied ? null : powerPlants.Where(def => def.IsResearchFinished && Firm(map, def) && -Draw(def) >= draw - supply)
            .OrderBy(def => def.CostListAdjusted(null, false).Sum(cost => cost.count * cost.thingDef.BaseMarketValue)).ThenBy(def => def.defName, StringComparer.Ordinal).FirstOrDefault();
    }

    internal static int Connect(Map map, ColonyMindComponent state, ColonyNeeds needs, IntVec3 cell, ThingDef plant, int now, int pawnId)
    {
        RoomPlanner.Bind();
        var budget = new RoomPlanner.Budget(needs);
        if (plant != null && !(budget.TryTake((plant, null, 1)) && PlaceGenerator(map, state, now, pawnId, plant)))
        {
            return -1;
        }
        return Route(map, cell, state, budget, now, pawnId);
    }

    private static bool PlaceGenerator(Map map, ColonyMindComponent state, int now, int pawnId, ThingDef def)
    {
        foreach (IntVec3 cell in SitePlan.OutdoorCells(map, Generator, deep: true).Concat(SitePlan.OutdoorCells(map, Generator)))
        {
            if (cell.Fogged(map) || !cell.Standable(map) || BuildPlanner.HasConstruction(map, cell)
                || state.rooms.Any(room => room.rect.ExpandedBy(1).Contains(cell)))
            {
                continue;
            }
            if (BuildService.Place(state, def, null, cell, def.defaultPlacingRot, Generator, pawnId, now) != null)
            {
                return true;
            }
        }
        return false;
    }

    internal static int Route(Map map, IntVec3 from, ColonyMindComponent state, RoomPlanner.Budget budget, int now, int pawnId)
    {
        if (conduit == null || generator == null)
        {
            return 0;
        }
        var parent = new Dictionary<IntVec3, IntVec3> { [from] = IntVec3.Invalid };
        var queue = new Queue<IntVec3>();
        queue.Enqueue(from);
        float radius = PlannerWeights.Build.ConduitSearchRadius;
        IntVec3 goal = IntVec3.Invalid;
        while (queue.Count > 0 && !goal.IsValid)
        {
            IntVec3 cell = queue.Dequeue();
            foreach (IntVec3 step in GenAdj.CardinalDirections)
            {
                IntVec3 next = cell + step;
                if (parent.ContainsKey(next) || !next.InBounds(map) || next.Fogged(map) || !next.InHorDistOf(from, radius))
                {
                    continue;
                }
                if (Feeds(map, next))
                {
                    parent[next] = cell;
                    goal = cell;
                    break;
                }
                if (!HasConduit(map, next) && !BuildService.Placeable(map, conduit, next, Rot4.North, null))
                {
                    continue;
                }
                parent[next] = cell;
                queue.Enqueue(next);
            }
        }
        if (!goal.IsValid)
        {
            return 0;
        }
        int placed = 0;
        for (IntVec3 cell = goal; cell.IsValid; cell = parent[cell])
        {
            if (HasConduit(map, cell) || !budget.TryTake((conduit, null, 1)))
            {
                continue;
            }
            placed += BuildService.Place(state, conduit, null, cell, Rot4.North, Conduit, pawnId, now) != null ? 1 : 0;
        }
        return placed;
    }

    private static bool Feeds(Map map, IntVec3 cell)
    {
        foreach (Thing thing in cell.GetThingList(map))
        {
            ThingDef def = thing.def.entityDefToBuild as ThingDef ?? thing.def;
            if (def == generator || PowerPlant(def) || (def.building?.isPowerConduit == true && thing is Building built && built.PowerComp?.PowerNet?.powerComps.Any(comp => comp is CompPowerPlant) == true))
            {
                return true;
            }
        }
        return false;
    }

    private static bool PowerPlant(ThingDef def)
    {
        return def?.comps != null && def.comps.Any(comp => comp.compClass != null && typeof(CompPowerPlant).IsAssignableFrom(comp.compClass));
    }

    private static bool HasConduit(Map map, IntVec3 cell)
    {
        return cell.GetThingList(map).Any(thing => (thing.def.entityDefToBuild as ThingDef ?? thing.def).building?.isPowerConduit == true);
    }

    internal static bool GreenhousePower(Map map, ColonyMindComponent state, RoomPlanner.Budget budget, int now, int pawnId, float draw)
    {
        float supply = map.listerBuildings.allBuildingsColonist.Where(building => PowerPlant(building.def)).Sum(building => Firm(map, building))
            + map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
                .Where(thing => thing.Faction == Faction.OfPlayer && PowerPlant(thing.def.entityDefToBuild as ThingDef)).Sum(thing => Firm(map, thing));
        if (supply >= draw)
        {
            return true;
        }
        foreach (ThingDef plant in powerPlants.Where(def => def.IsResearchFinished && Firm(map, def) && -Draw(def) >= draw - supply))
        {
            if (budget.TryTake((plant, null, 1)) && PlaceGenerator(map, state, now, pawnId, plant))
            {
                return true;
            }
        }
        return false;
    }

    internal static float Draw(ThingDef def)
    {
        CompProperties_Power power = def?.comps?.OfType<CompProperties_Power>().FirstOrDefault();
        return power?.PowerConsumption ?? 0f;
    }
}
