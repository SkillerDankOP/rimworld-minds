using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Minds;

[StaticConstructorOnStartup]
internal static class RaiderSeamOverlap
{
    static RaiderSeamOverlap()
    {
        MethodBase seam = AccessTools.Method(typeof(JobGiver_AIFightEnemy), "TryGiveJob");
        List<string> others = Harmony.GetPatchInfo(seam)?.Owners.Where(owner => owner != MindsMod.Harmony.Id).ToList() ?? new List<string>();
        if (others.Count > 0)
        {
            Log.Warning($"{MindsMod.Tag} {seam.DeclaringType.Name}.{seam.Name} is also patched by {string.Join(", ", others)}; the raider posture seam yields wherever they skip the original.");
        }
    }
}

[HarmonyPatch(typeof(JobGiver_AIFightEnemy), "TryGiveJob")]
internal static class RaiderFightPatch
{
    private const int Untouched = -1;
    private const int ClampExpiry = -2;
    private const int WhileSuppressed = -3;

    private static bool Prefix(JobGiver_AIFightEnemy __instance, Pawn pawn, ref Job __result, out int __state)
    {
        __state = Untouched;
        if (PostureSeam.Bypass || __instance.GetType() != typeof(JobGiver_AIFightEnemies) || !PostureSeam.RaiderCandidate(pawn))
        {
            return true;
        }
        try
        {
            CombatState state = CombatState.For(pawn.Map);
            state.Track(pawn).FightGiver = __instance;
            if (state.HasFreshPostureJob(pawn))
            {
                __result = pawn.CurJob;
                return false;
            }
            if (CeBridge.Suppressed(pawn))
            {
                __state = WhileSuppressed;
                return true;
            }
            if (!PostureSeam.Engaged(pawn) || PostureSeam.DecidedThisTick(pawn))
            {
                __state = ClampExpiry;
                return true;
            }
            PostureContext ctx = PostureSeam.Decide(pawn, out int action);
            if (PostureSeam.FightsVanilla(pawn, ctx, action))
            {
                __state = action;
                return true;
            }
            Job job = PostureActions.Make(ctx, action);
            if (PostureSeam.StandsIdle(job, action))
            {
                __result = null;
                return false;
            }
            state.SetPosture(pawn, PostureSeam.Adopt(pawn, job, __instance), action);
            __result = job;
            return false;
        }
        catch (Exception e)
        {
            PostureSeam.Fail(pawn, e);
            return true;
        }
    }

    private static void Postfix(JobGiver_AIFightEnemy __instance, Pawn pawn, Job __result, int __state)
    {
        if (__result == null || __state == Untouched)
        {
            return;
        }
        if (__state == ClampExpiry || __state == WhileSuppressed)
        {
            if (__result.expiryInterval > PostureContract.DecisionInterval)
            {
                __result.expiryInterval = PostureContract.DecisionInterval;
                __result.checkOverrideOnExpire = true;
            }
            if (__state == WhileSuppressed)
            {
                CombatState.For(pawn.Map).HoldWhileSuppressed(pawn, __result);
            }
            return;
        }
        PostureActions.Persist(__result);
        CombatState.For(pawn.Map).SetPosture(pawn, PostureSeam.Adopt(pawn, __result, __instance), __state);
    }
}
