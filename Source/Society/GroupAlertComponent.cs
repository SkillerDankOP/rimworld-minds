using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using WaylithMinds.Colony;
using WaylithMinds.Minds;

namespace WaylithMinds.Society;

public class GroupAlertComponent : MapComponent
{
    private const int Colonists = -1;
    private const int SightInterval = 60;
    private const int CalmTicks = GenDate.TicksPerHour;
    private const int QuietBetweenAlerts = 600;
    private const int MaxDistance = 20;
    private readonly Dictionary<int, GroupSignal> groups = new();
    private readonly List<GroupSignal> pending = new();

    private sealed class GroupSignal
    {
        internal readonly int Id;
        internal readonly Lord Lord;
        internal int NextSight;
        internal int LastThreat = -CalmTicks - 1;
        internal int LastAlert = -QuietBetweenAlerts - 1;
        internal int Reporter;
        internal string Kind;
        internal bool Dispatched;
        internal readonly List<object> Listeners = new();
        internal Dictionary<int, PriorRecipient> Before;

        internal GroupSignal(int id, Lord lord)
        {
            Id = id;
            Lord = lord;
        }
    }

    public GroupAlertComponent(Map map) : base(map) { }

    internal static bool Enabled => StorytellerMode.Active || PosturePolicies.Active || MindsMod.Settings?.colonyPlanner == true;

    private static int? Key(Pawn pawn)
    {
        if (pawn?.Spawned != true || pawn.Faction == null || !pawn.RaceProps.Humanlike || pawn.IsPrisoner || pawn.IsSlave) return null;
        if (pawn.Faction.IsPlayer && pawn.IsFreeColonist && pawn.Map.IsPlayerHome) return Colonists;
        Lord lord = pawn.GetLord();
        if (lord != null && lord.faction == pawn.Faction) return lord.loadID;
        return pawn.IsFreeColonist && pawn.Faction.IsPlayer ? Colonists : null;
    }

    private GroupSignal Of(int id, Lord lord)
    {
        if (!groups.TryGetValue(id, out GroupSignal group))
        {
            group = new GroupSignal(id, lord);
            groups.Add(id, group);
        }
        return group;
    }

    private IEnumerable<Pawn> Members(GroupSignal group) => group.Id == Colonists
        ? map.mapPawns.FreeColonistsSpawned : group.Lord.ownedPawns;

    internal static bool QualifiedWitness(Pawn observer) => observer.Spawned && !observer.Dead && !observer.Downed
        && !observer.InMentalState && !observer.DevelopmentalStage.Baby() && observer.Awake()
        && observer.health.capacities.CapableOf(PawnCapacityDefOf.Sight) && observer.health.capacities.CapableOf(PawnCapacityDefOf.Talking);

    private bool Sees(Pawn observer, Pawn other) => other.Map == map && observer.Position.InHorDistOf(other.Position, MaxDistance)
        && GenSight.LineOfSight(observer.Position, other.Position, map, skipFirstCell: true);

    internal readonly record struct PriorRecipient(int? Job, string Protection);
    internal sealed record DowningNotice(GroupAlertComponent Component, int Group, Lord Lord, Pawn Witness,
        Dictionary<int, PriorRecipient> Members);

    internal static DowningNotice BeforeDowning(Pawn pawn, Hediff cause)
    {
        if (cause?.def == HediffDefOf.Anesthetic || pawn.Downed || !Enabled || Key(pawn) is not int id) return null;
        GroupAlertComponent state = pawn.Map.GetComponent<GroupAlertComponent>();
        Lord lord = pawn.GetLord();
        GroupSignal group = state.Of(id, lord);
        int now = Find.TickManager.TicksGame;
        if (now - group.LastAlert < QuietBetweenAlerts) return null;
        Pawn witness = state.Members(group).FirstOrDefault(p => p != pawn && Key(p) == id && QualifiedWitness(p) && state.Sees(p, pawn));
        if (witness == null) return null;

        var members = state.Members(group).Where(p => p != pawn && Key(p) == id)
            .ToDictionary(p => p.thingIDNumber, p => new PriorRecipient(p.CurJob?.loadID, Protection(p)));
        return new DowningNotice(state, id, lord, witness, members);
    }

    internal void Fallen(DowningNotice notice)
    {
        GroupSignal group = Of(notice.Group, notice.Lord);
        int now = Find.TickManager.TicksGame;
        if (now - group.LastAlert >= QuietBetweenAlerts) Raise(group, notice.Witness, "medical", now, notice.Members);
    }

    internal void NoticeDanger(Pawn observer)
    {
        if (!QualifiedWitness(observer) || !Enabled || Key(observer) is not int id) return;
        Lord lord = observer.GetLord();
        if (id == Colonists ? map.mapPawns.FreeColonistsSpawned.Count < 2 : lord.ownedPawns.Count < 2) return;
        GroupSignal group = Of(id, lord);
        int now = Find.TickManager.TicksGame;
        if (now < group.NextSight) return;

        group.NextSight = now + SightInterval;
        foreach (IAttackTarget candidate in map.attackTargetsCache.GetPotentialTargetsFor(observer))
        {
            if (candidate.Thing is not Pawn stranger || !stranger.Spawned || stranger.Dead || stranger.Downed
                || !stranger.HostileTo(observer) || MentalCrisis.AggressiveAlly(stranger, observer) || !Sees(observer, stranger)) continue;
            bool newDanger = now - group.LastThreat >= CalmTicks;
            group.LastThreat = now;
            if (newDanger && now - group.LastAlert >= QuietBetweenAlerts) Raise(group, observer, "danger", now);
            return;
        }
    }

    private void Raise(GroupSignal group, Pawn witness, string kind, int now, Dictionary<int, PriorRecipient> before = null)
    {
        group.LastAlert = now;
        group.Reporter = witness.thingIDNumber;
        group.Kind = kind;
        group.Dispatched = false;
        group.Listeners.Clear();
        group.Before = before;
        pending.Add(group);
        Record.Write(witness, "group_alert", "Minds_GroupAlertRaised".Translate().Resolve(),
            ("Minds_GroupAlert_" + kind).Translate().Resolve(), true);
    }

    public override void MapComponentTick()
    {
        int now = Find.TickManager.TicksGame;
        if (pending.Count > 0)
        {
            GroupSignal[] ready = pending.ToArray();
            pending.Clear();
            foreach (GroupSignal group in ready)
            {
                if (Enabled && now - group.LastAlert < QuietBetweenAlerts
                    && (group.Id == Colonists || map.lordManager.lords.Contains(group.Lord))) Deliver(group);
                group.Before = null;
            }
        }
        if (groups.Count > 0 && now % GenDate.TicksPerDay == 0)
        {
            foreach (int id in groups.Where(row => now - Math.Max(row.Value.LastAlert, row.Value.LastThreat) > GenDate.TicksPerDay)
                .Select(row => row.Key).ToList()) groups.Remove(id);
        }
    }

    private void Deliver(GroupSignal group)
    {
        group.Dispatched = true;
        foreach (Pawn pawn in Members(group).ToList())
        {
            if (Key(pawn) != group.Id || pawn.thingIDNumber == group.Reporter) continue;
            string reason = Protection(pawn);
            bool wasAsleep = !pawn.Awake();
            int? prior = pawn.CurJob?.loadID;
            if (group.Before?.TryGetValue(pawn.thingIDNumber, out PriorRecipient before) == true)
                reason ??= before.Protection ?? (before.Job != prior ? "native_reconsidered" : null);
            if (reason == null)
            {
                try
                {
                    if (wasAsleep) pawn.jobs.curDriver.asleep = false;
                    pawn.jobs.CheckForJobOverride(ignoreQueue: false);
                }
                catch (Exception e)
                {
                    Log.ErrorOnce($"{MindsMod.Tag} group alert job reconsideration failed: {e}", 0x50c213);
                    reason = "job_error";
                }
            }
            if (Gym.GymBoot.Active)
                group.Listeners.Add(new { id = pawn.thingIDNumber, reason, reconsidered = reason == null,
                    was_asleep = wasAsleep, awake = pawn.Awake(), before_job = prior, after_job = pawn.CurJob?.loadID });
        }
    }

    private static string Protection(Pawn pawn)
    {
        if (pawn.Dead || pawn.Downed || pawn.InMentalState || pawn.DevelopmentalStage.Baby()
            || !pawn.health.capacities.CapableOf(PawnCapacityDefOf.Hearing)) return "unavailable";
        if (pawn.Drafted || pawn.jobs.jobQueue.Count != 0 || PawnUtility.PlayerForcedJobNowOrSoon(pawn)) return "orders";
        if (pawn.needs?.rest?.CurCategory >= RestCategory.VeryTired) return "exhausted";
        Job job = pawn.CurJob;
        if (pawn.CurrentBed()?.Medical == true || HealthAIUtility.ShouldSeekMedicalRest(pawn)
            || job?.def == JobDefOf.Rescue || job?.def == JobDefOf.TendPatient || job?.def == JobDefOf.FeedPatient
            || job?.bill is Bill_Medical || job?.workGiverDef?.workType == WorkTypeDefOf.Doctor
            || pawn.carryTracker?.CarriedThing is Pawn) return "medical";
        if (pawn.Awake() && ThreatResponse.Responding(pawn)) return "responding";
        if (pawn.Awake()) return job?.def.casualInterruptible == false || pawn.stances.FullBodyBusy ? "busy" : null;
        return pawn.jobs.curDriver is JobDriver_LayDown && job?.forceSleep != true ? null : "protected_sleep";
    }

    internal IReadOnlyList<object> Report()
    {
        return groups.Values.Where(g => g.Kind != null).Select(g => (object)new
        {
            group = g.Id, kind = g.Kind, tick = g.LastAlert, reporter = g.Reporter, dispatched = g.Dispatched,
            listeners = g.Listeners,
        }).ToList();
    }
}

[HarmonyPatch(typeof(Pawn_HealthTracker), "MakeDowned")]
internal static class GroupMedicalAlertPatch
{
    private static void Prefix(Pawn ___pawn, Hediff hediff, out GroupAlertComponent.DowningNotice __state)
    {
        __state = null;
        try { __state = GroupAlertComponent.BeforeDowning(___pawn, hediff); }
        catch (Exception e) { Log.ErrorOnce($"{MindsMod.Tag} group medical observation failed: {e}", 0x50c210); }
    }

    private static void Postfix(Pawn ___pawn, GroupAlertComponent.DowningNotice __state)
    {
        if (__state == null || !___pawn.Spawned || !___pawn.Downed || ___pawn.Dead) return;
        try { __state.Component.Fallen(__state); }
        catch (Exception e) { Log.ErrorOnce($"{MindsMod.Tag} group medical alert failed: {e}", 0x50c211); }
    }
}

[HarmonyPatch(typeof(Pawn_MindState), nameof(Pawn_MindState.MindStateTickInterval))]
internal static class GroupDangerAlertPatch
{
    private static void Postfix(Pawn_MindState __instance, Pawn ___pawn, int delta)
    {
        if (!__instance.anyCloseHostilesRecently || !___pawn.Spawned || !___pawn.IsHashIntervalTick(100, delta)) return;
        try { ___pawn.Map.GetComponent<GroupAlertComponent>()?.NoticeDanger(___pawn); }
        catch (Exception e) { Log.ErrorOnce($"{MindsMod.Tag} group danger alert failed: {e}", 0x50c212); }
    }
}
