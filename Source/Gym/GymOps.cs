using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using WaylithMinds.Colony;
using WaylithMinds.Compat;
using WaylithMinds.Minds;
using WaylithMinds.Narrative;
using WaylithMinds.Storytelling;

namespace WaylithMinds.Gym;

internal static class GymOps
{
    internal sealed class PawnSpec
    {
        internal PawnKindDef Kind;
        internal List<(TraitDef def, int degree)> Traits;
        internal bool ReplaceTraits;
        internal ThingDef Weapon;
        internal XenotypeDef Xenotype;
        internal List<GeneDef> Genes;
    }

    private static long statsTicks;
    private static double statsWallMs;

    internal static void ResetStats()
    {
        statsTicks = GymServer.TicksStepped;
        statsWallMs = GymServer.StepWallMs;
        HookTimer.Reset();
    }

    internal static Dictionary<string, object> Run(string op, JsonObject args)
    {
        return op switch
        {
            "ping" => new Dictionary<string, object>(),
            "world_fingerprint" => WorldFingerprint.Current,
            "stats" => Stats(),
            "compat" => Compat(),
            "observe" => Observe(args),
            "spawn_pawn" => SpawnPawn(args),
            "spawn_item" => SpawnItem(args),
            "add_trait" => AddTrait(args),
            "remove_trait" => RemoveTrait(args),
            "add_precept" => AddPrecept(args),
            "spawn_raid" => SpawnRaid(args),
            "down_pawn" => DownPawn(args),
            "prison_probe" => PrisonProbe(),
            "arrest_probe" => ArrestProbe(args),
            "recruit_mode" => new Dictionary<string, object> { ["opened"] = PrisonPlan.Open(RequireMap()) },
            "join_probe" => JoinProbe(),
            "seed_probe" => SeedProbe(),
            "set_policy" => SetPolicy(args),
            "pawn_kinds" => PawnKinds(args),
            "colony_status" => ColonyStatus(),
            "colony_decisions" => ColonyDecisionsOp(),
            "planner_replay" => PlannerReplayOp(),
            "outcome_model" => OutcomeModelOp(args),
            "engagement_model" => GymEngagement.ModelOp(args),
            "engagements" => GymEngagement.RecordsOp(args),
            "engagement_pack" => GymEngagement.PackOp(args),
            "threat_response" => ThreatResponse.Report(RequireMap(), args["finish"]?.GetValue<bool>() ?? false),
            "sources" => SourcesOp(args),
            "capabilities" => CapabilitiesOp(args),
            "capacity_probe" => CapacityProbe.Run(RequireMap(), args),
            "acquisition_probe" => AcquisitionProbe.Run(RequireMap(), args),
            "acquire_plan" => AcquisitionProbe.Plan(RequireMap(), args),
            "capability_probe" => args["case"] != null ? CapabilityExecutionProbe.Run(RequireMap(), args) : CapabilityProbe.Run(RequireMap()),
            "room_audit" => RoomAuditOp(args),
            "shelter" => Shelter.Report(RequireMap(), OptionalStr(args, "def")),
            "delegate" => Delegate(args),
            "assign_role" => AssignRole(args),
            "episode" => Episode(args),
            "despawn" => Despawn(args),
            "save" => Save(args),
            "narrative" => Narrative(args),
            "talk_prompt" => TalkPrompt(args),
            "reflection_prompt" => ReflectionPromptOp(args),
            "llm" => LlmOp(args),
            "narrative_stats" => NarrativeStats(),
            "speak" => Speak(args),
            "reflect" => Reflect(args),
            "reflect_answer" => ReflectAnswer(args),
            "send_letter" => SendLetter(args),
            "release" => Release(args),
            "tale_event" => TaleEvent(args),
            "defs" => Defs(),
            "trait_axes" => TraitClassifier.Report(OptionalStr(args, "def")),
            "answer_schema" => AnswerFormat(OptionalStr(args, "kind") ?? LlmRequest.KindReflection),
            "patches" => WaylithMinds.Compat.PatchReport.Build(),
            "hand" => HandOp(args),
            "main_buttons" => MainButtonsOp(args),
            "gizmos" => GizmosOp(args),
            "ui_lock_probe" => UiLockProbe(args),
            "pacing" => PacingProbe.Op(args),
            "pointer" => GymPointer.Op(args),
            "scale_probe" => ScaleProbe(args),
            "room_plan" => RoomPlan(args),
            "site_metrics" => SitePlan.Report(RequireMap()),
            "site_camera" => SitePlan.Camera(RequireMap(), args["size"] == null ? 40f : args["size"].GetValue<float>()),
            "share_bed" => ShareBed(args),
            _ => throw new ArgumentException($"unknown op {op}"),
        };
    }

    private static Dictionary<string, object> Episode(JsonObject args)
    {
        Dictionary<string, object> result;
        try
        {
            result = GymEpisode.Step(args);
        }
        catch
        {
            Telemetry.Flush();
            throw;
        }
        if (result != null)
        {
            Telemetry.Flush();
        }
        return result;
    }

    private static Dictionary<string, object> MainButtonsOp(JsonObject args)
    {
        RequireMap();
        if (args["settings"]?.GetValue<bool>() == true)
        {
            foreach (Window window in Find.WindowStack.Windows.Where(w => w.layer == WindowLayer.Dialog).ToList())
            {
                window.Close(doCloseSound: false);
            }
            SpectatorPacing.AsPlayer(() =>
            {
                MindsMod.OpenPlayerControls();
                return true;
            });
        }
        List<Dictionary<string, object>> buttons = DefDatabase<MainButtonDef>.AllDefsListForReading.OrderBy(def => def.order).ThenBy(def => def.defName)
            .Select(def => new Dictionary<string, object>
            {
                ["def"] = def.defName,
                ["label"] = def.LabelCap.Resolve(),
                ["worker"] = def.workerClass.FullName,
                ["mod"] = def.modContentPack?.Name ?? "Core",
                ["state"] = PlayerControls.StateOf(def).ToString().ToLowerInvariant(),
                ["visible"] = def.Worker.Visible,
                ["button_visible"] = def.buttonVisible,
                ["hotkey"] = def.hotKey?.defName,
            }).ToList();
        return new Dictionary<string, object>
        {
            ["storyteller_mode"] = StorytellerMode.Active,
            ["buttons"] = buttons,
            ["visible"] = buttons.Count(b => (bool)b["visible"]),
            ["hidden_visible"] = buttons.Where(b => (string)b["state"] == "hidden" && (bool)b["visible"]).Select(b => b["def"]).ToList(),
            ["windows"] = Windows(),
        };
    }

    private static Dictionary<string, object> GizmosOp(JsonObject args)
    {
        Map map = RequireMap();
        Thing thing = GizmoThing(map, args);
        string tab = OptionalStr(args, "tab");
        string openedType = null;
        if (tab != null)
        {
            foreach (Window window in Find.WindowStack.Windows.Where(w => w.layer == WindowLayer.Dialog).ToList())
            {
                window.Close(doCloseSound: false);
            }
        }
        Find.Selector.ClearSelection();
        Find.Selector.Select(thing, playSound: false);
        if (tab == "ITab_Pawn_Gear" && thing is Pawn gearPawn && gearPawn.inventory != null && !gearPawn.inventory.innerContainer.Any())
        {
            Thing meal = ThingMaker.MakeThing(ThingDefOf.MealSimple);
            gearPawn.inventory.innerContainer.TryAdd(meal);
        }
        List<Dictionary<string, object>> gizmos = thing is ISelectable selectable ? Gizmos(selectable, thing) : new List<Dictionary<string, object>>();
        if (tab != null)
        {
            Type type = GenTypes.GetTypeInAnyAssembly(tab) ?? throw new ArgumentException($"no inspect tab type {tab}");
            InspectTabBase opened = InspectPaneUtility.OpenTab(type);
            if (opened == null || opened.GetType() != type)
            {
                ForceTab(thing, type);
                opened = InspectPaneUtility.OpenTab(type);
            }
            if (opened == null || opened.GetType() != type)
            {
                throw new InvalidOperationException($"{thing.def.defName} offers no {tab} tab");
            }
            if (MainButtonDefOf.Inspect.TabWindow is MainTabWindow_Inspect pane)
            {
                pane.OpenTabType = type;
            }
            PlayerControls.ForcedTab = opened;
            openedType = type.Name + "/" + ((Find.MainTabsRoot?.OpenTab?.TabWindow as MainTabWindow_Inspect)?.OpenTabType?.Name ?? "none");
        }
        return new Dictionary<string, object>
        {
            ["thing"] = new Dictionary<string, object>
            {
                ["id"] = thing.thingIDNumber,
                ["def"] = thing.def.defName,
                ["pos"] = new[] { thing.Position.x, thing.Position.z },
            },
            ["tab"] = tab,
            ["opened_tab"] = openedType,
            ["gizmos"] = gizmos,
            ["disabled"] = gizmos.Count(g => (bool)g["disabled"]),
            ["selections"] = Selections(map),
            ["windows"] = Windows(),
        };
    }

    private static List<Dictionary<string, object>> Gizmos(ISelectable selectable, Thing thing)
    {
        List<Gizmo> list = selectable.GetGizmos().ToList();
        foreach (Designator designator in Find.ReverseDesignatorDatabase.AllDesignators)
        {
            Command_Action reverse = designator.CreateReverseDesignationGizmo(thing);
            if (reverse != null)
            {
                list.Add(reverse);
            }
        }
        return list.Select(gizmo => new Dictionary<string, object>
        {
            ["type"] = gizmo.GetType().Name,
            ["label"] = gizmo is Command command ? command.Label : null,
            ["disabled"] = gizmo.Disabled || PlayerControls.LocksGizmo(gizmo),
            ["raw_disabled"] = gizmo.Disabled,
            ["designator"] = gizmo is Designator,
            ["action_target"] = (gizmo as Command_Action)?.action?.Target?.GetType().Name,
        }).ToList();
    }

    private static void ForceTab(Thing thing, Type type)
    {
        thing.def.inspectorTabsResolved ??= new List<InspectTabBase>();
        thing.def.inspectorTabsResolved.RemoveAll(tab => tab.GetType() != type && type.IsAssignableFrom(tab.GetType()));
        if (thing.def.inspectorTabsResolved.All(tab => tab.GetType() != type))
        {
            thing.def.inspectorTabsResolved.Insert(0, (InspectTabBase)Activator.CreateInstance(type));
        }
    }

    private static Thing GizmoThing(Map map, JsonObject args)
    {
        if (args["id"] != null)
        {
            int id = args["id"].GetValue<int>();
            return map.listerThings.AllThings.FirstOrDefault(t => t.thingIDNumber == id)
                ?? map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == id)
                ?? throw new ArgumentException($"no thing or pawn with id {id} on the map");
        }
        if (args["cell"] is JsonArray cell)
        {
            IntVec3 at = new((int)cell[0], 0, (int)cell[1]);
            return map.thingGrid.ThingsAt(at).FirstOrDefault() ?? throw new ArgumentException($"nothing at {at.x},{at.z}");
        }
        throw new ArgumentException("missing id or cell");
    }

    private static List<string> Windows()
    {
        return Find.WindowStack.Windows.Select(window => window.GetType().Name).ToList();
    }

    private static List<Dictionary<string, object>> Selections(Map map)
    {
        var list = new List<Dictionary<string, object>>();
        Pawn colonist = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Dead);
        if (colonist != null)
        {
            list.Add(Selection("colonist", colonist.thingIDNumber, colonist.def.defName, colonist.LabelShortCap, colonist.GetGizmos()));
        }
        Building building = map.listerThings.AllThings.OfType<Building>().FirstOrDefault(b => b.GetGizmos().Any());
        if (building == null)
        {
            ThingDef def = ThingDef.Named("Bed");
            building = (Building)GenSpawn.Spawn(ThingMaker.MakeThing(def), RandomStandableCell(map), map);
        }
        if (building != null)
        {
            list.Add(Selection("building", building.thingIDNumber, building.def.defName, building.LabelShortCap, building.GetGizmos()));
        }
        Settlement settlement = Find.WorldObjects.Settlements.FirstOrDefault(s => s.Faction == Faction.OfPlayer);
        if (settlement != null)
        {
            list.Add(Selection("settlement", settlement.ID, settlement.def.defName, settlement.Label, settlement.GetGizmos()));
        }
        return list;
    }

    private static Dictionary<string, object> Selection(string kind, int id, string def, string label, IEnumerable<Gizmo> gizmos)
    {
        List<Dictionary<string, object>> rows = gizmos.Select(gizmo => new Dictionary<string, object>
        {
            ["type"] = gizmo.GetType().Name,
            ["label"] = gizmo is Command command ? command.Label : null,
            ["disabled"] = gizmo.Disabled || PlayerControls.LocksGizmo(gizmo),
            ["raw_disabled"] = gizmo.Disabled,
        }).ToList();
        return new Dictionary<string, object>
        {
            ["kind"] = kind,
            ["id"] = id,
            ["def"] = def,
            ["label"] = label,
            ["gizmos"] = rows,
            ["disabled"] = rows.Count(row => (bool)row["disabled"]),
        };
    }

    private sealed class ProbeAction
    {
        internal string Name;
        internal string Target;
        internal Func<object> Read;
        internal Action Attempt;
        internal Action Setup;
        internal Action Restore;
    }

    private static Dictionary<string, object> UiLockProbe(JsonObject args)
    {
        Map map = RequireMap();
        string gear = OptionalStr(args, "gear");
        bool? gearReplaced = gear == null ? null : SetGearReplacement(gear == "mod");
        if (args["read"]?.GetValue<bool>() == true)
        {
            if (OptionalStr(args, "tab") != null)
            {
                ProbeOpenTab(map, args);
            }
            Dictionary<string, object> read = ProbeRead(map);
            if (gearReplaced != null)
            {
                read["gear_replaced"] = gearReplaced;
            }
            return read;
        }
        var spawned = new List<string>();
        Pawn colonist = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Dead) ?? throw new InvalidOperationException("no spawned colonist to probe");
        Pawn animal = map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer).FirstOrDefault(p => p.RaceProps.Animal && !p.Dead && p.training != null && p.training.CanAssignToTrain(TrainableDefOf.Obedience).Accepted);
        if (animal == null)
        {
            PawnKindDef kind = DefDatabase<PawnKindDef>.AllDefsListForReading.FirstOrDefault(k => k.RaceProps.Animal && k.RaceProps.trainability != null
                && k.RaceProps.trainability.intelligenceOrder >= (TrainableDefOf.Obedience.requiredTrainability?.intelligenceOrder ?? 0));
            animal = MakePawn(ProbeSpec((kind ?? throw new InvalidOperationException("no trainable animal kind")).defName), Faction.OfPlayer, false);
            GenSpawn.Spawn(animal, RandomStandableCell(map), map);
            spawned.Add("animal");
        }
        animal.training.Train(TrainableDefOf.Obedience, null, true);
        Building_WorkTable bench = map.listerBuildings.AllBuildingsColonistOfClass<Building_WorkTable>().FirstOrDefault(b => b.def.AllRecipes.Count > 0);
        if (bench == null)
        {
            ThingDef def = DefDatabase<ThingDef>.AllDefsListForReading.FirstOrDefault(d => d.defName == "TableButcher") ?? throw new InvalidOperationException("no workbench on the map and no TableButcher def");
            bench = (Building_WorkTable)GenSpawn.Spawn(ThingMaker.MakeThing(def), RandomStandableCell(map), map);
            spawned.Add("bench");
        }
        RecipeDef recipe = bench.def.AllRecipes.FirstOrDefault() ?? throw new InvalidOperationException($"{bench.def.defName} offers no recipe");
        Zone_Stockpile stockpile = map.zoneManager.AllZones.OfType<Zone_Stockpile>().FirstOrDefault();
        if (stockpile == null)
        {
            stockpile = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
            map.zoneManager.RegisterZone(stockpile);
            stockpile.AddCell(RandomStandableCell(map));
            spawned.Add("stockpile");
        }
        Pawn spare = MakePawn(ProbeSpec(PawnKindDefOf.Colonist.defName), Faction.OfPlayer, false);
        GenSpawn.Spawn(spare, RandomStandableCell(map), map);
        spawned.Add("spare");
        Pawn carrier = MakePawn(ProbeSpec(PawnKindDefOf.Colonist.defName), Faction.OfPlayer, false);
        GenSpawn.Spawn(carrier, RandomStandableCell(map), map);
        spawned.Add("carrier");
        var probeBill = new Bill_Production(recipe);
        bench.billStack.AddBill(probeBill);
        List<Thing> haulables = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).Where(t => t.Spawned && !t.def.destroyOnDrop).Take(2).ToList();
        Thing item = haulables.FirstOrDefault();
        Thing second = haulables.Skip(1).FirstOrDefault();
        if (second != null)
        {
            map.designationManager.AddDesignation(new Designation(second, DesignationDefOf.Haul));
        }
        Area home = map.areaManager.Home;
        var actions = new List<ProbeAction>();
        int priority = colonist.workSettings.GetPriority(WorkTypeDefOf.Mining);
        actions.Add(new ProbeAction
        {
            Name = "work_priority", Target = "colonist",
            Read = () => colonist.workSettings.GetPriority(WorkTypeDefOf.Mining),
            Attempt = () => colonist.workSettings.SetPriority(WorkTypeDefOf.Mining, colonist.workSettings.GetPriority(WorkTypeDefOf.Mining) == 1 ? 2 : 1),
            Restore = () => colonist.workSettings.SetPriority(WorkTypeDefOf.Mining, priority),
        });
        actions.Add(new ProbeAction
        {
            Name = "timetable", Target = "colonist",
            Read = () => colonist.timetable.GetAssignment(6).defName,
            Attempt = () => colonist.timetable.SetAssignment(6, colonist.timetable.GetAssignment(6) == TimeAssignmentDefOf.Work ? TimeAssignmentDefOf.Anything : TimeAssignmentDefOf.Work),
        });
        actions.Add(new ProbeAction
        {
            Name = "area", Target = "colonist",
            Read = () => colonist.playerSettings.AreaRestrictionInPawnCurrentMap?.Label,
            Attempt = () => colonist.playerSettings.AreaRestrictionInPawnCurrentMap = colonist.playerSettings.AreaRestrictionInPawnCurrentMap == home ? null : home,
        });
        actions.Add(new ProbeAction
        {
            Name = "master", Target = "animal",
            Read = () => animal.playerSettings.Master?.thingIDNumber,
            Attempt = () => animal.playerSettings.Master = animal.playerSettings.Master == colonist ? null : colonist,
        });
        actions.Add(new ProbeAction
        {
            Name = "training", Target = "animal",
            Read = () => animal.training.GetWanted(TrainableDefOf.Obedience),
            Attempt = () => animal.training.SetWantedRecursive(TrainableDefOf.Obedience, !animal.training.GetWanted(TrainableDefOf.Obedience)),
        });
        AddPolicy(actions, "food_policy", "colonist", () => colonist.foodRestriction.CurrentFoodPolicy?.label, policy => colonist.foodRestriction.CurrentFoodPolicy = (FoodPolicy)policy,
            Current.Game.foodRestrictionDatabase.AllFoodRestrictions.Cast<Policy>().ToList());
        AddPolicy(actions, "apparel_policy", "colonist", () => colonist.outfits.CurrentApparelPolicy?.label, policy => colonist.outfits.CurrentApparelPolicy = (ApparelPolicy)policy,
            Current.Game.outfitDatabase.AllOutfits.Cast<Policy>().ToList());
        AddPolicy(actions, "drug_policy", "colonist", () => colonist.drugs.CurrentPolicy?.label, policy => colonist.drugs.CurrentPolicy = (DrugPolicy)policy,
            Current.Game.drugPolicyDatabase.AllPolicies.Cast<Policy>().ToList());
        if (item != null)
        {
            actions.Add(new ProbeAction
            {
                Name = "designation_add", Target = "item",
                Read = () => map.designationManager.DesignationOn(item, DesignationDefOf.Haul) != null,
                Attempt = () =>
                {
                    if (map.designationManager.DesignationOn(item, DesignationDefOf.Haul) == null)
                    {
                        map.designationManager.AddDesignation(new Designation(item, DesignationDefOf.Haul));
                    }
                },
                Restore = () =>
                {
                    Designation added = map.designationManager.DesignationOn(item, DesignationDefOf.Haul);
                    if (added != null)
                    {
                        map.designationManager.RemoveDesignation(added);
                    }
                },
            });
        }
        if (second != null)
        {
            actions.Add(new ProbeAction
            {
                Name = "designation_remove", Target = "item",
                Read = () => map.designationManager.DesignationOn(second, DesignationDefOf.Haul) != null,
                Attempt = () =>
                {
                    Designation found = map.designationManager.DesignationOn(second, DesignationDefOf.Haul);
                    if (found != null)
                    {
                        map.designationManager.RemoveDesignation(found);
                    }
                },
            });
        }
        if (item != null)
        {
            actions.Add(new ProbeAction
            {
                Name = "forbid", Target = "item",
                Read = () => item.IsForbidden(Faction.OfPlayer),
                Attempt = () => item.SetForbidden(!item.IsForbidden(Faction.OfPlayer)),
                Restore = () => item.SetForbidden(false),
            });
        }
        actions.Add(new ProbeAction
        {
            Name = "ordered_job", Target = "colonist",
            Read = () => (colonist.jobs.curJob?.def?.defName ?? "") + "/" + colonist.jobs.jobQueue.Count,
            Attempt = () => colonist.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Wait, 120), JobTag.Misc),
            Restore = () =>
            {
                colonist.jobs.EndCurrentJob(JobCondition.InterruptForced);
                colonist.jobs.jobQueue.Clear(colonist, canReturnToPool: true);
            },
        });
        actions.Add(new ProbeAction
        {
            Name = "bill_add", Target = "bill",
            Read = () => bench.billStack.Count,
            Attempt = () => bench.billStack.AddBill(new Bill_Production(recipe)),
            Restore = () =>
            {
                Bill last = bench.billStack.Bills.LastOrDefault();
                if (last != null && last != probeBill)
                {
                    bench.billStack.Delete(last);
                }
            },
        });
        actions.Add(new ProbeAction
        {
            Name = "bill_delete", Target = "bill",
            Read = () => bench.billStack.Count,
            Attempt = () =>
            {
                if (bench.billStack.Bills.Contains(probeBill))
                {
                    bench.billStack.Delete(probeBill);
                }
            },
            Restore = () =>
            {
                if (!bench.billStack.Bills.Contains(probeBill))
                {
                    bench.billStack.AddBill(probeBill);
                }
            },
        });
        actions.Add(new ProbeAction
        {
            Name = "filter_allow", Target = "stockpile",
            Read = () => stockpile.settings.filter.Allows(ThingDefOf.Steel),
            Attempt = () => stockpile.settings.filter.SetAllow(ThingDefOf.Steel, !stockpile.settings.filter.Allows(ThingDefOf.Steel)),
        });
        Name originalPawnName = colonist.Name;
        actions.Add(new ProbeAction
        {
            Name = "pawn_name", Target = "colonist",
            Read = () => colonist.Name?.ToStringFull,
            Attempt = () => colonist.Name = new NameTriple("Probe", "Probe", "Probe"),
            Restore = () => colonist.Name = originalPawnName,
        });
        string originalFactionName = Faction.OfPlayer.Name;
        actions.Add(new ProbeAction
        {
            Name = "faction_name", Target = "faction",
            Read = () => Faction.OfPlayer.Name,
            Attempt = () => Faction.OfPlayer.Name = "Probe",
            Restore = () => Faction.OfPlayer.Name = originalFactionName,
        });
        Precept_Role free = colonist.Ideo?.RolesListForReading.FirstOrDefault(r => r.Active && !r.IsAssigned(colonist));
        if (free != null)
        {
            actions.Add(new ProbeAction
            {
                Name = "role_assign", Target = "colonist",
                Read = () => free.IsAssigned(colonist),
                Attempt = () => free.Assign(colonist, false),
                Restore = () => free.Unassign(colonist, false),
            });
        }
        Precept_Role held = colonist.Ideo?.RolesListForReading.FirstOrDefault(r => r.IsAssigned(colonist));
        if (held != null)
        {
            actions.Add(new ProbeAction
            {
                Name = "role_unassign", Target = "colonist",
                Read = () => held.IsAssigned(colonist),
                Attempt = () => held.Unassign(colonist, false),
                Restore = () => held.Assign(colonist, false),
            });
        }
        actions.Add(new ProbeAction
        {
            Name = "banish", Target = "spare",
            Read = () => spare.Faction?.Name,
            Attempt = () => PawnBanishUtility.Banish(spare, false),
        });
        AddItemActions(actions, carrier, map);
        var rename = new Dialog_RenameBill(probeBill);
        actions.Add(new ProbeAction
        {
            Name = "rename_dialog", Target = "window",
            Read = () => Find.WindowStack.Windows.Contains(rename),
            Attempt = () => Find.WindowStack.Add(rename),
            Restore = () => Find.WindowStack.TryRemove(rename, false),
        });
        var menu = new FloatMenu(new List<FloatMenuOption> { new("probe", null) });
        actions.Add(new ProbeAction
        {
            Name = "float_menu", Target = "window",
            Read = () => Find.WindowStack.Windows.Contains(menu),
            Attempt = () => Find.WindowStack.Add(menu),
            Restore = () => Find.WindowStack.TryRemove(menu, false),
        });
        var rows = new List<Dictionary<string, object>>();
        foreach (ProbeAction action in actions)
        {
            string error = null;
            try
            {
                action.Setup?.Invoke();
            }
            catch (Exception e)
            {
                error = "setup " + e.GetType().Name + ": " + e.Message;
            }
            object before = action.Read();
            long inside = PlayerControls.Refusals;
            PlayerControls.Enter();
            try
            {
                action.Attempt();
            }
            catch (Exception e)
            {
                error ??= e.GetType().Name + ": " + e.Message;
            }
            bool refused = PlayerControls.Refusals > inside;
            object after = action.Read();
            PlayerControls.Leave();
            long outside = PlayerControls.Refusals;
            try
            {
                action.Attempt();
            }
            catch (Exception e)
            {
                error ??= e.GetType().Name + ": " + e.Message;
            }
            bool refusedOutside = PlayerControls.Refusals > outside;
            object changedTo = action.Read();
            try
            {
                action.Restore?.Invoke();
            }
            catch (Exception e)
            {
                error ??= "restore " + e.GetType().Name + ": " + e.Message;
            }
            rows.Add(new Dictionary<string, object>
            {
                ["name"] = action.Name,
                ["target"] = action.Target,
                ["inside"] = new Dictionary<string, object> { ["refused"] = refused, ["unchanged"] = Equals(before, after), ["state"] = before?.ToString() },
                ["outside"] = new Dictionary<string, object> { ["refused"] = refusedOutside, ["changed"] = !Equals(before, changedTo), ["state"] = changedTo?.ToString() },
                ["error"] = error,
            });
        }
        List<Dictionary<string, object>> widgets = WidgetProbe(colonist);
        bool passed = rows.All(row => (bool)((Dictionary<string, object>)row["inside"])["refused"] && (bool)((Dictionary<string, object>)row["inside"])["unchanged"]
            && !(bool)((Dictionary<string, object>)row["outside"])["refused"] && (bool)((Dictionary<string, object>)row["outside"])["changed"]);
        return new Dictionary<string, object>
        {
            ["storyteller_mode"] = StorytellerMode.Active,
            ["scope_closed_after"] = PlayerControls.ScopeDepth == 0,
            ["gear_replaced"] = gearReplaced,
            ["spawned"] = spawned,
            ["actions"] = rows,
            ["widgets"] = widgets,
            ["widgets_passed"] = widgets.All(row => (bool)row["held"]),
            ["passed"] = passed,
            ["state"] = ProbeRead(map),
        };
    }

    private static PawnSpec ProbeSpec(string kind)
    {
        return new PawnSpec { Kind = Def<PawnKindDef>(kind), Traits = new List<(TraitDef, int)>(), Genes = new List<GeneDef>() };
    }

    private static bool? SetGearReplacement(bool replaced)
    {
        Type type = GenTypes.GetTypeInAnyAssembly("NiceInventoryTab.ITab_Pawn_Gear_Patch");
        System.Reflection.FieldInfo field = type?.GetField("enabled", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        if (field == null)
        {
            return null;
        }
        field.SetValue(null, replaced);
        return replaced;
    }

    private static void ProbeOpenTab(Map map, JsonObject args)
    {
        Thing thing = GizmoThing(map, args);
        string tab = OptionalStr(args, "tab");
        Type type = GenTypes.GetTypeInAnyAssembly(tab) ?? throw new ArgumentException($"no inspect tab type {tab}");
        Find.Selector.ClearSelection();
        Find.Selector.Select(thing, playSound: false);
        InspectTabBase opened = InspectPaneUtility.OpenTab(type);
        if (opened == null || opened.GetType() != type)
        {
            ForceTab(thing, type);
            opened = InspectPaneUtility.OpenTab(type);
        }
        if (opened == null || opened.GetType() != type)
        {
            throw new InvalidOperationException($"{thing.def.defName} offers no {tab} tab");
        }
        Find.MainTabsRoot.SetCurrentTab(MainButtonDefOf.Inspect, playSound: false);
        if (MainButtonDefOf.Inspect.TabWindow is MainTabWindow_Inspect pane)
        {
            pane.OpenTabType = type;
        }
        PlayerControls.ForcedTab = opened;
    }

    private static void AddItemActions(List<ProbeAction> actions, Pawn carrier, Map map)
    {
        IntVec3 pos = carrier.Position;
        actions.Add(ContainerAction("owner_trydrop_near", carrier, (box, thing) => box.TryDrop(thing, ThingPlaceMode.Near, out Thing _)));
        actions.Add(ContainerAction("owner_trydrop_at", carrier, (box, thing) => box.TryDrop(thing, pos, map, ThingPlaceMode.Near, out Thing _)));
        actions.Add(ContainerAction("owner_trydrop_count", carrier, (box, thing) => box.TryDrop(thing, ThingPlaceMode.Near, 1, out Thing _)));
        actions.Add(ContainerAction("owner_trydrop_sound", carrier, (box, thing) => box.TryDrop(thing, pos, map, ThingPlaceMode.Near, out Thing _, null, null, true)));
        actions.Add(ContainerAction("owner_trydrop_all", carrier, (box, thing) => box.TryDropAll(pos, map, ThingPlaceMode.Near)));
        actions.Add(ContainerAction("owner_take", carrier, (box, thing) => box.Take(thing)));
        actions.Add(ContainerAction("owner_transfer", carrier, (box, thing) => box.TryTransferToContainer(thing, new ThingOwner<Thing>(carrier), true)));
        ThingDef apparelDef = DefDatabase<ThingDef>.AllDefsListForReading.FirstOrDefault(d => d.IsApparel && d.apparel.layers.Count == 1
            && d.apparel.layers[0] == ApparelLayerDefOf.OnSkin && d.apparel.bodyPartGroups.Contains(BodyPartGroupDefOf.Torso));
        if (apparelDef != null)
        {
            Apparel apparel = null;
            void Wear()
            {
                if (apparel == null || apparel.Destroyed)
                {
                    apparel = (Apparel)ThingMaker.MakeThing(apparelDef);
                }
                if (!carrier.apparel.WornApparel.Contains(apparel))
                {
                    if (apparel.Spawned)
                    {
                        apparel.DeSpawn();
                    }
                    carrier.apparel.Wear(apparel, dropReplacedApparel: false);
                }
            }
            void Rewear()
            {
                if (apparel != null && apparel.Spawned)
                {
                    apparel.Destroy();
                    apparel = null;
                }
                Wear();
            }
            foreach ((string name, Action<Apparel> attempt) in new (string, Action<Apparel>)[]
            {
                ("apparel_trydrop", ap => carrier.apparel.TryDrop(ap)),
                ("apparel_trydrop_out", ap => carrier.apparel.TryDrop(ap, out Apparel _)),
                ("apparel_trydrop_at", ap => carrier.apparel.TryDrop(ap, out Apparel _, pos, true)),
                ("apparel_remove", ap => carrier.apparel.Remove(ap)),
            })
            {
                actions.Add(new ProbeAction
                {
                    Name = name,
                    Target = "carrier",
                    Setup = Wear,
                    Read = () => apparel != null && carrier.apparel.WornApparel.Contains(apparel),
                    Attempt = () => attempt(apparel),
                    Restore = Rewear,
                });
            }
        }
        ThingDef weaponDef = DefDatabase<ThingDef>.AllDefsListForReading.FirstOrDefault(d => d.IsWeapon && d.equipmentType == EquipmentType.Primary && d.Verbs.Count > 0);
        if (weaponDef != null && carrier.equipment != null)
        {
            ThingWithComps weapon = null;
            void Equip()
            {
                if (weapon == null || weapon.Destroyed)
                {
                    weapon = (ThingWithComps)ThingMaker.MakeThing(weaponDef);
                }
                if (!carrier.equipment.AllEquipmentListForReading.Contains(weapon))
                {
                    if (weapon.Spawned)
                    {
                        weapon.DeSpawn();
                    }
                    weapon.holdingOwner?.Remove(weapon);
                    carrier.equipment.AddEquipment(weapon);
                }
            }
            void Reequip()
            {
                if (weapon != null && weapon.Spawned)
                {
                    weapon.Destroy();
                    weapon = null;
                }
                Equip();
            }
            foreach ((string name, Action<ThingWithComps> attempt) in new (string, Action<ThingWithComps>)[]
            {
                ("equipment_trydrop", eq => carrier.equipment.TryDropEquipment(eq, out ThingWithComps _, pos)),
                ("equipment_remove", eq => carrier.equipment.Remove(eq)),
                ("equipment_transfer", eq => carrier.equipment.TryTransferEquipmentToContainer(eq, carrier.inventory.innerContainer)),
                ("equipment_makeroom", eq => carrier.equipment.MakeRoomFor(eq)),
            })
            {
                actions.Add(new ProbeAction
                {
                    Name = name,
                    Target = "carrier",
                    Setup = Equip,
                    Read = () => weapon != null && carrier.equipment.AllEquipmentListForReading.Contains(weapon),
                    Attempt = () => attempt(weapon),
                    Restore = Reequip,
                });
            }
        }
        ThingDef carriedDef = new[] { ThingDefOf.Steel, ThingDefOf.MealSimple, ThingDefOf.Cloth, ThingDefOf.MedicineHerbal }
            .FirstOrDefault(d => !carrier.inventory.innerContainer.Any(t => t.def == d));
        if (carriedDef != null)
        {
            Thing carried = null;
            HashSet<Thing> known = new();
            void Carry()
            {
                carrier.inventory.innerContainer.RemoveAll(t => t.def == carriedDef);
                carried = ThingMaker.MakeThing(carriedDef);
                carrier.inventory.innerContainer.TryAdd(carried);
                known = new HashSet<Thing>(map.listerThings.ThingsOfDef(carriedDef));
            }
            void Recover()
            {
                foreach (Thing spawned in map.listerThings.ThingsOfDef(carriedDef).Where(t => !known.Contains(t)).ToList())
                {
                    spawned.Destroy();
                }
                Carry();
            }
            foreach ((string name, Action attempt) in new (string, Action)[]
            {
                ("inventory_dropcount", () => carrier.inventory.DropCount(carriedDef, 1)),
                ("inventory_dropall", () => carrier.inventory.DropAllNearPawn(pos)),
                ("inventory_removecount", () => carrier.inventory.RemoveCount(carriedDef, 1)),
                ("inventory_destroyall", () => carrier.inventory.DestroyAll()),
            })
            {
                actions.Add(new ProbeAction
                {
                    Name = name,
                    Target = "carrier",
                    Setup = Carry,
                    Read = () => carried != null && carrier.inventory.innerContainer.Contains(carried),
                    Attempt = attempt,
                    Restore = Recover,
                });
            }
        }
        actions.Add(new ProbeAction
        {
            Name = "start_job", Target = "carrier",
            Read = () => carrier.jobs.curJob?.def?.defName ?? "",
            Attempt = () => carrier.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Wait, 120), JobCondition.InterruptForced),
            Restore = () => carrier.jobs.EndCurrentJob(JobCondition.InterruptForced),
        });
    }

    private static ProbeAction ContainerAction(string name, Pawn carrier, Action<ThingOwner<Thing>, Thing> attempt)
    {
        Thing thing = null;
        ThingOwner<Thing> box = null;
        void Setup()
        {
            thing = ThingMaker.MakeThing(ThingDefOf.Steel);
            box = new ThingOwner<Thing>(carrier);
            box.TryAdd(thing);
        }
        return new ProbeAction
        {
            Name = name,
            Target = "carrier",
            Setup = Setup,
            Read = () => box != null && box.Contains(thing),
            Attempt = () => attempt(box, thing),
            Restore = () =>
            {
                if (thing != null && thing.Spawned)
                {
                    thing.Destroy();
                }
                Setup();
            },
        };
    }

    private sealed class WidgetCase
    {
        internal string Name;
        internal Action Draw;
        internal Func<object> Read;
    }

    private static List<Dictionary<string, object>> WidgetProbe(Pawn pawn)
    {
        var rows = new List<Dictionary<string, object>>();
        var rect = new Rect(40f, 40f, 200f, 24f);
        foreach (WidgetCase widget in WidgetCases(rect))
        {
            object before = widget.Read();
            long inside = PlayerControls.Refusals;
            bool drewInside = TryDraw(widget.Draw, out string errorInside);
            object after = widget.Read();
            bool refused = PlayerControls.Refusals > inside;
            long outside = PlayerControls.Refusals;
            bool drewOutside = TryDraw(widget.Draw, out string errorOutside);
            object changedTo = widget.Read();
            bool refusedOutside = PlayerControls.Refusals > outside;
            bool clicked = !Equals(before, changedTo);
            rows.Add(new Dictionary<string, object>
            {
                ["name"] = widget.Name,
                ["held"] = Equals(before, after) && (refused || !clicked),
                ["inside"] = new Dictionary<string, object> { ["refused"] = refused, ["unchanged"] = Equals(before, after), ["drew"] = drewInside, ["state"] = before?.ToString() },
                ["outside"] = new Dictionary<string, object> { ["refused"] = refusedOutside, ["clicked"] = clicked, ["drew"] = drewOutside, ["state"] = changedTo?.ToString() },
                ["error"] = errorInside ?? errorOutside,
            });
        }
        return rows;
    }

    private static List<WidgetCase> WidgetCases(Rect rect)
    {
        var cases = new List<WidgetCase>();
        bool check = false;
        cases.Add(new WidgetCase { Name = "Checkbox_xy", Draw = () => Widgets.Checkbox(rect.x, rect.y, ref check), Read = () => check });
        bool at = false;
        cases.Add(new WidgetCase { Name = "Checkbox_at", Draw = () => Widgets.Checkbox(rect.position, ref at), Read = () => at });
        bool labeled = false;
        cases.Add(new WidgetCase { Name = "CheckboxLabeled", Draw = () => Widgets.CheckboxLabeled(rect, "probe", ref labeled), Read = () => labeled });
        bool draggable = false;
        cases.Add(new WidgetCase { Name = "ToggleInvisibleDraggable", Draw = () => Widgets.ToggleInvisibleDraggable(rect, ref draggable), Read = () => draggable });
        bool selected = false;
        bool selectable = false;
        cases.Add(new WidgetCase { Name = "CheckboxLabeledSelectable", Draw = () => Widgets.CheckboxLabeledSelectable(rect, "probe", ref selected, ref selectable), Read = () => selectable + "/" + selected });
        MultiCheckboxState multi = MultiCheckboxState.Off;
        cases.Add(new WidgetCase { Name = "CheckboxMulti", Draw = () => multi = Widgets.CheckboxMulti(rect, multi), Read = () => multi });
        bool radioAt = false;
        cases.Add(new WidgetCase { Name = "RadioButton_at", Draw = () => radioAt = Widgets.RadioButton(rect.position, false), Read = () => radioAt });
        bool radioXy = false;
        cases.Add(new WidgetCase { Name = "RadioButton_xy", Draw = () => radioXy = Widgets.RadioButton(rect.x, rect.y, false), Read = () => radioXy });
        MedicalCareCategory care = MedicalCareCategory.NormalOrWorse;
        cases.Add(new WidgetCase { Name = "MedicalCareSetter", Draw = () => MedicalCareUtility.MedicalCareSetter(rect, ref care), Read = () => care });
        return cases;
    }

    private static bool TryDraw(Action draw, out string error)
    {
        Event saved = Event.current;
        error = null;
        try
        {
            Event.current = new Event { type = EventType.MouseDown, button = 0, mousePosition = new Vector2(100f, 100f) };
            draw();
            Event.current = new Event { type = EventType.MouseUp, button = 0, mousePosition = new Vector2(100f, 100f) };
            draw();
            return true;
        }
        catch (Exception e)
        {
            error = e.GetType().Name + ": " + e.Message;
            return false;
        }
        finally
        {
            Event.current = saved;
        }
    }

    private static void AddPolicy(List<ProbeAction> actions, string name, string target, Func<object> read, Action<Policy> write, List<Policy> policies)
    {
        if (policies.Count < 2)
        {
            return;
        }
        actions.Add(new ProbeAction
        {
            Name = name,
            Target = target,
            Read = read,
            Attempt = () =>
            {
                string current = read()?.ToString();
                Policy next = policies.FirstOrDefault(policy => policy.label != current) ?? policies[0];
                write(next);
            },
        });
    }

    private static Dictionary<string, object> ProbeRead(Map map)
    {
        Pawn colonist = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Dead);
        Pawn animal = map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer).FirstOrDefault(p => p.RaceProps.Animal && !p.Dead);
        var cells = PlayerControls.Cells.Select(pair => new Dictionary<string, object>
        {
            ["worker"] = pair.Key.worker,
            ["column"] = pair.Key.column,
            ["trainable"] = pair.Key.column == null ? null : DefDatabase<PawnColumnDef>.GetNamedSilentFail(pair.Key.column)?.trainable?.defName,
            ["pawn"] = pair.Key.pawn,
            ["rect"] = new[] { pair.Value.x, pair.Value.y, pair.Value.width, pair.Value.height },
        }).ToList();
        return new Dictionary<string, object>
        {
            ["storyteller_mode"] = StorytellerMode.Active,
            ["locked"] = PlayerControls.Locked,
            ["scope_depth"] = PlayerControls.ScopeDepth,
            ["colonist"] = colonist == null ? null : new Dictionary<string, object>
            {
                ["id"] = colonist.thingIDNumber,
                ["name"] = colonist.Name?.ToStringFull,
                ["priorities"] = colonist.workSettings == null ? null
                    : DefDatabase<WorkTypeDef>.AllDefsListForReading.ToDictionary(w => w.defName, w => colonist.workSettings.GetPriority(w)),
                ["timetable"] = colonist.timetable == null ? null : Enumerable.Range(0, 24).Select(hour => colonist.timetable.GetAssignment(hour).defName).ToList(),
                ["area"] = colonist.playerSettings?.AreaRestrictionInPawnCurrentMap?.Label,
                ["job"] = colonist.jobs?.curJob?.def?.defName,
                ["inventory"] = colonist.inventory?.innerContainer.Select(t => t.def.defName + "x" + t.stackCount).ToList(),
                ["apparel"] = colonist.apparel?.WornApparel.Select(a => a.def.defName).ToList(),
                ["weapon"] = colonist.equipment?.Primary?.def.defName,
                ["equipment"] = colonist.equipment?.AllEquipmentListForReading.Select(e => e.def.defName).ToList(),
                ["med_care"] = colonist.playerSettings?.medCare.ToString(),
                ["self_tend"] = colonist.playerSettings?.selfTend,
                ["hostility"] = colonist.playerSettings?.hostilityResponse.ToString(),
                ["food_policy"] = colonist.foodRestriction?.CurrentFoodPolicy?.label,
                ["apparel_policy"] = colonist.outfits?.CurrentApparelPolicy?.label,
                ["drug_policy"] = colonist.drugs?.CurrentPolicy?.label,
            },
            ["animal"] = animal == null ? null : new Dictionary<string, object>
            {
                ["id"] = animal.thingIDNumber,
                ["name"] = animal.Name?.ToStringFull,
                ["training"] = DefDatabase<TrainableDef>.AllDefsListForReading.ToDictionary(t => t.defName, t => animal.training?.GetWanted(t) ?? false),
                ["assignable"] = DefDatabase<TrainableDef>.AllDefsListForReading.Where(t => animal.training?.CanAssignToTrain(t).Accepted == true).Select(t => t.defName).ToList(),
                ["area"] = animal.playerSettings?.AreaRestrictionInPawnCurrentMap?.Label,
                ["master"] = animal.playerSettings?.Master?.LabelShort,
            },
            ["bills"] = map.listerBuildings.AllBuildingsColonistOfClass<Building_WorkTable>().Sum(b => b.billStack.Count),
            ["faction_name"] = Faction.OfPlayer.Name,
            ["faction_named"] = Faction.OfPlayer.HasName,
            ["naming_failed"] = ColonyNaming.Failed,
            ["naming_dialog_blocked"] = ColonyNaming.Blocks(new Dialog_NamePlayerFaction()),
            ["settlement"] = Find.WorldObjects.Settlements.Where(s => s.Faction == Faction.OfPlayer)
                .Select(s => new Dictionary<string, object> { ["name"] = s.Name, ["named_by_player"] = s.namedByPlayer }).FirstOrDefault(),
            ["chronicle"] = (Chronicle.Instance?.Entries ?? new List<ChronicleEntry>()).Where(entry => entry.kind == Chronicle.Decision).TakeLast(12)
                .Select(entry => new Dictionary<string, object> { ["tick"] = entry.tick, ["kind"] = entry.kind, ["pawn"] = entry.pawnName, ["text"] = entry.text, ["reason"] = entry.reason }).ToList(),
            ["windows"] = Windows(),
            ["refusals"] = PlayerControls.Refusals,
            ["float_menus"] = Find.WindowStack.Windows.Count(window => window is FloatMenu),
            ["dialogs"] = Find.WindowStack.Windows.Count(window => window.layer == WindowLayer.Dialog),
            ["table"] = new[] { PlayerControls.TableRect.x, PlayerControls.TableRect.y, PlayerControls.TableRect.width, PlayerControls.TableRect.height },
            ["cells"] = cells,
            ["gym_active"] = GymBoot.Active,
            ["table_draws"] = PlayerControls.TableDraws,
            ["cell_draws"] = PlayerControls.CellDraws,
            ["gear_drop"] = new[] { PlayerControls.DropRect.x, PlayerControls.DropRect.y, PlayerControls.DropRect.width, PlayerControls.DropRect.height },
            ["gear_pawns"] = map.mapPawns.FreeColonistsSpawned.Where(p => !p.Dead).Select(p => new Dictionary<string, object>
            {
                ["id"] = p.thingIDNumber,
                ["name"] = p.Name?.ToStringFull,
                ["apparel"] = p.apparel?.WornApparel.Select(a => a.def.defName).ToList(),
                ["equipment"] = p.equipment?.AllEquipmentListForReading.Select(e => e.def.defName).ToList(),
                ["inventory"] = p.inventory?.innerContainer.Select(t => t.def.defName + "x" + t.stackCount).ToList(),
                ["med_care"] = p.playerSettings?.medCare.ToString(),
                ["self_tend"] = p.playerSettings?.selfTend,
                ["hostility"] = p.playerSettings?.hostilityResponse.ToString(),
                ["ordered"] = (p.jobs?.curJob == null ? Enumerable.Empty<Job>() : new[] { p.jobs.curJob }).Concat(p.jobs?.jobQueue?.Select(queued => queued.job) ?? Enumerable.Empty<Job>())
                    .Where(job => job.playerForced).Select(job => $"{job.def.defName}:{job.targetA.Thing?.thingIDNumber}").ToList(),
            }).ToList(),
            ["health_care"] = new[] { PlayerControls.MedicalCareRect.x, PlayerControls.MedicalCareRect.y, PlayerControls.MedicalCareRect.width, PlayerControls.MedicalCareRect.height },
            ["health_self_tend"] = new[] { PlayerControls.SelfTendRect.x, PlayerControls.SelfTendRect.y, PlayerControls.SelfTendRect.width, PlayerControls.SelfTendRect.height },
            ["wild"] = map.mapPawns.AllPawnsSpawned.Where(p => p.Faction == null && p.RaceProps.Animal && !p.Dead).Select(p => new Dictionary<string, object>
            {
                ["id"] = p.thingIDNumber,
                ["def"] = p.def.defName,
                ["hunt"] = map.designationManager.DesignationOn(p, DesignationDefOf.Hunt) != null,
                ["tame"] = map.designationManager.DesignationOn(p, DesignationDefOf.Tame) != null,
            }).ToList(),
            ["refuelable"] = ProbeRefuelable(map),
            ["refuel_toggle"] = new[] { PlayerControls.RefuelToggleRect.x, PlayerControls.RefuelToggleRect.y, PlayerControls.RefuelToggleRect.width, PlayerControls.RefuelToggleRect.height },
            ["fuel_bar"] = new[] { PlayerControls.FuelBarRect.x, PlayerControls.FuelBarRect.y, PlayerControls.FuelBarRect.width, PlayerControls.FuelBarRect.height },
            ["fuel_gizmo_thing"] = PlayerControls.FuelGizmoThing,
            ["hostility_button"] = new[] { PlayerControls.HostilityRect.x, PlayerControls.HostilityRect.y, PlayerControls.HostilityRect.width, PlayerControls.HostilityRect.height },
            ["hostility_pawn"] = PlayerControls.HostilityPawn,
            ["tab_rect"] = new[] { PlayerControls.TabScreenRect.x, PlayerControls.TabScreenRect.y, PlayerControls.TabScreenRect.width, PlayerControls.TabScreenRect.height },
            ["gear_drops"] = PlayerControls.DropRects.Select(rect => new[] { rect.x, rect.y, rect.width, rect.height }).ToList(),
            ["mod_buttons"] = PlayerControls.ModButtons.Select(pair => new Dictionary<string, object>
            {
                ["tex"] = pair.Key,
                ["rect"] = new[] { pair.Value.x, pair.Value.y, pair.Value.width, pair.Value.height },
                ["draws"] = PlayerControls.ModButtonDraws.TryGetValue(pair.Key, out long draws) ? draws : 0,
            }).ToList(),
            ["open_tab"] = Find.MainTabsRoot?.OpenTab?.defName,
            ["inspect_tab"] = (MainButtonDefOf.Inspect.TabWindow as MainTabWindow_Inspect)?.OpenTabType?.Name,
            ["inspect_tabs"] = (Find.Selector.SingleSelectedThing?.GetInspectTabs() ?? Enumerable.Empty<InspectTabBase>()).Select(t => t.GetType().Name).ToList(),
            ["tab_draws"] = PlayerControls.TabDraws.ToDictionary(pair => pair.Key, pair => pair.Value),
            ["drop_buttons"] = PlayerControls.DropButtons,
        };
    }

    private static Dictionary<string, object> ProbeRefuelable(Map map)
    {
        CompRefuelable comp = Find.Selector.SingleSelectedThing?.TryGetComp<CompRefuelable>()
            ?? map.listerThings.AllThings.Select(t => t.TryGetComp<CompRefuelable>()).FirstOrDefault(c => c != null && c.Props.showAllowAutoRefuelToggle);
        return comp == null ? null : new Dictionary<string, object>
        {
            ["id"] = comp.parent.thingIDNumber,
            ["def"] = comp.parent.def.defName,
            ["auto_refuel"] = comp.allowAutoRefuel,
            ["target_fuel"] = comp.TargetFuelLevel,
            ["capacity"] = comp.Props.fuelCapacity,
            ["configurable"] = comp.Props.targetFuelLevelConfigurable,
            ["toggle"] = comp.Props.showAllowAutoRefuelToggle,
        };
    }

    private static Dictionary<string, object> HandOp(JsonObject args)
    {
        Map map = RequireMap();
        string action = Str(args, "action");
        switch (action)
        {
            case "state":
                return HandState(map);
            case "window":
                return HandWindowOp(args);
        }
        float points = args["points"]?.GetValue<float>() ?? -1f;
        HandResult result = action switch
        {
            "fire" => Hand.Fire(Def<IncidentDef>(Str(args, "incident")), points, ResolveFaction(OptionalStr(args, "faction")), OptionalDef<RaidStrategyDef>(args, "strategy"),
                OptionalDef<PawnsArrivalModeDef>(args, "arrival")),
            "raid" => Hand.Raid(points, ResolveFaction(OptionalStr(args, "faction")), OptionalDef<RaidStrategyDef>(args, "strategy"), OptionalDef<PawnsArrivalModeDef>(args, "arrival")),
            "arrival" => Hand.Arrival(Str(args, "kind") switch
            {
                "trader" => ArrivalKind.Trader,
                "visitors" => ArrivalKind.Visitors,
                string kind => throw new ArgumentException($"unknown arrival kind {kind}, expected trader or visitors"),
            }, ResolveFaction(OptionalStr(args, "faction"))),
            "weather" => Hand.Weather(Def<WeatherDef>(Str(args, "weather"))),
            "whisper" => Hand.Whisper(HandPawn(map, args), Str(args, "text"), Int(args, "importance")),
            "omen" => Hand.Omen(HandPawn(map, args), Str(args, "text")),
            "bless" => Hand.Bless(HandPawn(map, args), Str(args, "axis"), Float(args, "strength"), Float(args, "days")),
            "curse" => Hand.Curse(HandPawn(map, args), Str(args, "axis"), Float(args, "strength"), Float(args, "days")),
            _ => throw new ArgumentException($"unknown hand action {action}"),
        };
        if (!result.Ok)
        {
            throw new InvalidOperationException(result.Error);
        }
        return new Dictionary<string, object>
        {
            ["text"] = result.Text,
            ["points"] = result.Points >= 0f ? Math.Round(result.Points, 1) : null,
            ["letter"] = result.Letter,
            ["noticed"] = result.Noticed,
            ["arrived"] = result.Arrived.Select(p => new Dictionary<string, object>
            {
                ["id"] = p.thingIDNumber,
                ["kind"] = p.kindDef.defName,
                ["faction"] = p.Faction?.def.defName,
                ["hostile"] = p.HostileTo(Faction.OfPlayer),
                ["pos"] = new[] { p.Position.x, p.Position.z },
            }).ToList(),
        };
    }

    private static Dictionary<string, object> HandState(Map map)
    {
        int now = Find.TickManager.TicksGame;
        HandComponent hand = HandComponent.Instance;
        return new Dictionary<string, object>
        {
            ["tick"] = now,
            ["storyteller"] = Find.Storyteller.def.defName,
            ["hands_off"] = StorytellerMode.HandsOff,
            ["threat_points"] = Math.Round(StorytellerUtility.DefaultThreatPointsNow(map), 1),
            ["letters"] = Find.Archive.ArchivablesListForReading.OfType<Letter>().Select(l => new Dictionary<string, object>
            {
                ["tick"] = l.arrivalTick,
                ["def"] = l.def.defName,
                ["label"] = l.Label.Resolve(),
            }).ToList(),
            ["storyteller_incidents"] = Find.Storyteller.AllIncidentTargets.SelectMany(t => t.StoryState.lastFireTicks.Select(fired => new Dictionary<string, object>
            {
                ["def"] = fired.Key.defName,
                ["tick"] = fired.Value,
                ["target"] = t is Map ? "map" : t is World ? "world" : "caravan",
            })).OrderBy(d => (int)d["tick"]).ToList(),
            ["omens"] = hand?.Omens.Select(o => new Dictionary<string, object> { ["id"] = o.pawnId, ["tick"] = o.tick, ["text"] = o.text }).ToList(),
            ["budget"] = new Dictionary<string, object>
            {
                ["limit"] = MindsMod.Settings?.handDailyBudget ?? 0,
                ["left"] = hand?.BudgetLeft ?? -1,
                ["cooldown_hours"] = MindsMod.Settings?.handCooldownHours ?? 0f,
            },
            ["biases"] = hand?.Biases.Where(b => b.expires > now).Select(b => new Dictionary<string, object>
            {
                ["id"] = b.pawnId,
                ["axis"] = b.axis,
                ["delta"] = Math.Round(b.delta, 4),
                ["expires"] = b.expires,
            }).ToList(),
            ["chronicle"] = Chronicle.Instance?.Entries.Where(e => e.kind == Hand.ChronicleKind).Select(e => new Dictionary<string, object>
            {
                ["tick"] = e.tick,
                ["pawn"] = e.pawnName,
                ["text"] = e.text,
            }).ToList(),
        };
    }

    private static Dictionary<string, object> HandWindowOp(JsonObject args)
    {
        string name = OptionalStr(args, "tab") ?? "incidents";
        bool storyteller = name == "storyteller";
        if (!storyteller && !Enum.TryParse(name, true, out HandWindow.Tab _))
        {
            throw new ArgumentException($"unknown hand tab {name}, expected storyteller or one of {string.Join(", ", Enum.GetNames(typeof(HandWindow.Tab)))}");
        }
        var closed = new List<string>();
        foreach (Window window in Find.WindowStack.Windows.Where(w => w.layer == WindowLayer.Dialog || (storyteller && w is HandWindow)).ToList())
        {
            closed.Add(window.GetType().Name);
            window.Close(doCloseSound: false);
        }
        if (storyteller)
        {
            Find.WindowStack.Add(new Page_SelectStorytellerInGame());
        }
        else
        {
            HandWindow.Open(Enum.Parse<HandWindow.Tab>(name, true));
        }
        return new Dictionary<string, object> { ["tab"] = name, ["closed"] = closed };
    }

    private static Pawn HandPawn(Map map, JsonObject args)
    {
        int id = Int(args, "id");
        return FindPawn(map, id) ?? throw new ArgumentException($"no pawn with id {id} on the map");
    }

    private static float Float(JsonObject args, string key)
    {
        return (args[key] ?? throw new ArgumentException($"missing {key}")).GetValue<float>();
    }

    private static T OptionalDef<T>(JsonObject args, string key) where T : Def
    {
        string name = OptionalStr(args, key);
        return name.NullOrEmpty() ? null : Def<T>(name);
    }

    private sealed class ReflectWait
    {
        internal JsonObject Args;
        internal List<int> Ids;
        internal Dictionary<int, ReflectionOutcome> Outcomes;
        internal Stopwatch Clock;
        internal TimeSpan Limit;
    }

    private static ReflectWait reflectWait;

    private static Dictionary<string, object> TalkPrompt(JsonObject args)
    {
        Map map = RequireMap();
        Pawn a = FindPawn(map, Int(args, "a")) ?? throw new ArgumentException("a is not a pawn on this map");
        Pawn b = FindPawn(map, Int(args, "b")) ?? throw new ArgumentException("b is not a pawn on this map");
        string kind = OptionalStr(args, "kind") ?? "DeepTalk";
        InteractionDef def = DefDatabase<InteractionDef>.GetNamedSilentFail(kind) ?? throw new ArgumentException($"{kind} is not an interaction");
        List<(string name, string value)> parts = Conversations.PartsFor(a, b, def, OptionalStr(args, "record") ?? "");
        return new Dictionary<string, object>
        {
            ["a"] = a.LabelShort,
            ["b"] = b.LabelShort,
            ["kind"] = def.defName,
            ["prompt"] = Conversations.PromptFor(a, b, def, OptionalStr(args, "record") ?? ""),
            ["parts"] = parts.Select(p => new List<object> { p.name, p.value }).ToList(),
        };
    }

    private static Dictionary<string, object> ReflectionPromptOp(JsonObject args)
    {
        Map map = RequireMap();
        NarrativeComponent component = NarrativeComponent.Instance ?? throw new InvalidOperationException("the narrative component is missing from this game");
        Pawn pawn = FindPawn(map, Int(args, "id")) ?? throw new ArgumentException("id is not a pawn on this map");
        PawnMind mind = component.MindOf(pawn, true);
        List<(string name, string value)> parts = ReflectionPrompt.Parts(pawn, mind, Find.TickManager.TicksGame);
        return new Dictionary<string, object>
        {
            ["id"] = pawn.thingIDNumber,
            ["name"] = pawn.LabelShort,
            ["status"] = NarrativeComponent.Status(pawn),
            ["prompt"] = ReflectionPrompt.Render(ReflectionPrompt.Template, parts),
            ["parts"] = parts.Select(p => new List<object> { p.name, p.value }).ToList(),
        };
    }

    private static Dictionary<string, object> LlmOp(JsonObject args)
    {
        MindsSettings settings = MindsMod.Settings;
        if (OptionalStr(args, "provider") is string provider)
        {
            settings.UseProvider(provider);
        }
        settings.llmEndpoint = OptionalStr(args, "endpoint") ?? settings.llmEndpoint;
        settings.llmModel = OptionalStr(args, "model") ?? settings.llmModel;
        if (OptionalStr(args, "key") is string key)
        {
            settings.llmApiKeyEnv = key;
            ApiKeys.Forget();
        }
        if (OptionalStr(args, "key_service") is string keyService)
        {
            settings.llmKeyService = keyService;
            ApiKeys.Forget();
        }
        settings.llmParallel = args["parallel"] != null ? Int(args, "parallel") : settings.llmParallel;
        settings.narrativeEnabled = args["narrative"]?.GetValue<bool>() ?? settings.narrativeEnabled;
        settings.llmReflections = args["reflections"]?.GetValue<bool>() ?? settings.llmReflections;
        settings.llmConversations = args["conversations"]?.GetValue<bool>() ?? settings.llmConversations;
        settings.reflectionBudget = args["budget"] != null ? Int(args, "budget") : settings.reflectionBudget;
        if (args["reset"]?.GetValue<bool>() == true)
        {
            LlmClient.ResetStats();
        }
        Dictionary<string, object> stats = LlmClient.Stats();
        stats["endpoint"] = settings.llmEndpoint;
        stats["model"] = settings.llmModel;
        stats["parallel"] = settings.llmParallel;
        stats["key_source"] = ApiKeys.SourceOf(settings.llmApiKeyEnv).ToString();
        stats["key_service"] = ApiKeys.Service;
        stats["narrative"] = settings.narrativeEnabled;
        stats["reflections"] = settings.llmReflections;
        stats["conversations"] = settings.llmConversations;
        stats["tick"] = Find.TickManager?.TicksGame ?? 0;
        return stats;
    }

    private static Dictionary<string, object> ShareBed(JsonObject args)
    {
        Map map = RequireMap();
        Pawn first = FindPawn(map, Int(args, "id")) ?? throw new ArgumentException("id is not a pawn on this map");
        float Pull(Pawn other) => first.relations.SecondaryLovinChanceFactor(other) * other.relations.SecondaryLovinChanceFactor(first);
        Pawn second = args["other"] != null ? SecondPawn(map, args)
            : map.mapPawns.FreeColonistsSpawned.Where(p => p != first).OrderByDescending(Pull).ThenBy(p => p.thingIDNumber).FirstOrDefault()
            ?? throw new ArgumentException("no second colonist on the map");
        bool married = false;
        if (!LovePartnerRelationUtility.LovePartnerRelationExists(first, second))
        {
            MarriageCeremonyUtility.Married(first, second);
            married = true;
        }
        ThingDef def = DefDatabase<ThingDef>.AllDefsListForReading
            .Where(d => d.thingClass != null && typeof(Building_Bed).IsAssignableFrom(d.thingClass) && d.building != null && d.building.bed_humanlike
                && !d.building.bed_defaultMedical && d.BuildableByPlayer && BedUtility.GetSleepingSlotsCount(d.size) >= 2)
            .OrderBy(d => d.CostStuffCount + (d.CostList?.Sum(c => c.count) ?? 0)).ThenBy(d => d.defName).FirstOrDefault()
            ?? throw new InvalidOperationException("no buildable bed sleeps two");
        ThingDef stuff = def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null;
        IntVec3 cell = GenRadial.RadialCellsAround(first.Position, 12f, true)
            .FirstOrDefault(c => c.InBounds(map) && GenConstruct.CanPlaceBlueprintAt(def, c, Rot4.North, map, stuffDef: stuff).Accepted
                && GenAdj.OccupiedRect(c, Rot4.North, def.size).Cells.All(o => o.Standable(map) && o.GetFirstItem(map) == null && first.CanReach(o, PathEndMode.OnCell, Danger.Deadly)));
        if (!cell.IsValid)
        {
            throw new InvalidOperationException("no free spot for a shared bed near the pawn");
        }
        var bed = (Building_Bed)GenSpawn.Spawn(ThingMaker.MakeThing(def, stuff), cell, map, Rot4.North);
        bed.SetFaction(Faction.OfPlayer);
        bed.CompAssignableToPawn.TryAssignPawn(first);
        bed.CompAssignableToPawn.TryAssignPawn(second);
        return new Dictionary<string, object>
        {
            ["id"] = first.thingIDNumber,
            ["other"] = second.thingIDNumber,
            ["married"] = married,
            ["bed"] = bed.thingIDNumber,
            ["def"] = def.defName,
            ["owners"] = bed.OwnersForReading.Select(p => p.thingIDNumber).ToList(),
            ["lovin_factor"] = Math.Round(Pull(second), 3),
        };
    }

    private static Dictionary<string, object> Narrative(JsonObject args)
    {
        Map map = RequireMap();
        int id = Int(args, "id");
        NarrativeComponent component = NarrativeComponent.Instance ?? throw new InvalidOperationException("the narrative component is missing from this game");
        PawnMind mind = component.MindOf(id);
        if (mind == null && FindPawn(map, id) == null)
        {
            throw new ArgumentException($"no pawn or mind with id {id}");
        }
        int now = Find.TickManager.TicksGame;
        float[] bias = mind?.Bias(PostureContract.Axes?.Length ?? 0) ?? new float[PostureContract.Axes?.Length ?? 0];
        return new Dictionary<string, object>
        {
            ["memories"] = mind?.memories.Select(m => new Dictionary<string, object>
            {
                ["tick"] = m.tick,
                ["kind"] = m.kind,
                ["text"] = m.text,
                ["importance"] = m.importance,
                ["other"] = m.other,
                ["from"] = m.from,
            }).ToList() ?? new List<Dictionary<string, object>>(),
            ["beliefs"] = mind?.beliefs.Select(b => new Dictionary<string, object>
            {
                ["id"] = b.other,
                ["name"] = b.name,
                ["word"] = b.word,
                ["confidence"] = Math.Round(b.confidence, 3),
                ["tick"] = b.tick,
                ["event_tick"] = b.eventTick,
                ["source"] = b.source,
            }).ToList() ?? new List<Dictionary<string, object>>(),
            ["reflection"] = mind?.reflectionTick >= 0
                ? new Dictionary<string, object> { ["tick"] = mind.reflectionTick, ["text"] = mind.reflectionText, ["mood_note"] = mind.moodNote }
                : null,
            ["temperament_bias"] = bias.Select(b => Math.Round(b, 4)).ToList(),
            ["goals"] = mind?.goals.Where(g => g.Active(now)).Select(g => new Dictionary<string, object>
            {
                ["kind"] = g.kind,
                ["target"] = g.target,
                ["weight"] = Math.Round(g.weight, 3),
                ["expires"] = g.expires,
            }).ToList() ?? new List<Dictionary<string, object>>(),
            ["wish"] = mind?.wish,
            ["biography"] = mind?.biography,
            ["status"] = mind?.status,
            ["pending_event"] = mind?.pendingEvent,
            ["whim"] = mind?.whims.pending is MindWhim whim ? new Dictionary<string, object>
            {
                ["kind"] = whim.kind,
                ["target"] = whim.target,
                ["target_name"] = whim.targetName ?? whim.targetDef,
                ["reason"] = whim.reason,
                ["expires_hours"] = Math.Round((whim.expiresTick - now) / (double)GenDate.TicksPerHour, 1),
                ["attempts"] = whim.attempts,
                ["last_failure"] = whim.lastFailure,
            } : null,
            ["last_whim"] = mind?.whims.lastKind == null ? null : new Dictionary<string, object> { ["kind"] = mind.whims.lastKind, ["tick"] = mind.whims.lastTick, ["text"] = mind.whims.lastText },
            ["preferences"] = mind?.preferences.Rows() ?? new List<Dictionary<string, object>>(),
            ["social"] = mind?.social.Rows() ?? new List<Dictionary<string, object>>(),
        };
    }

    private static Dictionary<string, object> NarrativeStats()
    {
        Map map = RequireMap();
        List<ChronicleEntry> entries = Chronicle.Instance?.Entries ?? new List<ChronicleEntry>();
        return new Dictionary<string, object>
        {
            ["tick"] = Find.TickManager.TicksGame,
            ["day"] = GenDate.DaysPassed,
            ["hour"] = GenLocalDate.HourOfDay(map),
            ["day_tick"] = GenLocalDate.DayTick(map),
            ["counters"] = NarrativeComponent.Counters.ToDictionary(pair => pair.Key, pair => (object)pair.Value),
            ["chronicle"] = entries.GroupBy(e => e.kind).ToDictionary(g => g.Key, g => (object)g.Count()),
            ["whim_lines"] = ChronicleLines(entries, Whims.ChronicleKind),
            ["talk_lines"] = ChronicleLines(entries, Conversations.ChronicleKind),
        };
    }

    private static Dictionary<string, object> Speak(JsonObject args)
    {
        Map map = RequireMap();
        int id = Int(args, "id");
        Pawn pawn = FindPawn(map, id) ?? throw new ArgumentException($"no pawn with id {id} on the map");
        string text = Str(args, "text");
        int thrown = NarrativeComponent.Counters.GetValueOrDefault("speech_mote");
        int throttled = NarrativeComponent.Counters.GetValueOrDefault("speech_throttled");
        Speech.Speak(pawn, text);
        List<Dictionary<string, object>> lines = SpeechLines(map);
        return new Dictionary<string, object>
        {
            ["pawn"] = pawn.thingIDNumber,
            ["text"] = text,
            ["thrown"] = NarrativeComponent.Counters.GetValueOrDefault("speech_mote") > thrown,
            ["throttled"] = NarrativeComponent.Counters.GetValueOrDefault("speech_throttled") > throttled,
            ["count"] = lines.Count,
            ["lines"] = lines,
            ["overlay"] = map.GetComponent<SpeechOverlay>() != null,
            ["drawn"] = NarrativeComponent.Counters.GetValueOrDefault("speech_draw"),
            ["paused"] = Find.TickManager.Paused,
            ["drawing_map"] = WorldRendererUtility.DrawingMap,
            ["hide_motes"] = Find.UIRoot?.HideMotes ?? false,
            ["view"] = new List<object> { Find.CameraDriver.CurrentViewRect.minX, Find.CameraDriver.CurrentViewRect.minZ, Find.CameraDriver.CurrentViewRect.maxX, Find.CameraDriver.CurrentViewRect.maxZ },
        };
    }

    private static List<Dictionary<string, object>> SpeechLines(Map map)
    {
        CellRect view = Find.CameraDriver.CurrentViewRect;
        float now = Time.realtimeSinceStartup;
        var found = new List<Dictionary<string, object>>();
        foreach (Speech.Shown line in Speech.Live(map))
        {
            Pawn pawn = line.Pawn;
            Vector2 label = GenMapUI.LabelDrawPosFor(pawn, -0.4f);
            found.Add(new Dictionary<string, object>
            {
                ["pawn"] = pawn.thingIDNumber,
                ["name"] = pawn.LabelShort,
                ["text"] = line.Text,
                ["pos"] = new List<object> { Math.Round(pawn.DrawPos.x, 2), Math.Round(pawn.DrawPos.z, 2) },
                ["label_screen"] = new List<object> { Math.Round(label.x, 1), Math.Round(label.y, 1) },
                ["remaining"] = Math.Round(Math.Max(0f, line.Expires - now), 2),
                ["fade"] = Math.Round(Mathf.Clamp01((line.Expires - now) / 0.5f), 2),
                ["in_view"] = view.Contains(pawn.Position),
                ["fogged"] = map.fogGrid.IsFogged(pawn.Position),
            });
        }
        return found;
    }

    private static List<Dictionary<string, object>> ChronicleLines(List<ChronicleEntry> entries, string kind)
    {
        return entries.Where(e => e.kind == kind).Select(e => new Dictionary<string, object>
        {
            ["tick"] = e.tick,
            ["pawn"] = e.pawnName,
            ["text"] = e.text,
            ["reason"] = e.reason,
        }).ToList();
    }

    private static Dictionary<string, object> ReflectAnswer(JsonObject args)
    {
        Map map = RequireMap();
        NarrativeComponent component = NarrativeComponent.Instance ?? throw new InvalidOperationException("the narrative component is missing from this game");
        int id = Int(args, "id");
        Pawn pawn = FindPawn(map, id);
        if (pawn == null || pawn.Dead || !pawn.RaceProps.Humanlike)
        {
            throw new ArgumentException($"no living humanlike pawn with id {id}");
        }
        return new Dictionary<string, object> { ["results"] = new List<Dictionary<string, object>> { OutcomeRecord(component.ApplyAnswer(pawn, Str(args, "answer"))) } };
    }

    private static Dictionary<string, object> SendLetter(JsonObject args)
    {
        Map map = RequireMap();
        string label = Str(args, "label");
        string text = Str(args, "text");
        bool targeted = args["targeted"]?.GetValue<bool>() ?? false;
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        if (targeted)
        {
            Pawn about = colonists.FirstOrDefault() ?? throw new InvalidOperationException("no colonist to point the letter at");
            Find.LetterStack.ReceiveLetter(label, text, LetterDefOf.NeutralEvent, new LookTargets(about));
        }
        else
        {
            Find.LetterStack.ReceiveLetter(label, text, LetterDefOf.NeutralEvent);
        }
        NarrativeComponent component = NarrativeComponent.Instance;
        int remembered = colonists.Count(p => component?.MindOf(p.thingIDNumber)?.memories.Any(m => m.kind == "letter" && m.text.Contains(label)) == true);
        return new Dictionary<string, object> { ["remembered"] = remembered, ["colonists"] = colonists.Count };
    }

    private static Dictionary<string, object> Release(JsonObject args)
    {
        Map map = RequireMap();
        int id = Int(args, "id");
        Pawn pawn = FindPawn(map, id) ?? throw new ArgumentException($"no pawn with id {id} on the map");
        if (pawn.IsPrisonerOfColony)
        {
            GenGuest.PrisonerRelease(pawn);
        }
        else if (pawn.HostFaction == Faction.OfPlayer)
        {
            pawn.guest.SetGuestStatus(null);
        }
        else
        {
            throw new ArgumentException($"pawn {id} is neither a prisoner nor a guest of the colony");
        }
        return new Dictionary<string, object> { ["status"] = NarrativeComponent.Status(pawn) };
    }

    private static readonly RitualOutcomePossibility HealthyBirth = new() { label = "Healthy baby", description = "A healthy baby.", positivityIndex = 0 };

    private static Dictionary<string, object> TaleEvent(JsonObject args)
    {
        Map map = RequireMap();
        string kind = Str(args, "kind");
        int id = Int(args, "id");
        Pawn first = FindPawn(map, id) ?? throw new ArgumentException($"no pawn with id {id} on the map");
        var involved = new List<Pawn> { first };
        TaleDef expected;
        string skipped = null;
        bool? traded = null;
        switch (kind)
        {
            case "recruit":
                expected = TaleDefOf.Recruited;
                Pawn recruit = SecondPawn(map, args);
                involved.Add(recruit);
                InteractionWorker_RecruitAttempt.DoRecruit(first, recruit);
                break;
            case "marry":
                expected = TaleDefOf.Marriage;
                Pawn spouse = SecondPawn(map, args);
                involved.Add(spouse);
                MarriageCeremonyUtility.Married(first, spouse);
                break;
            case "birth":
                expected = TaleDefOf.GaveBirth;
                if (!ModsConfig.BiotechActive)
                {
                    skipped = "Biotech is not active";
                    break;
                }
                Pawn child = PregnancyUtility.ApplyBirthOutcome(HealthyBirth, 1f, null, null, first, first) as Pawn
                    ?? throw new InvalidOperationException("the birth outcome produced no pawn");
                involved.Add(child);
                break;
            case "trade":
                expected = TaleDefOf.TradedWith;
                Pawn trader = args["other"] != null ? SecondPawn(map, args) : TraderOn(map) ?? SendTrader(map);
                involved.Add(trader);
                traded = CompleteTrade(first, trader);
                break;
            default:
                throw new ArgumentException($"kind must be recruit, marry, birth or trade, not {kind}");
        }
        bool recorded = skipped == null && Find.TaleManager.AllTalesListForReading.Any(t => t.def == expected && t.AgeTicks == 0 && involved.All(t.Concerns));
        return new Dictionary<string, object>
        {
            ["kind"] = kind,
            ["tale"] = expected.defName,
            ["recorded"] = recorded,
            ["pawns"] = involved.Select(p => p.thingIDNumber).ToList(),
            ["skipped"] = skipped,
            ["traded"] = traded,
        };
    }

    private static Pawn SecondPawn(Map map, JsonObject args)
    {
        int id = Int(args, "other");
        return FindPawn(map, id) ?? throw new ArgumentException($"no pawn with id {id} on the map");
    }

    private static Pawn TraderOn(Map map)
    {
        return map.mapPawns.AllPawns.FirstOrDefault(p => p.trader?.traderKind != null && p.Faction != Faction.OfPlayer);
    }

    private static Pawn SendTrader(Map map)
    {
        IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentDefOf.TraderCaravanArrival.category, map);
        parms.forced = true;
        parms.points = -1f;
        if (!IncidentDefOf.TraderCaravanArrival.Worker.TryExecute(parms))
        {
            throw new InvalidOperationException("the trader caravan did not arrive");
        }
        return TraderOn(map) ?? throw new InvalidOperationException("the trader caravan arrived without a trader");
    }

    private static bool CompleteTrade(Pawn negotiator, Pawn trader)
    {
        TradeSession.SetupWith(trader, negotiator, giftMode: false);
        try
        {
            Tradeable item = TradeSession.deal.AllTradeables.FirstOrDefault(t => !t.IsCurrency && t.CountHeldBy(Transactor.Trader) > 0);
            if (item != null && item.CanAdjustTo(1).Accepted)
            {
                item.AdjustTo(1);
            }
            if (!TradeSession.deal.TryExecute(out bool traded))
            {
                TradeSession.deal.Reset();
                if (!TradeSession.deal.TryExecute(out traded))
                {
                    throw new InvalidOperationException($"the trade deal did not complete: {string.Join(", ", TradeSession.deal.cannotSellReasons)}");
                }
            }
            return traded;
        }
        finally
        {
            TradeSession.Close();
        }
    }

    private static Dictionary<string, object> Reflect(JsonObject args)
    {
        if (reflectWait != null && reflectWait.Args != args)
        {
            reflectWait = null;
        }
        try
        {
            return reflectWait == null ? StartReflect(args) : PollReflect();
        }
        catch
        {
            reflectWait = null;
            throw;
        }
    }

    private static Dictionary<string, object> StartReflect(JsonObject args)
    {
        Map map = RequireMap();
        NarrativeComponent component = NarrativeComponent.Instance ?? throw new InvalidOperationException("the narrative component is missing from this game");
        JsonArray ids = args["ids"] as JsonArray ?? throw new ArgumentException("missing ids");
        bool wait = args["wait"]?.GetValue<bool>() ?? false;
        var state = new ReflectWait { Args = args, Ids = ids.Select(node => (int)node).ToList(), Outcomes = new Dictionary<int, ReflectionOutcome>(), Clock = Stopwatch.StartNew() };
        state.Limit = TimeSpan.FromTicks(LlmClient.Timeout.Ticks * (LlmClient.Outstanding + state.Ids.Count + 1));
        foreach (int id in state.Ids.Distinct())
        {
            Pawn pawn = FindPawn(map, id) ?? PawnsFinder.AllMapsWorldAndTemporary_Alive.FirstOrDefault(p => p.thingIDNumber == id);
            if (pawn == null || pawn.Dead || !pawn.RaceProps.Humanlike)
            {
                state.Outcomes[id] = new ReflectionOutcome { PawnId = id, Error = $"no living humanlike pawn with id {id}" };
                continue;
            }
            int key = id;
            if (!component.Request(pawn, wait ? outcome => state.Outcomes[key] = outcome : null, out string error))
            {
                state.Outcomes[id] = new ReflectionOutcome { PawnId = id, Error = error };
            }
            else if (!wait)
            {
                state.Outcomes[id] = new ReflectionOutcome { PawnId = id, Ok = true };
            }
        }
        if (!wait)
        {
            return ReflectResults(state);
        }
        reflectWait = state;
        return PollReflect();
    }

    private static Dictionary<string, object> PollReflect()
    {
        ReflectWait state = reflectWait;
        NarrativeComponent.Instance?.Drain();
        bool complete = state.Ids.All(state.Outcomes.ContainsKey);
        if (!complete && state.Clock.Elapsed < state.Limit)
        {
            return null;
        }
        reflectWait = null;
        foreach (int id in state.Ids.Where(id => !state.Outcomes.ContainsKey(id)))
        {
            state.Outcomes[id] = new ReflectionOutcome { PawnId = id, Error = $"no answer within {state.Limit.TotalSeconds:0} s" };
        }
        return ReflectResults(state);
    }

    private static Dictionary<string, object> ReflectResults(ReflectWait state)
    {
        return new Dictionary<string, object> { ["results"] = state.Ids.Distinct().Select(id => OutcomeRecord(state.Outcomes[id])).ToList() };
    }

    private static Dictionary<string, object> OutcomeRecord(ReflectionOutcome o)
    {
        return new Dictionary<string, object>
        {
            ["id"] = o.PawnId,
            ["ok"] = o.Ok,
            ["reflection"] = o.Reflection,
            ["relationships"] = o.Relationships.Select(r => new Dictionary<string, object> { ["name"] = r.name, ["delta"] = r.delta, ["reason"] = r.reason }).ToList(),
            ["temperament"] = o.Temperament.GroupBy(t => t.axis).ToDictionary(g => g.Key, g => (object)Math.Round(g.Sum(t => t.delta), 3)),
            ["goals"] = o.Goals.Select(g => new Dictionary<string, object> { ["kind"] = g.kind, ["target"] = g.target, ["weight"] = Math.Round(g.weight, 3) }).ToList(),
            ["wish"] = o.Wish,
            ["whim"] = o.WhimKind == null ? null : new Dictionary<string, object> { ["kind"] = o.WhimKind, ["target"] = o.WhimTarget, ["status"] = o.WhimStatus },
            ["beliefs"] = o.Beliefs.Select(b => new Dictionary<string, object> { ["name"] = b.name, ["word"] = b.word, ["delta"] = Math.Round(b.delta, 3), ["confidence"] = Math.Round(b.confidence, 3) }).ToList(),
            ["rejected"] = o.Rejected.Select(r => new Dictionary<string, object> { ["field"] = r.field, ["reason"] = r.reason, ["detail"] = r.detail }).ToList(),
            ["clamped"] = o.Clamped.ToList(),
            ["error"] = o.Error,
            ["elapsed_ms"] = Math.Round(o.ElapsedMs, 1),
        };
    }

    private static Dictionary<string, object> CapabilitiesOp(JsonObject args)
    {
        Map map = RequireMap();
        Pawn pawn = FindPawn(map, Int(args, "pawn"));
        string product = OptionalStr(args, "def");
        string stat = OptionalStr(args, "stat");
        CapabilitySet result = CapabilityDiscovery.Query(pawn, product == null ? null : Def<ThingDef>(product), stat == null ? null : Def<StatDef>(stat));
        return new Dictionary<string, object>
        {
            ["discovery"] = System.Text.Json.JsonSerializer.SerializeToNode(result, ColonyDecisionContract.Json),
        };
    }

    private static Dictionary<string, object> SourcesOp(JsonObject args)
    {
        Map map = RequireMap();
        ThingDef thing = Def<ThingDef>(Str(args, "def"));
        Sourcing.Found found = Sourcing.Find(thing, map);
        return new Dictionary<string, object>
        {
            ["def"] = thing.defName,
            ["label"] = thing.LabelCap.Resolve(),
            ["counts"] = found.Counts,
            ["truncated"] = found.Truncated,
            ["sources"] = found.Sources.Select(source => new Dictionary<string, object>
            {
                ["kind"] = source.Kind.ToString().ToLowerInvariant(),
                ["description"] = source.Description,
                ["yield"] = Math.Round(source.Yield, 1),
                ["future_yield"] = Math.Round(source.FutureYield, 1),
                ["blocked_yield"] = Math.Round(source.BlockedYield, 1),
                ["availability"] = source.Availability,
                ["effort_ticks"] = Math.Round(source.EffortTicks, 0),
                ["effort_days"] = Math.Round(source.EffortTicks / GenDate.TicksPerDay, 2),
                ["per_effort"] = Math.Round(source.PerEffort, 4),
                ["things"] = source.Things,
                ["cells"] = source.Cells.Select(cell => new[] { cell.x, cell.z }).ToList(),
                ["detail"] = source.Detail,
            }).ToList(),
        };
    }

    private static Dictionary<string, object> RoomAuditOp(JsonObject args)
    {
        Map map = RequireMap();
        string probe = OptionalStr(args, "case");
        var built = new List<Dictionary<string, object>>();
        if (probe != null)
        {
            foreach (string kind in probe == "all" ? RenovationCases : new[] { probe })
            {
                built.Add(RenovationCase(map, kind));
            }
            map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
            foreach (Dictionary<string, object> record in built)
            {
                if (record.TryGetValue("room_cell", out object value) && value is int[] cell)
                {
                    record["room"] = new IntVec3(cell[0], 0, cell[1]).GetRoom(map)?.ID ?? -1;
                }
            }
        }
        List<RenovationProposal> proposals = Renovation.Audit(map);
        return new Dictionary<string, object>
        {
            ["proposals"] = proposals.Select(ProposalRecord).ToList(),
            ["kinds"] = proposals.GroupBy(proposal => proposal.Kind).ToDictionary(group => group.Key, group => group.Count()),
            ["built"] = built,
        };
    }

    private static readonly string[] RenovationCases = { "unroofed_stockpile", "roof_gap" };

    private static Dictionary<string, object> ProposalRecord(RenovationProposal proposal)
    {
        return new Dictionary<string, object>
        {
            ["kind"] = proposal.Kind,
            ["target"] = new Dictionary<string, object>
            {
                ["kind"] = proposal.TargetKind,
                ["id"] = proposal.TargetId,
                ["role"] = proposal.TargetRole,
                ["label"] = proposal.TargetLabel,
            },
            ["reason"] = proposal.Reason,
            ["cells"] = proposal.Cells.Select(cell => new[] { cell.X, cell.Z }).ToList(),
            ["materials"] = proposal.Materials.Select(material => new Dictionary<string, object> { ["def"] = material.Def, ["count"] = material.Count }).ToList(),
            ["effort_ticks"] = Math.Round(proposal.EffortTicks, 0),
            ["effort_days"] = Math.Round(proposal.EffortTicks / GenDate.TicksPerDay, 2),
            ["benefit"] = Math.Round(proposal.Benefit, 1),
            ["per_effort"] = Math.Round(proposal.PerEffort, 4),
        };
    }

    private static Dictionary<string, object> RenovationCase(Map map, string kind)
    {
        IntVec3 anchor = RenovationAnchor(map);
        switch (kind)
        {
            case "unroofed_stockpile":
            {
                CellRect rect = ClearRect(map, anchor, 3, 2);
                Zone_Stockpile zone = Stockpile(map, rect);
                Thing cloth = ThingMaker.MakeThing(ThingDefOf.Cloth);
                cloth.stackCount = 40;
                GenSpawn.Spawn(cloth, rect.Cells.First(), map);
                return new Dictionary<string, object> { ["kind"] = kind, ["zone"] = zone.ID, ["cells"] = Cells(rect), ["cloth"] = 40 };
            }
            case "roof_gap":
            {
                CellRect rect = ClearRect(map, anchor, 5, 5);
                ThingDef stuff = ThingDefOf.WoodLog;
                foreach (IntVec3 cell in rect.EdgeCells)
                {
                    if (cell != new IntVec3(rect.CenterCell.x, 0, rect.maxZ))
                    {
                        GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, stuff), cell, map);
                    }
                }
                GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Door, stuff), new IntVec3(rect.CenterCell.x, 0, rect.maxZ), map);
                CellRect interior = rect.ContractedBy(1);
                foreach (IntVec3 cell in interior)
                {
                    map.roofGrid.SetRoof(cell, RoofDefOf.RoofConstructed);
                }
                var unroofed = interior.Cells.Where(cell => cell.x != interior.CenterCell.x || cell.z == interior.minZ).Take(2).ToList();
                foreach (IntVec3 cell in unroofed)
                {
                    map.roofGrid.SetRoof(cell, null);
                }
                GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Bed, stuff), interior.CenterCell, map);
                return new Dictionary<string, object> { ["kind"] = kind, ["room_cell"] = new[] { interior.CenterCell.x, interior.CenterCell.z }, ["cells"] = Cells(rect), ["unroofed"] = unroofed.Select(cell => new[] { cell.x, cell.z }).ToList() };
            }
            default:
                throw new ArgumentException($"unknown room_audit case {kind}");
        }
    }

    private static IntVec3 RenovationAnchor(Map map)
    {
        List<Building> buildings = map.listerBuildings.allBuildingsColonist.ToList();
        if (buildings.Count == 0)
        {
            return map.Center;
        }
        return buildings.Aggregate(IntVec3.Zero, (sum, building) => sum + building.Position) / buildings.Count;
    }

    private static CellRect ClearRect(Map map, IntVec3 anchor, int width, int height)
    {
        int count = GenRadial.NumCellsInRadius(80f);
        for (int i = 0; i < count; i++)
        {
            IntVec3 center = anchor + GenRadial.RadialPattern[i];
            var rect = new CellRect(center.x - width / 2, center.z - height / 2, width, height);
            if (rect.InBounds(map) && rect.Cells.All(cell => ClearGround(map, cell)))
            {
                return rect;
            }
        }
        throw new InvalidOperationException($"no {width} by {height} clear ground within 80 cells of {anchor} for the renovation probe");
    }

    private static bool ClearGround(Map map, IntVec3 cell)
    {
        if (!cell.InBounds(map) || cell.Fogged(map) || cell.InNoBuildEdgeArea(map) || !cell.Standable(map) || cell.GetTerrain(map).IsWater)
        {
            return false;
        }
        if (cell.GetEdifice(map) != null || map.zoneManager.ZoneAt(cell) != null)
        {
            return false;
        }
        if (cell.GetThingList(map).Any(thing => thing is Blueprint || thing is Frame || thing.def.category == ThingCategory.Item))
        {
            return false;
        }
        Room room = cell.GetRoom(map);
        return room == null || room.PsychologicallyOutdoors;
    }

    private static Zone_Stockpile Stockpile(Map map, CellRect rect)
    {
        var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(zone);
        foreach (IntVec3 cell in rect)
        {
            zone.AddCell(cell);
        }
        return zone;
    }

    private static List<int[]> Cells(CellRect rect)
    {
        return rect.Cells.Select(cell => new[] { cell.x, cell.z }).ToList();
    }

    internal static Map RequireMap()
    {
        if (Current.ProgramState != ProgramState.Playing || Current.Game?.Maps.Count is not > 0)
        {
            throw new InvalidOperationException("no game with a map is running");
        }
        return Find.Maps[0];
    }

    internal static int Int(JsonObject args, string key)
    {
        return (args[key] ?? throw new ArgumentException($"missing {key}")).GetValue<int>();
    }

    internal static string Str(JsonObject args, string key)
    {
        return (string)(args[key] ?? throw new ArgumentException($"missing {key}"));
    }

    internal static string OptionalStr(JsonObject args, string key)
    {
        return args[key] == null ? null : (string)args[key];
    }

    private static T Def<T>(string name) where T : Def
    {
        return DefDatabase<T>.GetNamedSilentFail(name) ?? throw new ArgumentException($"no {typeof(T).Name} named {name}");
    }

    private static Dictionary<string, object> Stats()
    {
        Map map = RequireMap();
        double wallMs = GymServer.StepWallMs - statsWallMs;
        long ticks = GymServer.TicksStepped - statsTicks;
        Dictionary<string, object> hooks = HookTimer.Report(wallMs);
        double hooksMs = HookTimer.TotalMs;
        ResetStats();
        return new Dictionary<string, object>
        {
            ["ticks"] = ticks,
            ["wall_ms"] = Math.Round(wallMs, 1),
            ["tps"] = wallMs > 0 ? Math.Round(ticks / (wallMs / 1000.0), 1) : 0.0,
            ["heap_mb"] = Math.Round(GC.GetTotalMemory(false) / 1048576.0, 1),
            ["pawns"] = map.mapPawns.AllPawnsSpawnedCount,
            ["things"] = map.listerThings.AllThings.Count,
            ["hooks"] = hooks,
            ["hooks_ms"] = Math.Round(hooksMs, 3),
            ["hooks_pct"] = HookTimer.Percent(hooksMs, wallMs),
            ["telemetry"] = Telemetry.FilePath,
        };
    }

    private static Dictionary<string, object> ScaleProbe(JsonObject args)
    {
        Map map = RequireMap();
        ColonyMindComponent state = ColonyMindComponent.For(map) ?? throw new InvalidOperationException("no colony component on this map");
        int rounds = args["rounds"] == null ? 5 : Int(args, "rounds");
        var parts = new Dictionary<string, List<double>>
        {
            ["people"] = new List<double>(),
            ["world"] = new List<double>(),
            ["weather"] = new List<double>(),
            ["all"] = new List<double>(),
        };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int round = 0; round < rounds; round++)
        {
            foreach ((string name, ViewDirty part) in new[]
            {
                ("people", ViewDirty.People), ("world", ViewDirty.World), ("weather", ViewDirty.Weather), ("all", ViewDirty.All),
            })
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                ColonyView probeView = ColonyView.Compute(map, state, Find.TickManager.TicksGame, part);
                parts[name].Add((System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            }
        }
        clock.Stop();
        int placements = state.placements.Count;
        return new Dictionary<string, object>
        {
            ["rounds"] = rounds,
            ["colonists"] = ColonyNeeds.ColonistsOf(map).Count,
            ["things"] = map.listerThings.AllThings.Count,
            ["placements"] = placements,
            ["active"] = CapabilityPlanner.Scan(state).Count,
            ["decisions"] = state.journal?.Decisions.Count ?? 0,
            ["ms"] = parts.ToDictionary(pair => pair.Key, pair => Math.Round(pair.Value.OrderBy(v => v).ElementAt(pair.Value.Count / 2), 3)),
        };
    }

    private static Dictionary<string, object> RoomPlan(JsonObject args)
    {
        Map map = RequireMap();
        ColonyMindComponent state = ColonyMindComponent.For(map) ?? throw new InvalidOperationException("no colony component on this map");
        ColonyNeeds needs = ColonyNeeds.Compute(map);
        string role = OptionalStr(args, "role") ?? RoomPlanner.Kitchen;
        var report = new Dictionary<string, object> { ["role"] = role };
        RoomPlanner.Design design = RoomPlanner.DesignFor(role, map, needs, out string why);
        report["why"] = why;
        report["design"] = design == null ? "null" : $"{design.Width}x{design.Depth}";
        report["wall_stuff"] = design?.WallStuff?.defName;
        report["pieces"] = design?.Pieces.Select(piece => new Dictionary<string, object>
        {
            ["def"] = piece.Def.defName,
            ["stuff"] = piece.Stuff?.defName,
            ["count"] = piece.Count,
            ["optional"] = piece.Optional,
        }).ToList();
        report["can_start"] = RoomPlanner.CanStart(map, state, Find.TickManager.TicksGame);
        report["building"] = RoomPlanner.RoomsBuilding(map, state, Find.TickManager.TicksGame);
        report["wood"] = needs.Wood;
        report["steel"] = needs.Steel;
        report["stone"] = needs.Stone;
        PlannedRoom planned = RoomPlanner.PlanRoom(map, BuildPlanner.Anchor(map), needs, role, state, Find.TickManager.TicksGame, map.mapPawns.FreeColonists.FirstOrDefault()?.thingIDNumber ?? -1);
        report["planned"] = planned == null ? "null" : $"{planned.rect.Width}x{planned.rect.Height}";
        report["zones"] = map.zoneManager.AllZones.Count();
        return report;
    }

    private static Dictionary<string, object> Compat()
    {
        ModCompat.EnsureLoaded();
        List<CompatEntry> active = ModCompat.Active.ToList();
        return new Dictionary<string, object>
        {
            ["listed"] = ModCompat.Listed.Count,
            ["active"] = active.Select(entry => new Dictionary<string, object>
            {
                ["id"] = entry.Id,
                ["class"] = entry.Class,
                ["status"] = entry.Status,
                ["note"] = entry.Note,
            }).ToList(),
            ["overlaps"] = active.Where(entry => entry.Status == "overlap").Select(entry => entry.Id).ToList(),
            ["refused"] = Refusal.Hits.ToList(),
        };
    }

    private static Dictionary<string, object> Observe(JsonObject args)
    {
        Map map = RequireMap();
        List<Pawn> spawned = map.mapPawns.AllPawnsSpawned.ToList();
        IEnumerable<Pawn> pawns = args["ids"] is JsonArray ids
            ? ids.Select(id => FindPawn(map, (int)id)).Where(p => p != null)
            : spawned;
        return new Dictionary<string, object> { ["pawns"] = pawns.Select(p => Record(p, spawned)).ToList() };
    }

    private static Dictionary<string, object> Record(Pawn pawn, List<Pawn> spawned)
    {
        IntVec3 pos = pawn.PositionHeld;
        return new Dictionary<string, object>
        {
            ["id"] = pawn.thingIDNumber,
            ["name"] = pawn.LabelShort,
            ["faction"] = pawn.Faction?.def.defName,
            ["hostile"] = Faction.OfPlayer != null && pawn.HostileTo(Faction.OfPlayer),
            ["pos"] = new[] { pos.x, pos.z },
            ["downed"] = pawn.Downed,
            ["dead"] = pawn.Dead,
            ["drafted"] = pawn.Drafted,
            ["job"] = pawn.CurJobDef?.defName,
            ["traits"] = TraitRows(pawn),
            ["needs"] = new Dictionary<string, object>
            {
                ["food"] = Round(pawn.needs?.food?.CurLevel),
                ["rest"] = Round(pawn.needs?.rest?.CurLevel),
                ["mood"] = Round(pawn.needs?.mood?.CurLevel),
            },
            ["health"] = new Dictionary<string, object>
            {
                ["hp"] = Round(pawn.health.summaryHealth.SummaryHealthPercent),
                ["pain"] = Round(pawn.health.hediffSet.PainTotal),
                ["bleed"] = Round(pawn.health.hediffSet.BleedRateTotal),
                ["consciousness"] = Round(pawn.health.capacities.GetLevel(PawnCapacityDefOf.Consciousness)),
                ["moving"] = Round(pawn.health.capacities.GetLevel(PawnCapacityDefOf.Moving)),
            },
            ["nearest_hostile"] = NearestHostile(pawn, spawned),
            ["xenotype"] = ModsConfig.BiotechActive ? pawn.genes?.Xenotype?.defName : null,
            ["genes"] = ModsConfig.BiotechActive ? pawn.genes?.GenesListForReading.Where(g => g.Active).Select(g => g.def.defName).ToList() : null,
            ["temperament"] = PostureContract.Loaded && !pawn.Dead && pawn.RaceProps.Humanlike ? AxisMap(Temperament.Compute(pawn)) : null,
            ["social"] = SocialStyle.Loaded && !pawn.Dead && pawn.RaceProps.Humanlike ? SocialMap(SocialStyle.Axes(pawn)) : null,
            ["posture_obs"] = PostureObs(pawn),
        };
    }

    private static float[] PostureObs(Pawn pawn)
    {
        if (!PostureContract.Loaded || !pawn.Spawned || pawn.Dead || !pawn.RaceProps.Humanlike)
        {
            return null;
        }
        return PostureObservation.Build(pawn).Obs;
    }

    internal static Dictionary<string, object> SocialMap(float[] axes)
    {
        var map = new Dictionary<string, object>();
        string[] names = SocialStyle.Config?.Axes ?? Array.Empty<string>();
        for (int a = 0; a < axes.Length && a < names.Length; a++)
        {
            map[names[a]] = Math.Round(axes[a], 3);
        }
        return map;
    }

    internal static Dictionary<string, object> AxisMap(float[] axes)
    {
        var map = new Dictionary<string, object>();
        for (int a = 0; a < axes.Length; a++)
        {
            map[PostureContract.Axes[a]] = Math.Round(axes[a], 4);
        }
        return map;
    }

    private static Dictionary<string, object> AnswerFormat(string kind)
    {
        var format = AnswerSchema.ResponseFormat(kind) ?? throw new ArgumentException($"no answer schema for kind {kind}");
        return new Dictionary<string, object> { ["format"] = format.ToJsonString() };
    }

    private static Dictionary<string, object> Defs()
    {
        if (!PostureContract.Loaded)
        {
            throw new InvalidOperationException("the posture contract did not load, see the game log");
        }
        var traits = DefDatabase<TraitDef>.AllDefsListForReading.OrderBy(d => d.defName).Select(def => new Dictionary<string, object>
        {
            ["def"] = def.defName,
            ["source"] = Source(def),
            ["degrees"] = def.degreeDatas.Select(data => new Dictionary<string, object>
            {
                ["degree"] = data.degree,
                ["label"] = data.label,
                ["description"] = data.description,
                ["stat_offsets"] = Modifiers(data.statOffsets),
                ["stat_factors"] = Modifiers(data.statFactors),
                ["skill_gains"] = data.skillGains?.Where(g => g.skill != null).GroupBy(g => g.skill.defName).ToDictionary(g => g.Key, g => (object)g.Sum(s => s.amount)),
                ["aptitudes"] = Aptitudes(data.aptitudes),
                ["pain_factor"] = data.painFactor,
                ["pain_offset"] = data.painOffset,
                ["social_fight_factor"] = data.socialFightChanceFactor,
                ["random_mental_state"] = data.randomMentalState?.defName,
                ["generic"] = AxisMap(Temperament.Generic(data)),
                ["curated"] = Curated(Temperament.Curated(def, data.degree)),
                ["axes"] = AxisMap(Temperament.For(def, data.degree)),
            }).ToList(),
        }).ToList();
        var genes = DefDatabase<GeneDef>.AllDefsListForReading.OrderBy(d => d.defName).Select(def => new Dictionary<string, object>
        {
            ["def"] = def.defName,
            ["label"] = def.label,
            ["description"] = def.description,
            ["effects"] = def.customEffectDescriptions,
            ["source"] = Source(def),
            ["category"] = def.displayCategory?.defName,
            ["stat_offsets"] = Modifiers(def.statOffsets),
            ["stat_factors"] = Modifiers(def.statFactors),
            ["aptitudes"] = Aptitudes(def.aptitudes),
            ["pain_factor"] = def.painFactor,
            ["pain_offset"] = def.painOffset,
            ["social_fight_factor"] = def.socialFightChanceFactor,
            ["aggro_break_factor"] = def.aggroMentalBreakSelectionChanceFactor,
            ["forced_traits"] = def.forcedTraits?.Select(t => $"{t.def?.defName}:{t.degree}").ToList(),
            ["suppressed_traits"] = def.suppressedTraits?.Select(t => $"{t.def?.defName}:{t.degree}").ToList(),
            ["violence_disabled"] = (def.disabledWorkTags & WorkTags.Violent) != 0,
            ["generic"] = AxisMap(Temperament.Generic(def)),
            ["curated"] = Curated(Temperament.Curated(def)),
            ["axes"] = AxisMap(Temperament.For(def)),
        }).ToList();
        var precepts = DefDatabase<PreceptDef>.AllDefsListForReading.OrderBy(d => d.defName).Select(def => new Dictionary<string, object>
        {
            ["def"] = def.defName,
            ["label"] = def.label,
            ["description"] = def.description,
            ["source"] = Source(def),
            ["issue"] = def.issue?.defName,
            ["impact"] = def.impact.ToString(),
            ["class"] = def.preceptClass?.Name,
            ["stat_offsets"] = Modifiers(def.statOffsets),
            ["stat_factors"] = Modifiers(def.statFactors),
            ["role_effects"] = def.roleEffects?.OfType<RoleEffect_PawnStatModifier>().Where(e => e.statDef != null)
                .Select(e => $"{e.statDef.defName} {(e is RoleEffect_PawnStatFactor ? "x" : "+")}{e.modifier.ToString(CultureInfo.InvariantCulture)}").ToList(),
            ["generic"] = AxisMap(Temperament.Generic(def)),
            ["curated"] = Curated(Temperament.Curated(def)),
            ["axes"] = AxisMap(Temperament.For(def)),
        }).ToList();
        return new Dictionary<string, object>
        {
            ["axes"] = PostureContract.Axes,
            ["traits"] = traits,
            ["genes"] = genes,
            ["precepts"] = precepts,
            ["contract_misses"] = ContractMisses(),
        };
    }

    private static List<string> ContractMisses()
    {
        IEnumerable<string> Missing<T>(string table, IEnumerable<string> keys) where T : Def
        {
            return keys.Where(k => DefDatabase<T>.GetNamedSilentFail(k) == null).Select(k => $"{table}.{k}");
        }
        return Missing<TraitDef>("temperament_traits", PostureContract.TraitAxes.Keys)
            .Concat(Missing<TraitDef>("temperament_traits_per_degree", PostureContract.TraitAxesPerDegree.Keys))
            .Concat(Missing<GeneDef>("temperament_genes", PostureContract.GeneAxes.Keys))
            .Concat(Missing<PreceptDef>("temperament_precepts", PostureContract.PreceptAxes.Keys))
            .Concat(Missing<StatDef>("temperament_stat_offsets", PostureContract.StatOffsetAxes.Keys))
            .Concat(Missing<SkillDef>("temperament_skill_gains", PostureContract.SkillGainAxes.Keys))
            .ToList();
    }

    private static string Source(Def def)
    {
        return def.modContentPack?.PackageId;
    }

    private static Dictionary<string, object> Curated(float[] axes)
    {
        return axes == null ? null : AxisMap(axes);
    }

    private static Dictionary<string, object> Modifiers(List<StatModifier> modifiers)
    {
        return modifiers?.Where(m => m.stat != null).GroupBy(m => m.stat.defName).ToDictionary(g => g.Key, g => (object)g.Sum(m => m.value));
    }

    private static Dictionary<string, object> Aptitudes(List<Aptitude> aptitudes)
    {
        return aptitudes?.Where(a => a.skill != null).GroupBy(a => a.skill.defName).ToDictionary(g => g.Key, g => (object)g.Sum(a => a.level));
    }

    private static Dictionary<string, object> PawnKinds(JsonObject args)
    {
        RequireMap();
        bool hostileOnly = args["hostile"]?.GetValue<bool>() ?? false;
        var races = (args["races"] as JsonArray)?.Select(r => (string)r).ToHashSet() ?? new HashSet<string> { RaceClasses[0] };
        string unknown = races.FirstOrDefault(r => !RaceClasses.Contains(r));
        if (unknown != null)
        {
            throw new ArgumentException($"unknown race class {unknown}, expected {string.Join(", ", RaceClasses)}");
        }
        var kinds = new List<Dictionary<string, object>>();
        foreach (PawnKindDef kind in DefDatabase<PawnKindDef>.AllDefsListForReading.Where(k => k.race?.race != null && k.combatPower > 0f && races.Contains(RaceClass(k.race.race))).OrderBy(k => k.defName))
        {
            Faction faction = kind.defaultFactionDef == null ? null : Find.FactionManager.FirstFactionOfDef(kind.defaultFactionDef);
            bool hostile = faction != null && faction.HostileTo(Faction.OfPlayer);
            if (hostileOnly && !hostile)
            {
                continue;
            }
            kinds.Add(new Dictionary<string, object>
            {
                ["kind"] = kind.defName,
                ["race"] = RaceClass(kind.race.race),
                ["faction"] = kind.defaultFactionDef?.defName,
                ["combat_power"] = kind.combatPower,
                ["faction_hostile"] = hostile,
                ["fighter"] = kind.isFighter,
                ["leader"] = kind.factionLeader,
            });
        }
        return new Dictionary<string, object> { ["kinds"] = kinds };
    }

    private static readonly string[] RaceClasses = { "humanlike", "animal", "mechanoid", "entity" };

    private static string RaceClass(RaceProperties race)
    {
        return race.IsAnomalyEntity ? "entity" : race.IsMechanoid ? "mechanoid" : race.Animal ? "animal" : race.Humanlike ? "humanlike" : "other";
    }

    private static Dictionary<string, object> PlannerReplayOp()
    {
        ColonyMindComponent state = ColonyMindComponent.For(RequireMap());
        int now = Find.TickManager.TicksGame;
        return new Dictionary<string, object>
        {
            ["tick"] = now,
            ["allocation"] = WorkPlanner.Replay(state, now),
            ["selection"] = CapabilityPlanner.Replay(state, now),
            ["discovery"] = CapabilityPlanner.ReplayDiscovery(state),
            ["climate"] = ClimatePreparedness.Replay(state, now),
        };
    }

    private static Dictionary<string, object> ColonyDecisionsOp()
    {
        ColonyMindComponent state = ColonyMindComponent.For(RequireMap());
        state.journal ??= new DecisionJournal();
        string fault = state.RoundTripFault();
        if (fault != null) throw new System.IO.InvalidDataException($"live colony state will not reload: {fault}");
        return new Dictionary<string, object>
        {
            ["contract"] = JsonNode.Parse(ColonyDecisionContract.Definition),
            ["learning"] = new { mode = OutcomeLearning.Mode, model = OutcomeLearning.Model?.Id, status = OutcomeLearning.LoadStatus, contract_hash = ColonyDecisionContract.ContractHash },
            ["journal"] = JsonNode.Parse(state.journal.Serialize()),
            ["needs"] = System.Text.Json.JsonSerializer.SerializeToNode(state.needObservations, ColonyDecisionContract.Json),
            ["needs_dropped"] = state.needObservationDropped,
            ["capacity"] = System.Text.Json.JsonSerializer.SerializeToNode(state.capacityState, ColonyDecisionContract.Json),
            ["work_assignments"] = System.Text.Json.JsonSerializer.SerializeToNode(state.workAssignments, ColonyDecisionContract.Json),
            ["work_priorities"] = ColonyNeeds.ColonistsOf(state.map).Where(p => p.workSettings?.EverWork == true).ToDictionary(p => p.thingIDNumber.ToString(),
                p => new Dictionary<string, object>
                {
                    ["current"] = DefDatabase<WorkTypeDef>.AllDefsListForReading.ToDictionary(w => w.defName, w => p.workSettings.GetPriority(w)),
                    ["original"] = WaylithMinds.Narrative.NarrativeComponent.Instance?.MindOf(p, false)?.workOriginal,
                    ["owned"] = WaylithMinds.Narrative.NarrativeComponent.Instance?.MindOf(p, false)?.ownedWork,
                }),
            ["runtime_mods"] = LoadedModManager.RunningModsListForReading.Select(mod => new Dictionary<string, object>
            {
                ["package"] = mod.PackageId, ["root"] = mod.RootDir,
            }).ToList(),
        };
    }

    private static Dictionary<string, object> OutcomeModelOp(JsonObject args)
    {
        if (args["mode"] != null) OutcomeLearning.Configure(args["mode"].GetValue<string>(), args["seed"]?.GetValue<int>() ?? 0, args["model"]?.ToJsonString());
        OutcomeForecast forecast = args["forecast"] == null ? null : System.Text.Json.JsonSerializer.Deserialize<OutcomeForecast>(args["forecast"].ToJsonString(), ColonyDecisionContract.Json);
        if (forecast != null)
        {
            OutcomeLearning.Validate(forecast);
            if (forecast.Features.Length != ColonyDecisionContract.Current.Learning.Features.Count) throw new ArgumentException("wrong predictor feature count");
        }
        return new() { ["mode"] = OutcomeLearning.Mode, ["model"] = OutcomeLearning.Model?.Id,
            ["prediction"] = forecast == null ? null : System.Text.Json.JsonSerializer.SerializeToNode(OutcomeLearning.Predict(forecast, OutcomeLearning.Model), ColonyDecisionContract.Json) };
    }

    private static Dictionary<string, object> RefuelReport(Map map, Building building)
    {
        List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned.ToList();
        JobFailReason.Clear();
        var report = new Dictionary<string, object>
        {
            ["reach"] = colonists.Count(p => p.CanReach(building, PathEndMode.Touch, Danger.Deadly)),
            ["can"] = colonists.Count(p => p.CanReach(building, PathEndMode.Touch, Danger.Deadly) && RefuelWorkGiverUtility.CanRefuel(p, building)),
            ["colonists"] = colonists.Count,
        };
        JobFailReason.Clear();
        return report;
    }

    private static Dictionary<string, object> ColonyStatus()
    {
        Map map = RequireMap();
        ColonyNeeds needs = ColonyNeeds.Compute(map);
        WorkTypeDef cooking = DefDatabase<WorkTypeDef>.GetNamedSilentFail("Cooking");
        Pawn cook = Cook(map, cooking);
        var stocked = new SortedDictionary<string, int>();
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver))
        {
            if (thing.Spawned && thing.def.IsNutritionGivingIngestible)
            {
                stocked[thing.def.defName] = stocked.GetValueOrDefault(thing.def.defName) + thing.stackCount;
            }
        }
        var colonists = new List<Dictionary<string, object>>();
        int tended = 0;
        foreach (Pawn pawn in ColonyNeeds.ColonistsOf(map).OrderBy(p => p.thingIDNumber))
        {
            var priorities = new Dictionary<string, object>();
            if (pawn.workSettings != null && pawn.workSettings.EverWork)
            {
                foreach (WorkTypeDef work in DefDatabase<WorkTypeDef>.AllDefsListForReading)
                {
                    int priority = pawn.workSettings.GetPriority(work);
                    if (priority != 0)
                    {
                        priorities[work.defName] = priority;
                    }
                }
            }
            int tendedHere = pawn.health.hediffSet.hediffs.Count(hediff => hediff.IsTended());
            tended += tendedHere;
            colonists.Add(new Dictionary<string, object>
            {
                ["id"] = pawn.thingIDNumber,
                ["name"] = pawn.LabelShort,
                ["priorities"] = priorities,
                ["timetable"] = pawn.timetable?.times?.Select(t => t.defName).ToList(),
                ["has_bed"] = pawn.ownership?.OwnedBed != null,
                ["weapon"] = pawn.equipment?.Primary?.def.defName,
                ["starving"] = pawn.needs?.food?.Starving == true,
                ["malnutrition"] = Math.Round(pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Malnutrition)?.Severity ?? 0f, 3),
                ["bleed"] = Math.Round(pawn.health.hediffSet.BleedRateTotal, 4),
                ["needs_tend"] = pawn.health.HasHediffsNeedingTend(),
                ["tended"] = tendedHere,
                ["med_care"] = pawn.playerSettings?.medCare.ToString(),
                ["can_cook"] = cooking != null && !pawn.WorkTypeIsDisabled(cooking),
                ["cooking_priority"] = pawn.workSettings?.EverWork == true && cooking != null ? pawn.workSettings.GetPriority(cooking) : 0,
                ["job"] = pawn.CurJobDef?.defName,
                ["job_target"] = pawn.CurJob?.targetA.Thing?.LabelShort ?? "-",
                ["downed"] = pawn.Downed,
                ["hediffs"] = pawn.health.hediffSet.hediffs
                    .Where(hediff => hediff.def.isInfection || hediff.def.lethalSeverity > 0f || hediff.def.isBad)
                    .Select(hediff => $"{hediff.def.defName} {Math.Round(hediff.Severity, 2)}{(hediff.IsTended() ? " tended" : "")}")
                    .ToList(),
                ["mind"] = MindRecord(pawn, Find.TickManager.TicksGame),
                ["mood"] = Math.Round(pawn.needs?.mood?.CurLevel ?? 0f, 2),
                ["low_thoughts"] = LowThoughts(pawn),
            });
        }
        var food = new List<Dictionary<string, object>>();
        foreach (KeyValuePair<string, int> pair in stocked)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(pair.Key);
            int forbidden = 0;
            int reachable = 0;
            foreach (Thing thing in map.listerThings.ThingsOfDef(def))
            {
                if (!thing.Spawned)
                {
                    continue;
                }
                if (thing.IsForbidden(Faction.OfPlayer))
                {
                    forbidden += thing.stackCount;
                }
                else if (cook != null && cook.CanReach(thing, Verse.AI.PathEndMode.Touch, Danger.Deadly))
                {
                    reachable += thing.stackCount;
                }
            }
            food.Add(new Dictionary<string, object>
            {
                ["def"] = pair.Key,
                ["count"] = pair.Value,
                ["forbidden"] = forbidden,
                ["reachable"] = reachable,
                ["meal"] = def?.ingestible?.IsMeal == true,
            });
        }
        var stoves = new List<Dictionary<string, object>>();
        foreach (Building building in map.listerBuildings.allBuildingsColonist)
        {
            CompRefuelable fuel = building.TryGetComp<CompRefuelable>();
            if (fuel == null)
            {
                continue;
            }
            stoves.Add(new Dictionary<string, object>
            {
                ["def"] = building.def.defName,
                ["pos"] = new[] { building.Position.x, building.Position.z },
                ["fuel"] = Math.Round(fuel.Fuel, 1),
                ["capacity"] = Math.Round(fuel.Props.fuelCapacity, 1),
                ["has_fuel"] = fuel.HasFuel,
                ["auto_refuel"] = fuel.allowAutoRefuel,
                ["usable"] = building is not Building_WorkTable table || table.CurrentlyUsableForBills(),
                ["target"] = Math.Round(fuel.TargetFuelLevel, 1),
                ["should_refuel"] = fuel.ShouldAutoRefuelNow,
                ["roofed"] = building.Position.Roofed(map),
                ["designations"] = map.designationManager.AllDesignationsOn(building).Select(d => d.def.defName).ToList(),
                ["refuelers"] = RefuelReport(map, building),
            });
        }
        var cookHistory = ColonyMindComponent.For(map)?.cookJobs.Select(entry => new Dictionary<string, object>
        {
            ["tick"] = entry.tick,
            ["name"] = entry.name,
            ["job"] = entry.job,
            ["target"] = entry.target,
        }).ToList() ?? new List<Dictionary<string, object>>();
        var zones = map.zoneManager.AllZones.Select(zone => new Dictionary<string, object>
        {
            ["type"] = ZoneType(zone),
            ["cells"] = zone.CellCount,
            ["plant"] = (zone as Zone_Growing)?.GetPlantDefToGrow()?.defName,
        }).ToList();
        var blueprints = new SortedDictionary<string, int>();
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame)))
        {
            if (thing.Faction == Faction.OfPlayer && thing is (Blueprint_Build or Frame))
            {
                string def = thing.def.entityDefToBuild.defName;
                blueprints[def] = blueprints.GetValueOrDefault(def) + 1;
            }
        }
        var buildings = new SortedDictionary<string, int>();
        var bills = new List<Dictionary<string, object>>();
        foreach (Building building in map.listerBuildings.allBuildingsColonist)
        {
            if (building is Frame)
            {
                continue;
            }
            buildings[building.def.defName] = buildings.GetValueOrDefault(building.def.defName) + 1;
            if (building is IBillGiver giver && giver.BillStack != null)
            {
                bills.AddRange(giver.BillStack.Bills.Select(bill => BillRecord(building, bill, stocked)));
            }
        }
        var rooms = new SortedDictionary<string, int>();
        foreach (Room room in map.regionGrid.AllRooms)
        {
            if (room.ProperRoom && !room.PsychologicallyOutdoors && room.Role != null && room.Role != RoomRoleDefOf.None)
            {
                rooms[room.Role.defName] = rooms.GetValueOrDefault(room.Role.defName) + 1;
            }
        }
        var heating = new SortedDictionary<string, int>();
        foreach (Building building in map.listerBuildings.allBuildingsColonist)
        {
            CompHeatPusher pusher = building.TryGetComp<CompHeatPusher>();
            if (pusher != null && pusher.Props.heatPerSecond > 0f)
            {
                heating[building.def.defName] = heating.GetValueOrDefault(building.def.defName) + 1;
            }
        }
        var chronicle = Chronicle.Instance?.Entries.Where(entry => entry.kind == Chronicle.Decision || entry.kind == Chronicle.Request)
            .Select(entry => new Dictionary<string, object> { ["tick"] = entry.tick, ["kind"] = entry.kind, ["pawn"] = entry.pawnId, ["name"] = entry.pawnName, ["text"] = entry.text, ["reason"] = entry.reason }).ToList()
            ?? new List<Dictionary<string, object>>();
        ColonyMindComponent colony = ColonyMindComponent.For(map);
        ColonyView colonyView = colony != null && ColonyMindComponent.Enabled ? colony.View(Find.TickManager.TicksGame) : null;
        List<Dictionary<string, object>> deaths = Telemetry.RecentDeaths.Select(DeathRecord).ToList();
        List<Dictionary<string, object>> colonistDeaths = Telemetry.ColonistDeaths.Select(DeathRecord).ToList();
        return new Dictionary<string, object>
        {
            ["threat"] = new Dictionary<string, object>
            {
                ["danger"] = map.dangerWatcher.DangerRating.ToString(),
                ["hostile_pawns"] = map.attackTargetsCache.TargetsHostileToColony.Count(t => t is Pawn hostile && !hostile.Dead && !hostile.Downed),
                ["close_hostiles"] = map.mapPawns.FreeColonistsSpawned.Where(p => p.mindState?.anyCloseHostilesRecently == true).Select(p => p.thingIDNumber).ToList(),
            },
            ["colonists"] = colonists,
            ["zones"] = zones,
            ["blueprints"] = blueprints,
            ["buildings"] = buildings,
            ["bills"] = bills,
            ["food"] = food,
            ["stoves"] = stoves,
            ["cook"] = cook?.LabelShort,
            ["cook_jobs"] = cookHistory,
            ["rooms"] = rooms,
            ["heating"] = heating,
            ["cold_risk_days"] = Math.Round(needs.ColdRiskDays, 1),
            ["warm_shortfall"] = needs.WarmShortfall,
            ["tended"] = tended,
            ["stock"] = new Dictionary<string, object>
            {
                ["wood"] = needs.Wood,
                ["wood_free"] = needs.Available(ThingDefOf.WoodLog),
                ["steel"] = needs.Steel,
                ["steel_free"] = needs.Available(ThingDefOf.Steel),
                ["stone"] = needs.Stone,
                ["stone_stuff"] = needs.StoneStuff?.defName,
                ["medicine"] = needs.Medicine,
            },
            ["planned_rooms"] = colony?.rooms.Select(room => $"{room.role}{(RoomPlanner.Built(map, room) ? "" : " unbuilt")}").ToList() ?? new List<string>(),
            ["biome"] = map.Biome?.defName,
            ["raiders"] = map.attackTargetsCache.TargetsHostileToColony.Count(t => t.Thing is Pawn p && p.RaceProps.Humanlike && p.Faction != null && p.Spawned && !p.Dead && !p.Downed),
            ["outdoor_temp"] = Math.Round(map.mapTemperature.OutdoorTemp, 1),
            ["meals_cooked"] = ColonyRecord(RecordDefOf.MealsCooked),
            ["tends"] = ColonyRecord(RecordDefOf.TimesTendedOther),
            ["chronicle"] = chronicle,
            ["deaths"] = new Dictionary<string, object>
            {
                ["count"] = Telemetry.DeathCount, ["recent"] = deaths, ["hostile"] = Telemetry.HostileDeaths,
                ["colonist_count"] = colonistDeaths.Count, ["colonists"] = colonistDeaths,
            },
            ["mental"] = new Dictionary<string, object> { ["breaks"] = Telemetry.MentalBreaks, ["states"] = Telemetry.MentalStates },
            ["eats"] = Telemetry.Eats,
            ["wards"] = new Dictionary<string, object>
            {
                ["prisoners"] = map.mapPawns.PrisonersOfColonySpawnedCount,
                ["capturable"] = PrisonPlan.Capturable(map).Count,
                ["recruiting"] = PrisonPlan.Unasked(map).Count,
                ["spot"] = PrisonPlan.HasSpot(map),
            },
            ["nutrition_days"] = Math.Round(ColonyNeeds.NutritionDaysOf(map), 2),
            ["grow_days_left"] = Math.Round(needs.GrowDaysLeft, 1),
            ["roles"] = Authority.Report(map),
            ["leader"] = colonyView?.Leader == null ? null : HolderRecord(colonyView.Leader),
            ["moralist"] = colonyView?.Moralist == null ? null : HolderRecord(colonyView.Moralist),
            ["deliberation"] = new Dictionary<string, object>
            {
                ["count"] = colony?.deliberations ?? 0,
                ["mean_ms"] = colony == null || colony.deliberations == 0 ? 0.0 : Math.Round(colony.deliberationMs / colony.deliberations, 4),
                ["max_ms"] = Math.Round(colony?.deliberationMaxMs ?? 0.0, 4),
                ["asked"] = colony?.asked ?? 0,
                ["accepted"] = colony?.accepted ?? 0,
                ["refused"] = colony?.refused ?? 0,
            },
            ["skips"] = colony?.skips.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value) ?? new Dictionary<string, int>(),
            ["last_skip"] = colony?.lastSkip,
            ["last_skip_tick"] = colony?.lastSkipTick ?? -1,
        };
    }

    private static List<string> LowThoughts(Pawn pawn)
    {
        return Telemetry.LowThoughts(pawn).Select(pair => $"{pair.def} {Math.Round(pair.offset, 1)}").ToList();
    }

    private static Dictionary<string, object> DeathRecord(Telemetry.DeathRecord death) => new()
    {
        ["tick"] = death.Tick,
        ["id"] = death.Id,
        ["name"] = death.Name,
        ["faction"] = death.Faction,
        ["role"] = death.Role,
        ["cause"] = death.Cause,
        ["killer"] = death.Killer,
        ["instigator"] = death.Instigator,
        ["pos"] = death.Pos.IsValid ? new[] { death.Pos.x, death.Pos.z } : null,
        ["mental"] = death.Mental,
    };

    private static int ColonyRecord(RecordDef def)
    {
        return PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead
            .Where(pawn => pawn.RaceProps?.Humanlike == true && pawn.Faction == Faction.OfPlayer && pawn.records != null)
            .Distinct()
            .Sum(pawn => pawn.records.GetAsInt(def));
    }

    private static Dictionary<string, object> AssignRole(JsonObject args)
    {
        Map map = RequireMap();
        if (!ModsConfig.IdeologyActive)
        {
            throw new InvalidOperationException("Ideology is not active");
        }
        string wanted = Str(args, "role");
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        Pawn chosen = args["pawn"] == null ? null : FindPawn(map, Int(args, "pawn"));
        if (args["pawn"] != null && (chosen == null || !colonists.Contains(chosen)))
        {
            throw new ArgumentException("pawn must be a living colonist on the map");
        }
        IEnumerable<Pawn> candidates = chosen != null ? new[] { chosen }
            : colonists.Where(pawn => Authority.RoleOf(pawn) == null)
                .OrderByDescending(pawn => pawn.skills?.GetSkill(SkillDefOf.Social).Level ?? 0)
                .ThenBy(pawn => pawn.thingIDNumber);
        var seen = new List<string>();
        foreach (Pawn pawn in candidates)
        {
            Precept_Role role = pawn.Ideo?.PreceptsListForReading.OfType<Precept_Role>().FirstOrDefault(precept => RoleMatches(precept, wanted));
            if (role == null)
            {
                seen.Add($"{pawn.LabelShort}: no {wanted} role in {pawn.Ideo?.name ?? "no ideoligion"}");
                continue;
            }
            role.RecacheActivity();
            if (!role.Active || !pawn.IsFreeNonSlaveColonist || !role.RequirementsMet(pawn))
            {
                seen.Add($"{pawn.LabelShort}: {role.def.defName} active {role.Active}, requirements met {role.RequirementsMet(pawn)}");
                continue;
            }
            Authority.RoleOf(pawn)?.Unassign(pawn, false);
            role.Assign(pawn, addThoughts: true);
            ColonyMindComponent.For(map)?.Dirty(ViewDirty.People);
            return new Dictionary<string, object>
            {
                ["assigned"] = role.IsAssigned(pawn),
                ["id"] = pawn.thingIDNumber,
                ["name"] = pawn.LabelShort,
                ["role"] = role.def.defName,
                ["title"] = role.LabelCap,
            };
        }
        return new Dictionary<string, object> { ["assigned"] = false, ["why"] = seen };
    }

    private static bool RoleMatches(Precept_Role role, string wanted)
    {
        return wanted switch
        {
            "leader" => role.def.leaderRole,
            "moralist" => Authority.IsMoralist(role),
            _ => role.def.defName == wanted,
        };
    }

    private static Dictionary<string, object> Delegate(JsonObject args)
    {
        Map map = RequireMap();
        Pawn from = FindPawn(map, Int(args, "from"));
        Pawn to = FindPawn(map, Int(args, "to"));
        if (from == null || to == null || from == to || !from.IsFreeColonist || !to.IsFreeColonist)
        {
            throw new ArgumentException("from and to must be two different living colonists on the map");
        }
        string kind = Str(args, "kind");
        if (!Concerns.Kinds.Contains(kind) && kind != Concerns.Rest)
        {
            throw new ArgumentException($"{kind} is not a concern kind");
        }
        int grudge = args["grudge"]?.GetValue<int>() ?? 0;
        ThoughtDef insult = DefDatabase<ThoughtDef>.GetNamed("Insulted");
        for (int i = 0; i < grudge; i++)
        {
            to.needs?.mood?.thoughts?.memories?.TryGainMemory(insult, from);
        }
        ColonyMindComponent state = ColonyMindComponent.For(map) ?? throw new InvalidOperationException("the colony component is missing");
        PawnMind mind = NarrativeComponent.Instance?.MindOf(from, true) ?? throw new InvalidOperationException("the narrative component is missing");
        int now = Find.TickManager.TicksGame;
        mind.asks.RemoveAll(ask => ask.kind == kind && ask.to == to.thingIDNumber);
        AskOutcome outcome = Delegation.Weigh(to, from);
        int refused = state.refused;
        bool asked = Delegation.Ask(from, mind, to, kind, null, OptionalStr(args, "reason") ?? kind, state.View(now), now);
        return new Dictionary<string, object>
        {
            ["asked"] = asked,
            ["accepted"] = asked && state.refused == refused,
            ["opinion"] = Math.Round(outcome.Opinion, 1),
            ["mood"] = Math.Round(outcome.Mood, 3),
            ["score"] = Math.Round(outcome.Score, 3),
        };
    }

    private static Dictionary<string, object> HolderRecord(Authority.Holder holder)
    {
        return new Dictionary<string, object>
        {
            ["id"] = holder.Pawn?.thingIDNumber ?? -1,
            ["name"] = holder.Pawn?.LabelShort,
            ["role"] = holder.Role?.def.defName,
            ["title"] = holder.Title,
            ["speaker"] = holder.Speaker,
            ["why"] = holder.Why,
        };
    }

    private static Dictionary<string, object> MindRecord(Pawn pawn, int now)
    {
        PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn.thingIDNumber);
        return new Dictionary<string, object>
        {
            ["decisions"] = ColonyMindComponent.For(pawn.MapHeld)?.decisionsBy.GetValueOrDefault(pawn.thingIDNumber) ?? 0,
            ["last_decisions"] = mind?.decisions.Select(d => $"{d.kind}: {d.text}").ToList() ?? new List<string>(),
            ["tasks"] = mind?.tasks.Where(t => t.Open(now)).Select(t => new Dictionary<string, object>
            {
                ["kind"] = t.kind,
                ["work"] = t.work,
                ["from"] = t.fromName,
                ["hours_left"] = Math.Round((t.until - now) / (double)GenDate.TicksPerHour, 1),
                ["done"] = t.done,
            }).ToList() ?? new List<Dictionary<string, object>>(),
            ["concerns"] = mind?.concerns.Select(c => new Dictionary<string, object>
            {
                ["kind"] = c.kind,
                ["utility"] = Math.Round(c.utility, 3),
                ["threshold"] = Math.Round(c.threshold, 3),
                ["authority"] = c.authority,
            }).ToList() ?? new List<Dictionary<string, object>>(),
            ["role"] = Authority.RoleOf(pawn)?.def.defName,
        };
    }

    private static Pawn Cook(Map map, WorkTypeDef cooking)
    {
        if (cooking == null)
        {
            return null;
        }
        List<Pawn> cooks = ColonyNeeds.ColonistsOf(map)
            .Where(pawn => pawn.workSettings?.EverWork == true && !pawn.WorkTypeIsDisabled(cooking))
            .ToList();
        return cooks.Where(pawn => pawn.workSettings.GetPriority(cooking) is > 0 and <= 2)
            .OrderByDescending(pawn => pawn.skills?.GetSkill(SkillDefOf.Cooking).Level ?? 0)
            .FirstOrDefault()
            ?? cooks.OrderByDescending(pawn => pawn.skills?.GetSkill(SkillDefOf.Cooking).Level ?? 0).FirstOrDefault();
    }

    private static Dictionary<string, object> BillRecord(Building bench, Bill bill, SortedDictionary<string, int> stocked)
    {
        var production = bill as Bill_Production;
        int? target = production == null ? null
            : production.repeatMode == BillRepeatModeDefOf.TargetCount ? production.targetCount
            : production.repeatMode == BillRepeatModeDefOf.RepeatCount ? production.repeatCount
            : null;
        var accepts = stocked.Where(pair => bill.IsFixedOrAllowedIngredient(DefDatabase<ThingDef>.GetNamedSilentFail(pair.Key))).Select(pair => pair.Key).ToList();
        var rejects = stocked.Where(pair => !bill.IsFixedOrAllowedIngredient(DefDatabase<ThingDef>.GetNamedSilentFail(pair.Key))).Select(pair => pair.Key).ToList();
        return new Dictionary<string, object>
        {
            ["bench"] = bench.def.defName,
            ["recipe"] = bill.recipe.defName,
            ["mode"] = production?.repeatMode.defName,
            ["target"] = target,
            ["products"] = production == null ? null : production.recipe.WorkerCounter.CountProducts(production),
            ["unpause"] = production?.unpauseWhenYouHave,
            ["radius"] = Math.Round(bill.ingredientSearchRadius, 0),
            ["should_do"] = bill.ShouldDoNow(),
            ["suspended"] = bill.suspended,
            ["paused"] = production?.paused == true,
            ["accepts"] = accepts,
            ["rejects"] = rejects,
        };
    }

    private static string ZoneType(Zone zone)
    {
        return zone switch
        {
            Zone_Stockpile => "stockpile",
            Zone_Growing => "growing",
            _ => zone.GetType().Name.Replace("Zone_", "").ToLowerInvariant(),
        };
    }

    private static Dictionary<string, object> SetPolicy(JsonObject args)
    {
        PostureMode mode = PosturePolicies.Parse(Str(args, "policy"));
        float? temperature = args["temperature"]?.GetValue<float>();
        if (mode != PostureMode.Vanilla && !PostureContract.Loaded)
        {
            throw new InvalidOperationException("the posture contract did not load, see the game log");
        }
        PosturePolicies.Set(mode, temperature);
        return new Dictionary<string, object>();
    }

    private static double? Round(float? value)
    {
        return value.HasValue ? Math.Round(value.Value, 4) : null;
    }

    private static double? NearestHostile(Pawn pawn, List<Pawn> spawned)
    {
        if (!pawn.Spawned)
        {
            return null;
        }
        float best = float.MaxValue;
        foreach (Pawn other in spawned)
        {
            if (other != pawn && !other.Dead && !other.Downed && other.HostileTo(pawn))
            {
                best = Math.Min(best, pawn.Position.DistanceTo(other.Position));
            }
        }
        return best == float.MaxValue ? null : Math.Round(best, 2);
    }

    private static Pawn FindPawn(Map map, int id)
    {
        foreach (Pawn pawn in map.mapPawns.AllPawns)
        {
            if (pawn.thingIDNumber == id)
            {
                return pawn;
            }
        }
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse))
        {
            if (thing is Corpse corpse && corpse.InnerPawn?.thingIDNumber == id)
            {
                return corpse.InnerPawn;
            }
        }
        return null;
    }

    private static Dictionary<string, object> SpawnPawn(JsonObject args)
    {
        Map map = RequireMap();
        PawnSpec spec = Spec(args);
        Faction faction = ResolveFaction(OptionalStr(args, "faction"));
        IntVec3 cell = args["pos"] is JsonArray pos ? new IntVec3((int)pos[0], 0, (int)pos[1]) : RandomStandableCell(map);
        if (!cell.InBounds(map))
        {
            throw new ArgumentException($"pos {cell} is outside the map");
        }
        string guest = OptionalStr(args, "guest");
        GuestStatus? status = guest switch
        {
            null or "" => null,
            "prisoner" => GuestStatus.Prisoner,
            "guest" => GuestStatus.Guest,
            _ => throw new ArgumentException($"guest must be prisoner or guest, not {guest}"),
        };
        if (status != null && (faction == null || faction == Faction.OfPlayer))
        {
            throw new ArgumentException("a prisoner or guest needs a faction other than the player");
        }
        Pawn pawn = MakePawn(spec, faction, false);
        GenSpawn.Spawn(pawn, cell, map);
        if (status != null)
        {
            pawn.guest.SetGuestStatus(Faction.OfPlayer, status.Value);
        }
        return new Dictionary<string, object> { ["id"] = pawn.thingIDNumber };
    }

    internal static PawnSpec Spec(JsonObject args)
    {
        var spec = new PawnSpec
        {
            Kind = Def<PawnKindDef>(Str(args, "kind")),
            Traits = (args["traits"] as JsonArray)?.Select(t => ParseTrait((string)t)).ToList() ?? new List<(TraitDef, int)>(),
        };
        spec.ReplaceTraits = args["traits_replace"]?.GetValue<bool>() ?? spec.Traits.Count > 0;
        string xenotype = OptionalStr(args, "xenotype");
        spec.Xenotype = xenotype.NullOrEmpty() ? null : Def<XenotypeDef>(xenotype);
        spec.Genes = (args["genes"] as JsonArray)?.Select(g => Def<GeneDef>((string)g)).ToList() ?? new List<GeneDef>();
        if ((spec.Xenotype != null || spec.Genes.Count > 0) && !ModsConfig.BiotechActive)
        {
            throw new ArgumentException("xenotype and genes need Biotech");
        }
        string weaponName = OptionalStr(args, "weapon");
        spec.Weapon = weaponName.NullOrEmpty() ? null : Def<ThingDef>(weaponName);
        if (spec.Weapon != null && !spec.Weapon.IsWeapon)
        {
            throw new ArgumentException($"{weaponName} is not a weapon");
        }
        return spec;
    }

    internal static List<PawnSpec> Specs(JsonObject args, string key)
    {
        if (args[key] == null)
        {
            return new List<PawnSpec>();
        }
        JsonArray list = args[key] as JsonArray ?? throw new ArgumentException($"{key} must be a list");
        return list.Select(node => Spec(node as JsonObject ?? throw new ArgumentException($"{key} entries must be objects"))).ToList();
    }

    internal static Pawn MakePawn(PawnSpec spec, Faction faction, bool mustBeCapableOfViolence)
    {
        Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(spec.Kind, faction, forceGenerateNewPawn: true, mustBeCapableOfViolence: mustBeCapableOfViolence, forcedXenotype: spec.Xenotype));
        if (spec.ReplaceTraits)
        {
            ClearTraits(pawn);
        }
        foreach (GeneDef gene in spec.Genes)
        {
            if (pawn.genes == null)
            {
                throw new InvalidOperationException($"{spec.Kind.defName} has no genes");
            }
            pawn.genes.AddGene(gene, xenogene: true);
        }
        foreach ((TraitDef def, int degree) in spec.Traits)
        {
            ForceTrait(pawn, def, degree);
        }
        if (spec.Weapon != null)
        {
            if (pawn.equipment == null)
            {
                throw new InvalidOperationException($"{spec.Kind.defName} cannot hold equipment");
            }
            pawn.equipment.DestroyAllEquipment();
            ThingWithComps weapon = (ThingWithComps)ThingMaker.MakeThing(spec.Weapon, GenStuff.DefaultStuffFor(spec.Weapon));
            pawn.equipment.AddEquipment(weapon);
            CeBridge.Supply(pawn, weapon);
        }
        return pawn;
    }

    private static void ClearTraits(Pawn pawn)
    {
        if (pawn.story?.traits == null)
        {
            throw new InvalidOperationException($"{pawn.kindDef.defName} has no traits");
        }
        foreach (Trait trait in pawn.story.traits.allTraits.Where(t => t.sourceGene == null).ToList())
        {
            pawn.story.traits.RemoveTrait(trait);
        }
    }

    private static Faction ResolveFaction(string name)
    {
        switch (name)
        {
            case null or "":
                return null;
            case "player":
                return Faction.OfPlayer;
            case "hostile":
                return Find.FactionManager.RandomEnemyFaction(allowHidden: false, allowDefeated: false, allowNonHumanlike: false)
                    ?? throw new InvalidOperationException("no humanlike faction is hostile to the player");
            default:
                return Find.FactionManager.FirstFactionOfDef(Def<FactionDef>(name)) ?? throw new InvalidOperationException($"no faction of def {name} in this world");
        }
    }

    private static (TraitDef, int) ParseTrait(string text)
    {
        string[] parts = text.Split(':');
        TraitDef def = Def<TraitDef>(parts[0]);
        if (parts.Length > 1)
        {
            return (def, int.Parse(parts[1]));
        }
        return (def, def.degreeDatas.Any(d => d.degree == 0) ? 0 : def.degreeDatas[0].degree);
    }

    private static Dictionary<string, object> SpawnItem(JsonObject args)
    {
        Map map = RequireMap();
        string name = Str(args, "def");
        ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(name) ?? throw new ArgumentException($"{name} is not a thing def");
        int count = Math.Max(1, Int(args, "count"));
        bool minified = args["minified"]?.GetValue<bool>() ?? false;
        IntVec3 cell = args["pawn"] == null ? map.Center : FindPawn(map, Int(args, "pawn")).Position;
        if (!CellFinder.TryFindRandomCellNear(cell, map, 8, c => c.Standable(map) && !c.Fogged(map), out IntVec3 spot))
        {
            throw new ArgumentException("no free cell near the pawn");
        }
        Thing made = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
        made.stackCount = Math.Min(count, def.stackLimit);
        if (minified)
        {
            Thing wrapped = made.MakeMinified();
            GenSpawn.Spawn(wrapped, spot, map);
            return new Dictionary<string, object> { ["def"] = def.defName, ["minified"] = true, ["id"] = wrapped.thingIDNumber, ["at"] = new[] { spot.x, spot.z } };
        }
        if (!GenPlace.TryPlaceThing(made, spot, map, ThingPlaceMode.Near, out Thing placed))
        {
            throw new ArgumentException($"no room to drop {def.defName} near {spot}");
        }
        return new Dictionary<string, object>
        {
            ["def"] = def.defName,
            ["minified"] = false,
            ["id"] = placed.thingIDNumber,
            ["at"] = new[] { placed.Position.x, placed.Position.z },
        };
    }

    private static Dictionary<string, object> AddTrait(JsonObject args)
    {
        Pawn pawn = TraitPawn(args);
        (TraitDef def, int degree) = ParseTrait(Str(args, "trait"));
        if (args["degree"] != null)
        {
            degree = Int(args, "degree");
        }
        ForceTrait(pawn, def, degree);
        return TraitRecord(pawn);
    }

    private static Dictionary<string, object> AddPrecept(JsonObject args)
    {
        Map map = RequireMap();
        int id = Int(args, "id");
        Pawn pawn = FindPawn(map, id) ?? throw new ArgumentException($"no pawn with id {id} on the map");
        Ideo ideo = pawn.Ideo ?? throw new ArgumentException($"{pawn.LabelShort} has no ideo");
        PreceptDef def = Def<PreceptDef>(Str(args, "precept"));
        if (ideo.PreceptsListForReading.Any(p => p.def == def))
        {
            throw new ArgumentException($"{ideo.name} already has {def.defName}");
        }
        ideo.AddPrecept(PreceptMaker.MakePrecept(def), init: true);
        Temperament.InvalidateAll();
        return new Dictionary<string, object>
        {
            ["ideo"] = ideo.name,
            ["added"] = def.defName,
            ["precepts"] = ideo.PreceptsListForReading.Select(p => p.def.defName).ToList(),
        };
    }

    private static Dictionary<string, object> RemoveTrait(JsonObject args)
    {
        Pawn pawn = TraitPawn(args);
        TraitDef def = Def<TraitDef>(Str(args, "trait"));
        Trait trait = pawn.story.traits.GetTrait(def) ?? throw new ArgumentException($"{pawn.LabelShort} has no trait {def.defName}");
        pawn.story.traits.RemoveTrait(trait);
        return TraitRecord(pawn);
    }

    private static Pawn TraitPawn(JsonObject args)
    {
        Map map = RequireMap();
        int id = Int(args, "id");
        Pawn pawn = FindPawn(map, id) ?? throw new ArgumentException($"no pawn with id {id} on the map");
        if (pawn.story?.traits == null)
        {
            throw new ArgumentException($"{pawn.kindDef.defName} has no traits");
        }
        return pawn;
    }

    private static Dictionary<string, object> TraitRecord(Pawn pawn)
    {
        return new Dictionary<string, object>
        {
            ["id"] = pawn.thingIDNumber,
            ["traits"] = TraitRows(pawn),
            ["temperament"] = PostureContract.Loaded ? AxisMap(Temperament.Compute(pawn)) : null,
        };
    }

    private static List<Dictionary<string, object>> TraitRows(Pawn pawn)
    {
        return pawn.story?.traits?.allTraits.Select(t => new Dictionary<string, object> { ["def"] = t.def.defName, ["degree"] = t.Degree }).ToList()
            ?? new List<Dictionary<string, object>>();
    }

    private static void ForceTrait(Pawn pawn, TraitDef def, int degree)
    {
        if (pawn.story?.traits == null)
        {
            throw new InvalidOperationException($"{pawn.kindDef.defName} has no traits");
        }
        if (!def.degreeDatas.Any(d => d.degree == degree))
        {
            throw new ArgumentException($"trait {def.defName} has no degree {degree}");
        }
        foreach (Trait existing in pawn.story.traits.allTraits.Where(t => t.def == def || t.def.ConflictsWith(def)).ToList())
        {
            pawn.story.traits.RemoveTrait(existing);
        }
        pawn.story.traits.GainTrait(new Trait(def, degree, forced: true));
    }

    private static IntVec3 RandomStandableCell(Map map)
    {
        if (!CellFinder.TryFindRandomCell(map, c => c.Standable(map) && !c.Fogged(map), out IntVec3 cell))
        {
            throw new InvalidOperationException("no standable unfogged cell on the map");
        }
        return cell;
    }

    private static Dictionary<string, object> SpawnRaid(JsonObject args)
    {
        List<int> ids = FireRaid(RequireMap(), args).Select(p => p.thingIDNumber).ToList();
        return new Dictionary<string, object> { ["ids"] = ids };
    }

    private static Dictionary<string, object> DownPawn(JsonObject args)
    {
        Pawn pawn = FindPawn(RequireMap(), Int(args, "id")) ?? throw new ArgumentException($"no pawn with id {Int(args, "id")} on the map");
        if (!pawn.Downed && !pawn.Dead)
        {
            HealthUtility.DamageUntilDowned(pawn, allowBleedingWounds: false);
        }
        return new Dictionary<string, object> { ["id"] = pawn.thingIDNumber, ["downed"] = pawn.Downed, ["dead"] = pawn.Dead };
    }

    private static Dictionary<string, object> ArrestProbe(JsonObject args)
    {
        Map map = RequireMap();
        Pawn victim = FindPawn(map, Int(args, "id"));
        Pawn arrestor = ColonyNeeds.ColonistsOf(map).FirstOrDefault();
        if (victim == null || arrestor == null)
        {
            return new Dictionary<string, object>
            {
                ["victim_found"] = victim != null,
                ["arrestor_found"] = arrestor != null,
                ["all_pawns"] = map.mapPawns.AllPawns.Count,
                ["colonists"] = ColonyNeeds.ColonistsOf(map).Count,
                ["spawned"] = map.mapPawns.AllPawnsSpawned.Count,
            };
        }
        bool bedFound = CaptureUtility.TryGetBed(arrestor, victim, out Thing bed);
        if (args["order"]?.GetValue<bool>() == true)
        {
            CaptureUtility.OrderArrest(arrestor, victim);
        }
        System.Reflection.MethodInfo canBeArrested = AccessTools.AllTypes()
            .SelectMany(type => type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance))
            .FirstOrDefault(method => method.Name == "CanBeArrestedBy" && method.GetParameters().Length == 2);
        object arrested = canBeArrested == null ? "no method"
            : canBeArrested.Invoke(null, new object[] { victim, arrestor });
        return new Dictionary<string, object>
        {
            ["arrestor"] = arrestor.LabelShort,
            ["job"] = arrestor.CurJobDef?.defName,
            ["end"] = arrestor.jobs.curDriver?.CurToilString,
            ["bed"] = bedFound ? bed.LabelShort : "none",
            ["can_be_arrested"] = arrested?.ToString(),
            ["declared_by"] = canBeArrested?.DeclaringType?.FullName,
            ["can_reach_bed"] = bedFound && arrestor.CanReach(bed, PathEndMode.OnCell, Danger.Deadly),
            ["can_reserve_victim"] = arrestor.CanReserveAndReach(victim, PathEndMode.OnCell, Danger.Deadly),
            ["medical_rest"] = HealthAIUtility.ShouldSeekMedicalRest(victim),
            ["downed"] = victim.Downed,
            ["prisoner"] = victim.IsPrisoner,
            ["faction"] = victim.Faction?.Name,
            ["host"] = victim.HostFaction?.Name,
            ["aggro"] = victim.InAggroMentalState,
        };
    }

    private static Dictionary<string, object> SeedProbe()
    {
        Map map = RequireMap();
        List<ThingDef> locked = BuildPlanner.LockedCrops(map);
        List<ThingDef> unlockers = locked.SelectMany(Sowing.Unlockers).Distinct().ToList();
        return new Dictionary<string, object>
        {
            ["present"] = locked.Count > 0,
            ["locked"] = locked.Count,
            ["crops"] = locked.Select(def => def.defName).ToList(),
            ["recipes"] = unlockers.SelectMany(CapabilityIndex.Recipes).Distinct().Take(8)
                .Select(recipe => $"{recipe.defName} avail={recipe.AvailableNow} users={string.Join(",", CapabilityIndex.Users(recipe).Select(def => def.defName))}").ToList(),
            ["bundles"] = unlockers.Sum(def => map.listerThings.ThingsOfDef(def).Count),
        };
    }

    private static Dictionary<string, object> JoinProbe()
    {
        Map map = RequireMap();
        IncidentWorker worker = IncidentDefOf.WandererJoin.Worker;
        int before = map.mapPawns.AllPawnsSpawned.Count;
        int colonistsBefore = map.mapPawns.FreeColonistsSpawnedCount;
        IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.Misc, map);
        parms.forced = true;
        string error = null;
        bool fired = false;
        try
        {
            fired = worker.TryExecute(parms);
        }
        catch (System.Exception e)
        {
            error = e.ToString();
        }
        return new Dictionary<string, object>
        {
            ["worker"] = worker.GetType().FullName,
            ["pawn_kind"] = IncidentDefOf.WandererJoin.pawnKind?.defName,
            ["target"] = parms.target?.GetType().Name,
            ["fired"] = fired,
            ["error"] = error,
            ["before"] = before,
            ["after"] = map.mapPawns.AllPawnsSpawned.Count,
            ["colonists_before"] = colonistsBefore,
            ["colonists_after"] = map.mapPawns.FreeColonistsSpawnedCount,
            ["entry_cell"] = map.mapPawns.AllPawnsSpawned.Count(p => p.Faction != null),
        };
    }

    private static Dictionary<string, object> PrisonProbe()
    {        Map map = RequireMap();
        var beds = map.listerBuildings.allBuildingsColonist.OfType<Building_Bed>().Select(bed => new Dictionary<string, object>
        {
            ["def"] = bed.def.defName,
            ["pos"] = new[] { bed.Position.x, bed.Position.z },
            ["for_prisoners"] = bed.ForPrisoners,
            ["in_cell"] = bed.Position.IsInPrisonCell(map),
            ["room"] = bed.Position.GetRoom(map)?.Role?.defName,
            ["proper"] = bed.Position.GetRoom(map)?.ProperRoom ?? false,
            ["forbidden"] = bed.IsForbidden(Faction.OfPlayer),
        }).ToList();
        Pawn victim = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.Downed && p.Faction != null && p.Faction != Faction.OfPlayer);
        Pawn warden = ColonyNeeds.ColonistsOf(map).FirstOrDefault();
        return new Dictionary<string, object>
        {
            ["beds"] = beds,
            ["victim"] = victim?.thingIDNumber,
            ["bed"] = victim == null || warden == null ? null : CaptureUtility.TryGetBed(warden, victim, out Thing bed) ? bed.LabelShort : "none",
            ["prisoners"] = map.mapPawns.PrisonersOfColonySpawned.Select(p => new Dictionary<string, object>
            {
                ["id"] = p.thingIDNumber,
                ["name"] = p.LabelShort,
                ["mode"] = p.guest?.ExclusiveInteractionMode?.defName,
                ["recruitable"] = p.guest?.Recruitable,
                ["scheduled"] = p.guest?.ScheduledForInteraction,
                ["resistance"] = Math.Round(p.guest?.Resistance ?? 0f, 2),
                ["will"] = Math.Round(p.guest?.will ?? 0f, 2),
                ["secure"] = p.guest?.PrisonerIsSecure,
                ["in_cell"] = p.Position.IsInPrisonCell(map),
            }).ToList(),
            ["warden_priority"] = map.mapPawns.FreeColonistsSpawned.ToDictionary(p => p.LabelShort, p => p.workSettings?.GetPriority(WorkTypeDefOf.Warden) ?? 0),
            ["downed"] = map.mapPawns.AllPawnsSpawned.Where(p => p.Downed && !p.Dead).Select(p => new Dictionary<string, object>
            {
                ["id"] = p.thingIDNumber,
                ["humanlike"] = p.RaceProps.Humanlike,
                ["faction"] = p.Faction?.Name,
                ["host"] = p.HostFaction?.Name,
                ["guest"] = p.guest == null ? "none" : p.guest.Recruitable.ToString(),
                ["prisoner"] = p.IsPrisoner,
                ["slave"] = p.IsSlave,
                ["spawned"] = p.Spawned,
            }).ToList(),
        };
    }

    internal static List<Pawn> FireRaid(Map map, JsonObject args)
    {
        IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
        float points = (args["points"] ?? throw new ArgumentException("missing points")).GetValue<float>();
        parms.points = points;
        parms.forced = true;
        string strategy = OptionalStr(args, "strategy");
        if (!strategy.NullOrEmpty())
        {
            parms.raidStrategy = Def<RaidStrategyDef>(strategy);
        }
        string arrival = OptionalStr(args, "arrival");
        if (!arrival.NullOrEmpty())
        {
            parms.raidArrivalMode = Def<PawnsArrivalModeDef>(arrival);
        }
        string faction = OptionalStr(args, "faction");
        if (faction.NullOrEmpty())
        {
            parms.faction = RaidFaction(parms);
        }
        else
        {
            parms.faction = Find.FactionManager.FirstFactionOfDef(Def<FactionDef>(faction)) ?? throw new InvalidOperationException($"no faction of def {faction} in this world");
            if ((parms.raidStrategy == null || parms.raidArrivalMode == null) && IncidentDefOf.RaidEnemy.Worker is IncidentWorker_Raid worker)
            {
                ResolveRaidShape(worker, parms);
            }
        }
        var before = new HashSet<int>(map.mapPawns.AllPawns.Select(p => p.thingIDNumber));
        if (!IncidentDefOf.RaidEnemy.Worker.TryExecute(parms))
        {
            throw new InvalidOperationException($"raid incident did not fire: faction {parms.faction.Name} ({parms.faction.def.defName}), strategy {parms.raidStrategy?.defName ?? "none"}, arrival {parms.raidArrivalMode?.defName ?? "none"}, points {points:0.##}; {RaidAudit(parms)}");
        }
        return map.mapPawns.AllPawns.Where(p => !before.Contains(p.thingIDNumber)).ToList();
    }

    private static Faction RaidFaction(IncidentParms parms)
    {
        var candidates = new List<(Faction faction, RaidStrategyDef strategy, PawnsArrivalModeDef arrival)>();
        foreach (Faction faction in Find.FactionManager.AllFactions)
        {
            if (faction.HostileTo(Faction.OfPlayer) && RaidBlocker(faction, parms, out RaidStrategyDef strategy, out PawnsArrivalModeDef arrival) == null)
            {
                candidates.Add((faction, strategy, arrival));
            }
        }
        if (candidates.Count == 0)
        {
            throw new InvalidOperationException($"no hostile faction can field {parms.raidStrategy?.defName ?? "a raid"} by {parms.raidArrivalMode?.defName ?? "any arrival"} at {parms.points:0.##} points; {RaidAudit(parms)}");
        }
        var pick = candidates.RandomElementByWeight(c => Math.Max(c.faction.def.RaidCommonalityFromPoints(parms.points), 0.01f));
        parms.raidStrategy = pick.strategy;
        parms.raidArrivalMode = pick.arrival;
        return pick.faction;
    }

    private static void ResolveRaidShape(IncidentWorker_Raid worker, IncidentParms parms)
    {
        if (parms.raidStrategy == null)
        {
            worker.ResolveRaidStrategy(parms, PawnGroupKindDefOf.Combat);
        }
        if (parms.raidArrivalMode == null)
        {
            worker.TryResolveRaidArriveMode(parms);
        }
    }

    private static string RaidAudit(IncidentParms parms)
    {
        var lines = new List<string>();
        foreach (Faction faction in Find.FactionManager.AllFactions)
        {
            if (faction.HostileTo(Faction.OfPlayer))
            {
                lines.Add($"{faction.Name} ({faction.def.defName}) {RaidBlocker(faction, parms) ?? "fits"}");
            }
        }
        return lines.Count == 0 ? "no hostile faction in this world" : "hostile factions: " + string.Join(", ", lines);
    }

    private static string RaidBlocker(Faction faction, IncidentParms parms)
    {
        return RaidBlocker(faction, parms, out _, out _);
    }

    private static string RaidBlocker(Faction faction, IncidentParms parms, out RaidStrategyDef strategy, out PawnsArrivalModeDef arrival)
    {
        strategy = null;
        arrival = null;
        if (faction.temporary)
        {
            return "is temporary";
        }
        if (faction.defeated)
        {
            return "is defeated";
        }
        if (faction.deactivated)
        {
            return "is deactivated";
        }
        if (faction.def.raidsForbidden)
        {
            return "forbids raids";
        }
        if (IncidentDefOf.RaidEnemy.Worker is not IncidentWorker_Raid worker || !worker.FactionCanBeGroupSource(faction, parms, desperate: true))
        {
            return "cannot be a group source";
        }
        if (faction.def.pawnGroupMakers == null || !faction.def.pawnGroupMakers.Any(g => g.kindDef == PawnGroupKindDefOf.Combat))
        {
            return "has no combat group maker";
        }
        float minimum = faction.def.MinPointsToGeneratePawnGroup(PawnGroupKindDefOf.Combat);
        if (parms.points < minimum)
        {
            return $"needs {minimum:0} points";
        }
        Faction original = parms.faction;
        RaidStrategyDef originalStrategy = parms.raidStrategy;
        PawnsArrivalModeDef originalArrival = parms.raidArrivalMode;
        parms.faction = faction;
        try
        {
            ResolveRaidShape(worker, parms);
            strategy = parms.raidStrategy;
            arrival = parms.raidArrivalMode;
            return strategy == null ? "has no raid strategy"
                : arrival == null ? $"has no arrival mode for {strategy.defName}"
                : !strategy.Worker.CanUseWith(parms, PawnGroupKindDefOf.Combat) ? $"cannot use {strategy.defName}"
                : !arrival.Worker.CanUseWith(parms) ? $"cannot arrive by {arrival.defName}"
                : !FieldsPawns(parms) ? $"fields no pawns at {parms.points:0} points"
                : null;
        }
        finally
        {
            parms.faction = original;
            parms.raidStrategy = originalStrategy;
            parms.raidArrivalMode = originalArrival;
        }
    }

    private static bool FieldsPawns(IncidentParms parms)
    {
        PawnGroupMakerParms group = IncidentParmsUtility.GetDefaultPawnGroupMakerParms(PawnGroupKindDefOf.Combat, parms);
        group.points = IncidentWorker_Raid.AdjustedRaidPoints(parms.points, parms.raidArrivalMode, parms.raidStrategy, parms.faction, PawnGroupKindDefOf.Combat, parms.target);
        List<PawnGroupMaker> makers = parms.faction.def.pawnGroupMakers
            .Where(m => m.kindDef == PawnGroupKindDefOf.Combat && m.commonality > 0f && m.CanGenerateFrom(group))
            .ToList();
        return makers.Count > 0 && makers.All(m => PawnGroupMakerUtility.GetOptions(group, parms.faction.def, m.options, group.points, group.points, null).Count > 0);
    }

    private static Dictionary<string, object> Despawn(JsonObject args)
    {
        Map map = RequireMap();
        JsonArray ids = args["ids"] as JsonArray ?? throw new ArgumentException("missing ids");
        var missing = new List<int>();
        foreach (JsonNode node in ids)
        {
            int id = (int)node;
            Pawn pawn = FindPawn(map, id);
            if (pawn == null)
            {
                missing.Add(id);
            }
            else if (pawn.Dead)
            {
                pawn.Corpse?.Destroy();
            }
            else
            {
                pawn.Destroy();
            }
        }
        if (missing.Count > 0)
        {
            throw new ArgumentException($"no pawn with ids {string.Join(", ", missing)} on the map");
        }
        return new Dictionary<string, object>();
    }

    private static Dictionary<string, object> Save(JsonObject args)
    {
        RequireMap();
        string name = Str(args, "name");
        if (name.NullOrEmpty() || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException($"invalid save name {name}");
        }
        string path = GenFilePaths.FilePathForSavedGame(name);
        DateTime started = DateTime.UtcNow.AddSeconds(-1);
        GameDataSaveLoader.SaveGame(name);
        if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) < started)
        {
            throw new IOException($"save {name} was not written, see the game log");
        }
        return new Dictionary<string, object>();
    }
}

