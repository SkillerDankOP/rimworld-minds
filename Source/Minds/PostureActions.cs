using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using WaylithMinds.Colony;
using WaylithMinds.Colony.Tactics;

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
    private static float chargeReach;
    private static float rangedTargetFactor;
    private static SearchWeights exposure;

    internal static void Bind()
    {
        fallbackRadius = PostureContract.Field("FALLBACK", "radius");
        chargeReach = PostureContract.Field("CHARGE", "reach");
        rangedTargetFactor = PostureContract.Field("CHARGE", "ranged_target_factor");
        exposure = new SearchWeights(PostureContract.Field("FALLBACK", "exposure_end_weight"), PostureContract.Field("FALLBACK", "exposure_route_weight"),
            PostureContract.Field("FALLBACK", "exposure_danger_weight"), PostureContract.Field("FALLBACK", "exposure_distance_weight"), PostureContract.Field("FALLBACK", "exposure_cover_band"));
    }

    private static IntVec3 CoverCell(PostureContext ctx, IReadOnlyList<IntVec3> threats, float radius, Predicate<IntVec3> extra, string why)
    {
        return ctx.Hostile ? CoverSearch.Best(ctx.Pawn, threats, radius, extra, true, out _) : ExposureSearch.Best(ctx.Pawn, threats, radius, extra, true, exposure, why);
    }

    internal static bool HoldsRanged(Pawn pawn)
    {
        return pawn.equipment?.Primary?.def.IsRangedWeapon == true;
    }

    internal static Pawn ChargeTarget(Pawn pawn)
    {
        float own = MeleeCache.Value(pawn);
        Pawn best = null;
        float bestScore = float.MinValue;
        int bestDistance = int.MaxValue;
        float reachSquared = chargeReach * chargeReach;
        IReadOnlyList<Pawn> pawns = pawn.Map.mapPawns.AllPawnsSpawned;
        for (int k = 0; k < pawns.Count; k++)
        {
            Pawn other = pawns[k];
            int distance = other.Position.DistanceToSquared(pawn.Position);
            if (other == pawn || other.Dead || other.Downed || distance > reachSquared || !other.HostileTo(pawn))
            {
                continue;
            }
            float score = own / Mathf.Max(own + MeleeCache.Value(other), 1e-3f) * (HoldsRanged(other) ? rangedTargetFactor : 1f);
            if ((score > bestScore || score == bestScore && distance < bestDistance) && pawn.CanReach(other, PathEndMode.Touch, Danger.Deadly))
            {
                best = other;
                bestScore = score;
                bestDistance = distance;
            }
        }
        return best;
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
        if (track.Posture != PostureContract.Rescue || pawn.carryTracker?.CarriedThing is not Pawn { Downed: true } carried)
        {
            return null;
        }
        CombatState state = CombatState.For(pawn.Map);
        return CarryOn(pawn, carried, state.Ward(pawn).bed, state.CasualtyPoint(), false);
    }

    internal static Job Fetch(Pawn pawn, Pawn ward, Building_Bed bed, IntVec3 safePoint)
    {
        if (pawn.carryTracker?.CarriedThing == ward)
        {
            return CarryOn(pawn, ward, bed, safePoint, false);
        }
        if (!pawn.CanReserveAndReach(ward, PathEndMode.ClosestTouch, Danger.Deadly))
        {
            return null;
        }
        bed = Usable(pawn, bed, ward);
        Job job = bed != null ? JobMaker.MakeJob(JobDefOf.Rescue, ward, bed) : JobMaker.MakeJob(JobDefOf.CarryDownedPawnDrafted, ward);
        job.count = 1;
        return job;
    }

    private static Building_Bed Usable(Pawn rescuer, Building_Bed bed, Pawn ward)
    {
        return bed != null && bed.Spawned && bed.Map == rescuer.Map
            && rescuer.CanReserve(bed, bed.SleepingSlotsCount, 0)
            && RestUtility.CanUseBedNow(bed, ward, checkSocialProperness: false) ? bed : null;
    }

    private static Job CarryOn(Pawn pawn, Pawn carried, Building_Bed bed, IntVec3 safePoint, bool hostile)
    {
        bed = Usable(pawn, bed, carried);
        if (bed != null)
        {
            Job take = JobMaker.MakeJob(JobDefOf.Rescue, carried, bed);
            take.count = 1;
            return take;
        }
        IntVec3 safe = hostile ? safePoint : ReachableNear(pawn, safePoint);
        if (!safe.IsValid || safe == pawn.Position)
        {
            return null;
        }
        Job carry = JobMaker.MakeJob(MindsJobDefOf.Minds_Rescue, safe);
        carry.exitMapOnArrival = hostile;
        return carry;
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

    private static Verb VerbAgainst(Pawn pawn, Pawn target)
    {
        return target == null || pawn.WorkTagIsDisabled(WorkTags.Violent) ? null : pawn.TryGetAttackVerb(target, !pawn.IsColonist);
    }

    private static bool Attackable(Pawn pawn, Pawn target)
    {
        Verb verb = VerbAgainst(pawn, target);
        if (verb == null)
        {
            return false;
        }
        return verb.verbProps.IsMeleeAttack ? pawn.CanReach(target, PathEndMode.Touch, Danger.Deadly)
            : pawn.Position.InHorDistOf(target.Position, PostureObservation.WeakestRadius) && pawn.CanReach(target, PathEndMode.Touch, Danger.Deadly);
    }

    private static Pawn RangedFocus(PostureContext ctx, bool fromHere)
    {
        Pawn pawn = ctx.Pawn;
        return CombatState.For(pawn.Map).SharedFocus(pawn, target => VerbAgainst(pawn, target) is { } verb && !verb.verbProps.IsMeleeAttack
            && (fromHere ? verb.CanHitTarget(target) : Attackable(pawn, target)), null);
    }

    private static Job Hold(PostureContext ctx)
    {
        Pawn focus = ctx.Hostile ? null : ctx.ShootTarget ?? RangedFocus(ctx, true);
        if (focus == null)
        {
            return Stand(ctx, AttackVerb(ctx) != null);
        }
        ctx.Pawn.pather?.StopDead();
        Job attack = JobMaker.MakeJob(JobDefOf.AttackStatic, focus);
        attack.endIfCantShootTargetFromCurPos = true;
        return attack;
    }

    private static Job Advance(PostureContext ctx)
    {
        Pawn pawn = ctx.Pawn;
        Pawn focus = ctx.Hostile ? null : ctx.ShootTarget ?? RangedFocus(ctx, false);
        Pawn target = focus ?? ctx.NearestEnemy;
        Verb verb = focus != null ? VerbAgainst(pawn, focus) : AttackVerb(ctx);
        if (verb == null)
        {
            return Stand(ctx, false);
        }
        float distance = focus != null ? pawn.Position.DistanceTo(focus.Position) : ctx.NearestEnemyDist;
        float range = verb.EffectiveRange;
        if (!verb.verbProps.IsMeleeAttack && distance - 1f > ShootTuning.MeleeRange)
        {
            range = Mathf.Min(range, distance - 1f);
        }
        var request = new CastPositionRequest
        {
            caster = pawn,
            target = target,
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
        return JobMaker.MakeJob(JobDefOf.AttackMelee, ctx.ChargeTarget ?? ctx.NearestEnemy);
    }

    private static Job Fallback(PostureContext ctx)
    {
        Pawn pawn = ctx.Pawn;
        if (ctx.MoveCell.IsValid)
        {
            return JobMaker.MakeJob(MindsJobDefOf.Minds_Fallback, ctx.MoveCell);
        }
        if (ctx.NearestEnemy == null)
        {
            return Stand(ctx, false);
        }
        IntVec3 threat = ctx.NearestEnemy.Position;
        int current = pawn.Position.DistanceToSquared(threat);
        IntVec3 line = ctx.Hostile ? IntVec3.Invalid : ThreatResponse.PostOf(pawn)?.FallbackCell ?? IntVec3.Invalid;
        if (line.IsValid && line != pawn.Position && line.DistanceToSquared(threat) > current && pawn.CanReach(line, PathEndMode.OnCell, Danger.Deadly)
            && pawn.Map.pawnDestinationReservationManager.CanReserve(line, pawn))
        {
            PostureSeam.GymNote($"fallback line: {pawn} falls back from {pawn.Position} to the line at {line}");
            return JobMaker.MakeJob(MindsJobDefOf.Minds_Fallback, line);
        }
        IntVec3 cell = CoverCell(ctx, CoverThreats(ctx, threat), fallbackRadius, c => c.DistanceToSquared(threat) > current, "falls back");
        if (cell.IsValid && cell != pawn.Position)
        {
            return JobMaker.MakeJob(MindsJobDefOf.Minds_Fallback, cell);
        }
        return Stand(ctx, AttackVerb(ctx) != null);
    }

    private static IReadOnlyList<IntVec3> CoverThreats(PostureContext ctx, IntVec3 nearest)
    {
        return ctx.Hostile ? new[] { nearest } : CombatState.For(ctx.Pawn.Map).Shooters(ctx.Pawn, nearest);
    }

    internal static bool NeedsCare(Pawn pawn)
    {
        if (pawn.Faction != Faction.OfPlayer || !pawn.RaceProps.Humanlike || pawn.carryTracker?.CarriedThing is Pawn)
        {
            return false;
        }
        Pawn_HealthTracker health = pawn.health;
        return HealthUtility.TicksUntilDeathDueToBloodLoss(pawn) <= PostureContract.SelfCareBleedTicks
            || !pawn.kindDef.ignoresPainShock && health.hediffSet.PainTotal >= PostureContract.SelfCarePainShock * pawn.GetStatValue(StatDefOf.PainShockThreshold)
            || health.capacities.GetLevel(PawnCapacityDefOf.Consciousness) <= PostureContract.SelfCareConsciousness;
    }

    private static bool Wounded(Pawn pawn)
    {
        return NeedsCare(pawn) || pawn.Faction == Faction.OfPlayer && pawn.health.hediffSet.BleedRateTotal > 0f;
    }

    internal static Job Care(PostureContext ctx, out string where)
    {
        Pawn pawn = ctx.Pawn;
        float clear = PostureContract.TriageClearCells;
        Building_Bed bed = RestUtility.FindPatientBedFor(pawn);
        if (bed != null && CombatState.ThreatNear(pawn, bed.Position, clear))
        {
            bed = null;
        }
        Pawn doctor = bed?.Medical == true ? null : NearestDoctor(pawn, clear);
        IntVec3 cell = doctor != null ? ReachableNear(pawn, doctor.Position) : IntVec3.Invalid;
        if (bed != null && !cell.IsValid)
        {
            where = bed.def.defName;
            Job lay = JobMaker.MakeJob(JobDefOf.LayDown, bed);
            lay.checkOverrideOnExpire = true;
            return lay;
        }
        where = cell.IsValid ? "doctor " + doctor : "the safe point";
        cell = cell.IsValid ? cell : ReachableNear(pawn, ctx.SafePoint);
        if (!cell.IsValid || cell == pawn.Position)
        {
            return null;
        }
        Job job = JobMaker.MakeJob(MindsJobDefOf.Minds_Flee, cell);
        job.locomotionUrgency = LocomotionUrgency.Sprint;
        return job;
    }

    private static Pawn NearestDoctor(Pawn pawn, float clear)
    {
        Pawn nearest = null;
        foreach (Pawn other in pawn.Map.mapPawns.SpawnedPawnsInFaction(pawn.Faction))
        {
            if (other == pawn || !other.RaceProps.Humanlike || other.Downed || other.InMentalState || other.workSettings?.WorkIsActive(WorkTypeDefOf.Doctor) != true
                || !other.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation) || NeedsCare(other))
            {
                continue;
            }
            if ((nearest == null || other.Position.DistanceToSquared(pawn.Position) < nearest.Position.DistanceToSquared(pawn.Position))
                && !CombatState.ThreatNear(pawn, other.Position, clear))
            {
                nearest = other;
            }
        }
        return nearest;
    }

    private static Job Flee(PostureContext ctx)
    {
        Pawn pawn = ctx.Pawn;
        if (!ctx.Hostile && Wounded(pawn) && Chase(ctx, out _) == null)
        {
            return Care(ctx, out _) ?? Stand(ctx, false);
        }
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
        if (!ctx.Hostile && Wounded(pawn) && Chase(ctx, out _) == null && Care(ctx, out _) is { } care)
        {
            return care;
        }
        if (ctx.NearestEnemy != null)
        {
            Pawn animal = PostureSeam.Hunter(pawn, ctx.NearestEnemy) ?? ctx.NearestEnemy;
            Pawn prey = PostureSeam.Threatens(pawn, animal) ? PreyOf(animal) : null;
            Predicate<IntVec3> allowed = prey == null || prey == pawn ? null : OffPath(pawn.Position, animal, prey);
            IntVec3 cell = CoverCell(ctx, CoverThreats(ctx, ctx.NearestEnemy.Position), PostureObservation.CoverRadius, allowed, "takes cover");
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
        IntVec3 point = ctx.Hostile ? ctx.SafePoint : CombatState.For(pawn.Map).CasualtyPoint();
        if (pawn.carryTracker?.CarriedThing is Pawn { Downed: true } carried)
        {
            Building_Bed carryBed = ctx.Hostile ? null : CombatState.For(pawn.Map).Ward(pawn).bed;
            return CarryOn(pawn, carried, carryBed, point, ctx.Hostile) ?? Stand(ctx, false);
        }
        IntVec3 safe = ctx.Hostile ? point : ReachableNear(pawn, point);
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
            Building_Bed bed = ctx.Triaged ? ctx.WardBed : RestUtility.FindBedFor(ally, pawn, checkSocialProperness: false);
            bed = Usable(pawn, bed, ally);
            job = bed != null ? JobMaker.MakeJob(JobDefOf.Rescue, ally, bed) : JobMaker.MakeJob(JobDefOf.CarryDownedPawnDrafted, ally);
        }
        job.count = 1;
        return job;
    }

    private static Job Focus(PostureContext ctx)
    {
        Pawn pawn = ctx.Pawn;
        Pawn target = ctx.Hostile ? ctx.WeakestEnemy : CombatState.For(pawn.Map).SharedFocus(pawn, other => Attackable(pawn, other), ctx.WeakestEnemy);
        if (target == null)
        {
            return Advance(ctx);
        }
        Verb verb = VerbAgainst(pawn, target);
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

    private static Pawn Chase(PostureContext ctx, out Pawn animal)
    {
        Pawn pawn = ctx.Pawn;
        animal = PostureSeam.Hunter(pawn, ctx.NearestEnemy)
            ?? (PostureSeam.Threatens(pawn, ctx.NearestEnemy) ? ctx.NearestEnemy : null);
        return animal == null ? null : PreyOf(animal);
    }

    private static IntVec3 FleeCell(PostureContext ctx)
    {
        Pawn pawn = ctx.Pawn;
        Pawn prey = Chase(ctx, out Pawn animal);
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

    internal static IntVec3 ReachableNear(Pawn pawn, IntVec3 root)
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
