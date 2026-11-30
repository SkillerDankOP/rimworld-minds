using HarmonyLib;
using RimWorld;
using Verse;

namespace WaylithMinds.Minds;

internal static class TemperamentFields
{
    internal static readonly AccessTools.FieldRef<TraitSet, Pawn> TraitPawn = AccessTools.FieldRefAccess<TraitSet, Pawn>("pawn");
    internal static readonly AccessTools.FieldRef<Pawn_IdeoTracker, Pawn> IdeoPawn = AccessTools.FieldRefAccess<Pawn_IdeoTracker, Pawn>("pawn");
}

[HarmonyPatch(typeof(TraitSet), nameof(TraitSet.GainTrait))]
internal static class TemperamentTraitGainHook
{
    private static void Postfix(TraitSet __instance)
    {
        Temperament.Invalidate(TemperamentFields.TraitPawn(__instance));
        MeleeCache.Invalidate(TemperamentFields.TraitPawn(__instance));
    }
}

[HarmonyPatch(typeof(TraitSet), nameof(TraitSet.RemoveTrait))]
internal static class TemperamentTraitRemoveHook
{
    private static void Postfix(TraitSet __instance)
    {
        Temperament.Invalidate(TemperamentFields.TraitPawn(__instance));
        MeleeCache.Invalidate(TemperamentFields.TraitPawn(__instance));
    }
}

[HarmonyPatch(typeof(TraitSet), nameof(TraitSet.RecalculateSuppression))]
internal static class TemperamentTraitSuppressionHook
{
    private static void Postfix(TraitSet __instance)
    {
        Temperament.Invalidate(TemperamentFields.TraitPawn(__instance));
        MeleeCache.Invalidate(TemperamentFields.TraitPawn(__instance));
    }
}

[HarmonyPatch(typeof(Pawn_GeneTracker), nameof(Pawn_GeneTracker.AddGene), new[] { typeof(GeneDef), typeof(bool) })]
internal static class TemperamentGeneAddHook
{
    private static void Postfix(Pawn_GeneTracker __instance)
    {
        Temperament.Invalidate(__instance.pawn);
        MeleeCache.Invalidate(__instance.pawn);
    }
}

[HarmonyPatch(typeof(Pawn_GeneTracker), nameof(Pawn_GeneTracker.RemoveGene))]
internal static class TemperamentGeneRemoveHook
{
    private static void Postfix(Pawn_GeneTracker __instance)
    {
        Temperament.Invalidate(__instance.pawn);
        MeleeCache.Invalidate(__instance.pawn);
    }
}

[HarmonyPatch(typeof(Pawn_IdeoTracker), nameof(Pawn_IdeoTracker.SetIdeo))]
internal static class TemperamentIdeoHook
{
    private static void Prefix(Pawn_IdeoTracker __instance, out Ideo __state)
    {
        __state = __instance.Ideo;
    }

    private static void Postfix(Pawn_IdeoTracker __instance, Ideo __state)
    {
        Pawn pawn = TemperamentFields.IdeoPawn(__instance);
        Temperament.Invalidate(pawn);
        MeleeCache.Invalidate(pawn);
        Colony.IdeoValues.Invalidate();
        Narrative.IdeoDrift.Changed(pawn, __state, __instance.Ideo);
    }
}

[HarmonyPatch(typeof(Ideo), nameof(Ideo.AddPrecept))]
internal static class TemperamentPreceptAddHook
{
    private static void Postfix()
    {
        Temperament.InvalidateAll();
        MeleeCache.Clear();
        Colony.IdeoValues.Invalidate();
    }
}

[HarmonyPatch(typeof(Ideo), nameof(Ideo.RemovePrecept))]
internal static class TemperamentPreceptRemoveHook
{
    private static void Postfix()
    {
        Temperament.InvalidateAll();
        MeleeCache.Clear();
        Colony.IdeoValues.Invalidate();
    }
}

[HarmonyPatch(typeof(Ideo), nameof(Ideo.ClearPrecepts))]
internal static class TemperamentPreceptClearHook
{
    private static void Postfix()
    {
        Temperament.InvalidateAll();
        MeleeCache.Clear();
        Colony.IdeoValues.Invalidate();
    }
}

public class TemperamentLoadComponent : GameComponent
{
    public TemperamentLoadComponent(Game game)
    {
    }

    public override void StartedNewGame()
    {
        Temperament.InvalidateAll();
        MeleeCache.Clear();
        Colony.IdeoValues.Invalidate();
    }

    public override void LoadedGame()
    {
        Temperament.InvalidateAll();
        MeleeCache.Clear();
        Colony.IdeoValues.Invalidate();
    }
}
