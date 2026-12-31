using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal static class BuildService
{
    internal const string Unplaceable = "unplaceable";
    private const int SealBudgetFloor = 256;
    private const int SealBudgetPerCell = 4;
    private const int ReachBudget = 4096;
    private const int GateWitnessBudget = 4096;

    internal static bool HasWillingBuilder(ThingDef def, List<Pawn> residents)
    {
        if (!ModsConfig.IdeologyActive || def.canGenerateDefaultDesignator) return true;
        if (def.blueprintDef == null) return false;

        var preview = new Blueprint_Build { def = def.blueprintDef };
        return residents.Any(p => (p.Ideo == null || p.Ideo.MembersCanBuild(preview))
            && !p.WorkTypeIsDisabled(WorkTypeDefOf.Construction));
    }

    internal static bool Placeable(Map map, ThingDef def, IntVec3 cell, Rot4 rot, ThingDef stuff, Thing ignore = null) =>
        GenConstruct.CanPlaceBlueprintAt(def, cell, rot, map, thingToIgnore: ignore, stuffDef: stuff).Accepted;

    internal static string Refusal(Map map, ThingDef def, IntVec3 cell, Rot4 rot, ThingDef stuff, Thing ignore = null,
        IReadOnlyList<IntVec3> accessGates = null)
    {
        if (!Placeable(map, def, cell, rot, stuff, ignore))
        {
            return Unplaceable;
        }
        CellRect footprint = GenAdj.OccupiedRect(cell, rot, def.size);
        if (def.passability == Traversability.Impassable && !KeepsReach(map, footprint, accessGates: accessGates))
        {
            return "cuts_reach";
        }
        if (footprint.Cells.Any(c => c.GetThingList(map)
                .Any(thing => thing != ignore && thing is Blueprint or Frame && thing.Faction == Faction.OfPlayer && GenSpawn.SpawningWipes(def.blueprintDef, thing.def))))
        {
            return "wipes_planned";
        }
        return null;
    }

    internal static string Check(ColonyMindComponent state, ThingDef def, ThingDef stuff, IntVec3 cell, Rot4 rot, string kind, int now, Thing ignore = null,
        CapacityExecution run = null, IReadOnlyList<IntVec3> accessGates = null)
    {
        string refusal = !def.canGenerateDefaultDesignator && !HasWillingBuilder(def, ColonyNeeds.ColonistsOf(state.map))
            ? "no_willing_builder" : Refusal(state.map, def, cell, rot, stuff, ignore, accessGates);
        if (refusal == null && run != null && Footprint(state.map, def, cell, rot).Any(c => CapacityPlanner.CellClaimed(state, c, run)))
        {
            refusal = "cell_claimed";
        }
        if (refusal != null && refusal != Unplaceable)
        {
            state.Skip(kind, refusal, now);
        }
        return refusal;
    }

    internal static Blueprint_Build Place(ColonyMindComponent state, ThingDef def, ThingDef stuff, IntVec3 cell, Rot4 rot, string kind, int actor, int now,
        CapacityExecution run = null, IReadOnlyList<IntVec3> accessGates = null)
    {
        if (Check(state, def, stuff, cell, rot, kind, now, null, run, accessGates) != null)
        {
            return null;
        }
        Map map = state.map;
        GenSpawn.WipeExistingThings(cell, rot, def.blueprintDef, map, DestroyMode.Deconstruct);
        Blueprint_Build blueprint = GenConstruct.PlaceBlueprintForBuild(def, cell, map, rot, Faction.OfPlayer, stuff);
        state.Record(kind, def, stuff, cell, rot, now, -1, actor);
        if (run != null)
        {
            Claim(map, run, def, cell, rot);
            run.Bind(blueprint.thingIDNumber);
            run.Construction = blueprint.thingIDNumber;
        }
        return blueprint;
    }

    internal static Blueprint_Build Restuff(ColonyMindComponent state, Blueprint_Build blueprint, ThingDef stuff, string kind, int actor, int now)
    {
        if (blueprint == null || !blueprint.Spawned || blueprint.def.entityDefToBuild is not ThingDef def || stuff == blueprint.stuffToUse)
        {
            return null;
        }
        IntVec3 cell = blueprint.Position;
        Rot4 rot = blueprint.Rotation;
        if (Check(state, def, stuff, cell, rot, kind, now, blueprint) != null)
        {
            return null;
        }
        blueprint.Destroy(DestroyMode.Cancel);
        return Place(state, def, stuff, cell, rot, kind, actor, now);
    }

    internal static Blueprint_Install Install(ColonyMindComponent state, MinifiedThing packed, IntVec3 cell, Rot4 rot, string kind, int actor, int now,
        CapacityExecution run = null)
    {
        ThingDef def = packed.InnerThing.def;
        if (Check(state, def, null, cell, rot, kind, now, packed, run) != null)
        {
            return null;
        }
        Blueprint_Install blueprint = GenConstruct.PlaceBlueprintForInstall(packed, cell, state.map, rot, Faction.OfPlayer);
        state.Record(kind, def, packed.InnerThing.Stuff, cell, rot, now, -1, actor);
        if (run != null)
        {
            Claim(state.map, run, def, cell, rot);
            run.Bind(packed.thingIDNumber);
            run.Bind(blueprint.thingIDNumber);
        }
        return blueprint;
    }

    internal static Thing Spawn(ColonyMindComponent state, ThingDef def, IntVec3 cell, Rot4 rot, string kind, int actor, int now, CapacityExecution run = null)
    {
        if (def.GetStatValueAbstract(StatDefOf.WorkToBuild) > 0f || !Placeable(state.map, def, cell, rot, null))
        {
            return null;
        }
        Thing thing = ThingMaker.MakeThing(def);
        thing.SetFactionDirect(Faction.OfPlayer);
        Thing spawned = GenSpawn.Spawn(thing, cell, state.map, rot);
        state.Record(kind, def, null, cell, rot, now, -1, actor);
        if (run != null)
        {
            Claim(state.map, run, def, cell, rot);
            run.Bind(spawned.thingIDNumber);
            run.Construction = spawned.thingIDNumber;
        }
        return spawned;
    }

    internal static IEnumerable<IntVec3> Footprint(Map map, ThingDef def, IntVec3 cell, Rot4 rot)
    {
        foreach (IntVec3 c in GenAdj.OccupiedRect(cell, rot, def.size))
        {
            yield return c;
        }
        if (def.hasInteractionCell)
        {
            yield return ThingUtility.InteractionCellWhenAt(def, cell, rot, map);
        }
    }

    private static void Claim(Map map, CapacityExecution run, ThingDef def, IntVec3 cell, Rot4 rot)
    {
        foreach (IntVec3 c in Footprint(map, def, cell, rot))
        {
            if (!run.Claimed.Any(k => k[0] == c.x && k[1] == c.z))
            {
                run.Claimed.Add(new[] { c.x, c.z });
            }
        }
    }

    internal static void Replaced(Map map, int previous, Thing created)
    {
        ColonyMindComponent state = ColonyMindComponent.For(map);
        if (state == null || created?.Spawned != true) return;
        var entry = CapacityPlanner.Active(state).FirstOrDefault(e => e.attempt.Capacity.Construction == previous);
        if (entry.attempt == null) return;
        CapacityExecution run = entry.attempt.Capacity;
        run.Resources.Remove(previous);
        run.Bind(created.thingIDNumber);
        run.Construction = created.thingIDNumber;
        if (created is Building_Storage storage) StorageCapacity.BindBuilt(state, run, storage);
        ColonyDecisions.Emit(state, entry.decision, Find.TickManager.TicksGame);
    }

    internal static bool Seals(Map map, CellRect rect, IntVec3 outside)
    {
        int budget = Math.Max(SealBudgetFloor, rect.Area * SealBudgetPerCell);
        var open = new HashSet<IntVec3>();
        bool Passable(IntVec3 cell) => cell.InBounds(map) && !rect.Contains(cell) && cell.Walkable(map)
            && !cell.GetThingList(map).Any(thing => thing is Blueprint or Frame && thing.def.entityDefToBuild is ThingDef { passability: Traversability.Impassable });
        var starts = new List<IntVec3> { outside };
        starts.AddRange(rect.ExpandedBy(1).EdgeCells.Where(Passable));
        foreach (IntVec3 start in starts)
        {
            if (open.Contains(start) || !Passable(start))
            {
                continue;
            }
            var seen = new HashSet<IntVec3> { start };
            var frontier = new Queue<IntVec3>();
            frontier.Enqueue(start);
            bool escaped = false;
            while (frontier.Count > 0 && !escaped)
            {
                IntVec3 cell = frontier.Dequeue();
                foreach (IntVec3 next in GenAdj.CardinalDirections.Select(d => cell + d))
                {
                    if (seen.Contains(next) || !Passable(next))
                    {
                        continue;
                    }
                    if (open.Contains(next) || seen.Count >= budget)
                    {
                        escaped = true;
                        break;
                    }
                    seen.Add(next);
                    frontier.Enqueue(next);
                }
            }
            if (!escaped)
            {
                return true;
            }
            open.UnionWith(seen);
        }
        return false;
    }

    internal static bool Blocked(Map map, IntVec3 cell)
    {
        if (!cell.InBounds(map) || !cell.Walkable(map))
        {
            return true;
        }
        List<Thing> things = cell.GetThingList(map);
        for (int i = 0; i < things.Count; i++)
        {
            if (things[i] is Blueprint or Frame && things[i].def.entityDefToBuild is ThingDef { passability: Traversability.Impassable })
            {
                return true;
            }
        }
        return false;
    }

    internal static bool KeepsReach(Map map, CellRect footprint, ICollection<IntVec3> extra = null,
        IReadOnlyList<IntVec3> accessGates = null)
    {
        bool Closed(IntVec3 cell) => footprint.Contains(cell) || (extra != null && extra.Contains(cell)) || Blocked(map, cell);
        var label = new Dictionary<IntVec3, int>();
        var parent = new List<int>();
        int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
        var frontier = new Queue<IntVec3>();
        foreach (IntVec3 cell in footprint.ExpandedBy(1).EdgeCells)
        {
            bool cardinal = footprint.Cells.Any(inside => inside.AdjacentToCardinal(cell));
            if (cardinal && !Closed(cell) && !label.ContainsKey(cell))
            {
                label[cell] = parent.Count;
                parent.Add(parent.Count);
                frontier.Enqueue(cell);
            }
        }
        int sets = parent.Count;
        int seen = 0;
        while (sets > 1 && frontier.Count > 0 && seen++ < ReachBudget)
        {
            IntVec3 cell = frontier.Dequeue();
            foreach (IntVec3 step in GenAdj.CardinalDirections)
            {
                IntVec3 next = cell + step;
                if (Closed(next))
                {
                    continue;
                }
                if (!label.TryGetValue(next, out int other))
                {
                    label[next] = label[cell];
                    frontier.Enqueue(next);
                    continue;
                }
                int a = Find(label[cell]);
                int b = Find(other);
                if (a != b)
                {
                    parent[a] = b;
                    sets--;
                }
            }
        }
        if (sets <= 1)
        {
            return true;
        }
        return frontier.Count > 0 && accessGates is { Count: > 0 } && ReachThroughGate(map, footprint, accessGates, Closed);
    }

    private static bool ReachThroughGate(Map map, CellRect footprint, IReadOnlyList<IntVec3> gates, Func<IntVec3, bool> closed)
    {
        Pawn walker = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(pawn => pawn.CanOpenDoors && !pawn.Downed);
        if (walker == null)
        {
            return false;
        }
        bool CannotPass(IntVec3 cell) => closed(cell) || cell.GetEdifice(map) is Building_Door door
            && (door.IsForbidden(Faction.OfPlayer) || !door.PawnCanOpen(walker));
        List<IntVec3> entries = footprint.ExpandedBy(1).EdgeCells.Where(cell =>
            !closed(cell) && footprint.Cells.Any(inside => inside.AdjacentToCardinal(cell))).ToList();
        int budget = GateWitnessBudget;
        foreach (IntVec3 gate in gates.Where(cell => cell.InBounds(map)
            && cell.GetEdifice(map) is Building_Door door && door.Faction == Faction.OfPlayer && !CannotPass(cell))
            .OrderBy(cell => cell.DistanceToSquared(footprint.CenterCell)))
        {
            if (entries.All(entry => !CannotPass(entry) && GuidedReach(entry, gate, CannotPass, ref budget)))
            {
                return true;
            }
            if (budget <= 0)
            {
                break;
            }
        }
        return false;
    }

    private static bool GuidedReach(IntVec3 start, IntVec3 goal, Func<IntVec3, bool> closed, ref int budget)
    {
        int Distance(IntVec3 cell) => Math.Abs(cell.x - goal.x) + Math.Abs(cell.z - goal.z);
        var known = new HashSet<IntVec3> { start };
        var frontier = new PriorityQueue<IntVec3, int>();
        frontier.Enqueue(start, Distance(start));
        while (budget > 0 && frontier.TryDequeue(out IntVec3 cell, out _))
        {
            budget--;
            if (cell == goal)
            {
                return true;
            }
            foreach (IntVec3 step in GenAdj.CardinalDirections)
            {
                IntVec3 next = cell + step;
                if (known.Add(next) && !closed(next))
                {
                    frontier.Enqueue(next, Distance(next));
                }
            }
        }
        return false;
    }
}

[HarmonyPatch(typeof(Blueprint), nameof(Blueprint.TryReplaceWithSolidThing))]
internal static class CapacityBlueprintObservation
{
    private static void Postfix(Blueprint __instance, Thing createdThing, bool __result)
    {
        try { if (__result && createdThing?.Map != null) BuildService.Replaced(createdThing.Map, __instance.thingIDNumber, createdThing); }
        catch (Exception error) { Log.ErrorOnce($"{MindsMod.Tag} capacity blueprint observation failed: {error}", 0x61a03); }
    }
}

[HarmonyPatch(typeof(Frame), nameof(Frame.CompleteConstruction))]
internal static class CapacityConstructionObservation
{
    private static void Prefix(Frame __instance, out (Map map, IntVec3 cell) __state) => __state = (__instance.Map, __instance.Position);
    private static void Postfix(Frame __instance, (Map map, IntVec3 cell) __state)
    {
        if (!__instance.Destroyed || __state.map == null) return;
        try
        {
            Building built = __state.cell.GetThingList(__state.map).OfType<Building>().FirstOrDefault(b => b.def == __instance.def.entityDefToBuild);
            if (built != null) BuildService.Replaced(__state.map, __instance.thingIDNumber, built);
        }
        catch (Exception error) { Log.ErrorOnce($"{MindsMod.Tag} capacity construction observation failed: {error}", 0x61a04); }
    }
}
