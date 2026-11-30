using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Gym;
using WaylithMinds.Narrative;

namespace WaylithMinds.Storytelling;

internal enum PlayerControlState
{
    Visible,
    ReadOnly,
    Hidden,
}

internal struct ScopeState
{
    internal bool Open;
    internal bool Drawn;
    internal Rect Rect;
}

internal static class PlayerControls
{
    internal const float ListHeight = 168f;
    private const float RowHeight = 24f;
    private const float ChoiceWidth = 104f;
    private const float ScrollbarWidth = 16f;
    private const float MessageGap = 1.5f;
    private static readonly string[] HiddenByDefault = { "Architect", "Assign", "Research" };
    private static readonly string[] VisibleByDefault = { "World", "Quests", "Factions", "Ideos", "History", "Menu", "Minds_Chronicle", "Minds_Hand" };
    private static Vector2 scroll;
    private static float lastMessageAt = -100f;

    internal static int ScopeDepth;
    internal static long Refusals;
    internal static Rect TableRect;
    internal static Rect DropRect;
    internal static long DropButtons;
    internal static readonly List<Rect> DropRects = new();
    internal static readonly Dictionary<string, Rect> ModButtons = new();
    internal static readonly Dictionary<string, long> ModButtonDraws = new();
    internal static Rect MedicalCareRect;
    internal static Rect SelfTendRect;
    internal static Rect RefuelToggleRect;
    internal static Rect FuelBarRect;
    internal static int FuelGizmoThing = -1;
    internal static Rect HostilityRect;
    internal static int HostilityPawn = -1;
    internal static Rect TabScreenRect;
    internal static InspectTabBase ForcedTab;
    internal static readonly Dictionary<(string worker, string column, int pawn), Rect> Cells = new();
    internal static readonly Dictionary<(string worker, string column, int pawn), Rect> Drawn = new();
    internal static long TableDraws;
    internal static long CellDraws;
    internal static readonly Dictionary<string, long> TabDraws = new();

    internal static bool Locked => StorytellerMode.Active && ScopeDepth > 0;

    internal static bool LocksGizmos => StorytellerMode.Active && MindsMod.Settings?.lockGizmos == true;

    internal static bool LocksInspectTabs => StorytellerMode.Active && MindsMod.Settings?.inspectTabsReadOnly == true;

    internal static bool LocksBills => StorytellerMode.Active && MindsMod.Settings?.lockBills == true;

    internal static bool InertTable => ReadOnlyTab(OpenTab());

    internal static bool ReadOnlyTab(MainButtonDef def)
    {
        return StorytellerMode.Active && def != null && StateOf(def) == PlayerControlState.ReadOnly;
    }

    internal static void Enter()
    {
        ScopeDepth++;
    }

    internal static void Leave()
    {
        if (ScopeDepth > 0)
        {
            ScopeDepth--;
        }
    }

    internal static bool Refuse()
    {
        if (!Locked)
        {
            return false;
        }
        Refusals++;
        float now = Time.realtimeSinceStartup;
        if (now - lastMessageAt >= MessageGap)
        {
            lastMessageAt = now;
            Messages.Message("Minds_StorytellerRefused".Translate(), MessageTypeDefOf.RejectInput, historical: false);
        }
        return true;
    }

    internal static bool RefuseOnInput()
    {
        return !InputEvent || Refuse();
    }

    internal static bool RefusesWindow(Window window)
    {
        if (!Locked || window == null)
        {
            return false;
        }
        if (window is Dialog_InfoCard)
        {
            return false;
        }
        return window.GetType().Name.IndexOf("Tooltip", StringComparison.OrdinalIgnoreCase) < 0;
    }

    internal static bool LocksGizmo(Gizmo gizmo)
    {
        if (!LocksGizmos || gizmo == null)
        {
            return false;
        }
        Type type = gizmo.GetType();
        if (type.Assembly == typeof(PlayerControls).Assembly || type == typeof(Gizmo_RoomStats))
        {
            return false;
        }
        return type.Name.IndexOf("SelectSimilar", StringComparison.OrdinalIgnoreCase) < 0;
    }

    private static readonly Color FrameColor = new(1f, 0.86f, 0.4f, 0.55f);
    private static readonly Color BadgeBack = new(0.08f, 0.08f, 0.08f, 0.85f);
    private static readonly Color BadgeText = new(1f, 0.86f, 0.4f);
    private static readonly Color VeilColor = new(0.1f, 0.1f, 0.1f, 0.5f);

    internal static void DrawReadOnly(Rect rect)
    {
        if (rect.width < 2f || rect.height < 2f)
        {
            return;
        }
        Color color = GUI.color;
        GameFont font = Text.Font;
        TextAnchor anchor = Text.Anchor;
        GUI.color = FrameColor;
        Widgets.DrawBox(rect);
        Text.Font = GameFont.Tiny;
        string caption = "Minds_StorytellerReadOnlyBadge".Translate();
        Vector2 size = Text.CalcSize(caption);
        var badge = new Rect(rect.xMax - size.x - 14f, rect.y + 2f, size.x + 10f, size.y + 2f);
        GUI.color = BadgeBack;
        GUI.DrawTexture(badge, BaseContent.WhiteTex);
        GUI.color = BadgeText;
        Text.Anchor = TextAnchor.MiddleCenter;
        Widgets.Label(badge, caption);
        TooltipHandler.TipRegion(badge, "Minds_StorytellerReadOnly".Translate());
        GUI.color = color;
        Text.Font = font;
        Text.Anchor = anchor;
    }

    internal static void Veil(Rect rect)
    {
        if (!Locked || rect.width < 1f || rect.height < 1f)
        {
            return;
        }
        if (Event.current?.type == EventType.Repaint)
        {
            Color color = GUI.color;
            GUI.color = VeilColor;
            GUI.DrawTexture(rect, BaseContent.WhiteTex);
            GUI.color = color;
        }
        TooltipHandler.TipRegion(rect, "Minds_StorytellerRefused".Translate());
    }

    internal static bool InputEvent
    {
        get
        {
            Event current = Event.current;
            return current != null && (current.type == EventType.MouseDown || current.type == EventType.MouseUp || current.type == EventType.MouseDrag
                || current.type == EventType.KeyDown || current.type == EventType.Used);
        }
    }

    internal static Rect TabGuiRect(object tab)
    {
        FieldInfo field = AccessTools.Field(tab.GetType(), "size") ?? AccessTools.Field(typeof(InspectTabBase), "size");
        Vector2 size = field != null && field.GetValue(tab) is Vector2 value ? value : new Vector2(400f, 300f);
        return new Rect(0f, 0f, size.x, size.y);
    }

    internal static Rect InspectRect()
    {
        MainTabWindow window = Find.MainTabsRoot?.OpenTab?.TabWindow;
        if (window != null)
        {
            return window.windowRect;
        }
        return new Rect(0f, UI.screenHeight - 200f, UI.screenWidth, 200f);
    }

    internal static void DrawSettings(Rect rect)
    {
        List<MainButtonDef> defs = DefDatabase<MainButtonDef>.AllDefsListForReading.OrderBy(def => def.order).ThenBy(def => def.defName).ToList();
        var view = new Rect(0f, 0f, rect.width - ScrollbarWidth, defs.Count * RowHeight);
        Widgets.BeginScrollView(rect, ref scroll, view);
        float y = 0f;
        foreach (MainButtonDef def in defs)
        {
            Row(new Rect(0f, y, view.width, RowHeight), def);
            y += RowHeight;
        }
        Widgets.EndScrollView();
    }

    private static void Row(Rect row, MainButtonDef def)
    {
        Widgets.DrawHighlightIfMouseover(row);
        string mod = def.modContentPack?.Name ?? "Core";
        float nameWidth = row.width - ChoiceWidth;
        string label = def.LabelCap.Resolve() + " (" + mod + ")";
        Widgets.Label(new Rect(row.x, row.y, nameWidth, row.height), label.Truncate(nameWidth));
        if (Widgets.ButtonText(new Rect(row.x + nameWidth, row.y, ChoiceWidth, row.height), Label(StateOf(def))))
        {
            var options = new List<FloatMenuOption>();
            for (int i = 0; i < 3; i++)
            {
                var option = (PlayerControlState)i;
                options.Add(new FloatMenuOption(Label(option), () => SetState(def, option)));
            }
            Find.WindowStack.Add(new FloatMenu(options));
        }
    }

    private static MainButtonDef OpenTab()
    {
        if (Current.ProgramState != ProgramState.Playing || Find.WindowStack == null || Find.MainTabsRoot == null)
        {
            return null;
        }
        return Find.MainTabsRoot.OpenTab;
    }

    internal static bool Hides(MainButtonDef def)
    {
        return StorytellerMode.Hides(def);
    }

    internal static PlayerControlState Default(MainButtonDef def)
    {
        if (HiddenByDefault.Contains(def.defName))
        {
            return PlayerControlState.Hidden;
        }
        if (VisibleByDefault.Contains(def.defName))
        {
            return PlayerControlState.Visible;
        }
        bool table = def.tabWindowClass != null && typeof(MainTabWindow_PawnTable).IsAssignableFrom(def.tabWindowClass);
        return table ? PlayerControlState.ReadOnly : PlayerControlState.Hidden;
    }

    internal static PlayerControlState StateOf(MainButtonDef def)
    {
        if (def == null)
        {
            return PlayerControlState.Visible;
        }
        Dictionary<string, string> saved = MindsMod.Settings?.buttonStates;
        if (saved != null && saved.TryGetValue(def.defName, out string name) && TryParse(name, out PlayerControlState state))
        {
            return state;
        }
        return Default(def);
    }

    internal static void SetState(MainButtonDef def, PlayerControlState state)
    {
        if (def == null || MindsMod.Settings == null)
        {
            return;
        }
        MindsMod.Settings.buttonStates[def.defName] = Name(state);
        StorytellerMode.ApplyButtons();
    }

    internal static void Reset()
    {
        MindsMod.Settings?.buttonStates.Clear();
        StorytellerMode.ApplyButtons();
    }

    private static string Label(PlayerControlState state)
    {
        return ("Minds_SettingsTab_" + state).Translate().Resolve();
    }

    private static string Name(PlayerControlState state)
    {
        return state switch
        {
            PlayerControlState.ReadOnly => "readOnly",
            PlayerControlState.Hidden => "hidden",
            _ => "visible",
        };
    }

    private static bool TryParse(string name, out PlayerControlState state)
    {
        switch (name)
        {
            case "visible":
                state = PlayerControlState.Visible;
                return true;
            case "readOnly":
                state = PlayerControlState.ReadOnly;
                return true;
            case "hidden":
                state = PlayerControlState.Hidden;
                return true;
        }
        state = PlayerControlState.Visible;
        return false;
    }
}

[StaticConstructorOnStartup]
internal static class PlayerControlsWorkerPatches
{
    static PlayerControlsWorkerPatches()
    {
        Harmony harmony = MindsMod.Harmony;
        int patched = 0;
        foreach (System.Type type in GenTypes.AllTypes)
        {
            if (!typeof(MainButtonWorker).IsAssignableFrom(type) || (type.IsAbstract && type != typeof(MainButtonWorker)))
            {
                continue;
            }
            System.Reflection.MethodInfo getter = type == typeof(MainButtonWorker) ? AccessTools.PropertyGetter(type, "Visible") : AccessTools.DeclaredPropertyGetter(type, "Visible");
            if (getter != null)
            {
                harmony.Patch(getter, postfix: new HarmonyMethod(AccessTools.Method(typeof(PlayerControlsWorkerPatches), nameof(VisiblePostfix))));
                patched++;
            }
            System.Reflection.MethodInfo activate = type.IsAbstract ? null : AccessTools.DeclaredMethod(type, "Activate");
            if (activate != null)
            {
                harmony.Patch(activate, prefix: new HarmonyMethod(AccessTools.Method(typeof(PlayerControlsWorkerPatches), nameof(ActivatePrefix))));
                patched++;
            }
        }
        HarmonyMethod refuse = new(AccessTools.Method(typeof(PlayerControlsWorkerPatches), nameof(ActivatePrefix)));
        foreach (string name in new[] { "InterfaceTryActivate", "DoButton" })
        {
            System.Reflection.MethodInfo method = AccessTools.Method(typeof(MainButtonWorker), name);
            if (method != null)
            {
                harmony.Patch(method, prefix: refuse);
                patched++;
            }
        }
        Log.Message($"{MindsMod.Tag} player controls patched {patched} main button worker members");
    }

    private static void VisiblePostfix(MainButtonWorker __instance, ref bool __result)
    {
        if (__result && __instance?.def != null && PlayerControls.Hides(__instance.def))
        {
            __result = false;
        }
    }

    private static bool ActivatePrefix(MainButtonWorker __instance)
    {
        return __instance?.def == null || !PlayerControls.Hides(__instance.def);
    }
}

[HarmonyPatch(typeof(PawnTable), nameof(PawnTable.PawnTableOnGUI))]
internal static class PlayerControlsTablePatch
{
    [HarmonyPriority(Priority.First)]
    private static void Prefix(PawnTable __instance, Vector2 position, out ScopeState __state)
    {
        __state = new ScopeState { Open = PlayerControls.InertTable };
        PlayerControls.TableDraws++;
        PlayerControls.TableRect = UI.GUIToScreenRect(new Rect(position.x, position.y, __instance.Size.x, __instance.Size.y));
        if (GymBoot.Active && Event.current?.type != EventType.Layout)
        {
            PlayerControls.Cells.Clear();
            foreach (KeyValuePair<(string worker, string column, int pawn), Rect> pair in PlayerControls.Drawn)
            {
                PlayerControls.Cells[pair.Key] = pair.Value;
            }
            PlayerControls.Drawn.Clear();
        }
        if (__state.Open)
        {
            PlayerControls.Enter();
        }
    }

    private static void Postfix(ScopeState __state)
    {
        if (__state.Open)
        {
            PlayerControls.DrawReadOnly(PlayerControls.TableRect);
        }
    }

    private static void Finalizer(ScopeState __state)
    {
        if (__state.Open)
        {
            PlayerControls.Leave();
        }
    }
}

[StaticConstructorOnStartup]
internal static class PlayerControlsCellPatches
{
    static PlayerControlsCellPatches()
    {
        if (!GymBoot.Active)
        {
            return;
        }
        int patched = 0;
        foreach (Type type in GenTypes.AllTypes)
        {
            if (type == null || type.ContainsGenericParameters || !typeof(PawnColumnWorker).IsAssignableFrom(type))
            {
                continue;
            }
            MethodInfo method;
            try
            {
                method = AccessTools.DeclaredMethod(type, "DoCell", new[] { typeof(Rect), typeof(Pawn), typeof(PawnTable) });
            }
            catch (Exception e)
            {
                Log.Warning($"{MindsMod.Tag} no cell record on {type.FullName}: {e.Message}");
                continue;
            }
            if (method == null || method.IsAbstract)
            {
                continue;
            }
            MindsMod.Harmony.Patch(method, prefix: new HarmonyMethod(AccessTools.Method(typeof(PlayerControlsCellPatches), nameof(DoCellPrefix))));
            patched++;
        }
        Log.Message($"{MindsMod.Tag} read-only scope records {patched} pawn column cells");
    }

    private static void DoCellPrefix(PawnColumnWorker __instance, Rect rect, Pawn pawn)
    {
        PlayerControls.CellDraws++;
        if (pawn == null || !GymBoot.Active)
        {
            return;
        }
        PlayerControls.Drawn[(__instance.GetType().Name, __instance.def?.defName, pawn.thingIDNumber)] = UI.GUIToScreenRect(rect);
    }
}

[StaticConstructorOnStartup]
internal static class PlayerControlsScopePatches
{
    static PlayerControlsScopePatches()
    {
        Harmony harmony = MindsMod.Harmony;
        MethodInfo windowPrefix = AccessTools.Method(typeof(PlayerControlsScopePatches), nameof(WindowPrefix));
        MethodInfo windowPostfix = AccessTools.Method(typeof(PlayerControlsScopePatches), nameof(WindowPostfix));
        MethodInfo tabPrefix = AccessTools.Method(typeof(PlayerControlsScopePatches), nameof(TabPrefix));
        MethodInfo tabPostfix = AccessTools.Method(typeof(PlayerControlsScopePatches), nameof(TabPostfix));
        MethodInfo finalizer = AccessTools.Method(typeof(PlayerControlsScopePatches), nameof(ScopeFinalizer));
        int windows = 0;
        int tabs = 0;
        foreach (Type type in GenTypes.AllTypes)
        {
            if (type == null)
            {
                continue;
            }
            try
            {
                if (!type.IsAbstract && typeof(MainTabWindow).IsAssignableFrom(type))
                {
                    MethodInfo method = AccessTools.DeclaredMethod(type, "DoWindowContents", new[] { typeof(Rect) });
                    if (method != null)
                    {
                        harmony.Patch(method, prefix: new HarmonyMethod(windowPrefix), postfix: new HarmonyMethod(windowPostfix), finalizer: new HarmonyMethod(finalizer));
                        windows++;
                    }
                }
                if (type == typeof(ITab_PawnMind) || type == typeof(ITab_Pawn_Log) || !typeof(InspectTabBase).IsAssignableFrom(type))
                {
                    continue;
                }
                MethodInfo fill = AccessTools.DeclaredMethod(type, "FillTab", Type.EmptyTypes);
                if (fill != null && !fill.IsAbstract)
                {
                    harmony.Patch(fill, prefix: new HarmonyMethod(tabPrefix), postfix: new HarmonyMethod(tabPostfix), finalizer: new HarmonyMethod(finalizer));
                    tabs++;
                }
            }
            catch (Exception e)
            {
                Log.Warning($"{MindsMod.Tag} no read-only scope on {type.FullName}: {e.Message}");
            }
        }
        Log.Message($"{MindsMod.Tag} read-only scope on {windows} main tab windows and {tabs} inspect tabs");
    }

    private static void WindowPrefix(MainTabWindow __instance, Rect __0, out ScopeState __state)
    {
        __state = new ScopeState { Open = PlayerControls.ReadOnlyTab(__instance.def), Rect = __0 };
        if (__state.Open)
        {
            PlayerControls.Enter();
        }
    }

    private static void WindowPostfix(Rect __0, ScopeState __state)
    {
        if (PlayerControls.ForcedTab != null)
        {
            InspectTabBase forced = PlayerControls.ForcedTab;
            PlayerControls.ForcedTab = null;
            forced.DoTabGUI();
        }
        if (__state.Open)
        {
            PlayerControls.DrawReadOnly(__0);
            __state.Drawn = true;
        }
    }

    [HarmonyPriority(Priority.First)]
    private static void TabPrefix(object __instance, out ScopeState __state)
    {
        if (__instance is ITab_Pawn_Gear)
        {
            PlayerControls.DropRects.Clear();
        }
        __state = new ScopeState { Open = PlayerControls.LocksInspectTabs, Rect = PlayerControls.TabGuiRect(__instance) };
        if (__state.Open)
        {
            PlayerControls.Enter();
        }
    }

    private static void TabPostfix(object __instance, ScopeState __state)
    {
        string name = __instance.GetType().Name;
        PlayerControls.TabDraws.TryGetValue(name, out long count);
        PlayerControls.TabDraws[name] = count + 1;
        if (GymBoot.Active)
        {
            PlayerControls.TabScreenRect = UI.GUIToScreenRect(__state.Rect);
        }
        if (__state.Open)
        {
            PlayerControls.DrawReadOnly(__state.Rect);
            __state.Drawn = true;
        }
    }

    private static void ScopeFinalizer(ScopeState __state)
    {
        if (!__state.Open)
        {
            return;
        }
        if (!__state.Drawn)
        {
            PlayerControls.DrawReadOnly(__state.Rect);
        }
        PlayerControls.Leave();
    }
}

[HarmonyPatch(typeof(ITab_Bills), "FillTab")]
internal static class PlayerControlsBillsPatch
{
    private static void Prefix(out ScopeState __state)
    {
        __state = new ScopeState { Open = PlayerControls.LocksBills };
        if (__state.Open)
        {
            PlayerControls.Enter();
        }
    }

    private static void Postfix(ScopeState __state)
    {
        if (__state.Open)
        {
            PlayerControls.DrawReadOnly(PlayerControls.InspectRect());
        }
    }

    private static void Finalizer(ScopeState __state)
    {
        if (__state.Open)
        {
            PlayerControls.Leave();
        }
    }
}

[HarmonyPatch(typeof(ITab_Pawn_Gear), "DrawThingRow")]
internal static class PlayerControlsGearRowPatch
{
    private static void Prefix(ref float y, float width)
    {
        PlayerControls.DropRect = UI.GUIToScreenRect(new Rect(width - 48f, y, 24f, 24f));
    }
}

[HarmonyPatch]
internal static class PlayerControlsDropButtonPatch
{
    private static MethodBase TargetMethod()
    {
        return AccessTools.Method(typeof(Widgets), "ButtonImage", new[] { typeof(Rect), typeof(Texture2D), typeof(Color), typeof(Color), typeof(bool), typeof(string) });
    }

    private static void Prefix(Rect butRect, Texture2D tex)
    {
        if (tex != TexButton.Drop)
        {
            return;
        }
        PlayerControls.DropButtons++;
        PlayerControls.DropRect = UI.GUIToScreenRect(butRect);
        PlayerControls.DropRects.Add(PlayerControls.DropRect);
    }
}

[HarmonyPatch(typeof(Command), "GizmoOnGUIInt")]
internal static class PlayerControlsGizmoPatch
{
    private struct Disabled
    {
        public bool Value;
        public string Reason;
        public bool Locked;
    }

    private static void Prefix(Command __instance, out Disabled __state)
    {
        __state = new Disabled { Value = __instance.Disabled, Reason = __instance.disabledReason, Locked = PlayerControls.LocksGizmo(__instance) };
        if (!__state.Locked)
        {
            return;
        }
        __instance.Disabled = true;
        __instance.disabledReason = "Minds_StorytellerNoGizmo".Translate().Resolve();
    }

    private static void Finalizer(Command __instance, Disabled __state)
    {
        if (!__state.Locked)
        {
            return;
        }
        __instance.Disabled = __state.Value;
        __instance.disabledReason = __state.Reason;
    }
}

[HarmonyPatch(typeof(BuildCopyCommandUtility), nameof(BuildCopyCommandUtility.BuildCommand))]
internal static class PlayerControlsBuildCopyPatch
{
    private static void Postfix(ref Command __result)
    {
        if (__result == null || !PlayerControls.LocksGizmo(__result))
        {
            return;
        }
        __result.Disabled = true;
        __result.disabledReason = "Minds_StorytellerNoGizmo".Translate().Resolve();
    }
}

[HarmonyPatch(typeof(Designator), nameof(Designator.CreateReverseDesignationGizmo))]
internal static class PlayerControlsReverseGizmoPatch
{
    private static void Postfix(ref Command_Action __result)
    {
        if (__result == null || !PlayerControls.LocksGizmo(__result))
        {
            return;
        }
        __result.Disabled = true;
        __result.disabledReason = "Minds_StorytellerNoGizmo".Translate().Resolve();
    }
}

[StaticConstructorOnStartup]
internal static class PlayerControlsModButtonPatches
{
    static PlayerControlsModButtonPatches()
    {
        if (!GymBoot.Active)
        {
            return;
        }
        var record = new HarmonyMethod(AccessTools.Method(typeof(PlayerControlsModButtonPatches), nameof(Record)));
        int patched = 0;
        foreach (string name in new[] { "NiceInventoryTab.InventoryItem", "NiceInventoryTab.EquippedItem", "NiceInventoryTab.ApparelGridSlot" })
        {
            Type type = GenTypes.GetTypeInAnyAssembly(name);
            MethodInfo method = type == null ? null : AccessTools.Method(type, "DrawWhiteButton", new[] { typeof(Rect), typeof(Action<Rect>), typeof(Texture2D), typeof(bool) });
            if (method == null)
            {
                continue;
            }
            MindsMod.Harmony.Patch(method, prefix: record);
            patched++;
        }
        if (patched > 0)
        {
            Log.Message($"{MindsMod.Tag} read-only scope records {patched} inventory tab button helpers");
        }
    }

    private static void Record(Rect rect, Texture2D tex)
    {
        string name = tex == null ? "none" : tex.name;
        Rect screen = UI.GUIToScreenRect(rect);
        PlayerControls.ModButtons[name] = screen;
        PlayerControls.ModButtonDraws.TryGetValue(name, out long count);
        PlayerControls.ModButtonDraws[name] = count + 1;
    }
}

[StaticConstructorOnStartup]
internal static class PlayerControlsHealthPatches
{
    static PlayerControlsHealthPatches()
    {
        if (!GymBoot.Active)
        {
            return;
        }
        MethodInfo care = AccessTools.Method(typeof(MedicalCareUtility), "MedicalCareSelectButton", new[] { typeof(Rect), typeof(Pawn) });
        if (care != null)
        {
            MindsMod.Harmony.Patch(care, prefix: new HarmonyMethod(AccessTools.Method(typeof(PlayerControlsHealthPatches), nameof(CarePrefix))));
        }
        MethodInfo selfTend = AccessTools.Method(typeof(Widgets), "Checkbox",
            new[] { typeof(float), typeof(float), typeof(bool).MakeByRefType(), typeof(float), typeof(bool), typeof(bool), typeof(Texture2D), typeof(Texture2D) });
        if (selfTend != null)
        {
            MindsMod.Harmony.Patch(selfTend, prefix: new HarmonyMethod(AccessTools.Method(typeof(PlayerControlsHealthPatches), nameof(SelfTendPrefix))));
        }
        Type niceOverview = GenTypes.GetTypeInAnyAssembly("NiceHealthTab.OverviewTabWidget");
        MethodInfo niceRow = niceOverview == null ? null : AccessTools.Method(niceOverview, "DrawSelfTendRow", new[] { typeof(Rect), typeof(float).MakeByRefType() });
        niceRowRect = niceOverview == null ? null : AccessTools.Method(niceOverview, "RowRect", new[] { typeof(Rect), typeof(float) });
        if (niceRow != null && niceRowRect != null)
        {
            MindsMod.Harmony.Patch(niceRow, prefix: new HarmonyMethod(AccessTools.Method(typeof(PlayerControlsHealthPatches), nameof(NiceSelfTendPrefix))));
        }
    }

    private static MethodInfo niceRowRect;

    private static void NiceSelfTendPrefix(Rect rect, float curY)
    {
        if (GymBoot.Active)
        {
            PlayerControls.SelfTendRect = UI.GUIToScreenRect((Rect)niceRowRect.Invoke(null, new object[] { rect, curY }));
        }
    }

    private static void CarePrefix(Rect rect)
    {
        if (GymBoot.Active)
        {
            PlayerControls.MedicalCareRect = UI.GUIToScreenRect(rect);
        }
    }

    private static void SelfTendPrefix(float x, float y, ref bool checkOn, float size)
    {
        if (GymBoot.Active && Current.ProgramState == ProgramState.Playing && Find.Selector.SingleSelectedThing is Pawn { playerSettings: not null } pawn
            && System.Runtime.CompilerServices.Unsafe.AreSame(ref checkOn, ref pawn.playerSettings.selfTend))
        {
            PlayerControls.SelfTendRect = UI.GUIToScreenRect(new Rect(x, y, size, size));
        }
    }
}

[StaticConstructorOnStartup]
internal static class PlayerControlsProbePatches
{
    static PlayerControlsProbePatches()
    {
        if (!GymBoot.Active)
        {
            return;
        }
        Harmony harmony = MindsMod.Harmony;
        MethodInfo header = AccessTools.DeclaredMethod(typeof(Gizmo_SetFuelLevel), "DrawHeader");
        if (header != null)
        {
            harmony.Patch(header, prefix: new HarmonyMethod(typeof(PlayerControlsProbePatches), nameof(FuelHeaderPrefix)));
        }
        MethodInfo slider = AccessTools.DeclaredMethod(typeof(Gizmo_Slider), nameof(Gizmo.GizmoOnGUI), new[] { typeof(Vector2), typeof(float), typeof(GizmoRenderParms) });
        if (slider != null)
        {
            harmony.Patch(slider, postfix: new HarmonyMethod(typeof(PlayerControlsProbePatches), nameof(SliderPostfix)));
        }
        MethodInfo response = AccessTools.Method(typeof(HostilityResponseModeUtility), nameof(HostilityResponseModeUtility.DrawResponseButton));
        if (response != null)
        {
            harmony.Patch(response, prefix: new HarmonyMethod(typeof(PlayerControlsProbePatches), nameof(ResponsePrefix)));
        }
    }

    private static void FuelHeaderPrefix(Rect headerRect, CompRefuelable ___refuelable)
    {
        if (GymBoot.Active && ___refuelable?.Props.showAllowAutoRefuelToggle == true)
        {
            PlayerControls.RefuelToggleRect = UI.GUIToScreenRect(new Rect(headerRect.xMax - 24f, headerRect.y, 24f, 24f));
            PlayerControls.FuelGizmoThing = ___refuelable.parent?.thingIDNumber ?? -1;
        }
    }

    private static void SliderPostfix(Gizmo_Slider __instance, Rect ___barRect)
    {
        if (GymBoot.Active && __instance is Gizmo_SetFuelLevel)
        {
            PlayerControls.FuelBarRect = UI.GUIToScreenRect(___barRect);
        }
    }

    private static void ResponsePrefix(Rect rect, Pawn pawn, bool paintable)
    {
        if (GymBoot.Active && !paintable && pawn != null)
        {
            PlayerControls.HostilityRect = UI.GUIToScreenRect(rect);
            PlayerControls.HostilityPawn = pawn.thingIDNumber;
        }
    }
}

[StaticConstructorOnStartup]
internal static class PlayerControlsPressPatches
{
    static PlayerControlsPressPatches()
    {
        MethodInfo invisible = AccessTools.Method(typeof(Widgets), "ButtonInvisible", new[] { typeof(Rect), typeof(bool) });
        if (invisible != null)
        {
            MindsMod.Harmony.Patch(invisible, postfix: new HarmonyMethod(AccessTools.Method(typeof(PlayerControlsPressPatches), nameof(InvisiblePostfix))));
        }
        var draggable = new HarmonyMethod(AccessTools.Method(typeof(PlayerControlsPressPatches), nameof(DraggablePostfix)));
        foreach ((string name, Type[] args) in new (string, Type[])[]
        {
            ("ButtonInvisibleDraggable", new[] { typeof(Rect), typeof(bool) }),
            ("ButtonTextDraggable", new[] { typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?) }),
            ("ButtonTextDraggable", new[] { typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(Color), typeof(bool), typeof(TextAnchor?) }),
            ("ButtonImageDraggable", new[] { typeof(Rect), typeof(Texture2D), typeof(Color), typeof(Color) }),
        })
        {
            MethodInfo method = AccessTools.Method(typeof(Widgets), name, args);
            if (method != null)
            {
                MindsMod.Harmony.Patch(method, postfix: draggable);
            }
        }
    }

    private static void InvisiblePostfix(ref bool __result)
    {
        if (!__result || !PlayerControls.Locked)
        {
            return;
        }
        __result = false;
        PlayerControls.Refuse();
    }

    private static void DraggablePostfix(ref Widgets.DraggableResult __result)
    {
        if (__result == Widgets.DraggableResult.Idle || !PlayerControls.Locked)
        {
            return;
        }
        __result = Widgets.DraggableResult.Idle;
        PlayerControls.Refuse();
    }
}

[StaticConstructorOnStartup]
internal static class PlayerControlsValuePatches
{
    private static int gizmoDepth;

    static PlayerControlsValuePatches()
    {
        Harmony harmony = MindsMod.Harmony;
        MethodInfo toggle = AccessTools.Method(typeof(Widgets), nameof(Widgets.ToggleInvisibleDraggable));
        if (toggle != null)
        {
            harmony.Patch(toggle, prefix: new HarmonyMethod(typeof(PlayerControlsValuePatches), nameof(TogglePrefix)),
                postfix: new HarmonyMethod(typeof(PlayerControlsValuePatches), nameof(TogglePostfix)));
        }
        MethodInfo bar = AccessTools.Method(typeof(Widgets), nameof(Widgets.DraggableBar));
        if (bar != null)
        {
            harmony.Patch(bar, prefix: new HarmonyMethod(typeof(PlayerControlsValuePatches), nameof(BarPrefix)),
                postfix: new HarmonyMethod(typeof(PlayerControlsValuePatches), nameof(BarPostfix)));
        }
        MethodInfo keyDown = AccessTools.PropertyGetter(typeof(KeyBindingDef), nameof(KeyBindingDef.KeyDownEvent));
        if (keyDown != null)
        {
            harmony.Patch(keyDown, postfix: new HarmonyMethod(typeof(PlayerControlsValuePatches), nameof(KeyDownPostfix)));
        }
        var enter = new HarmonyMethod(typeof(PlayerControlsValuePatches), nameof(GizmoPrefix));
        var leave = new HarmonyMethod(typeof(PlayerControlsValuePatches), nameof(GizmoFinalizer));
        int patched = 0;
        foreach (Type type in GenTypes.AllTypes)
        {
            if (type == null || !typeof(Gizmo).IsAssignableFrom(type) || typeof(Command).IsAssignableFrom(type))
            {
                continue;
            }
            MethodInfo draw = AccessTools.DeclaredMethod(type, nameof(Gizmo.GizmoOnGUI), new[] { typeof(Vector2), typeof(float), typeof(GizmoRenderParms) });
            if (draw == null || draw.IsAbstract)
            {
                continue;
            }
            try
            {
                harmony.Patch(draw, prefix: enter, finalizer: leave);
                patched++;
            }
            catch (Exception e)
            {
                Log.Warning($"{MindsMod.Tag} gizmo lock skipped {type.FullName}: {e.Message}");
            }
        }
        Log.Message($"{MindsMod.Tag} gizmo lock scopes {patched} non-command gizmo draws");
        var header = new HarmonyMethod(typeof(PlayerControlsValuePatches), nameof(HeaderPrefix));
        var headerEnd = new HarmonyMethod(typeof(PlayerControlsValuePatches), nameof(HeaderFinalizer));
        foreach (Type type in GenTypes.AllTypes.Where(t => t != null && !t.IsInterface && typeof(IInspectPane).IsAssignableFrom(t)))
        {
            MethodInfo buttons = AccessTools.DeclaredMethod(type, nameof(IInspectPane.DoInspectPaneButtons));
            if (buttons != null && !buttons.IsAbstract)
            {
                harmony.Patch(buttons, prefix: header, finalizer: headerEnd);
            }
        }
        var suspend = new HarmonyMethod(typeof(PlayerControlsValuePatches), nameof(InfoPrefix));
        var resume = new HarmonyMethod(typeof(PlayerControlsValuePatches), nameof(InfoFinalizer));
        foreach (MethodInfo info in typeof(Widgets).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name is nameof(Widgets.InfoCardButton) or nameof(Widgets.InfoCardButtonCentered)))
        {
            harmony.Patch(info, prefix: suspend, finalizer: resume);
        }
    }

    [HarmonyPriority(Priority.First)]
    private static void HeaderPrefix(out bool __state)
    {
        __state = PlayerControls.LocksInspectTabs;
        if (__state)
        {
            PlayerControls.Enter();
        }
    }

    private static Exception HeaderFinalizer(Exception __exception, bool __state)
    {
        if (__state)
        {
            PlayerControls.Leave();
        }
        return __exception;
    }

    private static void InfoPrefix(out int __state)
    {
        __state = PlayerControls.ScopeDepth;
        PlayerControls.ScopeDepth = 0;
    }

    private static Exception InfoFinalizer(Exception __exception, int __state)
    {
        PlayerControls.ScopeDepth = __state;
        return __exception;
    }

    private static void TogglePrefix(bool checkOn, out bool __state)
    {
        __state = checkOn;
    }

    private static void TogglePostfix(ref bool checkOn, bool __state)
    {
        if (checkOn == __state || !PlayerControls.Locked)
        {
            return;
        }
        checkOn = __state;
        PlayerControls.Refuse();
    }

    private static void BarPrefix(float targetValue, out float __state)
    {
        __state = targetValue;
    }

    private static void BarPostfix(ref bool draggingBar, ref float targetValue, float __state)
    {
        if (!PlayerControls.Locked)
        {
            return;
        }
        draggingBar = false;
        if (targetValue != __state)
        {
            targetValue = __state;
            PlayerControls.Refuse();
        }
    }

    private static void KeyDownPostfix(ref bool __result)
    {
        if (__result && gizmoDepth > 0 && PlayerControls.Locked)
        {
            __result = false;
            PlayerControls.Refuse();
        }
    }

    private static void GizmoPrefix(Gizmo __instance, out bool __state)
    {
        __state = PlayerControls.LocksGizmo(__instance);
        if (__state)
        {
            gizmoDepth++;
            PlayerControls.Enter();
        }
    }

    private static Exception GizmoFinalizer(Exception __exception, bool __state)
    {
        if (__state)
        {
            gizmoDepth--;
            PlayerControls.Leave();
        }
        return __exception;
    }
}

[StaticConstructorOnStartup]
internal static class PlayerControlsVeilPatches
{
    static PlayerControlsVeilPatches()
    {
        Harmony harmony = MindsMod.Harmony;
        int patched = 0;
        void Patch(MethodInfo method, string postfix)
        {
            if (method == null)
            {
                Log.Warning($"{MindsMod.Tag} no read-only veil on a missing widget for {postfix}");
                return;
            }
            harmony.Patch(method, postfix: new HarmonyMethod(AccessTools.Method(typeof(PlayerControlsVeilPatches), postfix)));
            patched++;
        }
        Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.DrawButtonGraphic), new[] { typeof(Rect) }), nameof(VeilRect));
        Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.ButtonImage), new[] { typeof(Rect), typeof(Texture2D), typeof(Color), typeof(Color), typeof(bool), typeof(string) }), nameof(VeilImage));
        Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.ButtonImageFitted), new[] { typeof(Rect), typeof(Texture2D), typeof(Color), typeof(Color) }), nameof(VeilImage));
        Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.CheckboxDraw)), nameof(VeilCheckbox));
        Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.TextField), new[] { typeof(Rect), typeof(string) }), nameof(VeilRect));
        Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.TextField), new[] { typeof(Rect), typeof(string), typeof(int), typeof(System.Text.RegularExpressions.Regex) }), nameof(VeilRect));
        Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.HorizontalSlider),
            new[] { typeof(Rect), typeof(float), typeof(float), typeof(float), typeof(bool), typeof(string), typeof(string), typeof(string), typeof(float) }), nameof(VeilRect));
        Patch(AccessTools.Method(typeof(WidgetsWork), nameof(WidgetsWork.DrawWorkBoxFor)), nameof(VeilWorkBox));
        Patch(AccessTools.Method(typeof(PawnColumnWorker_Timetable), "DoTimeAssignment"), nameof(VeilRect));
        Log.Message($"{MindsMod.Tag} read-only veil on {patched} input widgets");
    }

    private static void VeilRect(Rect __0)
    {
        PlayerControls.Veil(__0);
    }

    private static void VeilImage(Rect __0, Texture2D __1)
    {
        if (__1 != TexButton.Info)
        {
            PlayerControls.Veil(__0);
        }
    }

    private static void VeilCheckbox(float x, float y, bool disabled, float size)
    {
        if (!disabled)
        {
            PlayerControls.Veil(new Rect(x, y, size, size));
        }
    }

    private static void VeilWorkBox(float x, float y, Pawn p, WorkTypeDef wType)
    {
        if (p != null && wType != null && !p.WorkTypeIsDisabled(wType))
        {
            PlayerControls.Veil(new Rect(x, y, 25f, 25f));
        }
    }
}
