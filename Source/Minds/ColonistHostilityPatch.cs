using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Minds;

[HarmonyPatch(typeof(JobGiver_ConfigurableHostilityResponse), "TryGiveJob")]
[HarmonyBefore("PerformanceOptimizer.Main")]
internal static class ColonistHostilityPatch
{
    [HarmonyPriority(Priority.First)]
    private static bool Prefix(JobGiver_ConfigurableHostilityResponse __instance, Pawn pawn, ref Job __result)
    {
        Job crisis = Colony.MentalCrisis.Respond(pawn);
        if (crisis != null)
        {
            __result = crisis;
            return false;
        }
        if (pawn.Faction == Faction.OfPlayer && pawn.CurJobDef == JobDefOf.TendPatient && pawn.Map != null
            && CombatState.For(pawn.Map).ContinuingGroundTend(pawn))
        {
            return true;
        }
        if (!PostureSeam.ColonistQualifies(pawn))
        {
            if (!Colony.MentalCrisis.Spared(pawn))
            {
                return true;
            }
            __result = null;
            return false;
        }
        if (CombatState.For(pawn.Map).HasPostureJob(pawn))
        {
            __result = null;
            return false;
        }
        Job job = PostureSeam.EntryJob(pawn, __instance);
        if (job == null)
        {
            return true;
        }
        __result = job;
        return false;
    }
}
