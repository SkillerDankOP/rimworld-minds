using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using WaylithMinds.Colony;
using WaylithMinds.Colony.Tactics;

namespace WaylithMinds.Minds;

internal sealed class PawnTrack
{
    internal int LastDamageTick = -1;
    internal IntVec3 PostNoted = IntVec3.Invalid;
    internal int LastAction = -1;
    internal int ActionSince = -1;
    internal Pawn HoldTarget;
    internal string HoldOrder;
    internal int FirstEnemySeenTick = -1;
    internal int LastEnemySeenTick = -1;
    internal int LastDecisionTick = -1;
    internal int Posture = -1;
    internal Job PostureJob;
    internal int PostureJobId = -1;
    internal JobGiver_AIFightEnemy FightGiver;
    internal int SuppressedJobId = -1;
    internal Pawn Ward;
    internal bool Caring;
    internal Pawn LastAttacker;
    internal bool FleeMasked;
    internal float Dealt;
    internal float Taken;
    internal float DealtMark;
    internal float TakenMark;
    internal float SideTakenMark;
}

public class CombatLoadComponent : GameComponent
{
    public CombatLoadComponent(Game game)
    {
    }

    public override void StartedNewGame() => CombatState.Reset();

    public override void LoadedGame() => CombatState.Reset();
}

public class CombatState : MapComponent
{
    private static readonly Dictionary<Pawn, (float before, int depth, int tick)> healthBefore = new();

    internal static void Reset()
    {
        healthBefore.Clear();
        PostureSeam.Reset();
    }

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
    private readonly Dictionary<Pawn, (Pawn ward, Building_Bed bed)> wards = new();
    private int triageTick = -1;
    private int patientTick = -1;
    private bool patientWaiting;
    private readonly Dictionary<Faction, FocusEntry> focus = new();
    private readonly List<Pawn> downedColonists = new();
    private int downedTick = -1;
    private readonly Dictionary<Pawn, float> hostileWatch = new();
    private readonly Dictionary<Pawn, Pawn> tenders = new();
    private readonly Dictionary<Pawn, Pawn> carriedBy = new();
    private IntVec3 casualtyPoint = IntVec3.Invalid;
    private int casualtyTick = -1;

    private sealed class FocusEntry
    {
        internal Pawn Target;
        internal int Used;
        internal readonly HashSet<int> Users = new();
    }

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
        int now = Find.TickManager.TicksGame;
        Gym.RaidOps.Tick(map, now);
        if (PosturePolicies.Active && now % PostureContract.DecisionInterval == 0)
        {
            TendCasualties(now);
            KickRescuers(now);
            if (Gym.GymBoot.Active)
            {
                WatchHostiles();
            }
        }
        if (posturePawns.Count == 0 && suppressedPawns.Count == 0)
        {
            return;
        }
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

    internal List<IntVec3> Shooters(Pawn pawn, IntVec3 fallback)
    {
        ScanTargets(Find.TickManager.TicksGame);
        var cells = new List<IntVec3>();
        if (targeters.TryGetValue(pawn, out List<Thing> by))
        {
            foreach (Thing attacker in by)
            {
                bool ranged = attacker is Building_Turret || attacker is Pawn shooter && shooter.CurrentEffectiveVerb is { } verb && !verb.verbProps.IsMeleeAttack;
                if (ranged && attacker.Spawned && attacker.HostileTo(pawn))
                {
                    cells.Add(attacker.Position);
                }
            }
        }
        if (cells.Count == 0 && fallback.IsValid)
        {
            cells.Add(fallback);
        }
        return cells;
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

    internal (Pawn ward, Building_Bed bed) Ward(Pawn rescuer)
    {
        int now = Find.TickManager.TicksGame;
        if (triageTick < 0 || now < triageTick || now - triageTick >= PostureContract.DecisionInterval)
        {
            triageTick = now;
            Triage();
        }
        if (!wards.TryGetValue(rescuer, out (Pawn ward, Building_Bed bed) entry))
        {
            return (null, null);
        }
        bool live = rescuer.carryTracker?.CarriedThing == entry.ward || entry.ward.Spawned && HealthAIUtility.WantsToBeRescued(entry.ward);
        return live && entry.ward.Downed ? entry : (null, null);
    }

    internal Pawn SharedFocus(Pawn pawn, Predicate<Pawn> attackable, Pawn own)
    {
        Faction side = pawn.Faction;
        if (side == null)
        {
            return own;
        }
        int now = Find.TickManager.TicksGame;
        bool held = focus.TryGetValue(side, out FocusEntry entry) && entry.Target.Spawned && !entry.Target.Dead && !entry.Target.Downed
            && entry.Target.HostileTo(side) && now - entry.Used <= PostureContract.PostureJobExpiry;
        if (held && attackable(entry.Target))
        {
            entry.Used = now;
            if (entry.Users.Add(pawn.thingIDNumber) && entry.Users.Count == 2)
            {
                PostureSeam.GymNote($"focus shared: {pawn} joins {entry.Target} for {side.Name}");
            }
            return entry.Target;
        }
        if (!held && own != null)
        {
            entry = new FocusEntry { Target = own, Used = now };
            entry.Users.Add(pawn.thingIDNumber);
            focus[side] = entry;
        }
        return own;
    }

    internal List<Pawn> DownedColonists()
    {
        int now = Find.TickManager.TicksGame;
        if (downedTick != now)
        {
            downedTick = now;
            downedColonists.Clear();
            downedColonists.AddRange(map.mapPawns.FreeColonistsSpawned.Where(p => p.Downed));
        }
        return downedColonists;
    }

    internal Pawn FocusOf(Faction side)
    {
        return side != null && focus.TryGetValue(side, out FocusEntry entry) && entry.Target.Spawned && !entry.Target.Dead && !entry.Target.Downed
            && Find.TickManager.TicksGame - entry.Used <= PostureContract.PostureJobExpiry ? entry.Target : null;
    }

    internal void PressFocus(Faction side, Pawn target)
    {
        if (side == null || target == null || FocusOf(side) == target)
        {
            return;
        }
        focus[side] = new FocusEntry { Target = target, Used = Find.TickManager.TicksGame };
    }

    internal bool PatientWaiting()
    {
        int now = Find.TickManager.TicksGame;
        if (patientTick != now)
        {
            patientTick = now;
            patientWaiting = Faction.OfPlayer != null && map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer)
                .Any(p => p.RaceProps.Humanlike && (HealthAIUtility.WantsToBeRescued(p) || p.InBed() && HealthAIUtility.ShouldBeTendedNowByPlayer(p)));
        }
        return patientWaiting;
    }

    internal static bool ThreatNear(Pawn searcher, IntVec3 cell, float radius)
    {
        List<IAttackTarget> targets = searcher.Map.attackTargetsCache.GetPotentialTargetsFor(searcher);
        for (int i = 0; i < targets.Count; i++)
        {
            if (!targets[i].ThreatDisabled(searcher) && targets[i].Thing.Position.InHorDistOf(cell, radius))
            {
                return true;
            }
        }
        IReadOnlyList<Pawn> pawns = searcher.Map.mapPawns.AllPawnsSpawned;
        for (int k = 0; k < pawns.Count; k++)
        {
            Pawn animal = pawns[k];
            if (animal.RaceProps.Animal && !animal.Downed && !animal.Dead && animal.Position.InHorDistOf(cell, radius) && animal.HostileTo(searcher))
            {
                return true;
            }
        }
        return false;
    }

    private bool ManhunterOnPath(Pawn searcher, IntVec3 from, IntVec3 to, float radius)
    {
        IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
        float dx = to.x - from.x;
        float dz = to.z - from.z;
        float length = dx * dx + dz * dz;
        for (int k = 0; k < pawns.Count; k++)
        {
            Pawn animal = pawns[k];
            if (!animal.RaceProps.Animal || animal.Downed || animal.Dead || !animal.InAggroMentalState || !animal.HostileTo(searcher))
            {
                continue;
            }
            float t = length <= 0f ? 0f : Mathf.Clamp01(((animal.Position.x - from.x) * dx + (animal.Position.z - from.z) * dz) / length);
            float ex = from.x + t * dx - animal.Position.x;
            float ez = from.z + t * dz - animal.Position.z;
            if (ex * ex + ez * ez <= radius * radius)
            {
                return true;
            }
        }
        return false;
    }

    private void Triage()
    {
        wards.Clear();
        Faction player = Faction.OfPlayer;
        if (player == null)
        {
            return;
        }
        float clear = PostureContract.TriageClearCells;
        IntVec3 safe = CasualtyPoint();
        var downed = new List<(Pawn pawn, int ticks)>();
        var free = new List<Pawn>();
        var taken = new HashSet<Pawn>();
        int fighters = 0;
        bool contact = false;
        foreach (Pawn pawn in map.mapPawns.SpawnedPawnsInFaction(player).ToList())
        {
            if (!pawn.RaceProps.Humanlike || pawn.Dead)
            {
                continue;
            }
            if (pawn.Downed)
            {
                if (HealthAIUtility.WantsToBeRescued(pawn))
                {
                    downed.Add((pawn, HealthUtility.TicksUntilDeathDueToBloodLoss(pawn)));
                }
                continue;
            }
            contact = contact || GenAI.EnemyIsNear(pawn, PostureContract.DangerRadius);
            Pawn carried = pawn.carryTracker?.CarriedThing as Pawn;
            Pawn target = PostureActions.IsRescueJob(pawn.CurJob) ? carried ?? pawn.CurJob.targetA.Thing as Pawn : null;
            if (target is { Downed: true })
            {
                wards[pawn] = (target, BedFor(target, pawn, clear));
                taken.Add(target);
                if (carried == target)
                {
                    carriedBy[target] = pawn;
                }
                continue;
            }
            fighters += Fights(pawn) ? 1 : 0;
            if (pawn.CurJobDef == JobDefOf.TendPatient && pawn.CurJob.targetA.Thing is Pawn { Downed: true } patient)
            {
                taken.Add(patient);
                continue;
            }
            if (carried == null && !pawn.InMentalState && !PostureActions.NeedsCare(pawn) && pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation)
                && pawn.health.capacities.CapableOf(PawnCapacityDefOf.Moving))
            {
                free.Add(pawn);
            }
        }
        foreach ((Pawn ward, int _) in downed.OrderBy(d => d.ticks).ThenBy(d => d.pawn.thingIDNumber))
        {
            if (taken.Contains(ward) || ThreatNear(ward, ward.Position, clear))
            {
                continue;
            }
            foreach (Pawn rescuer in free.Where(p => !wards.ContainsKey(p)).OrderBy(p => p.Position.DistanceToSquared(ward.Position)).ToList())
            {
                bool fights = Fights(rescuer);
                if (contact && fights && fighters <= 1 || ward.IsForbidden(rescuer) || ThreatNear(rescuer, rescuer.Position, clear)
                    || !Steerable(rescuer) || !rescuer.CanReserveAndReach(ward, PathEndMode.ClosestTouch, Danger.Deadly))
                {
                    continue;
                }
                Building_Bed bed = BedFor(ward, rescuer, clear);
                if (bed == null && (ward.Position.InHorDistOf(safe, PostureObservation.SafeRadius) || ThreatNear(rescuer, safe, clear)))
                {
                    continue;
                }
                if (ManhunterOnPath(rescuer, rescuer.Position, ward.Position, clear) || ManhunterOnPath(rescuer, ward.Position, bed?.Position ?? safe, clear))
                {
                    continue;
                }
                wards[rescuer] = (ward, bed);
                fighters -= fights ? 1 : 0;
                break;
            }
        }
    }

    private static bool Steerable(Pawn pawn)
    {
        return PostureSeam.ColonistQualifies(pawn) || pawn.jobs != null && !pawn.Drafted && !PawnUtility.PlayerForcedJobNowOrSoon(pawn)
            && !ThreatResponse.Holds(pawn) && !Wildlife.Responding(pawn);
    }

    private void KickRescuers(int now)
    {
        if (Faction.OfPlayer == null || !map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer).Any(HealthAIUtility.WantsToBeRescued))
        {
            return;
        }
        triageTick = now;
        Triage();
        foreach ((Pawn rescuer, (Pawn ward, Building_Bed _)) in wards.ToList())
        {
            if (rescuer.Spawned && !PostureActions.IsRescueJob(rescuer.CurJob) && rescuer.carryTracker?.CarriedThing != ward && !PostureSeam.ColonistQualifies(rescuer))
            {
                rescuer.jobs.CheckForJobOverride();
            }
        }
    }

    private void TendCasualties(int now)
    {
        Faction player = Faction.OfPlayer;
        ColonyMindComponent colony = ColonyMindComponent.For(map);
        foreach (Pawn gone in tenders.Keys.Concat(carriedBy.Keys).Where(p => p.Dead || !p.Downed || !p.SpawnedOrAnyParentSpawned).ToList())
        {
            tenders.Remove(gone);
            carriedBy.Remove(gone);
        }
        if (player == null || colony == null)
        {
            return;
        }
        DefenceContract c = DefenceContract.Get;
        float clear = PostureContract.TriageClearCells;
        List<Pawn> colonists = map.mapPawns.SpawnedPawnsInFaction(player).Where(p => p.RaceProps.Humanlike && !p.Dead).ToList();
        IntVec3 point = IntVec3.Invalid;
        foreach (Pawn patient in colonists.Where(p => p.Downed && !p.InBed() && HealthAIUtility.ShouldBeTendedNowByPlayer(p))
            .OrderBy(p => HealthUtility.TicksUntilDeathDueToBloodLoss(p)).ThenBy(p => p.thingIDNumber).ToList())
        {
            if (tenders.TryGetValue(patient, out Pawn running) && Tending(running, patient) || colonists.Any(p => p.carryTracker?.CarriedThing == patient)
                || wards.Values.Any(w => w.ward == patient && w.bed != null) || ThreatNear(patient, patient.Position, clear)
                || !colony.cooldowns.Ready(CasualtyTend, now, c.TendRecheckTicks, patient.thingIDNumber))
            {
                continue;
            }
            (Pawn doctor, bool pulled) = Tender(patient, colonists, clear, c);
            if (doctor == null)
            {
                continue;
            }
            Thing medicine = HealthAIUtility.FindBestMedicine(doctor, patient);
            Job job = medicine == null ? JobMaker.MakeJob(JobDefOf.TendPatient, patient)
                : medicine.SpawnedParentOrMe != medicine ? JobMaker.MakeJob(JobDefOf.TendPatient, patient, medicine, medicine.SpawnedParentOrMe)
                : JobMaker.MakeJob(JobDefOf.TendPatient, patient, medicine);
            ClearPosture(doctor);
            doctor.jobs.StartJob(job, JobCondition.InterruptForced, tag: JobTag.Misc);
            suppressedPawns.Remove(doctor);
            tenders[patient] = doctor;
            colony.cooldowns.Mark(CasualtyTend, now, patient.thingIDNumber);
            point = point.IsValid ? point : CasualtyPoint();
            string where = patient.Position.InHorDistOf(point, c.CasualtyRadiusCells) ? "at the casualty point" : "where it lies";
            float odds = ThreatResponse.For(map)?.Plan?.Odds ?? -1f;
            PostureSeam.GymNote($"casualty tend: {doctor} tends {patient} {where}, {HealthUtility.TicksUntilDeathDueToBloodLoss(patient)} ticks to bleed out, "
                + $"{(pulled ? "pulled from the line" : "free")}, odds {odds:0.00}, medicine {medicine?.def.defName ?? "none"}");
            if (colony.cooldowns.Ready(CasualtyLine, now, GenDate.TicksPerDay, patient.thingIDNumber))
            {
                colony.cooldowns.Mark(CasualtyLine, now, patient.thingIDNumber);
                string hours = (HealthUtility.TicksUntilDeathDueToBloodLoss(patient) / (float)GenDate.TicksPerHour).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                DecisionRecord.Write(doctor, Concerns.Hospital, (pulled ? "Minds_CasualtyPulled" : "Minds_CasualtyTend").Translate(patient.LabelShort).Resolve(),
                    "Minds_CasualtyWhy".Translate(patient.LabelShort, hours).Resolve());
            }
        }
    }

    private const string CasualtyTend = "casualty_tend";
    private const string CasualtyLine = "casualty_line";

    private static bool Tending(Pawn doctor, Pawn patient) => doctor.Spawned && doctor.CurJobDef == JobDefOf.TendPatient && doctor.CurJob.targetA.Thing == patient;

    internal bool ContinuingGroundTend(Pawn doctor)
    {
        if (doctor.CurJob?.targetA.Thing is not Pawn { Spawned: true, Downed: true } patient
            || !tenders.TryGetValue(patient, out Pawn assigned) || assigned != doctor
            || !Tending(doctor, patient) || PostureActions.NeedsCare(doctor))
        {
            return false;
        }
        float clear = PostureContract.TriageClearCells;
        return !ThreatNear(doctor, doctor.Position, clear) && !ThreatNear(patient, patient.Position, clear);
    }

    private (Pawn doctor, bool pulled) Tender(Pawn patient, List<Pawn> colonists, float clear, DefenceContract c)
    {
        bool contact = colonists.Any(p => !p.Downed && GenAI.EnemyIsNear(p, PostureContract.DangerRadius));
        int fighters = colonists.Count(p => !p.Downed && Fights(p) && !PostureActions.IsRescueJob(p.CurJob) && p.CurJobDef != JobDefOf.TendPatient);
        ThreatPlan plan = ThreatResponse.For(map)?.Plan;
        bool oddsAllow = plan is not { Acts: true } || plan.Odds >= c.DoctorPullOdds;
        IEnumerable<Pawn> able = colonists.Where(p => p != patient && !p.Downed && !p.InMentalState && p.carryTracker?.CarriedThing == null && !PostureActions.NeedsCare(p)
            && p.CurJobDef != JobDefOf.TendPatient && p.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation) && p.health.capacities.CapableOf(PawnCapacityDefOf.Moving)
            && p.jobs != null && !p.Drafted && !PawnUtility.PlayerForcedJobNowOrSoon(p) && !Wildlife.Responding(p));
        IEnumerable<Pawn> order = carriedBy.TryGetValue(patient, out Pawn rescuer) && able.Contains(rescuer) && PawnPick.Fits(rescuer, WorkTypeDefOf.Doctor)
            ? new[] { rescuer }.Concat(PawnPick.Ranked(able, WorkTypeDefOf.Doctor, patient.Position).Where(p => p != rescuer))
            : PawnPick.Ranked(able, WorkTypeDefOf.Doctor, patient.Position);
        foreach (Pawn doctor in order)
        {
            bool onLine = HasPostureJob(doctor) || ThreatResponse.Holds(doctor);
            if (onLine && (!oddsAllow || contact && Fights(doctor) && fighters <= 1) || ThreatNear(doctor, doctor.Position, clear) && !onLine
                || patient.IsForbidden(doctor)
                || !doctor.CanReserveAndReach(patient, PathEndMode.ClosestTouch, Danger.Deadly))
            {
                continue;
            }
            return (doctor, onLine);
        }
        return (null, false);
    }

    internal IntVec3 CasualtyPoint()
    {
        int now = Find.TickManager.TicksGame;
        if (!casualtyPoint.IsValid || casualtyTick < 0 || now - casualtyTick >= PostureContract.DecisionInterval)
        {
            casualtyPoint = ComputeCasualtyPoint(now);
            casualtyTick = now;
        }
        return casualtyPoint;
    }

    private IntVec3 ComputeCasualtyPoint(int now)
    {
        DefenceContract c = DefenceContract.Get;
        TacticalField field = TacticalField.For(map);
        FieldLayer hostile = field?.Ready == true ? field.Layer(TacticalField.Hostile) : null;
        int unit = Math.Max(1, Mathf.RoundToInt(c.DangerTicksPerPercent));
        float Risk(IntVec3 cell)
        {
            int i = map.cellIndices.CellToIndex(cell);
            return hostile == null ? 0f : hostile.Exposure(i) + c.CasualtyDangerWeight * hostile.Danger(i, now, unit);
        }
        Building_Bed best = null;
        float bestRisk = float.PositiveInfinity;
        foreach (Building building in map.listerBuildings.allBuildingsColonist)
        {
            if (building is Building_Bed { Medical: true, ForPrisoners: false } bed && bed.def.building.bed_humanlike && Risk(bed.Position) < bestRisk)
            {
                best = bed;
                bestRisk = Risk(bed.Position);
            }
        }
        if (best != null)
        {
            return best.Position;
        }
        IntVec3 safe = PlayerSafePoint();
        Faction player = Faction.OfPlayer;
        IEnumerable<Pawn> doctors = player == null ? Enumerable.Empty<Pawn>() : map.mapPawns.SpawnedPawnsInFaction(player)
            .Where(p => p.RaceProps.Humanlike && !p.Downed && !p.Dead && !HasPostureJob(p) && !ThreatResponse.Holds(p) && p.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation));
        IntVec3 root = PawnPick.Best(doctors, WorkTypeDefOf.Doctor, safe)?.Position ?? safe;
        int count = GenRadial.NumCellsInRadius(c.CasualtyRadiusCells);
        var cells = new List<(IntVec3 cell, float score)>();
        for (int k = 0; k < count; k++)
        {
            IntVec3 cell = root + GenRadial.RadialPattern[k];
            if (cell.InBounds(map) && cell.Standable(map))
            {
                cells.Add((cell, Risk(cell) + c.CasualtyDistanceWeight * GenRadial.RadialPattern[k].LengthHorizontal));
            }
        }
        foreach ((IntVec3 cell, float _) in cells.OrderBy(x => x.score).ThenBy(x => x.cell.x).ThenBy(x => x.cell.z))
        {
            if (map.reachability.CanReach(root, cell, PathEndMode.OnCell, TraverseMode.PassDoors, Danger.Deadly))
            {
                return cell;
            }
        }
        return safe;
    }

    private void WatchHostiles()
    {
        if (Faction.OfPlayer == null)
        {
            return;
        }
        foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
        {
            if (pawn.RaceProps.Humanlike && !pawn.IsPrisoner && pawn.HostileTo(Faction.OfPlayer))
            {
                hostileWatch[pawn] = pawn.health.summaryHealth.SummaryHealthPercent;
            }
        }
        foreach ((Pawn pawn, float hp) in hostileWatch.ToList())
        {
            if (pawn.Dead || !pawn.SpawnedOrAnyParentSpawned)
            {
                hostileWatch.Remove(pawn);
                PostureSeam.GymNote($"hostile ended: {pawn} {(pawn.Dead ? "killed" : "left")} at hp {hp:0.00}, {(Track(pawn).FleeMasked ? "flee was masked" : "flee never masked")}");
            }
        }
    }

    internal string AttackerKind(Pawn pawn)
    {
        Pawn attacker = tracks.TryGetValue(pawn, out PawnTrack track) ? track.LastAttacker : null;
        return attacker == null ? "none" : attacker.RaceProps.Animal ? "animal" : attacker.RaceProps.Humanlike ? "humanlike" : "other";
    }

    private static bool Fights(Pawn pawn)
    {
        return !pawn.WorkTagIsDisabled(WorkTags.Violent) && !pawn.InMentalState;
    }

    private static Building_Bed BedFor(Pawn ward, Pawn rescuer, float clear)
    {
        Building_Bed bed = RestUtility.FindBedFor(ward, rescuer, checkSocialProperness: false);
        return bed != null && !ThreatNear(rescuer, bed.Position, clear) ? bed : null;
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
        if (instigator != null && instigator != victim)
        {
            track.LastAttacker = instigator;
        }
        lastDamageTick = now;
        if (drop <= 0f)
        {
            return;
        }
        track.Taken += drop;
        TacticalField.For(map)?.Hurt(victim, drop);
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
        IntVec3 centre = SafeCentre();
        TacticalField field = TacticalField.For(map);
        if (field?.Ready != true || field.HostileWatchers == 0 || !centre.InBounds(map))
        {
            return centre;
        }
        DefenceContract c = DefenceContract.Get;
        FieldLayer hostile = field.Layer(TacticalField.Hostile);
        int now = Find.TickManager.TicksGame;
        int unit = Math.Max(1, Mathf.RoundToInt(c.DangerTicksPerPercent));
        int count = GenRadial.NumCellsInRadius(c.SafeRadiusCells);
        var cells = new List<(IntVec3 cell, float score)>();
        for (int k = 0; k < count; k++)
        {
            IntVec3 cell = centre + GenRadial.RadialPattern[k];
            if (cell.InBounds(map) && cell.Standable(map))
            {
                int i = map.cellIndices.CellToIndex(cell);
                cells.Add((cell, hostile.Exposure(i) + c.SafeDangerWeight * hostile.Danger(i, now, unit) + c.SafeDistanceWeight * GenRadial.RadialPattern[k].LengthHorizontal));
            }
        }
        foreach ((IntVec3 cell, float _) in cells.OrderBy(x => x.score).ThenBy(x => x.cell.x).ThenBy(x => x.cell.z))
        {
            if (map.reachability.CanReach(centre, cell, PathEndMode.OnCell, TraverseMode.PassDoors, Danger.Deadly))
            {
                return cell;
            }
        }
        return centre;
    }

    private IntVec3 SafeCentre()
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
