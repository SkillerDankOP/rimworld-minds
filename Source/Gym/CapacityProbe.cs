using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Colony;

namespace WaylithMinds.Gym;

internal static class CapacityProbe
{
    internal static bool Enabled { get; private set; }
    private static string scenario;
    private static int actor;
    private static IntVec3 center;
    private static readonly List<int> sources = new();
    private static readonly HashSet<string> sourceDefs = new();
    private static int originalZone;
    private static string originalBinding;
    internal static bool NativeWorkReady(ColonyMindComponent state) => scenario is "capacity_existing" or "capacity_merge" or "capacity_policy" or "capacity_no_workers"
        || (state.journal?.Decisions ?? new()).Any(d => d.Attempts.Any(a => a.Capacity?.HasIssued == true));
    internal static void ResetIfOther(string name) { if (name != "capacity_base") Enabled = false; }

    internal static Dictionary<string, object> Run(Map map, JsonObject args)
    {
        string name = args["case"].GetValue<string>();
        string action = args["action"]?.GetValue<string>() ?? "setup";
        ColonyMindComponent state = ColonyMindComponent.For(map);
        Dictionary<string, object> result;
        if (action == "setup")
        {
            foreach (Pawn pawn in map.mapPawns.FreeColonists)
            {
                pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, startNewJob: false);
                pawn.jobs.ClearQueuedJobs();
                pawn.carryTracker.CarriedThing?.Destroy();
                pawn.inventory?.innerContainer.ClearAndDestroyContents();
            }
            if (scenario != null)
                foreach (Zone zone in map.zoneManager.AllZones.Where(z => z.Cells.Any(c => CellRect.CenteredOn(center, 5).Contains(c))).ToList()) map.zoneManager.DeregisterZone(zone);
            Enabled = false;
            result = CapabilityExecutionProbe.Run(map, new() { ["case"] = "capacity_base" });
            actor = (int)result["actor"];
            int[] cell = (int[])result["center"];
            center = new(cell[0], 0, cell[1]);
            foreach (IntVec3 location in CellRect.CenteredOn(center, 4))
                foreach (Thing item in location.GetThingList(map).Where(t => t.def.category == ThingCategory.Item).ToList()) item.Destroy();
            scenario = name;
            state.speakerId = actor;
            state.capacityState = new();
            state.needObservations.Clear();
            state.needObservationDropped = 0;
            state.workAssignments.Clear();
            sources.Clear();
            sourceDefs.Clear();
            originalZone = -1;
            originalBinding = null;
            Setup(map, state, name);
            Enabled = true;
        }
        else if (action == "resume")
        {
            result = CapabilityExecutionProbe.Run(map, new() { ["case"] = "capacity_base", ["action"] = "resume", ["actor"] = args["actor"]!.DeepClone(), ["center"] = args["center"]!.DeepClone() });
            actor = args["actor"].GetValue<int>();
            center = new(args["center"][0].GetValue<int>(), 0, args["center"][1].GetValue<int>());
            scenario = name;
            sources.Clear();
            sources.AddRange(args["sources"].AsArray().Select(n => n.GetValue<int>()));
            sourceDefs.Clear();
            foreach (JsonNode def in args["source_defs"].AsArray()) sourceDefs.Add(def.GetValue<string>());
            originalZone = args["original_zone"].GetValue<int>();
            originalBinding = args["original_binding"]?.GetValue<string>();
            Enabled = true;
        }
        else
        {
            if (action == "edit")
            {
                var run = CapacityPlanner.Active(state).First(e => e.attempt.Capacity.Proposal.Domain == "storage").attempt.Capacity;
                if (run.Destination >= 0) StorageCapacity.Destination(map, run.DestinationKind, run.Destination).GetStoreSettings().Priority = StoragePriority.Critical;
                else CapabilityPlanner.FindThing(map, run.Construction)?.Destroy(DestroyMode.Cancel);
            }
            else if (action == "remove_sources")
                foreach (int id in sources.Concat(CapacityPlanner.Active(state).Where(e => e.attempt.Capacity.Proposal.Domain == "storage")
                    .SelectMany(e => e.attempt.Capacity.Proposal.Targets.Select(t => t.Thing))).Distinct().ToList())
                    CapabilityPlanner.FindThing(map, id)?.Destroy();
            else if (action != "sample" && action != "query") throw new ArgumentException("unknown capacity probe action");
            result = CapabilityExecutionProbe.Run(map, new() { ["case"] = "capacity_base", ["action"] = "sample" });
        }
        result["case"] = scenario;
        result["capacity"] = JsonSerializer.SerializeToNode(state.capacityState, ColonyDecisionContract.Json);
        CapacityObservation observed = new StorageCapacity().Observe(state, Find.TickManager.TicksGame);
        result["storage"] = JsonSerializer.SerializeToNode(observed, ColonyDecisionContract.Json);
        if (action == "query" && observed.Deficit > 0)
            result["offers"] = JsonSerializer.SerializeToNode(new StorageCapacity().Propose(state, map.mapPawns.FreeColonists.First(p => p.thingIDNumber == actor), observed), ColonyDecisionContract.Json);
        result["sources"] = sources.ToArray();
        result["source_defs"] = sourceDefs.ToArray();
        result["original_zone"] = originalZone;
        result["original_binding"] = originalBinding;
        IHaulDestination original = StorageCapacity.Destination(map, "zone", originalZone);
        result["original_current_binding"] = original == null ? null : StorageCapacity.Binding(original);
        result["source_stored"] = sources.Count(id => CapabilityPlanner.FindThing(map, id) is Thing t && StoreUtility.IsInValidStorage(t));
        result["source_unstored_units"] = sources.Select(id => CapabilityPlanner.FindThing(map, id)).Where(t => t != null && !StoreUtility.IsInValidStorage(t)).Sum(t => t.stackCount);
        result["native_stored_units"] = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).Where(t => t.Spawned && sourceDefs.Contains(t.def.defName) && StoreUtility.IsInValidStorage(t)).Sum(t => t.stackCount);
        result["storage_buildings"] = map.listerBuildings.allBuildingsColonist.OfType<Building_Storage>().Select(b => new { id = b.thingIDNumber, def = b.def.defName }).ToArray();
        result["zones"] = map.zoneManager.AllZones.OfType<Zone_Stockpile>().Select(z => new { id = z.ID, cells = z.Cells.Select(c => new[] { c.x, c.z }).ToArray(), binding = StorageCapacity.Binding(z) }).ToArray();
        result["zone_contents"] = map.zoneManager.AllZones.OfType<Zone_Stockpile>().Select(z => new { id = z.ID,
            cells = z.Cells.Select(c => new { cell = new[] { c.x, c.z }, things = c.GetThingList(map).Select(t => new { id = t.thingIDNumber, def = t.def.defName, count = t.stackCount }).ToArray() }).ToArray() }).ToArray();
        return result;
    }

    private static void Setup(Map map, ColonyMindComponent state, string name)
    {
        string[] allowed = { "capacity_new", "capacity_full", "capacity_existing", "capacity_merge", "capacity_policy", "capacity_expand", "capacity_configure",
            "capacity_dense", "capacity_heldout", "capacity_gather", "capacity_blocked", "capacity_edit", "capacity_interruption", "capacity_reload", "capacity_consumed", "capacity_no_workers" };
        if (!allowed.Contains(name)) throw new ArgumentException("unknown capacity scenario");
        foreach (Pawn pawn in map.mapPawns.FreeColonists)
        {
            Job holding = JobMaker.MakeJob(JobDefOf.Wait, CapacityContract.Current.TimeoutTicks);
            holding.playerForced = pawn.thingIDNumber != actor;
            pawn.jobs.StartJob(holding);
        }
        foreach (Pawn pawn in map.mapPawns.FreeColonists.Where(p => p.thingIDNumber != actor))
        {
            pawn.Position = center + new IntVec3(-3, 0, -3);
            pawn.Notify_Teleported();
            pawn.apparel.DestroyAll();
            pawn.apparel.Wear((Apparel)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Apparel_Parka"), ThingDefOf.Cloth));
            foreach (WorkTypeDef type in DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(t => !pawn.WorkTypeIsDisabled(t)))
            {
                pawn.workSettings.SetPriority(type, 0);
                WaylithMinds.Narrative.NarrativeComponent.Instance.MindOf(pawn, true).ownedWork[type.defName] = 2;
            }
        }
        ThingDef previous = DefDatabase<ThingDef>.GetNamedSilentFail("MindsUnseenCapacityFixture");
        if (previous != null) previous.researchPrerequisites = DefDatabase<ResearchProjectDef>.AllDefsListForReading.Where(r => !r.IsFinished).Take(1).ToList();
        bool dense = name is "capacity_dense" or "capacity_heldout" or "capacity_gather" or "capacity_interruption" or "capacity_reload";
        bool owned = dense || name is "capacity_expand" or "capacity_configure";
        Zone_Stockpile zone = null;
        if (name != "capacity_new" && name != "capacity_consumed" && name != "capacity_edit" && name != "capacity_blocked")
        {
            zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager) { label = "Minds work probe" };
            map.zoneManager.RegisterZone(zone);
            zone.settings.filter.SetDisallowAll();
            zone.settings.filter.SetAllow(ThingDefOf.Steel, true);
            if (name != "capacity_policy" && name != "capacity_configure") zone.settings.filter.SetAllow(ThingDefOf.WoodLog, true);
            if (dense) zone.settings.filter.SetAllow(ThingDefOf.Cloth, true);
            zone.AddCell(center + new IntVec3(-2, 0, 1));
            if (dense) zone.AddCell(center + new IntVec3(-1, 0, 1));
            if (name is "capacity_full" or "capacity_expand") Spawn(ThingDefOf.Steel, center + new IntVec3(-2, 0, 1), 75);
            if (name == "capacity_merge") Spawn(ThingDefOf.WoodLog, center + new IntVec3(-2, 0, 1), 25);
            originalZone = zone.ID;
            originalBinding = StorageCapacity.Binding(zone);
            if (owned) state.capacityState.Owned.Add(new() { Kind = "zone", Id = zone.ID, Binding = originalBinding });
        }
        int count = dense ? 6 : 1;
        for (int i = 0; i < count; i++)
        {
            Thing thing = Spawn(dense ? ThingDefOf.Cloth : ThingDefOf.WoodLog,
                center + new IntVec3(2 + i % 2, 0, -2 + i / 2), name == "capacity_merge" ? 25 : 75);
            sources.Add(thing.thingIDNumber);
            sourceDefs.Add(thing.def.defName);
        }
        if (dense || name == "capacity_blocked")
        {
            foreach (IntVec3 cell in CellRect.CenteredOn(center, 4)) map.areaManager.Home[cell] = false;
            foreach (int id in sources) map.areaManager.Home[CapabilityPlanner.FindThing(map, id).Position] = true;
            if (zone != null) foreach (IntVec3 cell in zone.Cells) map.areaManager.Home[cell] = true;
        }
        if (name == "capacity_blocked") foreach (int id in sources) CapabilityPlanner.FindThing(map, id)?.SetForbidden(true, false);
        if (name == "capacity_no_workers")
        {
            Pawn pawn = map.mapPawns.FreeColonists.First(p => p.thingIDNumber == actor);
            WaylithMinds.Narrative.NarrativeComponent.Instance.MindOf(pawn, true).ownedWork[WorkTypeDefOf.Hauling.defName] = 2;
        }
        if (dense)
        {
            foreach (Thing material in map.listerThings.ThingsOfDef(ThingDefOf.WoodLog).ToList()) material.SetForbidden(true, false);
            if (name == "capacity_gather")
            {
                ThingDef treeDef = DefDatabase<ThingDef>.AllDefsListForReading.First(d => d.plant?.IsTree == true && d.plant.harvestedThingDef == ThingDefOf.WoodLog && d.plant.harvestYield >= 30);
                Plant tree = (Plant)Spawn(treeDef, center + new IntVec3(1, 0, 2), 1);
                tree.Growth = 1f;
            }
            else Spawn(ThingDefOf.WoodLog, center + new IntVec3(0, 0, -3), 75);
        }
        if (name == "capacity_heldout")
        {
            ThingDef template = DefDatabase<ThingDef>.GetNamed("Shelf");
            ThingDef unseen = CapabilityProbe.Clone(template, "MindsUnseenCapacityFixture");
            unseen.researchPrerequisites = new();
            unseen.size = new IntVec2(1, 1);
            unseen.building = (BuildingProperties)HarmonyLib.AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(template.building, null);
            unseen.building.maxItemsInCell = 6;
            unseen.costList = new();
            unseen.costStuffCount = 1;
            unseen.statBases = template.statBases.Select(s => new StatModifier { stat = s.stat, value = s.stat == StatDefOf.WorkToBuild ? 200 : s.value }).ToList();
            unseen.blueprintDef = CapabilityProbe.Clone(template.blueprintDef, "MindsUnseenCapacityBlueprint");
            unseen.frameDef = CapabilityProbe.Clone(template.frameDef, "MindsUnseenCapacityFrame");
            unseen.blueprintDef.entityDefToBuild = unseen;
            unseen.frameDef.entityDefToBuild = unseen;
            unseen.blueprintDef.size = unseen.size;
            unseen.frameDef.size = unseen.size;
        }

        Thing Spawn(ThingDef def, IntVec3 cell, int amount)
        {
            Thing thing = ThingMaker.MakeThing(def);
            thing.stackCount = amount;
            return GenSpawn.Spawn(thing, cell, map);
        }
    }
}
