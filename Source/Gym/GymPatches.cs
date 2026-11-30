using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace WaylithMinds.Gym;

[HarmonyPatch(typeof(TickManager), nameof(TickManager.TickManagerUpdate))]
internal static class GymTickPatch
{
    private static bool Prepare() => GymBoot.Active;

    [HarmonyPriority(Priority.First)]
    private static bool Prefix()
    {
        if (!GymBoot.Active)
        {
            return true;
        }
        GymServer.Frame();
        return false;
    }
}

[HarmonyPatch(typeof(Storyteller), nameof(Storyteller.StorytellerTick))]
internal static class GymStorytellerPatch
{
    private static bool Prepare() => GymBoot.Active;

    private static bool Prefix()
    {
        return !GymBoot.Active;
    }
}

[HarmonyPatch]
internal static class GymFramePatch
{
    private static bool Prepare() => GymBoot.Active;

    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Root_Play), nameof(Root_Play.Update));
        yield return AccessTools.Method(typeof(Root_Entry), nameof(Root_Entry.Update));
    }

    private static void Postfix()
    {
        if (GymBoot.Active)
        {
            GymBoot.AfterFrame();
        }
    }
}

[HarmonyPatch]
internal static class GymInitFailurePatch
{
    private static bool Prepare() => GymBoot.Active;

    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(GameAndMapInitExceptionHandlers), nameof(GameAndMapInitExceptionHandlers.ErrorWhileGeneratingMap));
        yield return AccessTools.Method(typeof(GameAndMapInitExceptionHandlers), nameof(GameAndMapInitExceptionHandlers.ErrorWhileLoadingGame));
    }

    private static void Postfix(Exception e)
    {
        if (GymBoot.Active)
        {
            GymBoot.OnInitException(e);
        }
    }
}

internal static class GymHeadlessCe
{
    internal static MethodBase BoundsMethod(string name)
    {
        if (!GymBoot.Active || Waylith.EngineApplication.Instance?.Options.Headless != true)
        {
            return null;
        }
        Type injector = AccessTools.TypeByName("CombatExtended.BoundsInjector");
        return injector == null ? null : AccessTools.Method(injector, name);
    }
}

[HarmonyPatch]
internal static class GymHeadlessBoundsPatch
{
    private const string Target = "ExtractBounds";

    private static bool Prepare()
    {
        return GymHeadlessCe.BoundsMethod(Target) != null;
    }

    private static MethodBase TargetMethod()
    {
        return GymHeadlessCe.BoundsMethod(Target);
    }

    private static bool Prefix(ref Vector2 __result)
    {
        __result = Vector2.one;
        return false;
    }
}

[HarmonyPatch]
internal static class GymHeadlessBoundsInjectPatch
{
    private const string Target = "Inject";

    private static bool Prepare()
    {
        return GymHeadlessCe.BoundsMethod(Target) != null;
    }

    private static MethodBase TargetMethod()
    {
        return GymHeadlessCe.BoundsMethod(Target);
    }

    private static bool Prefix()
    {
        return false;
    }
}
