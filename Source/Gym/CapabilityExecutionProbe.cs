using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using WaylithMinds.Colony;

namespace WaylithMinds.Gym;

internal static class CapabilityExecutionProbe
{
    private static Map isolated;
    private static readonly List<Thing> created = new();
    private static Pawn actor;
    private static Pawn other;
    private static IntVec3 center;
    private static string scenario;
    private static Thing workItem;
    private static readonly List<int> threats = new();
    internal static bool Isolated(Map map) => GymBoot.Active && isolated == map;
    internal static bool WorkEnabled { get; private set; }

    internal static Dictionary<string, object> Run(Map map, JsonObject args)
    {
        string name = args["case"].GetValue<string>();
        string action = args["action"]?.GetValue<string>() ?? "setup";
        ColonyMindComponent state = ColonyMindComponent.For(map);
        if (action == "resume")
        {
            if (!ReferenceEquals(isolated, map)) created.Clear();
            isolated = map;
            actor = map.mapPawns.FreeColonists.First(p => p.thingIDNumber == args["actor"].GetValue<int>());
            center = args["center"] is JsonArray savedCenter && savedCenter.Count == 2
                ? new IntVec3(savedCenter[0].GetValue<int>(), 0, savedCenter[1].GetValue<int>()) : actor.Position;
            if (!center.InBounds(map)) throw new ArgumentException("probe center outside map");
            scenario = name;
            WorkEnabled = name.StartsWith("work_", StringComparison.Ordinal);
            WorkEnabled |= name == "capacity_base";
        }
        else if (action == "setup") Setup(map, state, name);
        else if (action == "interrupt")
        {
            actor.jobs.EndCurrentJob(JobCondition.InterruptForced);
            actor.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Wait, 10000));
        }
        else if (action == "remove_target")
        {
            var entry = CapabilityPlanner.Active(state).First();
            Thing target = CapabilityPlanner.FindThing(map, entry.attempt.Execution.Product ?? entry.attempt.Execution.Proposal.Target);
            target?.Destroy();
        }
        else if (action == "unblock")
        {
            foreach (Thing thing in created.Where(t => !t.Destroyed && t is Apparel)) thing.SetForbidden(false, false);
        }
        else if (action == "disable") MindsMod.Settings.colonyPlanner = false;
        else if (action == "warm_up") actor.Position.GetRoom(map).Temperature = actor.GetStatValue(StatDefOf.ComfyTemperatureMax) - 2.5f;
        else if (action == "override_work") actor.workSettings.SetPriority(WorkTypeDefOf.Hauling, 2);
        else if (action == "queue_order")
        {
            Job queued = JobMaker.MakeJob(JobDefOf.Wait, 10000);
            queued.playerForced = true;
            actor.jobs.jobQueue.EnqueueLast(queued, JobTag.Misc);
        }
        else if (action == "leave_map")
        {
            actor.jobs.EndCurrentJob(JobCondition.InterruptForced);
            actor.DeSpawn();
            Find.WorldPawns.PassToWorld(actor, PawnDiscardDecideMode.KeepForever);
        }
        else if (action == "enable") MindsMod.Settings.colonyPlanner = true;
        else if (action == "release")
        {
            actor.drafter.Drafted = false;
            actor.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Wait, 1000));
        }
        else if (action == "distant_threat") SpawnDistantThreat(map);
        else if (action == "reheat") { Room room = actor.Position.GetRoom(map); if (room != null) room.Temperature = actor.GetStatValue(StatDefOf.ComfyTemperatureMax) + 10f; }
        else if (action != "sample") throw new ArgumentException("unknown execution probe action");
        var observations = map.mapPawns.FreeColonists.Where(p => p == actor || p == other).Select(p => new
        {
            actor = p.thingIDNumber, observation = CapabilityPlanner.Observe(p),
            job = p.CurJobDef?.defName, bed = p.CurrentBed()?.thingIDNumber,
            worn = p.apparel.WornApparel.Select(a => a.thingIDNumber).ToList(),
        }).ToList();
        return new()
        {
            ["case"] = scenario, ["tick"] = Find.TickManager.TicksGame, ["actor"] = actor.thingIDNumber,
            ["center"] = new[] { center.x, center.z },
            ["other"] = other?.thingIDNumber, ["observations"] = observations,
            ["job_id"] = actor.CurJob?.loadID,
            ["queued_jobs"] = actor.jobs.jobQueue.Select(q => q.job.loadID).ToArray(),
            ["journal"] = JsonNode.Parse(state.journal.Serialize()),
            ["needs"] = JsonSerializer.SerializeToNode(state.needObservations, ColonyDecisionContract.Json),
            ["needs_dropped"] = state.needObservationDropped,
            ["threat"] = ThreatReport(map),
            ["skips"] = state.skips.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value),
            ["last_skip"] = state.lastSkip, ["last_skip_tick"] = state.lastSkipTick,
            ["work_assignments"] = JsonSerializer.SerializeToNode(state.workAssignments, ColonyDecisionContract.Json),
            ["work_priorities"] = new { hauling = actor.workSettings.GetPriority(WorkTypeDefOf.Hauling), cleaning = actor.workSettings.GetPriority(WorkTypeDefOf.Cleaning) },
            ["work_priorities_all"] = DefDatabase<WorkTypeDef>.AllDefsListForReading.ToDictionary(d => d.defName, d => actor.workSettings.GetPriority(d)),
            ["work_stored"] = (workItem ?? CapabilityPlanner.FindThing(map, state.workAssignments.FirstOrDefault(w => w.Actor == actor.thingIDNumber)?.Target)) is Thing stock
                && stock.Spawned && stock.Position.GetZone(map)?.label == "Minds work probe",
            ["filth_remaining"] = CellRect.CenteredOn(center, 4).Cells.Where(c => c.InBounds(map)).Sum(c => c.GetThingList(map).OfType<Filth>().Count()),
            ["sown_plants"] = CellRect.CenteredOn(center, 4).Cells.Where(c => c.InBounds(map)).Sum(c => c.GetThingList(map).OfType<Plant>().Count(p => p.sown)),
            ["bills"] = map.listerBuildings.allBuildingsColonist.OfType<IBillGiver>().Sum(g => g.BillStack?.Count ?? 0),
            ["bill_records"] = map.listerBuildings.allBuildingsColonist.OfType<IBillGiver>().SelectMany(g => g.BillStack.Bills)
                .OfType<Bill_Production>().Select(b => new { id = b.GetUniqueLoadID(), pawn = b.PawnRestriction?.thingIDNumber,
                    suspended = b.suspended, repeat = b.repeatMode.defName, count = b.repeatCount,
                    ingredients = b.ingredientFilter.AllowedThingDefs.Select(d => d.defName).ToList() }).ToList(),
            ["blueprints"] = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Count,
            ["fixtures"] = created.Where(t => t is Apparel && !t.Destroyed).Select(t => new { id = t.thingIDNumber, def = t.def.defName, spawned = t.Spawned }).ToList(),
            ["fixture_discovery"] = name == "cold_heldout" ? JsonSerializer.SerializeToNode(CapabilityDiscovery.Query(actor,
                DefDatabase<ThingDef>.GetNamed("MindsExecutionUnseenGarment"), StatDefOf.Insulation_Cold), ColonyDecisionContract.Json) : null,
        };
    }

    private static void SpawnDistantThreat(Map map)
    {
        IntVec3 site = FarCell(map, center);
        Faction faction = Find.FactionManager.RandomEnemyFaction(allowHidden: false, allowDefeated: false, allowNonHumanlike: false)
            ?? throw new InvalidOperationException("no humanlike faction is hostile to the player");
        PawnKindDef kind = DefDatabase<PawnKindDef>.AllDefsListForReading
            .Where(k => k.race?.race?.Humanlike == true && k.combatPower > 0f && k.defaultFactionDef != null
                && Find.FactionManager.FirstFactionOfDef(k.defaultFactionDef)?.HostileTo(Faction.OfPlayer) == true)
            .OrderBy(k => k.combatPower).ThenBy(k => k.defName, StringComparer.Ordinal).First();
        Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction, forceGenerateNewPawn: true));
        GenSpawn.Spawn(pawn, site, map);
        created.Add(pawn);
        foreach (IntVec3 cell in GenAdj.CellsAdjacent8Way(new TargetInfo(site, map)).Where(c => c.InBounds(map)
            && c.GetEdifice(map) == null && !c.GetThingList(map).Any(t => t is Pawn)))
        {
            Thing wall = ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.WoodLog);
            GenSpawn.Spawn(wall, cell, map);
            created.Add(wall);
        }
        map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
        LordMaker.MakeNewLord(faction, new LordJob_DefendPoint(site), map, new List<Pawn> { pawn });
        threats.Add(pawn.thingIDNumber);
    }

    private static IntVec3 FarCell(Map map, IntVec3 anchor)
    {
        IntVec3 best = IntVec3.Invalid;
        float bestDistance = -1f;
        for (int x = 1; x < map.Size.x - 1; x++)
        {
            for (int z = 1; z < map.Size.z - 1; z++)
            {
                var cell = new IntVec3(x, 0, z);
                if (!cell.Standable(map) || cell.Fogged(map) || cell.GetEdifice(map) != null || cell.GetThingList(map).Count > 0) continue;
                float distance = cell.DistanceToSquared(anchor);
                if (distance > bestDistance) { bestDistance = distance; best = cell; }
            }
        }
        if (!best.IsValid) throw new InvalidOperationException("no distant cell for the threat probe");
        return best;
    }

    private static Dictionary<string, object> ThreatReport(Map map) => new()
    {
        ["distant"] = threats.ToArray(),
        ["hostile_pawns"] = map.attackTargetsCache.TargetsHostileToColony.Count(t => t is Pawn hostile && !hostile.Dead && !hostile.Downed),
        ["danger"] = map.dangerWatcher.DangerRating.ToString(),
        ["close"] = map.mapPawns.FreeColonistsSpawned.Where(p => p.mindState?.anyCloseHostilesRecently == true).Select(p => p.thingIDNumber).ToArray(),
        ["gate"] = map.mapPawns.FreeColonistsSpawned.ToDictionary(p => p.thingIDNumber, p => ThreatGate.Blocker(p)),
    };

    private static void Setup(Map map, ColonyMindComponent state, string name)
    {
        if (!ReferenceEquals(isolated, map)) created.Clear();
        CapacityProbe.ResetIfOther(name);
        if (!new[] { "cold_stock", "cold_recipe", "cold_choice", "cold_blocked", "cold_competing", "rest_use", "rest_install", "rest_recipe", "wait", "cold_heldout", "priority", "heat_stock", "thermal_tradeoff", "thermal_relocate", "thermal_bed", "thermal_forecast", "work_haul", "work_clean", "work_sow", "work_protected", "work_empty", "capacity_base" }.Contains(name))
            throw new ArgumentException("unknown execution scenario");
        MindsMod.Settings.colonyPlanner = false;
        CapabilityPlanner.Tick(state, Find.TickManager.TicksGame);
        WorkOpportunities.Tick(state, Find.TickManager.TicksGame);
        MindsMod.Settings.colonyPlanner = true;
        MindsMod.Settings.narrativeEnabled = false;
        if (center.IsValid && CellRect.CenteredOn(center, 5).InBounds(map))
            foreach (IntVec3 cell in CellRect.CenteredOn(center, 5)) map.roofGrid.SetRoof(cell, null);
        foreach (DecisionAttempt attempt in state.journal?.Decisions.SelectMany(d => d.Attempts) ?? Enumerable.Empty<DecisionAttempt>())
        {
            Thing product = CapabilityPlanner.FindThing(map, attempt.Execution?.Product);
            if (product?.Destroyed == false) product.Destroy();
            Thing installed = CapabilityPlanner.FindThing(map, attempt.Execution?.Installed);
            if (installed?.Destroyed == false) installed.Destroy();
        }
        foreach (Thing thing in created.Where(t => !t.Destroyed)) thing.Destroy();
        created.Clear();
        threats.Clear();
        isolated = map;
        scenario = name;
        state.journal = new DecisionJournal();
        state.needObservations.Clear();
        state.needObservationDropped = 0;
        state.workAssignments.Clear();
        WorkEnabled = name.StartsWith("work_", StringComparison.Ordinal) || name == "capacity_base";
        workItem = null;
        foreach (Zone zone in map.zoneManager.AllZones.Where(z => z.label == "Minds work probe").ToList()) map.zoneManager.DeregisterZone(zone);
        actor = map.mapPawns.FreeColonists.First(p => !p.Downed && !p.WorkTypeIsDisabled(WorkTypeDefOf.Construction)
            && !p.WorkTypeIsDisabled(WorkTypeDefOf.Crafting)
            && (name != "work_sow" || !p.WorkTypeIsDisabled(WorkTypeDefOf.Growing))
            && (name != "capacity_base" || !p.WorkTypeIsDisabled(WorkTypeDefOf.PlantCutting) && !p.WorkTypeIsDisabled(WorkTypeDefOf.Hauling)));
        other = map.mapPawns.FreeColonists.First(p => p != actor && !p.Downed);
        if (!center.IsValid || !CellRect.CenteredOn(center, 9).InBounds(map) || created.Count == 0) center = FindSite(map);
        CellRect room = CellRect.CenteredOn(center, 5);
        foreach (IntVec3 cell in room.Cells)
        {
            foreach (Thing thing in cell.GetThingList(map).Where(t => t is not Pawn && t.def.category != ThingCategory.Mote).ToList()) thing.Destroy();
            map.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
            map.snowGrid.SetDepth(cell, 0f);
            map.fogGrid.Unfog(cell);
            map.roofGrid.SetRoof(cell, null);
            map.areaManager.NoRoof[cell] = false;
            if (cell.x == room.minX || cell.x == room.maxX || cell.z == room.minZ || cell.z == room.maxZ)
                Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.WoodLog), cell);
        }
        foreach (IntVec3 cell in room.Cells) map.roofGrid.SetRoof(cell, RoofDefOf.RoofConstructed);
        foreach (Pawn pawn in map.mapPawns.FreeColonists.ToList())
        {
            pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
            pawn.drafter.Drafted = pawn != actor;
            pawn.ownership.UnclaimBed();
            pawn.needs.food.CurLevel = 1f;
            pawn.needs.rest.CurLevel = 1f;
            if (pawn != actor)
            {
                pawn.Position = GenRadial.RadialCellsAround(center + new IntVec3(8, 0, 0), 5, true)
                    .First(c => c.InBounds(map) && c.Standable(map) && !c.Fogged(map) && !c.GetThingList(map).Any(t => t is Pawn));
                pawn.Notify_Teleported();
            }
        }
        actor.Position = center;
        actor.Notify_Teleported();
        actor.apparel.DestroyAll();
        for (int hour = 0; hour < GenDate.HoursPerDay; hour++) actor.timetable.SetAssignment(hour, TimeAssignmentDefOf.Anything);
        foreach (SkillRecord skill in actor.skills.skills) skill.Level = 20;
        foreach (WorkTypeDef work in DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(w => !actor.WorkTypeIsDisabled(w))) actor.workSettings.SetPriority(work, 2);
        actor.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Wait, 1000));
        bool cold = name.StartsWith("cold", StringComparison.Ordinal) || name == "priority";
        if (!cold)
        {
            actor.needs.rest.CurLevel = name == "wait" || WorkEnabled || name.StartsWith("heat", StringComparison.Ordinal) || name.StartsWith("thermal", StringComparison.Ordinal) ? 1f : 0.4f;
            actor.apparel.Wear((Apparel)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Apparel_Parka"), ThingDefOf.Cloth));
        }
        map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
        center.GetRoom(map).Temperature = cold ? -15f : 22f;
        ThingDef garment = DefDatabase<ThingDef>.GetNamed("Apparel_Parka");
        foreach (ThingDef probe in DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.defName.StartsWith("MindsSummerGarment_", StringComparison.Ordinal)))
            actor.outfits.CurrentApparelPolicy.filter.SetAllow(probe, false);
        ThingDef priorProbe = DefDatabase<ThingDef>.GetNamedSilentFail("MindsExecutionUnseenGarment");
        if (priorProbe != null && name != "cold_heldout") actor.outfits.CurrentApparelPolicy.filter.SetAllow(priorProbe, false);
        if (name == "cold_heldout")
        {
            garment = CapabilityProbe.Clone(garment, "MindsExecutionUnseenGarment");
            actor.outfits.CurrentApparelPolicy.filter.SetAllow(garment, true);
        }
        if (name is "cold_stock" or "cold_choice" or "cold_blocked" or "cold_competing" or "cold_heldout" or "priority")
        {
            Thing apparel = Spawn(ThingMaker.MakeThing(garment, ThingDefOf.Cloth), center + new IntVec3(3, 0, 0));
            apparel.SetForbidden(name == "cold_blocked", false);
        }
        if (name == "cold_competing")
        {
            other.drafter.Drafted = false;
            other.Position = center + new IntVec3(0, 0, 2);
            other.Notify_Teleported();
            other.apparel.DestroyAll();
            other.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Wait, 1000));
        }
        if (name is "rest_use" or "wait" or "priority" || WorkEnabled || name == "heat_stock" || name == "thermal_relocate" || name == "thermal_bed" || name == "thermal_forecast")
        {
            Building_Bed bed = (Building_Bed)Spawn(ThingMaker.MakeThing(ThingDefOf.Bed, ThingDefOf.WoodLog), center + new IntVec3(-3, 0, 0));
            if (name == "wait" || WorkEnabled || name == "heat_stock" || name == "thermal_relocate" || name == "thermal_forecast") actor.ownership.ClaimBedIfNonMedical(bed);
            if (name == "priority") actor.needs.rest.CurLevel = 0.4f;
        }
        if (name == "thermal_bed")
        {
            foreach (Building_Bed previousBed in created.OfType<Building_Bed>().ToList()) previousBed.Destroy();
            for (int z = center.z - 4; z <= center.z + 4; z++)
                Spawn(ThingMaker.MakeThing(z == center.z ? ThingDefOf.Door : ThingDefOf.Wall, ThingDefOf.WoodLog), new IntVec3(center.x + 1, 0, z));
            Building_Bed bed = (Building_Bed)Spawn(ThingMaker.MakeThing(ThingDefOf.Bed, ThingDefOf.WoodLog), center + new IntVec3(3, 0, 0));
            actor.Position = center + new IntVec3(-2, 0, 0);
            actor.Notify_Teleported();
            actor.needs.rest.CurLevel = 0.4f;
            if (actor.needs.joy != null) actor.needs.joy.CurLevel = 1f;
            actor.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Wait, 10000));
            map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
            actor.Position.GetRoom(map).Temperature = 22f;
            bed.Position.GetRoom(map).Temperature = 65f;
        }
        if (name == "rest_install")
        {
            Thing bed = ThingMaker.MakeThing(ThingDefOf.Bed, ThingDefOf.WoodLog);
            bed.SetFaction(Faction.OfPlayer);
            Spawn(bed.MakeMinified(), center + new IntVec3(3, 0, 0));
        }
        if (name is "cold_recipe" or "cold_choice" or "rest_recipe")
        {
            RecipeDef recipe;
            ThingDef bench;
            if (name is "cold_recipe" or "cold_choice")
            {
                recipe = CapabilityIndex.Recipes(garment).First();
                bench = CapabilityIndex.Users(recipe).First(d => d.MadeFromStuff && !d.comps.Any(c => c.compClass == typeof(CompPowerTrader)));
            }
            else
            {
                recipe = DefDatabase<RecipeDef>.GetNamedSilentFail("MindsExecutionBedRecipe");
                if (recipe == null)
                {
                    recipe = new RecipeDef
                    {
                        defName = "MindsExecutionBedRecipe", label = "rest furniture probe", workAmount = 1500,
                        workSkill = SkillDefOf.Crafting, products = new() { new(ThingDefOf.Bed, 1) },
                        ingredients = new(), recipeUsers = new() { DefDatabase<ThingDef>.GetNamed("HandTailoringBench") },
                        fixedIngredientFilter = new(), defaultIngredientFilter = new(),
                    };
                    recipe.fixedIngredientFilter.SetAllow(ThingDefOf.WoodLog, true);
                    recipe.defaultIngredientFilter.SetAllow(ThingDefOf.WoodLog, true);
                    var ingredient = new IngredientCount { filter = recipe.fixedIngredientFilter };
                    ingredient.SetBaseCount(8);
                    recipe.ingredients.Add(ingredient);
                    CapabilityProbe.Register(recipe);
                }
                bench = recipe.recipeUsers[0];
            }
            Spawn(ThingMaker.MakeThing(bench, bench.MadeFromStuff ? ThingDefOf.WoodLog : null), center + new IntVec3(-3, 0, -3));
            Thing supply = ThingMaker.MakeThing(name is "cold_recipe" or "cold_choice" ? ThingDefOf.Cloth : ThingDefOf.WoodLog);
            supply.stackCount = name is "cold_recipe" or "cold_choice" ? 75 : 8;
            Spawn(supply, center + new IntVec3(3, 0, 0));
        }
        if (name is "heat_stock" or "thermal_tradeoff" or "thermal_forecast")
        {
            ThingDef summer = CapabilityProbe.Clone(garment, "MindsSummerGarment_" + name);
            summer.statBases = summer.statBases.Where(s => s.stat != StatDefOf.Insulation_Heat && s.stat != StatDefOf.Insulation_Cold).ToList();
            summer.statBases.Add(new StatModifier { stat = StatDefOf.Insulation_Heat, value = 50f });
            summer.statBases.Add(new StatModifier { stat = StatDefOf.Insulation_Cold, value = 0f });
            actor.outfits.CurrentApparelPolicy.filter.SetAllow(summer, true);
            Apparel item = (Apparel)ThingMaker.MakeThing(summer, ThingDefOf.Cloth);
            if (name is "heat_stock" or "thermal_forecast") Spawn(item, center + new IntVec3(3, 0, 0));
            else
            {
                actor.apparel.DestroyAll();
                actor.apparel.Wear(item);
                Spawn(ThingMaker.MakeThing(garment, ThingDefOf.Cloth), center + new IntVec3(3, 0, 0));
            }
        }
        if (name == "thermal_relocate")
        {
            IntVec3 cell = center + new IntVec3(5, 0, 0);
            cell.GetEdifice(map).Destroy();
            Spawn(ThingMaker.MakeThing(ThingDefOf.Door, ThingDefOf.WoodLog), cell);
        }
        if (WorkEnabled)
        {
            if (actor.needs.joy != null) actor.needs.joy.CurLevel = 1f;
            foreach (IntVec3 cell in CellRect.CenteredOn(center, 4)) map.areaManager.Home[cell] = true;
            foreach (WorkTypeDef type in DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(t => !actor.WorkTypeIsDisabled(t))) actor.workSettings.SetPriority(type, 0);
            var mind = WaylithMinds.Narrative.NarrativeComponent.Instance.MindOf(actor, true);
            mind.baselineTaken = true;
            mind.workDefaults = true;
            foreach (WorkTypeDef type in DefDatabase<WorkTypeDef>.AllDefsListForReading)
            { mind.workBaseline[type.defName] = 0; mind.ownedWork[type.defName] = 0; }
            if (name == "work_protected") mind.ownedWork[WorkTypeDefOf.Hauling.defName] = 2;
            if (name != "work_empty" && name != "work_clean" && name != "work_sow" && name != "capacity_base")
            {
                var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager) { label = "Minds work probe" };
                map.zoneManager.RegisterZone(zone);
                zone.AddCell(center + new IntVec3(-2, 0, 2));
                workItem = ThingMaker.MakeThing(ThingDefOf.WoodLog);
                workItem.stackCount = 10;
                Spawn(workItem, center + new IntVec3(3, 0, 0));
            }
            if (name == "work_clean")
            {
                map.terrainGrid.SetTerrain(center + new IntVec3(3, 0, 0), DefDatabase<TerrainDef>.GetNamed("WoodPlankFloor"));
                FilthMaker.TryMakeFilth(center + new IntVec3(3, 0, 0), map, ThingDefOf.Filth_Dirt, 3);
            }
            if (name == "work_sow")
            {
                IntVec3 cell = center + new IntVec3(3, 0, 0);
                map.roofGrid.SetRoof(cell, null);
                map.areaManager.NoRoof[cell] = true;
                var growing = new Zone_Growing(map.zoneManager) { label = "Minds work probe" };
                map.zoneManager.RegisterZone(growing);
                growing.AddCell(cell);
                growing.SetPlantDefToGrow(DefDatabase<ThingDef>.GetNamed("Plant_Rice"));
            }
        }
        map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
        if (name != "thermal_bed") center.GetRoom(map).Temperature = name == "heat_stock" || name.StartsWith("thermal", StringComparison.Ordinal) ? 65f : cold ? -15f : 22f;
        if (name == "thermal_forecast") actor.Position.GetRoom(map).Temperature = actor.GetStatValue(StatDefOf.ComfyTemperatureMax) - 5f;
    }

    private static Thing Spawn(Thing thing, IntVec3 cell)
    {
        if (thing.def.CanHaveFaction) thing.SetFaction(Faction.OfPlayer);
        GenSpawn.Spawn(thing, cell, isolated, Rot4.North);
        thing.SetForbidden(false, false);
        created.Add(thing);
        return thing;
    }

    private static IntVec3 FindSite(Map map)
    {
        return GenRadial.RadialCellsAround(map.Center, 35, true).First(c => CellRect.CenteredOn(c, 9).InBounds(map) && !c.Fogged(map));
    }
}
