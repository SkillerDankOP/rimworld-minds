using HarmonyLib;
using RimWorld;
using Verse;
using WaylithMinds.Colony;

namespace WaylithMinds.Customs;

[HarmonyPatch(typeof(WorkGiver_HunterHunt), nameof(WorkGiver_HunterHunt.HasJobOnThing))]
internal static class HuntCustomPatch
{
    private static void Postfix(Pawn pawn, Thing t, bool forced, ref bool __result)
    {
        if (__result && !forced && t is Pawn prey && pawn.Faction is { IsPlayer: true } && ColonyMindComponent.Enabled && CustomsContract.Current != null)
        {
            __result = CustomsGate.MayHunt(pawn, prey);
        }
    }
}
