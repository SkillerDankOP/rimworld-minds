using System;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace WaylithMinds.Minds;

[DefOf]
public static class MindsJobDefOf
{
    public static JobDef Minds_Advance;
    public static JobDef Minds_Fallback;
    public static JobDef Minds_Flee;
    public static JobDef Minds_Hide;
    public static JobDef Minds_Rescue;

    static MindsJobDefOf()
    {
        DefOfHelper.EnsureInitializedInCtor(typeof(MindsJobDefOf));
    }
}

internal static class PostureActions
{
    private static float fallbackRadius;

    internal static void Bind()
    {
        fallbackRadius = PostureContract.Field("FALLBACK", "radius");
    }

    internal static Job Make(PostureContext ctx, int action)
    {
        Job job = action == PostureContract.Hold ? Hold(ctx)
            : action == PostureContract.Advance ? Advance(ctx)
            : action == PostureContract.Charge ? Charge(ctx)
            : action == PostureContract.Fallback ? Fallback(ctx)
            : action == PostureContract.Flee ? Flee(ctx)
            : action == PostureContract.HideTend ? HideTend(ctx)
            : action == PostureContract.Rescue ? Rescue(ctx)
            : action == PostureContract.Focus ? Focus(ctx)
            : throw new ArgumentOutOfRangeException(nameof(action), action, "unknown posture action");
        return IsRescueJob(job) ? job : Persist(job);
    }

    internal static bool IsRescueJob(Job job)
    {
        JobDef def = job?.def;
        return def == JobDefOf.Rescue || def == JobDefOf.CarryDownedPawnDrafted || def == JobDefOf.CarryDownedPawnToExit || def == MindsJobDefOf.Minds_Rescue;
    }

    internal static bool Rescuing(Pawn pawn)
    {
        return IsRescueJob(pawn.CurJob) && (pawn.carryTracker?.CarriedThing is Pawn || pawn.CurJob.targetA.Thing is Pawn { Downed: true });
    }

    internal static Job Persist(Job job)
    {
        job.expiryInterval = PostureContract.PostureJobExpiry;
        job.checkOverrideOnExpire = true;
        return job;
    }

    internal static Job Wait()
    {
        return JobMaker.MakeJob(JobDefOf.Wait, PostureContract.DecisionInterval, true);
    }

    internal static Job KeepCarrying(Pawn pawn, PawnTrack track)
    {
        if (track.Posture != PostureContract.Rescue || pawn.carryTracker?.CarriedThing is not Pawn { Downed: true })
        {
            return null;
        }
        IntVec3 safe = ReachableNear(pawn, CombatState.For(pawn.Map).PlayerSafePoint());
        return safe.IsValid && safe != pawn.Position ? JobMaker.MakeJob(MindsJobDefOf.Minds_Rescue, safe) : null;
    }

    private static Verb AttackVerb(PostureContext ctx)
    {
        Pawn pawn = ctx.Pawn;
        if (ctx.NearestEnemy == null || pawn.WorkTagIsDisabled(WorkTags.Violent))
        {
            return null;
        }
        return pawn.TryGetAttackVerb(ctx.NearestEnemy, !pawn.IsColonist);
    }

    private static Job Stand(PostureContext ctx, bool fight)
    {
        ctx.Pawn.pather?.StopDead();
        return JobMaker.MakeJob(fight ? JobDefOf.Wait_Combat : JobDefOf.Wait);
    }

    private static Job Hold(PostureContext ctx)
    {
        return Stand(ctx, AttackVerb(ctx) != null);
    }

    private static Job Advance(PostureContext ctx)
    {
        Pawn pawn = ctx.Pawn;
        Verb verb = AttackVerb(ctx);
        if (verb == null)
        {
            return Stand(ctx, false);
        }
        float range = verb.EffectiveRange;
        if (!verb.verbProps.IsMeleeAttack && ctx.NearestEnemyDist - 1f > ShootTuning.MeleeRange)
        {
            range = Mathf.Min(range, ctx.NearestEnemyDist - 1f);
        }
        var request = new CastPositionRequest
        {
            caster = pawn,
            target = ctx.NearestEnemy,
            verb = verb,
            maxRangeFromTarget = range,
            wantCoverFromTarget = true,
        };
        if (CastPositionFinder.TryFindCastPosition(request, out IntVec3 dest) && dest != pawn.Position)
        {
            return JobMaker.MakeJob(MindsJobDefOf.Minds_Advance, dest);
        }
        return Stand(ctx, true);
    }

    private static Job Charge(PostureContext ctx)
    {
        if (AttackVerb(ctx) == null)
        {
            return Stand(ctx, false);
        }
        return JobMaker.MakeJob(JobDefOf.AttackMelee, ctx.NearestEnemy);
    }

    private static Job Fallback(PostureContext ctx)
    {
        Pawn pawn = ctx.Pawn;
        if (ctx.NearestEnemy == null)
        {
            return Stand(ctx, false);
        }
        IntVec3 threat = ctx.NearestEnemy.Position;
        int current = pawn.Position.DistanceToSquared(threat);
        IntVec3 cell = CoverSearch.Best(pawn, threat, fallbackRadius, c => c.DistanceToSquared(threat) > current, true, out _);
        if (cell.IsValid && cell != pawn.Position)
        {
            return JobMaker.MakeJob(MindsJobDefOf.Minds_Fallback, cell);
        }
        return Stand(ctx, AttackVerb(ctx) != null);
    }

    private static Job Flee(PostureContext ctx)
    {
        Pawn pawn = ctx.Pawn;
        IntVec3 dest = ctx.Hostile ? ctx.SafePoint : FleeCell(ctx);
        if (!dest.IsValid || dest == pawn.Position)
        {
            return Stand(ctx, false);
        }
        Job job = JobMaker.MakeJob(MindsJobDefOf.Minds_Flee, dest);
        job.locomotionUrgency = LocomotionUrgency.Sprint;
        job.exitMapOnArrival = ctx.Hostile;
        return job;
    }

    private static Job HideTend(PostureContext ctx)
    {
        Pawn pawn = ctx.Pawn;
        if (pawn.health.hediffSet.BleedRateTotal > 0f && CanSelfTend(pawn))
        {
            Job tend = JobMaker.MakeJob(JobDefOf.TendPatient, pawn);
            tend.endAfterTendedOnce = true;
            return tend;
        }
        if (ctx.NearestEnemy != null)
        {
            Pawn animal = PostureSeam.Hunter(pawn, ctx.NearestEnemy) ?? ctx.NearestEnemy;
            Pawn prey = PostureSeam.Threatens(pawn, animal) ? PreyOf(animal) : null;
            Predicate<IntVec3> allowed = prey == null || prey == pawn ? null : OffPath(pawn.Position, animal, prey);
            IntVec3 cell = CoverSearch.Best(pawn, ctx.NearestEnemy.Position, PostureObservation.CoverRadius, allowed, true, out _);
            if (cell.IsValid && cell != pawn.Position)
            {
                return JobMaker.MakeJob(MindsJobDefOf.Minds_Hide, cell);
            }
        }
        return Stand(ctx, false);
    }

    private static Job Rescue(PostureContext ctx)
    {
        Pawn pawn = ctx.Pawn;
        IntVec3 safe = ctx.Hostile ? ctx.SafePoint : ReachableNear(pawn, ctx.SafePoint);
        if (pawn.carryTracker?.CarriedThing is Pawn { Downed: true })
        {
            if (!safe.IsValid || safe == pawn.Position)
            {
                return Stand(ctx, false);
            }
            Job carry = JobMaker.MakeJob(MindsJobDefOf.Minds_Rescue, safe);
            carry.exitMapOnArrival = ctx.Hostile;
            return carry;
        }
        Pawn ally = ctx.DownedAlly;
        if (ally == null || !safe.IsValid || !pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation)
            || !pawn.CanReserveAndReach(ally, PathEndMode.ClosestTouch, Danger.Deadly))
        {
            return Hold(ctx);
        }
        Job job;
        if (ctx.Hostile)
        {
            job = JobMaker.MakeJob(JobDefOf.CarryDownedPawnToExit, ally, safe);
        }
        else
        {
            Building_Bed bed = RestUtility.FindBedFor(ally, pawn, checkSocialProperness: false);
            job = bed != null ? JobMaker.MakeJob(JobDefOf.Rescue, ally, bed) : JobMaker.MakeJob(JobDefOf.CarryDownedPawnDrafted, ally);
        }
        job.count = 1;
        return job;
    }

    private static Job Focus(PostureContext ctx)
    {
        Pawn pawn = ctx.Pawn;
        Pawn target = ctx.WeakestEnemy;
        if (target == null)
        {
            return Advance(ctx);
        }
        Verb verb = pawn.WorkTagIsDisabled(WorkTags.Violent) ? null : pawn.TryGetAttackVerb(target, !pawn.IsColonist);
        if (verb == null)
        {
            return Stand(ctx, false);
        }
        if (verb.verbProps.IsMeleeAttack)
        {
            return JobMaker.MakeJob(JobDefOf.AttackMelee, target);
        }
        if (verb.CanHitTarget(target))
        {
            Job attack = JobMaker.MakeJob(JobDefOf.AttackStatic, target);
            attack.endIfCantShootTargetFromCurPos = true;
            return attack;
        }
        var request = new CastPositionRequest
        {
            caster = pawn,
            target = target,
            verb = verb,
            maxRangeFromTarget = verb.EffectiveRange,
            wantCoverFromTarget = true,
        };
        if (CastPositionFinder.TryFindCastPosition(request, out IntVec3 dest) && dest != pawn.Position)
        {
            return JobMaker.MakeJob(MindsJobDefOf.Minds_Advance, dest);
        }
        return Stand(ctx, true);
    }

    private static bool CanSelfTend(Pawn pawn)
    {
        bool playerAllows = pawn.Faction != Faction.OfPlayer
            || (pawn.playerSettings != null && pawn.playerSettings.selfTend && HealthAIUtility.ShouldBeTendedNowByPlayer(pawn));
        return playerAllows
            && pawn.RaceProps.Humanlike
            && pawn.health.HasHediffsNeedingTend()
            && pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation)
            && !pawn.InAggroMentalState
            && !(pawn.IsColonist && pawn.WorkTypeIsDisabled(WorkTypeDefOf.Doctor))
            && pawn.Map.reservationManager.CanReserve(pawn, pawn);
    }

    internal static Pawn PreyOf(Pawn animal)
    {
        Job job = animal.CurJob;
        if (job != null && (job.def == JobDefOf.PredatorHunt || job.def == JobDefOf.AttackMelee) && job.targetA.Thing is Pawn prey)
        {
            return prey;
        }
        return animal.InAggroMentalState ? animal.mindState?.enemyTarget as Pawn : null;
    }

    internal static IntVec3 Refuge(Pawn pawn, Pawn animal, Predicate<IntVec3> allowed = null)
    {
        Map map = pawn.Map;
        Room predatorRoom = animal.GetRoom();
        IntVec3 best = IntVec3.Invalid;
        int bestDistance = int.MaxValue;
        foreach (Room room in map.regionGrid.AllRooms)
        {
            if (!room.ProperRoom || room.PsychologicallyOutdoors || room.TouchesMapEdge || room.IsDoorway || room == predatorRoom)
            {
                continue;
            }
            IntVec3 cell = IntVec3.Invalid;
            int distance = int.MaxValue;
            foreach (IntVec3 inside in room.Cells)
            {
                int d = inside.DistanceToSquared(pawn.Position);
                if (d < distance && d < bestDistance && inside.Standable(map) && (allowed == null ? d < inside.DistanceToSquared(animal.Position) : allowed(inside)))
                {
                    cell = inside;
                    distance = d;
                }
            }
            if (cell.IsValid && (cell == pawn.Position || pawn.CanReach(cell, PathEndMode.OnCell, Danger.Deadly)))
            {
                best = cell;
                bestDistance = distance;
            }
        }
        return best;
    }

    private static IntVec3 FleeCell(PostureContext ctx)
    {
        Pawn pawn = ctx.Pawn;
        Pawn animal = PostureSeam.Hunter(pawn, ctx.NearestEnemy)
            ?? (PostureSeam.Threatens(pawn, ctx.NearestEnemy) ? ctx.NearestEnemy : null);
        Pawn prey = animal == null ? null : PreyOf(animal);
        IntVec3 safe = ReachableNear(pawn, ctx.SafePoint);
        if (prey == null)
        {
            return safe;
        }
        Predicate<IntVec3> allowed = prey == pawn ? c => c.DistanceToSquared(pawn.Position) < c.DistanceToSquared(animal.Position) : OffPath(pawn.Position, animal, prey);
        IntVec3 refuge = Refuge(pawn, animal, prey == pawn ? null : allowed);
        if (refuge.IsValid)
        {
            return refuge;
        }
        IntVec3 ally = prey == pawn && animal.InAggroMentalState ? NearestAlly(pawn, allowed) : IntVec3.Invalid;
        if (ally.IsValid)
        {
            return ally;
        }
        if (safe.IsValid && safe != pawn.Position && allowed(safe))
        {
            return safe;
        }
        return Away(pawn, animal.Position, allowed);
    }

    private static IntVec3 NearestAlly(Pawn pawn, Predicate<IntVec3> allowed)
    {
        Pawn nearest = null;
        foreach (Pawn other in pawn.Map.mapPawns.SpawnedPawnsInFaction(pawn.Faction))
        {
            if (other != pawn && other.RaceProps.Humanlike && !other.Downed && !other.Dead && allowed(other.Position)
                && (nearest == null || other.Position.DistanceToSquared(pawn.Position) < nearest.Position.DistanceToSquared(pawn.Position)))
            {
                nearest = other;
            }
        }
        if (nearest == null || nearest.Position.AdjacentTo8WayOrInside(pawn.Position))
        {
            return IntVec3.Invalid;
        }
        IntVec3 cell = ReachableNear(pawn, nearest.Position);
        return cell == pawn.Position ? IntVec3.Invalid : cell;
    }

    private static IntVec3 Away(Pawn pawn, IntVec3 threat, Predicate<IntVec3> allowed)
    {
        Map map = pawn.Map;
        int current = pawn.Position.DistanceToSquared(threat);
        int count = GenRadial.NumCellsInRadius(fallbackRadius);
        IntVec3 best = IntVec3.Invalid;
        int farthest = current;
        for (int i = 0; i < count; i++)
        {
            IntVec3 cell = pawn.Position + GenRadial.RadialPattern[i];
            int d = cell.InBounds(map) ? cell.DistanceToSquared(threat) : 0;
            if (d > farthest && cell.Standable(map) && allowed(cell) && pawn.CanReach(cell, PathEndMode.OnCell, Danger.Deadly))
            {
                best = cell;
                farthest = d;
            }
        }
        return best;
    }

    private static Predicate<IntVec3> OffPath(IntVec3 from, Pawn animal, Pawn prey)
    {
        IntVec3 a = animal.Position;
        IntVec3 b = prey.Position;
        float here = LineDistanceSquared(from, a, b);
        return cell => LineDistanceSquared(cell, a, b) >= here;
    }

    private static float LineDistanceSquared(IntVec3 p, IntVec3 a, IntVec3 b)
    {
        float dx = b.x - a.x;
        float dz = b.z - a.z;
        float length = dx * dx + dz * dz;
        float t = length <= 0f ? 0f : Mathf.Clamp01(((p.x - a.x) * dx + (p.z - a.z) * dz) / length);
        float ex = p.x - (a.x + t * dx);
        float ez = p.z - (a.z + t * dz);
        return ex * ex + ez * ez;
    }

    private static IntVec3 ReachableNear(Pawn pawn, IntVec3 root)
    {
        Map map = pawn.Map;
        foreach (IntVec3 offset in GenRadial.RadialPattern)
        {
            IntVec3 cell = root + offset;
            if (cell.InBounds(map) && cell.Standable(map) && pawn.CanReach(cell, PathEndMode.OnCell, Danger.Deadly))
            {
                return cell;
            }
        }
        return IntVec3.Invalid;
    }
}
