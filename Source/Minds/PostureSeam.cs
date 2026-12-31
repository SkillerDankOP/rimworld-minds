using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Colony;
using WaylithMinds.Colony.Tactics;
using WaylithMinds.Gym;

namespace WaylithMinds.Minds;

internal static class PostureSeam
{
    private static readonly Func<JobGiver_AIFightEnemy, Pawn, Job> fightJob =
        AccessTools.MethodDelegate<Func<JobGiver_AIFightEnemy, Pawn, Job>>(AccessTools.Method(typeof(JobGiver_AIFightEnemy), "TryGiveJob"));

    private static readonly Dictionary<int, (int progress, int releasedUntil)> control = new();

    internal static void Reset() => control.Clear();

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
            CombatState state = CombatState.For(pawn.Map);
            bool engaged = near || any && !DoctorCalled(pawn, state) && (state.WithinCombat(pawn, Find.TickManager.TicksGame) || pawn.Faction == Faction.OfPlayer && Rally.Called(pawn));
            return Held(pawn, engaged);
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

    private static bool DoctorCalled(Pawn pawn, CombatState state)
    {
        return pawn.Faction == Faction.OfPlayer && pawn.workSettings?.WorkIsActive(WorkTypeDefOf.Doctor) == true && state.PatientWaiting();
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
        return pawn.Faction != null && pawn.Faction == Faction.OfPlayer && !pawn.Drafted && !Ordered(pawn) && Engaged(pawn);
    }

    private static bool Ordered(Pawn pawn)
    {
        Job job = pawn.CurJob;
        bool planned = job != null && job.def == JobDefOf.TendPatient && job.workGiverDef == null && !job.draftedTend;
        return PawnUtility.PlayerForcedJobNowOrSoon(pawn) && !(planned && CombatState.ThreatNear(pawn, pawn.Position, PostureContract.DangerRadius));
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
            int? rule = Rule(pawn, ctx, state, track);
            string why = "rule";
            if (rule == null)
            {
                (action, why) = Resolve.Direct(pawn, ctx, track, PosturePolicies.Decide(ctx.Obs, pawn, Masks(pawn, ctx)));
            }
            else
            {
                action = rule.Value;
            }
            RaidOps.Decided(pawn, track.LastAction, action, why);
            if (action != track.LastAction)
            {
                track.ActionSince = track.LastDecisionTick;
            }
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

    private static int? Rule(Pawn pawn, PostureContext ctx, CombatState state, PawnTrack track)
    {
        if (ctx.Hostile)
        {
            return null;
        }
        bool caring = PostureActions.NeedsCare(pawn) && !Resolve.FightsOn(pawn);
        if (caring != track.Caring)
        {
            track.Caring = caring;
            if (caring && GymBoot.Active)
            {
                PostureActions.Care(ctx, out string where);
                GymNote($"self-care: {pawn} leaves for {where}, {HealthUtility.TicksUntilDeathDueToBloodLoss(pawn)} ticks to bleed out, attacker {state.AttackerKind(pawn)}");
            }
        }
        if (caring)
        {
            return PostureContract.Flee;
        }
        (Pawn ward, Building_Bed bed) = state.Ward(pawn);
        if (ward == null)
        {
            return null;
        }
        NoteWard(pawn, state, track, ward, bed, "posture");
        ctx.DownedAlly = ward;
        ctx.WardBed = bed;
        ctx.Triaged = true;
        return PostureContract.Rescue;
    }

    private static void NoteWard(Pawn pawn, CombatState state, PawnTrack track, Pawn ward, Building_Bed bed, string path)
    {
        if (track.Ward != ward)
        {
            track.Ward = ward;
            GymNote($"triage rescue: {pawn} takes {ward} under {path}, {HealthUtility.TicksUntilDeathDueToBloodLoss(ward)} ticks to bleed out, "
                + $"to {bed?.def.defName ?? "the casualty point"}, attacker {state.AttackerKind(ward)}");
        }
    }

    internal static Job Fetch(Pawn pawn)
    {
        if (pawn.Map == null || pawn.Faction != Faction.OfPlayer || !PosturePolicies.Active)
        {
            return null;
        }
        CombatState state = CombatState.For(pawn.Map);
        (Pawn ward, Building_Bed bed) = state.Ward(pawn);
        if (ward == null)
        {
            return null;
        }
        Job job = PostureActions.Fetch(pawn, ward, bed, state.CasualtyPoint());
        if (job != null)
        {
            NoteWard(pawn, state, state.Track(pawn), ward, bed, "vanilla");
        }
        return job;
    }

    private static bool[] Masks(Pawn pawn, PostureContext ctx)
    {
        bool[] bar = PredatorBar(pawn, ctx);
        if (ctx.Hostile)
        {
            return DefenceOps.FightOn ? FightOnBar(pawn, ctx.Obs, bar) : bar;
        }
        ctx.ChargeTarget = PostureActions.ChargeTarget(pawn);
        Pawn target = ctx.ChargeTarget ?? ctx.NearestEnemy;
        if (target != null && PostureActions.HoldsRanged(pawn) && MeleeCache.Value(target) > MeleeCache.Value(pawn))
        {
            bar = PosturePolicies.Bar(bar, PostureContract.Charge);
        }
        return PostBar(pawn, bar);
    }

    private static bool[] PostBar(Pawn pawn, bool[] bar)
    {
        ThreatAssignment post = ThreatResponse.PostOf(pawn);
        if (post == null || !pawn.Position.InHorDistOf(post.Cell, DefenceContract.Get.PostHoldCells))
        {
            return bar;
        }
        PawnTrack track = CombatState.For(pawn.Map).Track(pawn);
        if (track.PostNoted != post.Cell)
        {
            track.PostNoted = post.Cell;
            GymNote($"post held: {pawn} on its post at {post.Cell}, fallback line {post.FallbackCell}");
        }
        return PosturePolicies.Bar(PosturePolicies.Bar(bar, PostureContract.Advance), PostureContract.Charge);
    }

    private static bool[] FightOnBar(Pawn pawn, float[] o, bool[] bar)
    {
        DefenceContract c = DefenceContract.Get;
        if (o[c.FleeHp] <= c.FleeHpAtOrBelow || o[c.FleeAlliesLost] >= c.FleeAlliesLostAtOrAbove)
        {
            return bar;
        }
        PawnTrack track = CombatState.For(pawn.Map).Track(pawn);
        if (!track.FleeMasked)
        {
            track.FleeMasked = true;
            GymNote($"flee masked: {pawn} fights on at hp {o[c.FleeHp]:0.00}, allies lost {o[c.FleeAlliesLost]:0.00}");
        }
        return PosturePolicies.Bar(bar, c.FleeAction);
    }

    internal static void GymNote(string text)
    {
        if (GymBoot.Active)
        {
            Log.Message($"{MindsMod.Tag} {text}");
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

    private static bool[] PredatorBar(Pawn pawn, PostureContext ctx)
    {
        if (pawn.Faction != Faction.OfPlayer || !PlannerWeights.Ready)
        {
            return null;
        }
        Pawn hunter = Hunter(pawn, ctx.NearestEnemy);
        if (hunter != null)
        {
            bool inReach = hunter.Position.AdjacentTo8WayOrInside(pawn.Position);
            bool escapable = inReach && pawn.GetStatValue(StatDefOf.MoveSpeed) > hunter.GetStatValue(StatDefOf.MoveSpeed) && PostureActions.Refuge(pawn, hunter).IsValid;
            return PosturePolicies.PredatorBar(hunter.InAggroMentalState, true, inReach, escapable, ctx.DownedAlly != null, PostureActions.HoldsRanged(pawn));
        }
        Pawn animal = ctx.NearestEnemy;
        if (animal?.RaceProps?.Animal != true || ThreatResponse.Owns(animal))
        {
            return null;
        }
        if (!Unbeatable(pawn, animal))
        {
            return PosturePolicies.Engaged(ctx.DownedAlly != null);
        }
        Pawn prey = PostureActions.PreyOf(animal);
        bool caught = prey != null && prey.Faction == Faction.OfPlayer && animal.Position.AdjacentTo8WayOrInside(prey.Position);
        return PosturePolicies.PredatorBar(animal.InAggroMentalState || caught, false, false, false, ctx.DownedAlly != null, PostureActions.HoldsRanged(pawn));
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
                Retarget(pawn, ctx, action);
                return;
            }
            Job job = null;
            if (!colonist && track.FightGiver != null && FightsVanilla(pawn, ctx, action))
            {
                job = VanillaFightJob(track.FightGiver, pawn);
            }
            job = job == null ? PostureActions.Make(ctx, action) : PostureActions.Persist(job);
            if (!colonist && StandsIdle(job, action))
            {
                state.ClearPosture(pawn);
                pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
                return;
            }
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

    internal static bool FightsVanilla(Pawn pawn, PostureContext ctx, int action)
    {
        return action == PostureContract.Hold || action == PostureContract.Advance && Resolve.InReach(pawn, ctx.NearestEnemy);
    }

    private static void Retarget(Pawn pawn, PostureContext ctx, int action)
    {
        Pawn target = action == PostureContract.Hold ? ctx.ShootTarget : action == PostureContract.Charge ? ctx.ChargeTarget : null;
        if (ctx.Hostile || (target == null || pawn.CurJob.targetA.Thing == target) && !ctx.MoveCell.IsValid)
        {
            return;
        }
        if (pawn.CurJobDef == JobDefOf.AttackStatic)
        {
            pawn.CurJob.targetA = target;
            return;
        }
        Job job = PostureActions.Make(ctx, action);
        CombatState.For(pawn.Map).SetPosture(pawn, job, action);
        pawn.jobs.StartJob(job, JobCondition.InterruptForced, cancelBusyStances: false);
    }

    internal static bool StandsIdle(Job job, int action)
    {
        return action == PostureContract.Advance && (job.def == JobDefOf.Wait_Combat || job.def == JobDefOf.Wait);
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
