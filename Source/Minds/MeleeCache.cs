using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace WaylithMinds.Minds;

internal static class MeleeCache
{
    private static readonly Dictionary<int, float> values = new();

    internal static readonly AccessTools.FieldRef<PawnCapacitiesHandler, Pawn> CapacitiesPawn =
        AccessTools.FieldRefAccess<PawnCapacitiesHandler, Pawn>("pawn");

    internal static float Value(Pawn pawn)
    {
        int id = pawn.thingIDNumber;
        if (values.TryGetValue(id, out float value))
        {
            return value;
        }
        value = pawn.GetStatValue(StatDefOf.MeleeDPS);
        values[id] = value;
        return value;
    }

    internal static void Invalidate(Pawn pawn)
    {
        if (pawn != null)
        {
            values.Remove(pawn.thingIDNumber);
        }
    }

    internal static void Clear()
    {
        values.Clear();
    }
}

[HarmonyPatch(typeof(PawnCapacitiesHandler), nameof(PawnCapacitiesHandler.Notify_CapacityLevelsDirty))]
internal static class MeleeCacheCapacityHook
{
    private static void Postfix(PawnCapacitiesHandler __instance)
    {
        MeleeCache.Invalidate(MeleeCache.CapacitiesPawn(__instance));
    }
}

[HarmonyPatch(typeof(Hediff), nameof(Hediff.Severity), MethodType.Setter)]
internal static class MeleeCacheSeverityHook
{
    private static void Postfix(Hediff __instance)
    {
        HediffStage stage = __instance.CurStage;
        if (stage != null && (stage.multiplyStatChangesBySeverity || stage.statOffsetsBySeverity != null || stage.statFactorsBySeverity != null))
        {
            MeleeCache.Invalidate(__instance.pawn);
        }
    }
}

[HarmonyPatch(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.Notify_EquipmentAdded))]
internal static class MeleeCacheEquipmentAddHook
{
    private static void Postfix(Pawn_EquipmentTracker __instance)
    {
        MeleeCache.Invalidate(__instance.pawn);
    }
}

[HarmonyPatch(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.Notify_EquipmentRemoved))]
internal static class MeleeCacheEquipmentRemoveHook
{
    private static void Postfix(Pawn_EquipmentTracker __instance)
    {
        MeleeCache.Invalidate(__instance.pawn);
    }
}

[HarmonyPatch(typeof(Pawn_ApparelTracker), nameof(Pawn_ApparelTracker.Notify_ApparelAdded))]
internal static class MeleeCacheApparelAddHook
{
    private static void Postfix(Pawn_ApparelTracker __instance)
    {
        MeleeCache.Invalidate(__instance.pawn);
    }
}

[HarmonyPatch(typeof(Pawn_ApparelTracker), nameof(Pawn_ApparelTracker.Notify_ApparelRemoved))]
internal static class MeleeCacheApparelRemoveHook
{
    private static void Postfix(Pawn_ApparelTracker __instance)
    {
        MeleeCache.Invalidate(__instance.pawn);
    }
}

[HarmonyPatch(typeof(SkillRecord), nameof(SkillRecord.Learn))]
internal static class MeleeCacheSkillLearnHook
{
    private static void Prefix(SkillRecord __instance, out int __state)
    {
        __state = __instance.GetLevel();
    }

    private static void Postfix(SkillRecord __instance, int __state)
    {
        if (__instance.GetLevel() != __state)
        {
            MeleeCache.Invalidate(__instance.Pawn);
        }
    }
}

[HarmonyPatch(typeof(SkillRecord), nameof(SkillRecord.Level), MethodType.Setter)]
internal static class MeleeCacheSkillLevelHook
{
    private static void Postfix(SkillRecord __instance)
    {
        MeleeCache.Invalidate(__instance.Pawn);
    }
}

public class MeleeCacheMapComponent : MapComponent
{
    public MeleeCacheMapComponent(Map map) : base(map)
    {
    }

    public override void MapRemoved()
    {
        MeleeCache.Clear();
    }
}
