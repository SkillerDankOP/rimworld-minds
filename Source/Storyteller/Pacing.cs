using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using WaylithMinds.Colony;

namespace WaylithMinds.Storytelling;

internal static class SpectatorPacing
{
    private static readonly AccessTools.FieldRef<TickManager, TimeSpeed> Speed = AccessTools.FieldRefAccess<TickManager, TimeSpeed>("curTimeSpeed");
    private static readonly AccessTools.FieldRef<WindowStack, List<Window>> StackWindows = AccessTools.FieldRefAccess<WindowStack, List<Window>>("windows");
    private static readonly AccessTools.FieldRef<WindowStack, bool> StartDialogOpen = AccessTools.FieldRefAccess<WindowStack, bool>("gameStartDialogOpen");
    private static readonly AccessTools.FieldRef<Dialog_NodeTree, DiaNode> NodeOf = AccessTools.FieldRefAccess<Dialog_NodeTree, DiaNode>("curNode");
    private static readonly AccessTools.FieldRef<Dialog_NodeTree, string> NodeTitle = AccessTools.FieldRefAccess<Dialog_NodeTree, string>("title");
    private static readonly ConditionalWeakTable<Window, object> PlayerWindows = new();
    private static readonly object Mark = new();
    private static int controlDepth;
    private static int uiDepth;
    private static int keyFrame = -1;
    private static Game game;
    private static TimeSpeed baseline;

    internal static int PlayerDepth;
    internal static readonly Dictionary<string, long> Counters = new();
    internal static readonly List<string> Deferred = new();

    internal static bool Active => StorytellerMode.Active && Current.ProgramState == ProgramState.Playing && Current.Game != null;

    internal static bool OverridesPrefs => StorytellerMode.Active && Current.Game != null;

    internal static bool PlayerTime
    {
        get
        {
            if (controlDepth > 0 || PlayerDepth > 0)
            {
                return true;
            }
            EventType? type = Event.current?.type;
            return keyFrame == Time.frameCount && (type == EventType.KeyDown || type == EventType.Used);
        }
    }

    internal static bool PlayerOpens => PlayerTime || uiDepth > 0;

    internal static TimeSpeed Baseline => baseline;

    internal static void Count(string name)
    {
        Counters.TryGetValue(name, out long count);
        Counters[name] = count + 1;
    }

    internal static void Reset()
    {
        Counters.Clear();
        Deferred.Clear();
    }

    internal static T AsPlayer<T>(Func<T> action)
    {
        PlayerDepth++;
        try
        {
            return action();
        }
        finally
        {
            PlayerDepth--;
        }
    }

    internal static bool IsPlayerWindow(Window window)
    {
        return window != null && PlayerWindows.TryGetValue(window, out _);
    }

    internal static bool RefusesDrop(TickManager manager, TimeSpeed next)
    {
        if (!Active || PlayerTime || next >= manager.CurTimeSpeed)
        {
            return false;
        }
        Count(next == TimeSpeed.Paused ? "pauses_refused" : "drops_refused");
        return true;
    }

    internal static void PlayerSet(TickManager manager)
    {
        if (PlayerTime)
        {
            baseline = manager.CurTimeSpeed;
        }
    }

    internal static void EnterControls()
    {
        controlDepth++;
    }

    internal static void LeaveControls()
    {
        if (controlDepth > 0)
        {
            controlDepth--;
        }
    }

    internal static void TimeKey()
    {
        keyFrame = Time.frameCount;
    }

    internal static bool EnterUi()
    {
        Event current = Event.current;
        bool input = current != null && (current.type is EventType.MouseDown or EventType.MouseUp or EventType.MouseDrag or EventType.KeyDown or EventType.KeyUp or EventType.ScrollWheel)
            || Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonUp(0) || Input.GetMouseButtonUp(1) || Input.anyKeyDown;
        if (input)
        {
            uiDepth++;
        }
        return input;
    }

    internal static void LeaveUi(bool entered)
    {
        if (entered && uiDepth > 0)
        {
            uiDepth--;
        }
    }

    internal static void Frame()
    {
        TickManager manager = Current.Game?.tickManager;
        if (manager == null)
        {
            return;
        }
        if (game != Current.Game || !Active)
        {
            game = Current.Game;
            baseline = manager.CurTimeSpeed;
            return;
        }
        TimeSpeed now = manager.CurTimeSpeed;
        if (now < baseline)
        {
            Speed(manager) = baseline;
            Count("speed_restored");
        }
        else
        {
            baseline = now;
        }
        Count("frames");
        if (manager.Paused)
        {
            Count("pause_frames");
        }
        if (manager.slower.ForcedNormalSpeed)
        {
            Count("slow_frames");
        }
    }

    internal static bool Admit(Window window)
    {
        if (PlayerOpens)
        {
            PlayerWindows.AddOrUpdate(window, Mark);
            return true;
        }
        if (!Active || !window.forcePause)
        {
            return true;
        }
        if (!Deferrable(window))
        {
            Count("windows_unpaused");
            return true;
        }
        Defer(window);
        return false;
    }

    internal static bool ForcePauses(WindowStack stack)
    {
        foreach (Window window in StackWindows(stack))
        {
            if (window.forcePause && IsPlayerWindow(window))
            {
                return true;
            }
        }
        return false;
    }

    private static bool Deferrable(Window window)
    {
        if (window.layer != WindowLayer.Dialog || window is Page || window is Dialog_InfoCard)
        {
            return false;
        }
        return window is Dialog_NodeTree || window is Dialog_MessageBox || window is Dialog_Confirm || window.GetType().Assembly != typeof(Window).Assembly;
    }

    private static void Defer(Window window)
    {
        WindowStack stack = Find.WindowStack;
        if (window is Dialog_NodeTree && StartDialogOpen(stack))
        {
            stack.Notify_GameStartDialogClosed();
            Find.MusicManagerPlay.disabled = false;
        }
        string title = Title(window);
        string body = Body(window);
        var letter = new DeferredWindowLetter
        {
            def = LetterDefOf.NeutralEvent,
            ID = Find.UniqueIDsManager.GetNextLetterID(),
            Window = window,
            Acknowledgement = IsAcknowledgement(window),
            Approach = ApproachingGroups.Take(window),
        };
        letter.Label = "Minds_DeferredDialogLabel".Translate(title);
        letter.Text = body.NullOrEmpty() ? "Minds_DeferredDialogText".Translate() : "Minds_DeferredDialogText".Translate() + "\n\n" + body;
        Find.LetterStack.ReceiveLetter(letter, playSound: false);
        Deferred.Add(window.GetType().Name);
        Count("windows_deferred");
    }

    private static bool IsAcknowledgement(Window window)
    {
        if (window.GetType() == typeof(Dialog_MessageBox) && window is Dialog_MessageBox box)
        {
            return !box.buttonADestructive && box.buttonAAction == null && box.buttonBAction == null
                && box.buttonCAction == null && box.acceptAction == null && box.cancelAction == null
                && box.buttonBText.NullOrEmpty() && box.buttonCText.NullOrEmpty();
        }
        if (window.GetType() != typeof(Dialog_NodeTree) || window is not Dialog_NodeTree tree || tree.closeAction != null)
            return false;
        var options = NodeOf(tree)?.options;
        return options?.Count == 1 && options[0] is { disabled: false, action: null, link: null, linkLateBind: null, resolveTree: true };
    }

    private static string Title(Window window)
    {
        string title = window switch
        {
            Dialog_MessageBox box => box.title,
            Dialog_NodeTree tree => NodeTitle(tree),
            _ => null,
        };
        if (title.NullOrEmpty())
        {
            string first = Body(window)?.Split('\n').FirstOrDefault()?.StripTags();
            title = first.NullOrEmpty() ? window.GetType().Name.Replace("Dialog_", "") : first;
        }
        return title.Length > 60 ? title.Substring(0, 60) + "..." : title;
    }

    private static string Body(Window window)
    {
        return window switch
        {
            Dialog_MessageBox box => box.text.Resolve(),
            Dialog_NodeTree tree => NodeOf(tree)?.text.Resolve(),
            _ => null,
        };
    }
}

public class DeferredWindowLetter : StandardLetter
{
    internal Window Window;
    internal bool Acknowledgement;
    internal ApproachingGroups.Request Approach;

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Values.Look(ref Acknowledgement, "mindsAcknowledgement");
    }

    public override void OpenLetter()
    {
        Window window = Window;
        if (window == null)
        {
            base.OpenLetter();
            return;
        }
        Window = null;
        Find.LetterStack.RemoveLetter(this);
        Find.WindowStack.Add(window);
    }
}

[StaticConstructorOnStartup]
internal static class SpectatorPacingPatches
{
    private static readonly HashSet<KeyBindingDef> TimeBindings = new();

    static SpectatorPacingPatches()
    {
        Harmony harmony = MindsMod.Harmony;
        int patched = 0;
        void Patch(MethodBase method, string prefix = null, string postfix = null, string finalizer = null)
        {
            if (method == null)
            {
                Log.Warning($"{MindsMod.Tag} spectator pacing found no target for {prefix ?? postfix ?? finalizer}");
                return;
            }
            HarmonyMethod Make(string name) => name == null ? null : new HarmonyMethod(AccessTools.Method(typeof(SpectatorPacingPatches), name));
            harmony.Patch(method, prefix: Make(prefix), postfix: Make(postfix), finalizer: Make(finalizer));
            patched++;
        }
        Patch(AccessTools.Method(typeof(TimeSlower), nameof(TimeSlower.SignalForceNormalSpeed)), prefix: nameof(SignalPrefix));
        Patch(AccessTools.Method(typeof(TimeSlower), nameof(TimeSlower.SignalForceNormalSpeedShort)), prefix: nameof(SignalPrefix));
        Patch(AccessTools.PropertyGetter(typeof(TimeSlower), nameof(TimeSlower.ForcedNormalSpeed)), postfix: nameof(ForcedPostfix));
        Patch(AccessTools.PropertySetter(typeof(TickManager), nameof(TickManager.CurTimeSpeed)), prefix: nameof(SpeedPrefix), postfix: nameof(SpeedPostfix));
        Patch(AccessTools.Method(typeof(TickManager), nameof(TickManager.TogglePaused)), prefix: nameof(TogglePrefix), postfix: nameof(SpeedPostfix));
        Patch(AccessTools.Method(typeof(GlobalControlsUtility), nameof(GlobalControlsUtility.DoTimespeedControls)), prefix: nameof(ControlsPrefix), finalizer: nameof(ControlsFinalizer));
        Patch(AccessTools.Method(typeof(TimeControls), nameof(TimeControls.DoTimeControlsGUI)), prefix: nameof(ControlsPrefix), finalizer: nameof(ControlsFinalizer));
        Patch(AccessTools.PropertyGetter(typeof(KeyBindingDef), nameof(KeyBindingDef.KeyDownEvent)), postfix: nameof(KeyPostfix));
        Patch(AccessTools.Method(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootOnGUI)), prefix: nameof(UiPrefix), finalizer: nameof(UiFinalizer));
        Patch(AccessTools.Method(typeof(Root_Play), nameof(Root_Play.Update)), prefix: nameof(FramePrefix));
        Patch(AccessTools.Method(typeof(WindowStack), nameof(WindowStack.Add)), prefix: nameof(AddPrefix));
        Patch(AccessTools.PropertyGetter(typeof(WindowStack), nameof(WindowStack.WindowsForcePause)), postfix: nameof(ForcePausePostfix));
        Patch(AccessTools.Method(typeof(LetterStack), nameof(LetterStack.OpenAutomaticLetters)), prefix: nameof(AutomaticLettersPrefix));
        Patch(AccessTools.PropertyGetter(typeof(Prefs), nameof(Prefs.AutomaticPauseMode)), postfix: nameof(AutoPausePostfix));
        Patch(AccessTools.PropertyGetter(typeof(Prefs), nameof(Prefs.PauseOnLoad)), postfix: nameof(PauseOnLoadPostfix));
        Log.Message($"{MindsMod.Tag} spectator pacing patched {patched} pause and slowdown members");
    }

    private static bool IsTimeBinding(KeyBindingDef def)
    {
        if (TimeBindings.Count == 0)
        {
            foreach (KeyBindingDef binding in new[] { KeyBindingDefOf.TogglePause, KeyBindingDefOf.TimeSpeed_Normal, KeyBindingDefOf.TimeSpeed_Fast, KeyBindingDefOf.TimeSpeed_Superfast,
                         KeyBindingDefOf.TimeSpeed_Ultrafast, KeyBindingDefOf.TimeSpeed_Slower, KeyBindingDefOf.TimeSpeed_Faster })
            {
                if (binding != null)
                {
                    TimeBindings.Add(binding);
                }
            }
        }
        return TimeBindings.Contains(def);
    }

    [HarmonyPriority(Priority.First)]
    private static bool SignalPrefix()
    {
        if (!SpectatorPacing.Active)
        {
            return true;
        }
        SpectatorPacing.Count("slowdowns_refused");
        return false;
    }

    private static void ForcedPostfix(ref bool __result)
    {
        if (__result && SpectatorPacing.Active)
        {
            __result = false;
        }
    }

    [HarmonyPriority(Priority.First)]
    private static bool SpeedPrefix(TickManager __instance, TimeSpeed value)
    {
        return !SpectatorPacing.RefusesDrop(__instance, value);
    }

    [HarmonyPriority(Priority.First)]
    private static bool TogglePrefix(TickManager __instance)
    {
        return __instance.CurTimeSpeed == TimeSpeed.Paused || !SpectatorPacing.RefusesDrop(__instance, TimeSpeed.Paused);
    }

    private static void SpeedPostfix(TickManager __instance)
    {
        SpectatorPacing.PlayerSet(__instance);
    }

    [HarmonyPriority(Priority.First)]
    private static void ControlsPrefix()
    {
        SpectatorPacing.EnterControls();
    }

    private static void ControlsFinalizer()
    {
        SpectatorPacing.LeaveControls();
    }

    private static void KeyPostfix(KeyBindingDef __instance, bool __result)
    {
        if (__result && IsTimeBinding(__instance))
        {
            SpectatorPacing.TimeKey();
        }
    }

    [HarmonyPriority(Priority.First)]
    private static void UiPrefix(out bool __state)
    {
        __state = SpectatorPacing.EnterUi();
    }

    private static void UiFinalizer(bool __state)
    {
        SpectatorPacing.LeaveUi(__state);
    }

    private static void FramePrefix()
    {
        SpectatorPacing.Frame();
    }

    [HarmonyPriority(Priority.Last)]
    private static bool AddPrefix(Window window, bool __runOriginal)
    {
        return __runOriginal && (window == null || SpectatorPacing.Admit(window));
    }

    private static void ForcePausePostfix(WindowStack __instance, ref bool __result)
    {
        if (__result && SpectatorPacing.Active && !SpectatorPacing.ForcePauses(__instance))
        {
            __result = false;
        }
    }

    private static bool AutomaticLettersPrefix()
    {
        return !SpectatorPacing.Active;
    }

    private static void AutoPausePostfix(ref AutomaticPauseMode __result)
    {
        if (SpectatorPacing.OverridesPrefs)
        {
            __result = AutomaticPauseMode.Never;
        }
    }

    private static void PauseOnLoadPostfix(ref bool __result)
    {
        if (SpectatorPacing.OverridesPrefs)
        {
            __result = false;
        }
    }
}
