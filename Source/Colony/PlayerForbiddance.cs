using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal static class PlayerForbiddance
{
    private sealed class Mark { }

    private static readonly ConditionalWeakTable<CompForbiddable, Mark> marks = new();

    internal static bool Protected(Thing thing) => thing?.TryGetComp<CompForbiddable>() is { Forbidden: true } comp
        && marks.TryGetValue(comp, out _);

    internal static bool RestrictPayment(Tradeable currency)
    {
        int payment = currency.CountToTransferToDestination;
        if (payment <= 0) return true;
        bool Forbidden(Thing stack) => stack.IsForbidden(Faction.OfPlayer);
        if (currency.thingsColony.Where(t => !Forbidden(t)).Sum(t => t.stackCount) < payment) return false;
        currency.thingsColony.RemoveAll(Forbidden);
        return true;
    }

    internal static void Record(CompForbiddable comp, bool deliberate)
    {
        if (comp == null) return;
        if (deliberate && comp.Forbidden) marks.GetValue(comp, _ => new Mark());
        else marks.Remove(comp);
    }

    internal static void Expose(CompForbiddable comp)
    {
        bool deliberate = marks.TryGetValue(comp, out _);
        Scribe_Values.Look(ref deliberate, "mindsPlayerForbid", false);
        if (Scribe.mode == LoadSaveMode.LoadingVars) Record(comp, deliberate);
    }
}

[HarmonyPatch(typeof(Designator_Forbid), nameof(Designator_Forbid.DesignateThing))]
internal static class PlayerForbidDesignatorPatch
{
    private static void Postfix(Thing t) => PlayerForbiddance.Record(t.TryGetComp<CompForbiddable>(), deliberate: true);
}

[HarmonyPatch(typeof(CompForbiddable), nameof(CompForbiddable.CompGetGizmosExtra))]
internal static class PlayerForbidTogglePatch
{
    private static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result, CompForbiddable __instance)
    {
        foreach (Gizmo gizmo in __result)
        {
            if (gizmo is Command_Toggle { tutorTag: "ToggleForbidden", toggleAction: { } action } toggle
                && __instance.parent.def.category == ThingCategory.Item)
            {
                toggle.toggleAction = Wrap(action, __instance);
            }
            yield return gizmo;
        }
    }

    private static Action Wrap(Action action, CompForbiddable comp) => () =>
    {
        bool wasForbidden = comp.Forbidden;
        action();
        if (comp.Forbidden != wasForbidden) PlayerForbiddance.Record(comp, comp.Forbidden);
    };
}

[HarmonyPatch(typeof(CompForbiddable), nameof(CompForbiddable.Forbidden), MethodType.Setter)]
internal static class PlayerForbidClearPatch
{
    private static void Postfix(CompForbiddable __instance, bool value)
    {
        if (!value) PlayerForbiddance.Record(__instance, deliberate: false);
    }
}

[HarmonyPatch(typeof(CompForbiddable), nameof(CompForbiddable.PostExposeData))]
internal static class PlayerForbidSavePatch
{
    private static void Postfix(CompForbiddable __instance) => PlayerForbiddance.Expose(__instance);
}

[HarmonyPatch(typeof(CompForbiddable), nameof(CompForbiddable.PostSplitOff))]
internal static class PlayerForbidSplitPatch
{
    private static void Postfix(CompForbiddable __instance, Thing piece)
    {
        if (PlayerForbiddance.Protected(__instance.parent)) PlayerForbiddance.Record(piece.TryGetComp<CompForbiddable>(), deliberate: true);
    }
}
