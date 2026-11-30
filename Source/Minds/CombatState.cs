using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace WaylithMinds.Minds;

internal sealed class PawnTrack
{
    internal int LastDamageTick = -1;
    internal int LastAction = -1;
    internal int FirstEnemySeenTick = -1;
    internal int LastEnemySeenTick = -1;
    internal int LastDecisionTick = -1;
    internal int Posture = -1;
    internal Job PostureJob;
    internal int PostureJobId = -1;
    internal JobGiver_AIFightEnemy FightGiver;
    internal int SuppressedJobId = -1;
    internal float Dealt;
    internal float Taken;
    internal float DealtMark;
    internal float TakenMark;
    internal float SideTakenMark;
}

public class CombatState : MapComponent
{
    private static readonly Dictionary<Pawn, (float before, int depth, int tick)> healthBefore = new();

    private readonly Dictionary<Pawn, PawnTrack> tracks = new();
    private readonly Dictionary<Faction, float> sideTaken = new();
    private readonly List<Pawn> playerGroup = new();
    private readonly List<Pawn> hostileGroup = new();
    private readonly List<Pawn> posturePawns = new();
    private readonly List<Pawn> suppressedPawns = new();
    private readonly Dictionary<Lord, HashSet<Pawn>> lordRosters = new();
    private readonly Dictionary<Pawn, List<Thing>> targeters = new();
    private readonly List<Building_Turret> turrets = new();
    private int targetScanTick = -1;
    private int lastCombatTick = -1;
    private int lastDamageTick = -1;
    private IntVec3 playerSafePoint = IntVec3.Invalid;
    private int safePointTick = -1;

    public CombatState(Map map) : base(map)
    {
    }

    internal static int CombatTimeout => PostureContract.CombatTimeout;

    internal List<Pawn> PlayerGroup => playerGroup;

    internal List<Pawn> HostileGroup => hostileGroup;

    internal static CombatState For(Map map)
    {
        return map.GetComponent<CombatState>();
    }

    internal PawnTrack Track(Pawn pawn)
    {
        if (!tracks.TryGetValue(pawn, out PawnTrack track))
        {
            track = new PawnTrack { SideTakenMark = SideTaken(pawn.Faction) };
            tracks[pawn] = track;
        }
        return track;
    }

    internal void Begin(IEnumerable<Pawn> players, IEnumerable<Pawn> hostiles)
    {
        playerGroup.Clear();
        playerGroup.AddRange(players);
        hostileGroup.Clear();
        hostileGroup.AddRange(hostiles);
        lastCombatTick = Find.TickManager.TicksGame;
        playerSafePoint = IntVec3.Invalid;
        foreach (Pawn gone in tracks.Keys.Where(p => p.Discarded).ToList())
        {
            tracks.Remove(gone);
        }
        posturePawns.RemoveAll(p => p.Discarded);
        suppressedPawns.RemoveAll(p => p.Discarded);
        foreach (Lord gone in lordRosters.Keys.Where(l => !map.lordManager.lords.Contains(l)).ToList())
        {
            lordRosters.Remove(gone);
        }
    }

    public override void MapComponentTick()
    {
        if (posturePawns.Count == 0 && suppressedPawns.Count == 0)
        {
            return;
        }
        int now = Find.TickManager.TicksGame;
        ResumeAfterSuppression(now);
        for (int i = posturePawns.Count - 1; i >= 0; i--)
        {
            if (i >= posturePawns.Count)
            {
                continue;
            }
            Pawn pawn = posturePawns[i];
            PawnTrack track = Track(pawn);
            if (!PosturePolicies.Active || !IsPostureJob(pawn, track))
            {
                ClearPosture(pawn);
                continue;
            }
            if (now - track.LastDecisionTick >= PostureContract.DecisionInterval && !CeBridge.Suppressed(pawn))
            {
                PostureSeam.Redecide(pawn, track);
            }
        }
    }

    internal void HoldWhileSuppressed(Pawn pawn, Job job)
    {
        Track(pawn).SuppressedJobId = job?.loadID ?? -1;
        if (!suppressedPawns.Contains(pawn))
        {
            suppressedPawns.Add(pawn);
        }
    }

    private void ResumeAfterSuppression(int now)
    {
        for (int i = suppressedPawns.Count - 1; i >= 0; i--)
        {
            Pawn pawn = suppressedPawns[i];
            PawnTrack track = Track(pawn);
            bool colonist = pawn.Faction == Faction.OfPlayer;
            bool held = colonist ? !IsPostureJob(pawn, track) : pawn.CurJob != null && pawn.CurJob.loadID == track.SuppressedJobId;
            if (!PosturePolicies.Active || !pawn.Spawned || !held)
            {
                suppressedPawns.RemoveAt(i);
                continue;
            }
            if (CeBridge.Suppressed(pawn) || now - track.LastDecisionTick < PostureContract.DecisionInterval)
            {
                continue;
            }
            suppressedPawns.RemoveAt(i);
            if (!colonist || PostureSeam.ColonistQualifies(pawn))
            {
                pawn.jobs.CheckForJobOverride();
            }
        }
    }

    internal bool HasPostureJob(Pawn pawn)
    {
        return tracks.TryGetValue(pawn, out PawnTrack track) && IsPostureJob(pawn, track);
    }

    internal bool HasFreshPostureJob(Pawn pawn)
    {
        if (!HasPostureJob(pawn))
        {
            return false;
        }
        Job job = pawn.CurJob;
        return job.expiryInterval <= 0 || Find.TickManager.TicksGame < job.startTick + job.expiryInterval;
    }

    internal int CurrentPosture(Pawn pawn)
    {
        return tracks.TryGetValue(pawn, out PawnTrack track) && IsPostureJob(pawn, track) ? track.Posture : -1;
    }

    internal void SetPosture(Pawn pawn, Job job, int action)
    {
        PawnTrack track = Track(pawn);
        track.Posture = action;
        track.PostureJob = job;
        track.PostureJobId = job.loadID;
        if (!posturePawns.Contains(pawn))
        {
            posturePawns.Add(pawn);
        }
    }

    internal void ClearPosture(Pawn pawn)
    {
        if (tracks.TryGetValue(pawn, out PawnTrack track))
        {
            track.Posture = -1;
            track.PostureJob = null;
            track.PostureJobId = -1;
        }
        posturePawns.Remove(pawn);
    }

    private static bool IsPostureJob(Pawn pawn, PawnTrack track)
    {
        Job job = pawn.CurJob;
        return track.PostureJob != null && job == track.PostureJob && job.loadID == track.PostureJobId;
    }

    internal void NoteEnemyNear(Pawn pawn, int now)
    {
        PawnTrack track = Track(pawn);
        if (track.FirstEnemySeenTick < 0 || now - track.LastEnemySeenTick > CombatTimeout)
        {
            track.FirstEnemySeenTick = now;
        }
        track.LastEnemySeenTick = now;
        if (lastCombatTick < 0 || now - lastCombatTick > CombatTimeout)
        {
            BeginFromMap();
        }
        lastCombatTick = now;
    }

    internal bool WithinCombat(Pawn pawn, int now)
    {
        return tracks.TryGetValue(pawn, out PawnTrack track) && track.LastEnemySeenTick >= 0 && now - track.LastEnemySeenTick <= CombatTimeout;
    }

    internal int LastDamageTick => lastDamageTick;

    internal int TicksInCombat(Pawn pawn, int now)
    {
        if (!tracks.TryGetValue(pawn, out PawnTrack track) || track.FirstEnemySeenTick < 0 || now - track.LastEnemySeenTick > CombatTimeout)
        {
            return 0;
        }
        return now - track.FirstEnemySeenTick;
    }

    internal List<Building_Turret> ActiveTurrets(int now)
    {
        ScanTargets(now);
        return turrets;
    }

    internal bool Targeted(Pawn pawn, int now)
    {
        ScanTargets(now);
        if (!targeters.TryGetValue(pawn, out List<Thing> by))
        {
            return false;
        }
        foreach (Thing attacker in by)
        {
            if (attacker.HostileTo(pawn))
            {
                return true;
            }
        }
        return false;
    }

    private void ScanTargets(int now)
    {
        if (targetScanTick == now)
        {
            return;
        }
        targetScanTick = now;
        targeters.Clear();
        turrets.Clear();
        IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
        for (int k = 0; k < pawns.Count; k++)
        {
            Pawn attacker = pawns[k];
            if (attacker.Dead || attacker.Downed)
            {
                continue;
            }
            NoteTarget(attacker, attacker.TargetCurrentlyAimingAt.Thing);
            NoteTarget(attacker, attacker.mindState?.enemyTarget);
            Job job = attacker.CurJob;
            if (job != null && (job.def == JobDefOf.AttackMelee || job.def == JobDefOf.AttackStatic))
            {
                NoteTarget(attacker, job.targetA.Thing);
            }
        }
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.AttackTarget))
        {
            if (thing is Building_Turret turret && turret.Spawned && !turret.ThreatDisabled(null))
            {
                turrets.Add(turret);
                NoteTarget(turret, turret.CurrentTarget.Thing);
            }
        }
    }

    private void NoteTarget(Thing attacker, Thing target)
    {
        if (target is not Pawn victim || victim == attacker || victim.Dead || !victim.Spawned)
        {
            return;
        }
        if (!targeters.TryGetValue(victim, out List<Thing> by))
        {
            by = new List<Thing>(2);
            targeters[victim] = by;
        }
        if (!by.Contains(attacker))
        {
            by.Add(attacker);
        }
    }

    internal bool DamagedWithin(Pawn pawn, int now, float window)
    {
        return tracks.TryGetValue(pawn, out PawnTrack track) && track.LastDamageTick >= 0 && now - track.LastDamageTick <= window;
    }

    internal (float dealt, float taken, float ally) TakeSinceDecision(Pawn pawn)
    {
        PawnTrack track = Track(pawn);
        float dealt = track.Dealt - track.DealtMark;
        float taken = track.Taken - track.TakenMark;
        float side = SideTaken(pawn.Faction);
        float ally = Mathf.Max(0f, side - track.SideTakenMark - taken);
        track.DealtMark = track.Dealt;
        track.TakenMark = track.Taken;
        track.SideTakenMark = side;
        return (dealt, taken, ally);
    }

    internal static (float lost, float alive) GroupStatus(ICollection<Pawn> group, int start)
    {
        if (group == null || start <= 0)
        {
            return (0f, 1f);
        }
        int lost = 0;
        int dead = 0;
        foreach (Pawn pawn in group)
        {
            lost += pawn.Dead || pawn.Downed ? 1 : 0;
            dead += pawn.Dead ? 1 : 0;
        }
        return ((float)lost / start, (float)(start - dead) / start);
    }

    internal (float lost, float alive) LordStatus(Lord lord)
    {
        if (!lordRosters.TryGetValue(lord, out HashSet<Pawn> roster))
        {
            roster = new HashSet<Pawn>();
            lordRosters[lord] = roster;
        }
        roster.UnionWith(lord.ownedPawns);
        int start = Mathf.Max(lord.numPawnsEverGained, roster.Count);
        (float lost, float alive) = GroupStatus(roster, start);
        return (Mathf.Max(lost, (float)lord.numPawnsLostViolently / start), alive);
    }

    internal IntVec3 PlayerSafePoint()
    {
        int now = Find.TickManager.TicksGame;
        if (!playerSafePoint.IsValid || now - safePointTick >= GenTicks.TickRareInterval)
        {
            playerSafePoint = ComputePlayerSafePoint();
            safePointTick = now;
        }
        return playerSafePoint;
    }

    internal static void BeforeDamage(Pawn victim)
    {
        int now = Find.TickManager.TicksGame;
        int depth = OpenDepth(victim);
        healthBefore[victim] = depth > 0
            ? (healthBefore[victim].before, depth + 1, now)
            : (victim.health.summaryHealth.SummaryHealthPercent, 1, now);
    }

    internal static int OpenDepth(Pawn victim)
    {
        return healthBefore.TryGetValue(victim, out (float before, int depth, int tick) open) && open.tick == Find.TickManager.TicksGame ? open.depth : 0;
    }

    internal static void DamageApplied(Pawn victim, DamageInfo dinfo)
    {
        if (healthBefore.TryGetValue(victim, out (float before, int depth, int tick) open))
        {
            Flush(victim, dinfo, open, open.depth);
        }
    }

    internal static void DamageDone(Pawn victim)
    {
        if (!healthBefore.TryGetValue(victim, out (float before, int depth, int tick) open))
        {
            return;
        }
        if (open.depth > 1)
        {
            healthBefore[victim] = (open.before, open.depth - 1, open.tick);
            return;
        }
        healthBefore.Remove(victim);
    }

    internal static void DamageUnwound(Pawn victim, DamageInfo dinfo, int depth)
    {
        if (healthBefore.TryGetValue(victim, out (float before, int depth, int tick) open) && open.depth > depth)
        {
            Flush(victim, dinfo, open, depth);
        }
    }

    private static void Flush(Pawn victim, DamageInfo dinfo, (float before, int depth, int tick) open, int depth)
    {
        float health = victim.health.summaryHealth.SummaryHealthPercent;
        if (depth > 0)
        {
            healthBefore[victim] = (health, depth, open.tick);
        }
        else
        {
            healthBefore.Remove(victim);
        }
        Map map = victim.MapHeld;
        if (map != null)
        {
            For(map)?.Record(victim, dinfo.Instigator as Pawn, open.before - health);
        }
    }

    private void Record(Pawn victim, Pawn instigator, float drop)
    {
        int now = Find.TickManager.TicksGame;
        PawnTrack track = Track(victim);
        track.LastDamageTick = now;
        lastDamageTick = now;
        if (drop <= 0f)
        {
            return;
        }
        track.Taken += drop;
        if (victim.Faction != null)
        {
            sideTaken[victim.Faction] = SideTaken(victim.Faction) + drop;
        }
        if (instigator != null && instigator != victim && instigator.HostileTo(victim))
        {
            Track(instigator).Dealt += drop;
        }
    }

    private float SideTaken(Faction faction)
    {
        return faction != null && sideTaken.TryGetValue(faction, out float total) ? total : 0f;
    }

    private void BeginFromMap()
    {
        var players = new List<Pawn>();
        var hostiles = new List<Pawn>();
        foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
        {
            if (pawn.Dead || pawn.Downed)
            {
                continue;
            }
            if (pawn.Faction == Faction.OfPlayer && pawn.RaceProps.Humanlike)
            {
                players.Add(pawn);
            }
            else if (Faction.OfPlayer != null && pawn.HostileTo(Faction.OfPlayer))
            {
                hostiles.Add(pawn);
            }
        }
        Begin(players, hostiles);
    }

    private IntVec3 ComputePlayerSafePoint()
    {
        Area_Home home = map.areaManager?.Home;
        if (home != null && home.TrueCount > 0)
        {
            return Centroid(home.ActiveCells);
        }
        var beds = new List<IntVec3>();
        foreach (Building building in map.listerBuildings.allBuildingsColonist)
        {
            if (building is Building_Bed bed && !bed.ForPrisoners && bed.def.building.bed_humanlike && bed.OwnersForReading.Any(owner => owner.IsColonist))
            {
                beds.Add(bed.Position);
            }
        }
        return beds.Count > 0 ? Centroid(beds) : map.Center;
    }

    private static IntVec3 Centroid(IEnumerable<IntVec3> cells)
    {
        long x = 0;
        long z = 0;
        int n = 0;
        foreach (IntVec3 cell in cells)
        {
            x += cell.x;
            z += cell.z;
            n++;
        }
        return new IntVec3((int)(x / n), 0, (int)(z / n));
    }
}

[HarmonyPatch(typeof(Pawn_HealthTracker), nameof(Pawn_HealthTracker.PreApplyDamage))]
internal static class CombatDamageBeforePatch
{
    private static void Prefix(Pawn ___pawn)
    {
        CombatState.BeforeDamage(___pawn);
    }

    private static void Postfix(Pawn ___pawn, bool absorbed)
    {
        if (absorbed)
        {
            CombatState.DamageDone(___pawn);
        }
    }
}

[HarmonyPatch(typeof(Pawn_HealthTracker), nameof(Pawn_HealthTracker.PostApplyDamage))]
internal static class CombatDamageAfterPatch
{
    private static void Prefix(Pawn ___pawn, DamageInfo dinfo)
    {
        CombatState.DamageApplied(___pawn, dinfo);
    }

    private static void Postfix(Pawn ___pawn)
    {
        CombatState.DamageDone(___pawn);
    }
}

[HarmonyPatch(typeof(Thing), nameof(Thing.TakeDamage))]
internal static class CombatDamageUnwindPatch
{
    private static void Prefix(Thing __instance, out int __state)
    {
        __state = __instance is Pawn pawn ? CombatState.OpenDepth(pawn) : 0;
    }

    private static void Finalizer(Thing __instance, DamageInfo dinfo, Exception __exception, int __state)
    {
        if (__exception != null && __instance is Pawn pawn)
        {
            CombatState.DamageUnwound(pawn, dinfo, __state);
        }
    }
}
