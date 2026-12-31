using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Colony;

namespace WaylithMinds.Storytelling;

internal static class CrashPodCare
{
    internal const string Root = "RefugeePodCrash";

    internal static void LookForPatient()
    {
        foreach (Quest quest in Find.QuestManager.QuestsListForReading)
        {
            if (quest.State != QuestState.Ongoing || quest.root?.defName != Root
                || quest.root.modContentPack?.IsOfficialMod != true)
                continue;

            foreach (QuestPart_DropPods delivery in quest.PartsListForReading.OfType<QuestPart_DropPods>())
            {
                Map map = delivery.mapParent?.Map;
                if (map?.IsPlayerHome != true || GenHostility.AnyHostileActiveThreatToPlayer(map))
                    continue;

                Pawn patient = delivery.Things.OfType<Pawn>().FirstOrDefault(p => p.Spawned && p.Map == map
                    && p.RaceProps.Humanlike && p.ageTracker.Adult && !p.Dead && !p.IsMutant && !p.IsPrisoner
                    && !p.IsWildMan() && !p.mindState.WillJoinColonyIfRescued
                    && p.Faction != Faction.OfPlayer && p.Faction?.HostileTo(Faction.OfPlayer) != true
                    && !p.Position.Fogged(map) && HealthAIUtility.ShouldEverReceiveMedicalCareFromPlayer(p)
                    && p.health.HasHediffsNeedingTend());
                if (patient != null && Attend(map, patient))
                    return;
            }
        }
    }

    private static bool Attend(Map map, Pawn patient)
    {
        if (!HealthAIUtility.WantsToBeRescued(patient) || GenAI.EnemyIsNear(patient, 25f))
            return false;

        var colonists = map.mapPawns.FreeColonistsSpawned;
        if (colonists.Any(p => AlreadyHelping(p.CurJob, patient) || p.jobs.jobQueue.Any(q => AlreadyHelping(q.job, patient))))
            return false;

        foreach (Pawn carer in colonists.Where(Available).OrderBy(p => p.Position.DistanceToSquared(patient.Position)))
        {
            if (patient.IsForbidden(carer) || patient.Position.IsForbidden(carer)
                || !carer.CanReserveAndReach(patient, PathEndMode.ClosestTouch, Danger.None))
                continue;

            Job job = Rescue(carer, patient);
            if (job == null)
                continue;

            Job previous = carer.CurJob;
            int id = job.loadID;
            carer.jobs.StartJob(job, previous == null ? JobCondition.None : JobCondition.InterruptOptional,
                resumeCurJobAfterwards: previous != null && !previous.def.isIdle, tag: JobTag.Misc, preToilReservationsCanFail: true);
            if (carer.CurJob == job && job.loadID == id)
                return true;
        }
        return false;
    }

    private static bool Available(Pawn carer) =>
        Authority.Able(carer) && carer.ageTracker.Adult && !carer.Drafted && carer.Awake()
        && carer.workSettings?.GetPriority(WorkTypeDefOf.Doctor) > 0
        && carer.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation)
        && !PawnUtility.PlayerForcedJobNowOrSoon(carer) && !carer.jobs.jobQueue.Any(q => q.job.playerForced)
        && carer.jobs.IsCurrentJobPlayerInterruptible()
        && carer.CurJob?.def.casualInterruptible != false && carer.CurJob?.def.forceCompleteBeforeNextJob != true
        && carer.CurJob?.bill?.recipe?.IsSurgery != true && carer.carryTracker.CarriedThing is not Pawn
        && carer.CurJobDef != JobDefOf.Ingest && carer.CurJobDef != JobDefOf.Flee
        && !IsCareJob(carer.CurJobDef);

    private static bool AlreadyHelping(Job job, Pawn patient) => job?.targetA.Pawn == patient && IsCareJob(job.def);

    private static bool IsCareJob(JobDef def) => def == JobDefOf.Rescue || def == JobDefOf.TendPatient
        || def == JobDefOf.FeedPatient || def == JobDefOf.Capture || def == JobDefOf.Arrest;

    private static Job Rescue(Pawn carer, Pawn patient)
    {
        Building_Bed bed = RestUtility.FindBedFor(patient, carer, checkSocialProperness: false);
        if (bed == null || bed.IsForbidden(carer) || bed.Position.IsForbidden(carer)
            || !carer.CanReserveAndReach(bed, PathEndMode.OnCell, Danger.None, bed.SleepingSlotsCount, 0))
            return null;

        Job job = JobMaker.MakeJob(JobDefOf.Rescue, patient, bed);
        job.count = 1;
        return job;
    }
}
