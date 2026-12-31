using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using WaylithMinds.Narrative;
using WaylithMinds.Storytelling;

namespace WaylithMinds.Colony;

[StaticConstructorOnStartup]
internal static class StorytellerMode
{
    private static readonly Dictionary<MainButtonDef, bool> originalVisibility = new();

    static StorytellerMode()
    {
        ApplyButtons();
    }

    internal static bool HandsOff => MindsMod.Settings?.handsOffMode == true && Current.Game != null && !PlayerStoryteller.Selected;

    internal static bool Active => MindsMod.Settings?.storytellerMode == true || PlayerStoryteller.Selected || HandsOff;

    internal static bool Hides(MainButtonDef button)
    {
        return Active && button != null && button != MainButtonDefOf.Inspect && PlayerControls.StateOf(button) == PlayerControlState.Hidden;
    }

    internal static void Apply()
    {
        ApplyButtons();
        if (!Active || Current.ProgramState != ProgramState.Playing || Find.UIRoot is not UIRoot_Play)
        {
            return;
        }
        Find.DesignatorManager.Deselect();
        foreach (Map map in Find.Maps)
        {
            foreach (Pawn pawn in map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer).ToList())
            {
                if (pawn.drafter?.Drafted == true)
                {
                    pawn.drafter.Drafted = false;
                }
            }
        }
    }

    internal static void ApplyButtons()
    {
        foreach (MainButtonDef button in DefDatabase<MainButtonDef>.AllDefsListForReading)
        {
            if (!originalVisibility.ContainsKey(button))
            {
                originalVisibility[button] = button.buttonVisible;
            }
            button.buttonVisible = originalVisibility[button] && !Hides(button);
        }
        if (Current.ProgramState == ProgramState.Playing && Find.MainTabsRoot != null && Hides(Find.MainTabsRoot.OpenTab))
        {
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        }
    }
}

[HarmonyPatch(typeof(MainTabsRoot), nameof(MainTabsRoot.ToggleTab))]
internal static class StorytellerTabPatch
{
    private static bool Prefix(MainTabsRoot __instance, MainButtonDef newTab)
    {
        return !StorytellerMode.Hides(newTab) || __instance.OpenTab == newTab;
    }
}

public class StorytellerModeComponent : GameComponent
{
    public StorytellerModeComponent(Game game)
    {
    }

    public override void GameComponentTick() => ColonyInbox.Tick();

    public override void LoadedGame()
    {
        if (!Compat.Refusal.Blocked)
        {
            LongEventHandler.ExecuteWhenFinished(StorytellerMode.Apply);
        }
    }
}

[HarmonyPatch(typeof(Pawn_DraftController), nameof(Pawn_DraftController.Drafted), MethodType.Setter)]
internal static class StorytellerDraftPatch
{
    private static bool Prefix(bool value)
    {
        return !value || !StorytellerMode.Active;
    }
}

[HarmonyPatch(typeof(Pawn_DraftController), "GetGizmos")]
internal static class StorytellerDraftGizmoPatch
{
    private static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> gizmos, Pawn_DraftController __instance)
    {
        foreach (Gizmo gizmo in gizmos)
        {
            if (StorytellerMode.Active && !__instance.Drafted && gizmo is Command_Toggle { hotKey: var key } toggle && key == KeyBindingDefOf.Command_ColonistDraft)
            {
                toggle.Disable("Minds_StorytellerNoDraft".Translate());
            }
            yield return gizmo;
        }
    }
}

[HarmonyPatch(typeof(FloatMenuMakerMap), nameof(FloatMenuMakerMap.GetOptions))]
internal static class StorytellerOrdersPatch
{
    [HarmonyPriority(Priority.First)]
    private static bool Prefix(ref List<FloatMenuOption> __result, ref FloatMenuContext context)
    {
        if (!StorytellerMode.Active)
        {
            return true;
        }
        __result = new List<FloatMenuOption>();
        context = null;
        return false;
    }

    [HarmonyPriority(Priority.Last)]
    private static void Postfix(ref List<FloatMenuOption> __result)
    {
        if (StorytellerMode.Active)
        {
            __result = new List<FloatMenuOption>();
        }
    }
}

[StaticConstructorOnStartup]
internal static class StorytellerMutationPatches
{
    private sealed class Target
    {
        internal Type Type;
        internal string Name;
        internal Type[] Args;
        internal bool Setter;
    }

    private static readonly Target[] Targets =
    {
        new() { Type = typeof(Pawn_WorkSettings), Name = "SetPriority", Args = new[] { typeof(WorkTypeDef), typeof(int) } },
        new() { Type = typeof(Pawn_TimetableTracker), Name = "SetAssignment", Args = new[] { typeof(int), typeof(TimeAssignmentDef) } },
        new() { Type = typeof(Pawn_PlayerSettings), Name = "AreaRestrictionInPawnCurrentMap", Setter = true },
        new() { Type = typeof(Pawn_PlayerSettings), Name = "Master", Setter = true },
        new() { Type = typeof(Pawn_TrainingTracker), Name = "SetWantedRecursive", Args = new[] { typeof(TrainableDef), typeof(bool) } },
        new() { Type = typeof(Pawn_FoodRestrictionTracker), Name = "CurrentFoodPolicy", Setter = true },
        new() { Type = typeof(Pawn_OutfitTracker), Name = "CurrentApparelPolicy", Setter = true },
        new() { Type = typeof(Pawn_DrugPolicyTracker), Name = "CurrentPolicy", Setter = true },
        new() { Type = typeof(Pawn_EquipmentTracker), Name = "AddEquipment", Args = new[] { typeof(ThingWithComps) } },
        new() { Type = typeof(Pawn_ApparelTracker), Name = "Wear", Args = new[] { typeof(Apparel), typeof(bool), typeof(bool) } },
        new() { Type = typeof(FoodUtility), Name = "IngestFromInventoryNow", Args = new[] { typeof(Pawn), typeof(Thing) } },
        new() { Type = typeof(Pawn_JobTracker), Name = "TryTakeOrderedJob", Args = new[] { typeof(Job), typeof(JobTag?), typeof(bool) } },
        new() { Type = typeof(ITab_Pawn_Gear), Name = "InterfaceDrop", Args = new[] { typeof(Thing) } },
        new() { Type = typeof(ITab_Pawn_Gear), Name = "InterfaceIngest", Args = new[] { typeof(Thing) } },
        new() { Type = typeof(DesignationManager), Name = "AddDesignation", Args = new[] { typeof(Designation) } },
        new() { Type = typeof(DesignationManager), Name = "RemoveDesignation", Args = new[] { typeof(Designation) } },
        new() { Type = typeof(DesignationManager), Name = "TryRemoveDesignation", Args = new[] { typeof(IntVec3), typeof(DesignationDef) } },
        new() { Type = typeof(DesignationManager), Name = "TryRemoveDesignationOn", Args = new[] { typeof(Thing), typeof(DesignationDef) } },
        new() { Type = typeof(ForbidUtility), Name = "SetForbidden", Args = new[] { typeof(Thing), typeof(bool), typeof(bool) } },
        new() { Type = typeof(ForbidUtility), Name = "TrySetForbidden", Args = new[] { typeof(Thing), typeof(bool) } },
        new() { Type = typeof(BillStack), Name = "AddBill", Args = new[] { typeof(Bill) } },
        new() { Type = typeof(BillStack), Name = "Delete", Args = new[] { typeof(Bill) } },
        new() { Type = typeof(ThingFilter), Name = "SetAllow", Args = new[] { typeof(ThingDef), typeof(bool) } },
        new() { Type = typeof(ThingFilter), Name = "SetAllow", Args = new[] { typeof(SpecialThingFilterDef), typeof(bool) } },
        new() { Type = typeof(ThingFilter), Name = "SetAllow", Args = new[] { typeof(ThingCategoryDef), typeof(bool), typeof(IEnumerable<ThingDef>), typeof(IEnumerable<SpecialThingFilterDef>) } },
        new() { Type = typeof(ThingFilter), Name = "SetAllow", Args = new[] { typeof(StuffCategoryDef), typeof(bool) } },
        new() { Type = typeof(ThingFilter), Name = "SetAllowAllWhoCanMake", Args = new[] { typeof(ThingDef) } },
        new() { Type = typeof(ThingFilter), Name = "SetDisallowAll", Args = new[] { typeof(IEnumerable<ThingDef>), typeof(IEnumerable<SpecialThingFilterDef>) } },
        new() { Type = typeof(ThingFilter), Name = "SetAllowAll", Args = new[] { typeof(ThingFilter), typeof(bool) } },
        new() { Type = typeof(Pawn), Name = "Name", Setter = true },
        new() { Type = typeof(Faction), Name = "Name", Setter = true },
        new() { Type = typeof(Precept_RoleSingle), Name = "Assign", Args = new[] { typeof(Pawn), typeof(bool) } },
        new() { Type = typeof(Precept_RoleSingle), Name = "Unassign", Args = new[] { typeof(Pawn), typeof(bool) } },
        new() { Type = typeof(Precept_RoleMulti), Name = "Assign", Args = new[] { typeof(Pawn), typeof(bool) } },
        new() { Type = typeof(Precept_RoleMulti), Name = "Unassign", Args = new[] { typeof(Pawn), typeof(bool) } },
        new() { Type = typeof(PawnBanishUtility), Name = "Banish", Args = new[] { typeof(Pawn), typeof(bool) } },
        new() { Type = typeof(PawnBanishUtility), Name = "Banish", Args = new[] { typeof(Pawn), typeof(PlanetTile), typeof(bool) } },
        new() { Type = typeof(ThingOwner), Name = "TryDrop", Args = new[] { typeof(Thing), typeof(ThingPlaceMode), typeof(int), typeof(Thing).MakeByRefType(), typeof(Action<Thing, int>), typeof(Predicate<IntVec3>) } },
        new() { Type = typeof(ThingOwner), Name = "TryDrop", Args = new[] { typeof(Thing), typeof(IntVec3), typeof(Map), typeof(ThingPlaceMode), typeof(int), typeof(Thing).MakeByRefType(), typeof(Action<Thing, int>), typeof(Predicate<IntVec3>) } },
        new() { Type = typeof(ThingOwner), Name = "TryDrop", Args = new[] { typeof(Thing), typeof(ThingPlaceMode), typeof(Thing).MakeByRefType(), typeof(Action<Thing, int>), typeof(Predicate<IntVec3>) } },
        new() { Type = typeof(ThingOwner), Name = "TryDrop", Args = new[] { typeof(Thing), typeof(IntVec3), typeof(Map), typeof(ThingPlaceMode), typeof(Thing).MakeByRefType(), typeof(Action<Thing, int>), typeof(Predicate<IntVec3>), typeof(bool) } },
        new() { Type = typeof(ThingOwner), Name = "TryDropAll", Args = new[] { typeof(IntVec3), typeof(Map), typeof(ThingPlaceMode), typeof(Action<Thing, int>), typeof(Predicate<IntVec3>), typeof(bool) } },
        new() { Type = typeof(ThingOwner), Name = "Take", Args = new[] { typeof(Thing), typeof(int) } },
        new() { Type = typeof(ThingOwner), Name = "Take", Args = new[] { typeof(Thing) } },
        new() { Type = typeof(ThingOwner), Name = "TryTransferToContainer", Args = new[] { typeof(Thing), typeof(ThingOwner), typeof(bool) } },
        new() { Type = typeof(ThingOwner), Name = "TryTransferToContainer", Args = new[] { typeof(Thing), typeof(ThingOwner), typeof(int), typeof(bool) } },
        new() { Type = typeof(Pawn_ApparelTracker), Name = "TryDrop", Args = new[] { typeof(Apparel) } },
        new() { Type = typeof(Pawn_ApparelTracker), Name = "TryDrop", Args = new[] { typeof(Apparel), typeof(Apparel).MakeByRefType() } },
        new() { Type = typeof(Pawn_ApparelTracker), Name = "TryDrop", Args = new[] { typeof(Apparel), typeof(Apparel).MakeByRefType(), typeof(IntVec3), typeof(bool) } },
        new() { Type = typeof(Pawn_ApparelTracker), Name = "Remove", Args = new[] { typeof(Apparel) } },
        new() { Type = typeof(Pawn_EquipmentTracker), Name = "TryDropEquipment", Args = new[] { typeof(ThingWithComps), typeof(ThingWithComps).MakeByRefType(), typeof(IntVec3), typeof(bool) } },
        new() { Type = typeof(Pawn_EquipmentTracker), Name = "Remove", Args = new[] { typeof(ThingWithComps) } },
        new() { Type = typeof(Pawn_EquipmentTracker), Name = "TryTransferEquipmentToContainer", Args = new[] { typeof(ThingWithComps), typeof(ThingOwner) } },
        new() { Type = typeof(Pawn_EquipmentTracker), Name = "MakeRoomFor", Args = new[] { typeof(ThingWithComps) } },
        new() { Type = typeof(Pawn_EquipmentTracker), Name = "MakeRoomFor", Args = new[] { typeof(ThingWithComps), typeof(ThingWithComps).MakeByRefType() } },
        new() { Type = typeof(Pawn_EquipmentTracker), Name = "DropAllEquipment", Args = new[] { typeof(IntVec3), typeof(bool), typeof(bool) } },
        new() { Type = typeof(Pawn_InventoryTracker), Name = "DropAllNearPawn", Args = new[] { typeof(IntVec3), typeof(bool), typeof(bool) } },
        new() { Type = typeof(Pawn_InventoryTracker), Name = "DropCount", Args = new[] { typeof(ThingDef), typeof(int), typeof(bool), typeof(bool) } },
        new() { Type = typeof(Pawn_InventoryTracker), Name = "RemoveCount", Args = new[] { typeof(ThingDef), typeof(int), typeof(bool) } },
        new() { Type = typeof(Pawn_InventoryTracker), Name = "DestroyAll", Args = new[] { typeof(DestroyMode) } },
        new() { Type = typeof(Pawn_JobTracker), Name = "StartJob", Args = new[] { typeof(Job), typeof(JobCondition), typeof(ThinkNode), typeof(bool), typeof(bool), typeof(ThinkTreeDef), typeof(JobTag?), typeof(bool), typeof(bool), typeof(bool?), typeof(bool), typeof(bool), typeof(bool) } },
    };

    static StorytellerMutationPatches()
    {
        var prefix = new HarmonyMethod(AccessTools.Method(typeof(StorytellerMutationPatches), nameof(Refuse)));
        int patched = 0;
        foreach (Target target in Targets)
        {
            MethodBase method = target.Setter ? AccessTools.PropertySetter(target.Type, target.Name) : AccessTools.Method(target.Type, target.Name, target.Args);
            if (method == null)
            {
                Log.Warning($"{MindsMod.Tag} no {target.Type.Name}.{target.Name} to refuse");
                continue;
            }
            MindsMod.Harmony.Patch(method, prefix: prefix);
            patched++;
        }
        Log.Message($"{MindsMod.Tag} read-only scope refuses {patched} of {Targets.Length} mutations");
    }

    private static bool Refuse()
    {
        return !PlayerControls.Refuse();
    }
}

[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
internal static class StorytellerWindowPatch
{
    private static bool Prefix(Window window)
    {
        if (StorytellerMode.Active && ColonyNaming.Blocks(window))
        {
            return false;
        }
        if (!PlayerControls.RefusesWindow(window))
        {
            return true;
        }
        PlayerControls.Refuse();
        return false;
    }
}

[HarmonyPatch(typeof(Faction), nameof(Faction.FactionTick))]
internal static class StorytellerNamingPatch
{
    private static void Postfix(Faction __instance)
    {
        if (__instance.IsPlayer)
        {
            ColonyNaming.Attempt();
        }
    }
}

internal static class ColonyNaming
{
    internal static bool Failed;

    internal static bool Blocks(Window window)
    {
        return StorytellerMode.Active && !Failed && IsNamingDialog(window);
    }

    internal static bool IsNamingDialog(Window window)
    {
        return window is Dialog_NamePlayerFaction || window is Dialog_NamePlayerSettlement || window is Dialog_NamePlayerFactionAndSettlement;
    }

    internal static bool Attempt()
    {
        if (Failed || !StorytellerMode.Active || Current.ProgramState != ProgramState.Playing || Faction.OfPlayer == null || Find.WorldObjects == null)
        {
            return false;
        }
        if (Find.TickManager.TicksGame % 1000 != 200)
        {
            return false;
        }
        try
        {
            return Name();
        }
        catch (Exception e)
        {
            Failed = true;
            Log.Error($"{MindsMod.Tag} colony naming failed for {Faction.OfPlayer?.def?.defName}, the vanilla naming dialog is allowed from now on and naming is not attempted again: {e}");
            return false;
        }
    }

    private static bool Name()
    {
        if (Environment.GetEnvironmentVariable("MINDS_NAMING_FAULT") == "1")
        {
            throw new InvalidOperationException("MINDS_NAMING_FAULT");
        }
        bool nameFaction = NamePlayerFactionAndSettlementUtility.CanNameFactionNow();
        Settlement target;
        if (nameFaction)
        {
            target = Find.WorldObjects.Settlements.Find(settlement => NamePlayerFactionAndSettlementUtility.CanNameSettlementSoon(settlement));
        }
        else
        {
            target = Find.WorldObjects.Settlements.Find(settlement => NamePlayerFactionAndSettlementUtility.CanNameSettlementNow(settlement));
            if (target == null)
            {
                return false;
            }
            nameFaction = NamePlayerFactionAndSettlementUtility.CanNameFactionSoon();
        }
        Pawn namer = Namer(target);
        if (namer == null)
        {
            return false;
        }
        string factionName = nameFaction ? NameGenerator.GenerateName(Faction.OfPlayer.def.factionNameMaker, NamePlayerFactionDialogUtility.IsValidName) : null;
        string settlementName = target != null ? NameGenerator.GenerateName(Faction.OfPlayer.def.settlementNameMaker, NamePlayerSettlementDialogUtility.IsValidName) : null;
        if (nameFaction && factionName.NullOrEmpty())
        {
            return false;
        }
        if (target != null && settlementName.NullOrEmpty())
        {
            return false;
        }
        if (nameFaction)
        {
            NamePlayerFactionDialogUtility.Named(factionName);
        }
        if (target != null)
        {
            NamePlayerSettlementDialogUtility.Named(target, settlementName);
        }
        string colony = Faction.OfPlayer.Name;
        string text = target == null
            ? "Minds_ChronicleColonyFactionNamed".Translate(namer.LabelShort, colony).Resolve()
            : "Minds_ChronicleColonyNamed".Translate(namer.LabelShort, colony, target.Name).Resolve();
        Chronicle.Add(Chronicle.Decision, namer, text, "Minds_ChronicleColonyNamedReason".Translate().Resolve());
        NarrativeComponent.Remember(namer, "decision", "Minds_MemoryColonyNamed".Translate(colony, target?.Name ?? colony).Resolve(), 5, null);
        return true;
    }

    private static Pawn Namer(Settlement settlement)
    {
        Map map = settlement?.Map ?? Find.AnyPlayerHomeMap;
        if (map == null)
        {
            return null;
        }
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        int speakerId = ColonyMindComponent.For(map)?.speakerId ?? -1;
        Authority.Holder leader = Authority.Leader(colonists, Authority.Speaker(colonists, speakerId));
        return leader?.Pawn ?? colonists.FirstOrDefault(Authority.Able);
    }
}

[StaticConstructorOnStartup]
internal static class StorytellerWidgetPatches
{
    private struct Pair
    {
        internal bool Selected;
        internal bool CheckOn;
    }

    private static readonly (string Name, Type[] Args)[] Toggles =
    {
        ("Checkbox", new[] { typeof(Vector2), typeof(bool).MakeByRefType(), typeof(float), typeof(bool), typeof(bool), typeof(Texture2D), typeof(Texture2D) }),
        ("Checkbox", new[] { typeof(float), typeof(float), typeof(bool).MakeByRefType(), typeof(float), typeof(bool), typeof(bool), typeof(Texture2D), typeof(Texture2D) }),
        ("CheckboxLabeled", new[] { typeof(Rect), typeof(string), typeof(bool).MakeByRefType(), typeof(bool), typeof(Texture2D), typeof(Texture2D), typeof(bool), typeof(bool) }),
        ("ToggleInvisibleDraggable", new[] { typeof(Rect), typeof(bool).MakeByRefType(), typeof(bool), typeof(bool) }),
    };

    static StorytellerWidgetPatches()
    {
        try
        {
            Patch();
        }
        catch (Exception e)
        {
            Log.Error($"{MindsMod.Tag} read-only scope could not hold the toggle widgets: {e}");
        }
    }

    private static void Patch()
    {
        Harmony harmony = MindsMod.Harmony;
        var prefix = new HarmonyMethod(AccessTools.Method(typeof(StorytellerWidgetPatches), nameof(TogglePrefix)));
        var postfix = new HarmonyMethod(AccessTools.Method(typeof(StorytellerWidgetPatches), nameof(TogglePostfix)));
        int patched = 0;
        foreach ((string name, Type[] args) in Toggles)
        {
            MethodBase method = AccessTools.Method(typeof(Widgets), name, args);
            if (method == null)
            {
                Log.Warning($"{MindsMod.Tag} no Widgets.{name} to hold read-only");
                continue;
            }
            harmony.Patch(method, prefix: prefix, postfix: postfix);
            patched++;
        }
        MethodBase selectable = AccessTools.Method(typeof(Widgets), "CheckboxLabeledSelectable",
            new[] { typeof(Rect), typeof(string), typeof(bool).MakeByRefType(), typeof(bool).MakeByRefType(), typeof(Texture2D), typeof(float) });
        if (selectable != null)
        {
            harmony.Patch(selectable, prefix: new HarmonyMethod(AccessTools.Method(typeof(StorytellerWidgetPatches), nameof(PairPrefix))),
                postfix: new HarmonyMethod(AccessTools.Method(typeof(StorytellerWidgetPatches), nameof(PairPostfix))));
            patched++;
        }
        MethodBase multi = AccessTools.Method(typeof(Widgets), "CheckboxMulti", new[] { typeof(Rect), typeof(MultiCheckboxState), typeof(bool) });
        if (multi != null)
        {
            harmony.Patch(multi, prefix: new HarmonyMethod(AccessTools.Method(typeof(StorytellerWidgetPatches), nameof(MultiPrefix))),
                postfix: new HarmonyMethod(AccessTools.Method(typeof(StorytellerWidgetPatches), nameof(MultiPostfix))));
            patched++;
        }
        foreach (Type[] args in new[] { new[] { typeof(Vector2), typeof(bool), typeof(bool) }, new[] { typeof(float), typeof(float), typeof(bool), typeof(bool) } })
        {
            MethodBase radio = AccessTools.Method(typeof(Widgets), "RadioButton", args);
            if (radio == null)
            {
                continue;
            }
            harmony.Patch(radio, prefix: new HarmonyMethod(AccessTools.Method(typeof(StorytellerWidgetPatches), nameof(RadioPrefix))),
                postfix: new HarmonyMethod(AccessTools.Method(typeof(StorytellerWidgetPatches), nameof(RadioPostfix))));
            patched++;
        }
        Log.Message($"{MindsMod.Tag} read-only scope holds {patched} toggle widgets");
    }

    private static void TogglePrefix(ref bool checkOn, out bool __state)
    {
        __state = checkOn;
    }

    private static void TogglePostfix(ref bool checkOn, bool __state)
    {
        if (!PlayerControls.Locked || checkOn == __state)
        {
            return;
        }
        checkOn = __state;
        PlayerControls.RefuseOnInput();
    }

    private static void PairPrefix(ref bool selected, ref bool checkOn, out Pair __state)
    {
        __state = new Pair { Selected = selected, CheckOn = checkOn };
    }

    private static void PairPostfix(ref bool selected, ref bool checkOn, Pair __state)
    {
        if (!PlayerControls.Locked)
        {
            return;
        }
        if (selected != __state.Selected)
        {
            selected = __state.Selected;
            PlayerControls.RefuseOnInput();
        }
        if (checkOn != __state.CheckOn)
        {
            checkOn = __state.CheckOn;
            PlayerControls.RefuseOnInput();
        }
    }

    private static void MultiPrefix(MultiCheckboxState state, out MultiCheckboxState __state)
    {
        __state = state;
    }

    private static void MultiPostfix(ref MultiCheckboxState __result, MultiCheckboxState __state)
    {
        if (PlayerControls.Locked && __result != __state)
        {
            __result = __state;
            PlayerControls.RefuseOnInput();
        }
    }

    private static void RadioPrefix(bool chosen, out bool __state)
    {
        __state = chosen;
    }

    private static void RadioPostfix(ref bool __result, bool __state)
    {
        if (PlayerControls.Locked && __result && !__state)
        {
            __result = false;
            PlayerControls.RefuseOnInput();
        }
    }
}

[HarmonyPatch]
internal static class StorytellerMedicalCarePatch
{
    private static bool Prepare()
    {
        if (TargetMethod() != null)
        {
            return true;
        }
        Log.Warning($"{MindsMod.Tag} no MedicalCareUtility.MedicalCareSetter to hold read-only");
        return false;
    }

    private static MethodBase TargetMethod()
    {
        return AccessTools.Method(typeof(MedicalCareUtility), "MedicalCareSetter", new[] { typeof(Rect), typeof(MedicalCareCategory).MakeByRefType() });
    }

    private static void Prefix(ref MedicalCareCategory medCare, out MedicalCareCategory __state)
    {
        __state = medCare;
    }

    private static void Postfix(ref MedicalCareCategory medCare, MedicalCareCategory __state)
    {
        if (PlayerControls.Locked && medCare != __state)
        {
            medCare = __state;
            PlayerControls.RefuseOnInput();
        }
    }
}
