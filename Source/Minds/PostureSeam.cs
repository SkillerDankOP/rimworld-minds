using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Colony;
using WaylithMinds.Gym;

namespace WaylithMinds.Minds;

internal static class PostureSeam
{
    private static readonly Func<JobGiver_AIFightEnemy, Pawn, Job> fightJob =
        AccessTools.MethodDelegate<Func<JobGiver_AIFightEnemy, Pawn, Job>>(AccessTools.Method(typeof(JobGiver_AIFightEnemy), "TryGiveJob"));

    private static readonly Dictionary<int, (int progress, int releasedUntil)> control = new();

    internal static bool Bypass { get; private set; }

    internal static bool Engaged(Pawn pawn)
    {
        if (!PosturePolicies.Active || !pawn.Spawned || pawn.Dead || pawn.Downed || !pawn.RaceProps.Humanlike)
        {
            return false;
        }
        long started = HookTimer.Start(Hook.SeamGate);
        try
        {
            if (pawn.CurJobDef == MindsJobDefOf.Minds_Flee || PostureActions.Rescuing(pawn))
            {
                return true;
            }
            Threats(pawn, out bool near, out bool any);
            return Held(pawn, near || (any && CombatState.For(pawn.Map).WithinCombat(pawn, Find.TickManager.TicksGame)));
        }
        finally
        {
            HookTimer.Stop(Hook.SeamGate, started);
        }
    }

    private static bool Held(Pawn pawn, bool engaged)
    {
        int id = pawn.thingIDNumber;
        if (!engaged || pawn.Faction != Faction.OfPlayer || !PlannerWeights.Ready)
        {
            control.Remove(id);
            return engaged;
        }
        int now = Find.TickManager.TicksGame;
        int span = (int)(PlannerWeights.Crisis.PostureReleaseHours * GenDate.TicksPerHour);
        if (!control.TryGetValue(id, out (int progress, int releasedUntil) held))
        {
            held = (now, -1);
        }
        if (now < held.releasedUntil)
        {
            return false;
        }
        if (span > 0 && now - held.progress >= span)
        {
            control[id] = (now + span, now + span);
            return false;
        }
        control[id] = held;
        return true;
    }

    private static void Progress(Pawn pawn, float dealt, float taken)
    {
        if ((dealt > 0f || taken > 0f) && control.TryGetValue(pawn.thingIDNumber, out (int progress, int releasedUntil) held))
        {
            control[pawn.thingIDNumber] = (Find.TickManager.TicksGame, held.releasedUntil);
        }
    }

    internal static bool ColonistQualifies(Pawn pawn)
    {
        return pawn.Faction != null && pawn.Faction == Faction.OfPlayer && !pawn.Drafted && !PawnUtility.PlayerForcedJobNowOrSoon(pawn) && Engaged(pawn);
    }

    internal static bool HandOver(Pawn pawn, bool held)
    {
        if (!ColonistQualifies(pawn))
        {
            return false;
        }
        if (held)
        {
            pawn.jobs.CheckForJobOverride();
        }
        return true;
    }

    internal static bool RaiderCandidate(Pawn pawn)
    {
        return PosturePolicies.Active && pawn.Faction != Faction.OfPlayer && pawn.RaceProps.Humanlike && PostureObservation.IsHostileSide(pawn);
    }

    internal static bool DecidedThisTick(Pawn pawn)
    {
        return CombatState.For(pawn.Map).Track(pawn).LastDecisionTick == Find.TickManager.TicksGame;
    }

    internal static PostureContext Decide(Pawn pawn, out int action)
    {
        long started = HookTimer.Start(Hook.Seam);
        try
        {
            CombatState state = CombatState.For(pawn.Map);
            PawnTrack track = state.Track(pawn);
            track.LastDecisionTick = Find.TickManager.TicksGame;
            PostureContext ctx = PostureObservation.Build(pawn);
            float[] stale = PosturePolicies.LastSample.Weights;
            action = PosturePolicies.Decide(ctx.Obs, pawn, PredatorBar(pawn, ctx));
            track.LastAction = action;
            (float[] weights, float total) = PosturePolicies.LastSample;
            (float dealt, float taken, float ally) = state.TakeSinceDecision(pawn);
            Progress(pawn, dealt, taken);
            GymEpisode.Record(pawn, ctx, action, dealt, taken, ally);
            Telemetry.RecordDecision(pawn, ctx, action, weights == stale ? null : weights, total);
            return ctx;
        }
        finally
        {
            HookTimer.Stop(Hook.Seam, started);
        }
    }

    internal static bool Unbeatable(Pawn pawn, Pawn animal)
    {
        return pawn.Faction == Faction.OfPlayer && animal?.RaceProps?.Animal == true && PlannerWeights.Ready && !ThreatResponse.Owns(animal) && !Wildlife.Engaging(pawn.Map, animal);
    }

    internal static bool Prey(Pawn pawn, Pawn animal)
    {
        return pawn.Faction == Faction.OfPlayer && animal?.RaceProps?.Animal == true && PlannerWeights.Ready && PostureActions.PreyOf(animal) == pawn;
    }

    internal static bool Threatens(Pawn pawn, Pawn animal)
    {
        return Prey(pawn, animal) || Unbeatable(pawn, animal);
    }

    internal static Pawn Hunter(Pawn pawn, Pawn nearest)
    {
        if (pawn.Faction != Faction.OfPlayer || !PlannerWeights.Ready)
        {
            return null;
        }
        if (Prey(pawn, nearest))
        {
            return nearest;
        }
        Map map = pawn.Map;
        if (map == null)
        {
            return null;
        }
        float radius = PostureObservation.ThreatRadius;
        foreach (Pawn animal in map.mapPawns.AllPawnsSpawned)
        {
            if (animal == pawn || animal.RaceProps?.Animal != true || animal.Dead || animal.Downed
                || !animal.Position.InHorDistOf(pawn.Position, radius))
            {
                continue;
            }
            if (PostureActions.PreyOf(animal) == pawn)
            {
                return animal;
            }
        }
        return null;
    }

    private static bool Armed(Pawn pawn)
    {
        return pawn.equipment?.Primary?.def.IsRangedWeapon == true;
    }

    private static readonly bool PreyMask = System.Environment.GetEnvironmentVariable("MINDS_PREDATOR_PREY_MASK") != "0";
    private static readonly bool EngagedMask = System.Environment.GetEnvironmentVariable("MINDS_ENGAGED_MASK") != "0";

    private static bool[] PredatorBar(Pawn pawn, PostureContext ctx)
    {
        if (pawn.Faction != Faction.OfPlayer || !PlannerWeights.Ready)
        {
            return null;
        }
        Pawn hunter = PreyMask ? Hunter(pawn, ctx.NearestEnemy) : null;
        if (hunter != null)
        {
            bool inReach = hunter.Position.AdjacentTo8WayOrInside(pawn.Position);
            bool escapable = inReach && pawn.GetStatValue(StatDefOf.MoveSpeed) > hunter.GetStatValue(StatDefOf.MoveSpeed) && PostureActions.Refuge(pawn, hunter).IsValid;
            return PosturePolicies.PredatorBar(hunter.InAggroMentalState, true, inReach, escapable, ctx.DownedAlly != null, Armed(pawn));
        }
        Pawn animal = ctx.NearestEnemy;
        if (animal?.RaceProps?.Animal != true || ThreatResponse.Owns(animal))
        {
            return null;
        }
        if (!Unbeatable(pawn, animal))
        {
            return EngagedMask ? PosturePolicies.Engaged(ctx.DownedAlly != null) : null;
        }
        Pawn prey = PostureActions.PreyOf(animal);
        bool caught = prey != null && prey.Faction == Faction.OfPlayer && animal.Position.AdjacentTo8WayOrInside(prey.Position);
        return PosturePolicies.PredatorBar(animal.InAggroMentalState || caught, false, false, false, ctx.DownedAlly != null, Armed(pawn));
    }

    internal static Job EntryJob(Pawn pawn, ThinkNode source)
    {
        long started = HookTimer.Start(Hook.Seam);
        try
        {
            CombatState state = CombatState.For(pawn.Map);
            if (state.HasFreshPostureJob(pawn))
            {
                return pawn.CurJob;
            }
            if (DecidedThisTick(pawn))
            {
                Job carry = PostureActions.KeepCarrying(pawn, state.Track(pawn));
                if (carry == null)
                {
                    return PostureActions.Wait();
                }
                state.SetPosture(pawn, carry, PostureContract.Rescue);
                return carry;
            }
            PostureContext ctx = Decide(pawn, out int action);
            Job job = PostureActions.Make(ctx, action);
            state.SetPosture(pawn, Adopt(pawn, job, source), action);
            return job;
        }
        catch (Exception e)
        {
            Fail(pawn, e);
            return null;
        }
        finally
        {
            HookTimer.Stop(Hook.Seam, started);
        }
    }

    internal static Job WhileSuppressed(Pawn pawn)
    {
        CombatState state = CombatState.For(pawn.Map);
        if (state.HasFreshPostureJob(pawn))
        {
            return pawn.CurJob;
        }
        state.HoldWhileSuppressed(pawn, null);
        return null;
    }

    internal static Job Adopt(Pawn pawn, Job offered, ThinkNode source)
    {
        Job current = pawn.CurJob;
        JobDriver driver = pawn.jobs?.curDriver;
        if (current == null || driver == null || current == offered || current.def != offered.def || current.jobGiver != source || !driver.IsContinuation(offered))
        {
            return offered;
        }
        return PostureActions.Persist(current);
    }

    internal static void Redecide(Pawn pawn, PawnTrack track)
    {
        CombatState state = CombatState.For(pawn.Map);
        long started = HookTimer.Start(Hook.Seam);
        try
        {
            bool colonist = pawn.Faction == Faction.OfPlayer;
            if (!(colonist ? ColonistQualifies(pawn) : RaiderCandidate(pawn) && Engaged(pawn)))
            {
                state.ClearPosture(pawn);
                pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
                return;
            }
            if (DecidedThisTick(pawn))
            {
                return;
            }
            PostureContext ctx = Decide(pawn, out int action);
            if (action == track.Posture)
            {
                return;
            }
            Job job = null;
            if (!colonist && track.FightGiver != null && (action == PostureContract.Hold || action == PostureContract.Advance))
            {
                job = VanillaFightJob(track.FightGiver, pawn);
            }
            job = job == null ? PostureActions.Make(ctx, action) : PostureActions.Persist(job);
            state.SetPosture(pawn, job, action);
            pawn.jobs.StartJob(job, JobCondition.InterruptForced);
        }
        catch (Exception e)
        {
            state.ClearPosture(pawn);
            Fail(pawn, e);
        }
        finally
        {
            HookTimer.Stop(Hook.Seam, started);
        }
    }

    internal static void Fail(Pawn pawn, Exception e)
    {
        Log.ErrorOnce($"{MindsMod.Tag} posture decision for {pawn} failed: {e}", e.GetType().FullName.GetHashCode());
    }

    private static Job VanillaFightJob(JobGiver_AIFightEnemy giver, Pawn pawn)
    {
        Bypass = true;
        try
        {
            return fightJob(giver, pawn);
        }
        finally
        {
            Bypass = false;
        }
    }

    private static void Threats(Pawn pawn, out bool near, out bool any)
    {
        float radius = PostureObservation.ThreatRadius;
        float radiusSquared = radius * radius;
        near = false;
        any = false;
        IReadOnlyList<Pawn> pawns = pawn.Map.mapPawns.AllPawnsSpawned;
        for (int k = 0; k < pawns.Count; k++)
        {
            Pawn other = pawns[k];
            if (other == pawn || other.Dead || other.Downed || !other.HostileTo(pawn) || MentalCrisis.AggressiveAlly(other, pawn))
            {
                continue;
            }
            any = true;
            if ((other.Position - pawn.Position).LengthHorizontalSquared <= radiusSquared)
            {
                near = true;
                return;
            }
        }
    }
}
