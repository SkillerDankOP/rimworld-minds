using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class RestingFeed : IExposable
{
    internal int Doctor;
    internal int Job;

    public void ExposeData()
    {
        Scribe_Values.Look(ref Doctor, "doctor");
        Scribe_Values.Look(ref Job, "job");
    }
}


internal static class CrisisPlanner
{
    internal const string RetreatLabel = "Minds retreat";
    internal const string MealStockpileKind = "mealstockpile";
    internal const string MedicalSpotKind = "medicalspot";
    private const string BedRestWork = "PatientBedRest";
    private const string MedicalSpotDef = "SleepingSpot";

    private static List<WorkGiver_Scanner> careGivers;

    internal const string FoodCrisis = "food";
    internal const string ColdCrisis = "cold";
    internal const string HeatCrisis = "heat";
    internal const string StarvingCrisis = "starving";

    private static List<ThingDef> mealDefs;
    private static WorkTypeDef bedRest;
    private static ThingDef medicalSpot;
    private static Map crisisMap;
    private static int crisisTick = -1;
    private static string crisisKind;

    static CrisisPlanner()
    {
        GameReset.Register(() =>
        {
            crisisMap = null;
            crisisTick = -1;
            crisisKind = null;
        });
    }

    internal static string Crisis(Map map)
    {
        if (map == null || !map.IsPlayerHome)
        {
            return null;
        }
        int now = Find.TickManager.TicksGame;
        if (map != crisisMap || now != crisisTick)
        {
            crisisMap = map;
            crisisTick = now;
            crisisKind = AssessCrisis(map, now);
        }
        return crisisKind;
    }

    private static string AssessCrisis(Map map, int now)
    {
        return Assess(ColonyNeeds.ColonistsOf(map), () =>
        {
            ColonyView view = ColonyMindComponent.Enabled ? ColonyMindComponent.For(map)?.View(now) : null;
            return (view?.Inputs.NutritionDays ?? ColonyNeeds.Compute(map).NutritionDays, view?.Climate);
        });
    }

    internal static string Assess(List<Pawn> colonists, System.Func<(float nutritionDays, ClimateState climate)> world)
    {
        if (colonists.Any(pawn => pawn.needs?.food?.Starving == true))
        {
            return StarvingCrisis;
        }
        if (colonists.Any(pawn => pawn.health.hediffSet.HasHediff(HediffDefOf.Hypothermia)))
        {
            return ColdCrisis;
        }
        if (colonists.Any(pawn => pawn.health.hediffSet.HasHediff(HediffDefOf.Heatstroke)))
        {
            return HeatCrisis;
        }
        if (!PlannerWeights.Ready || colonists.Count == 0)
        {
            return null;
        }
        (float nutritionDays, ClimateState climate) = world();
        if (nutritionDays < PlannerWeights.Supply.UrgentFoodDays)
        {
            return FoodCrisis;
        }
        if (climate == null)
        {
            return null;
        }
        if (climate.UnsafeHeat)
        {
            return HeatCrisis;
        }
        return climate.UnsafeCold ? ColdCrisis : null;
    }

    internal static (int colonists, int animals) Retreat(Map map, ColonyMindComponent state, Pawn threat, Pawn leader, int now)
    {
        int hours = (int)PlannerWeights.Crisis.PredatorRetreatHours;
        Area_Allowed area = AreaFor(map);
        if (area == null)
        {
            return (0, 0);
        }
        state.retreatAreaId = area.ID;
        state.retreatUntil = now + hours * GenDate.TicksPerHour;
        state.retreatBy = leader.thingIDNumber;
        state.retreatThreat = threat.thingIDNumber;
        int restricted = 0;
        foreach (Pawn colonist in ColonyNeeds.ColonistsOf(map))
        {
            if (colonist.playerSettings != null && (colonist.playerSettings.AreaRestrictionInPawnCurrentMap == null || ThreatResponse.Avoids(colonist.playerSettings.AreaRestrictionInPawnCurrentMap)) && !Strained(map, colonist, area))
            {
                colonist.playerSettings.AreaRestrictionInPawnCurrentMap = area;
                restricted++;
            }
        }
        int animals = 0;
        foreach (Pawn animal in map.mapPawns.SpawnedColonyAnimals.ToList())
        {
            if (animal.playerSettings?.SupportsAllowedAreas == true && animal.playerSettings.AreaRestrictionInPawnCurrentMap == null)
            {
                animal.playerSettings.AreaRestrictionInPawnCurrentMap = area;
                animals++;
            }
        }
        return (restricted, animals);
    }

    private static Area RetreatArea(Map map, ColonyMindComponent state)
    {
        return state.retreatAreaId < 0 ? null : map.areaManager.AllAreas.FirstOrDefault(candidate => candidate.ID == state.retreatAreaId);
    }

    internal static List<Pawn> Unreachable(Map map, ColonyMindComponent state, List<Pawn> colonists)
    {
        Area area = RetreatArea(map, state);
        if (area == null)
        {
            return new List<Pawn>();
        }
        float radius = PlannerWeights.Crisis.RescueClearRadius;
        List<Pawn> threats = map.mapPawns.AllPawnsSpawned.Where(animal => animal.RaceProps?.Animal == true && !animal.Dead && !animal.Downed
            && (animal.thingIDNumber == state.retreatThreat || Wildlife.Hostile(animal))).ToList();
        return colonists.Where(pawn => pawn.Spawned && pawn.Downed && !pawn.InBed() && !area[pawn.Position]
            && threats.All(threat => !threat.Position.InHorDistOf(pawn.Position, radius))).ToList();
    }

    internal static int OpenRescue(Map map, ColonyMindComponent state, List<Pawn> downed)
    {
        Area area = RetreatArea(map, state);
        if (area == null)
        {
            return 0;
        }
        foreach (Pawn pawn in downed)
        {
            area[pawn.Position] = true;
        }
        return downed.Count;
    }

    internal static List<Pawn> Untreated(List<Pawn> colonists)
    {
        return colonists.Where(pawn => pawn.Spawned && !pawn.Dead && ((pawn.Downed && !pawn.InBed())
            || (pawn.InBed() && (HealthAIUtility.ShouldBeTendedNowByPlayer(pawn) || (FeedPatientUtility.ShouldBeFed(pawn) && FeedPatientUtility.IsHungry(pawn)))))).ToList();
    }

    private static List<WorkGiver_Scanner> CareGivers()
    {
        return careGivers ??= DefDatabase<WorkGiverDef>.AllDefsListForReading
            .Where(def => def.workType == WorkTypeDefOf.Doctor && !typeof(WorkGiver_DoBill).IsAssignableFrom(def.giverClass))
            .OrderByDescending(def => def.priorityInType).Select(def => def.Worker).OfType<WorkGiver_Scanner>().ToList();
    }

    internal static JobDef Treat(ColonyMindComponent state, Pawn doctor, Pawn patient, int now, bool interrupt)
    {
        if (doctor.jobs == null || doctor.Drafted || Treating(doctor) && !interrupt)
        {
            return null;
        }
        float bleed = PlannerWeights.Crisis.BleedRate;
        foreach (WorkGiver_Scanner scanner in CareGivers())
        {
            if (doctor.WorkTypeIsDisabled(scanner.def.workType) || scanner.MissingRequiredCapacity(doctor) != null
                || scanner.ShouldSkip(doctor) || !scanner.HasJobOnThing(doctor, patient))
            {
                continue;
            }
            Job job = scanner.JobOnThing(doctor, patient);
            if (job == null || !state.cooldowns.Ready(CareMark(job.def), now, GenDate.TicksPerHour, patient.thingIDNumber))
            {
                continue;
            }
            bool urgent = interrupt || patient.Downed || patient.health.hediffSet.BleedRateTotal > bleed;
            bool issued = job.def == JobDefOf.FeedPatient ? TryFeed(doctor, job, urgent)
                : doctor.jobs.TryTakeOrderedJob(job, JobTag.Misc, requestQueueing: !urgent);
            if (issued)
            {
                state.cooldowns.Mark(CareMark(job.def), now, patient.thingIDNumber);
                if (job.def == JobDefOf.FeedPatient && doctor.CurJob != job && doctor.jobs.curDriver is JobDriver_LayDown)
                    state.restingFeeds[patient.thingIDNumber] = new RestingFeed { Doctor = doctor.thingIDNumber, Job = job.loadID };
                return job.def;
            }
        }
        return null;
    }

    private static bool TryFeed(Pawn doctor, Job job, bool urgent, bool allowQueue = true)
    {
        Thing food = job.targetA.Thing;
        Pawn patient = job.targetB.Pawn;
        if (!doctor.Awake() || PawnUtility.PlayerForcedJobNowOrSoon(doctor) || doctor.jobs.jobQueue.Any(q => q.job.playerForced)
            || food == null || food.IsForbidden(doctor) || patient == null || patient.IsForbidden(doctor)
            || food is not Building_NutrientPasteDispenser && FoodUtility.GetMaxAmountToPickup(food, doctor, job.count) <= 0) return false;

        Job current = doctor.CurJob;
        bool idle = current == null || current.def.isIdle || doctor.mindState.IsIdle;
        bool canStart = (idle || urgent) && CanStartFeed(doctor, current);
        if (!canStart && !allowQueue) return false;

        job.playerForced = false;
        if (!job.TryMakePreToilReservations(doctor, errorOnFailed: false))
        {
            doctor.ClearReservationsForJob(job);
            return false;
        }

        if (canStart)
        {
            int jobId = job.loadID;
            doctor.jobs.StartJob(job, current == null ? JobCondition.None : JobCondition.InterruptOptional,
                resumeCurJobAfterwards: current != null && !idle && !IsTreatJob(current.def), tag: JobTag.Misc, preToilReservationsCanFail: true);
            return job.loadID == jobId && (doctor.CurJob == job || allowQueue && doctor.jobs.jobQueue.Contains(job));
        }

        doctor.jobs.jobQueue.EnqueueLast(job, JobTag.Misc);
        return true;
    }

    private static bool CanStartFeed(Pawn doctor, Job current) => doctor.jobs.IsCurrentJobPlayerInterruptible()
        && current?.def.forceCompleteBeforeNextJob != true && current?.def.casualInterruptible != false;

    private static string CareMark(JobDef job) => Cooldowns.Care + ":" + (job?.defName ?? MedicalSpotKind);

    internal static bool CareOff;

    internal static int DispatchCare(Map map, ColonyMindComponent state, List<Pawn> colonists, int now)
    {
        if (CareOff)
        {
            return 0;
        }
        var clock = new Dictionary<Pawn, long>();
        long Clock(Pawn pawn) => clock.TryGetValue(pawn, out long ticks) ? ticks : clock[pawn] = TicksToDeath(pawn);
        var taken = new HashSet<Pawn>();
        int sent = 0;
        List<Pawn> untreated = Untreated(colonists);
        Pawn doctor = PawnPick.Best(colonists, WorkTypeDefOf.Doctor);
        List<string> cared = untreated.Count == 0 && state.careSet.Count == 0 || doctor == null ? new List<string>() : SetCare(state.View(now).Needs, state);
        if (cared.Count > 0)
        {
            DecisionRecord.Write(doctor, Concerns.Hospital, "Minds_DoCare".Translate(string.Join(", ", cared)).Resolve(), "Minds_ConcernCareFit".Translate(untreated.Count).Resolve());
        }
        if (state.restingFeeds.Count > 0 && now % GenDate.TicksPerHour == 0)
        {
            foreach (int id in state.restingFeeds.Keys.Where(id => FindRestingFeed(colonists, state.restingFeeds[id]).job == null).ToList())
                state.restingFeeds.Remove(id);
        }
        var patients = untreated.Select(p => (pawn: p, attended: Attended(map, p)))
            .Where(p => !p.attended || state.restingFeeds.ContainsKey(p.pawn.thingIDNumber)).OrderBy(p => Clock(p.pawn))
            .ThenByDescending(p => p.pawn.Downed && !p.pawn.InBed()).ThenByDescending(p => p.pawn.health.hediffSet.BleedRateTotal).ToList();
        foreach ((Pawn patient, bool attended) in patients)
        {
            if (attended)
            {
                if (TryTransferRestingFeed(state, colonists, patient, taken, now)) sent++;
                continue;
            }
            var carers = PawnPick.Ranked(colonists.Where(c => !taken.Contains(c) && Carer(c, patient)), WorkTypeDefOf.Doctor, patient.Position)
                .Select(c => (carer: c, free: Free(c, Clock(patient), Clock))).Where(entry => entry.free != null).ToList();
            if (carers.Count > 0 && patient.Downed && !patient.InBed() && state.cooldowns.Ready(CareMark(null), now, GenDate.TicksPerHour, patient.thingIDNumber)
                && RestUtility.FindBedFor(patient, carers[0].carer, checkSocialProperness: false) == null)
            {
                state.cooldowns.Mark(CareMark(null), now, patient.thingIDNumber);
                PlaceMedicalSpot(map, BuildPlanner.Anchor(map), state, now, carers[0].carer.thingIDNumber);
            }
            foreach ((Pawn carer, bool? interrupt) in carers)
            {
                JobDef job = Treat(state, carer, patient, now, interrupt == true);
                if (job == null)
                {
                    continue;
                }
                taken.Add(carer);
                string phrase = job == JobDefOf.Rescue ? "Minds_DoRescue" : job == JobDefOf.FeedPatient ? "Minds_DoFeed" : "Minds_DoTend";
                DecisionRecord.Write(carer, Concerns.Hospital, phrase.Translate(patient.LabelShort).Resolve(), Why(patient, Clock(patient)));
                sent++;
                break;
            }
        }
        return sent + TendSelves(map, state, colonists, now);
    }

    private static (Pawn doctor, Job job) FindRestingFeed(List<Pawn> colonists, RestingFeed claim)
    {
        Pawn doctor = colonists.FirstOrDefault(p => p.thingIDNumber == claim.Doctor);
        Job job = doctor?.jobs?.jobQueue.Select(q => q.job).FirstOrDefault(j => j.loadID == claim.Job && j.def == JobDefOf.FeedPatient && !j.playerForced);
        return (doctor, job);
    }

    private static bool TryTransferRestingFeed(ColonyMindComponent state, List<Pawn> colonists, Pawn patient, HashSet<Pawn> taken, int now)
    {
        if (!state.restingFeeds.TryGetValue(patient.thingIDNumber, out RestingFeed claim) || !FeedPatientUtility.ShouldBeFed(patient)
            || !FeedPatientUtility.IsHungry(patient)) return false;
        (Pawn doctor, Job job) = FindRestingFeed(colonists, claim);
        if (job == null || doctor.jobs.curDriver is not JobDriver_LayDown || PawnUtility.PlayerForcedJobNowOrSoon(doctor) || job.targetB.Pawn != patient
            || Attended(state.map, patient, job) || job.targetA.Thing is not Thing { Spawned: true, IngestibleNow: true } food) return false;
        if (!patient.IsForbidden(doctor) && !food.IsForbidden(doctor)
            && doctor.CanReach(patient, PathEndMode.Touch, Danger.Deadly) && doctor.CanReach(food, PathEndMode.ClosestTouch, Danger.Deadly)) return false;

        Pawn backup = PawnPick.Ranked(colonists.Where(p => p != doctor && !taken.Contains(p) && Carer(p, patient)
            && !Treating(p) && !p.InBed() && !HealthAIUtility.ShouldSeekMedicalRest(p)
            && (p.CurJob == null || p.CurJob.def.isIdle) && CanStartFeed(p, p.CurJob) && !p.jobs.jobQueue.AnyPlayerForced
            && p.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation) && !patient.IsForbidden(p) && !food.IsForbidden(p)
            && patient.WillEat(food, p) && food.IsSociallyProper(p)), WorkTypeDefOf.Doctor, patient.Position)
            .FirstOrDefault(p => p.CanReach(patient, PathEndMode.Touch, Danger.Some) && p.CanReach(food, PathEndMode.ClosestTouch, Danger.Some));
        if (backup == null) return false;

        Job replacement = JobMaker.MakeJob(JobDefOf.FeedPatient, food, patient);
        replacement.count = job.count;
        int replacementId = replacement.loadID;
        int oldJobId = job.loadID;
        doctor.ClearReservationsForJob(job);
        bool started = false;
        try
        {
            TryFeed(backup, replacement, urgent: false, allowQueue: false);
        }
        finally
        {
            started = backup.CurJob == replacement && replacement.loadID == replacementId;
            bool originalStillQueued = job.loadID == oldJobId && !job.playerForced && doctor.jobs.jobQueue.Contains(job);
            if (started)
            {
                if (originalStillQueued) doctor.jobs.jobQueue.RemoveAll(doctor, queued => queued == job && queued.loadID == oldJobId);
                state.restingFeeds.Remove(patient.thingIDNumber);
                state.cooldowns.Mark(CareMark(JobDefOf.FeedPatient), now, patient.thingIDNumber);
            }
            else
            {
                if (replacement.loadID == replacementId)
                {
                    if (backup.jobs.jobQueue.Contains(replacement))
                        backup.jobs.jobQueue.RemoveAll(backup, queued => queued == replacement && queued.loadID == replacementId);
                    else backup.ClearReservationsForJob(replacement);
                }
                if (originalStillQueued && !job.TryMakePreToilReservations(doctor, errorOnFailed: false)) doctor.ClearReservationsForJob(job);
            }
        }
        if (!started) return false;

        taken.Add(backup);
        DecisionRecord.Write(backup, Concerns.Hospital, "Minds_DoFeed".Translate(patient.LabelShort).Resolve(), Why(patient, TicksToDeath(patient)));
        return true;
    }

    private static string Why(Pawn patient, long ticks)
    {
        return ticks < int.MaxValue
            ? "Minds_ConcernPatientDying".Translate(patient.LabelShort, (ticks / (float)GenDate.TicksPerHour).ToString("0.#")).Resolve()
            : "Minds_ConcernPatient".Translate(patient.LabelShort).Resolve();
    }

    private static bool? Free(Pawn carer, long ticks, System.Func<Pawn, long> clock)
    {
        if (!Treating(carer))
        {
            return false;
        }
        Pawn current = CareTarget(IsTreatJob(carer.CurJobDef) ? carer.CurJob : carer.jobs.jobQueue.FirstOrDefault(queued => IsTreatJob(queued.job.def))?.job);
        return current != null && clock(current) > ticks * (double)PlannerWeights.Crisis.CareSwitchFactor ? true : null;
    }

    private static int TendSelves(Map map, ColonyMindComponent state, List<Pawn> colonists, int now)
    {
        int sent = 0;
        foreach (Pawn doctor in colonists.Where(p => p.Spawned && !p.Downed && p.playerSettings != null && HealthAIUtility.ShouldBeTendedNowByPlayer(p)
            && PawnPick.Fits(p, WorkTypeDefOf.Doctor) && !Attended(map, p) && !colonists.Any(c => Carer(c, p))))
        {
            bool enabled = !doctor.playerSettings.selfTend;
            doctor.playerSettings.selfTend = true;
            JobDef job = Treat(state, doctor, doctor, now, false);
            if (job == null && !enabled)
            {
                continue;
            }
            string phrase = job == null ? "Minds_DoSelfTendAllow".Translate().Resolve() : "Minds_DoSelfTend".Translate().Resolve();
            DecisionRecord.Write(doctor, Concerns.Hospital, phrase, Why(doctor, TicksToDeath(doctor)));
            sent++;
        }
        return sent;
    }

    internal static bool Living(Pawn pawn) => pawn != null && !pawn.Dead && !pawn.Destroyed && pawn.needs != null && pawn.health != null;

    internal static long TicksToDeath(Pawn pawn)
    {
        if (!Living(pawn)) return long.MaxValue;
        long ticks = HealthUtility.TicksUntilDeathDueToBloodLoss(pawn);
        foreach (Hediff hediff in pawn.health.hediffSet.hediffs)
        {
            if (hediff.def.lethalSeverity <= 0f || hediff is not HediffWithComps with)
            {
                continue;
            }
            float perDay = with.comps.OfType<HediffComp_SeverityModifierBase>().Sum(comp => comp.SeverityChangePerDay());
            if (perDay <= 0f)
            {
                continue;
            }
            float days = (hediff.def.lethalSeverity - hediff.Severity) / perDay;
            ImmunityRecord record = with.TryGetComp<HediffComp_Immunizable>() == null ? null : pawn.health.immunity?.GetImmunityRecord(hediff.def);
            float gain = record == null ? 0f : record.ImmunityChangePerTick(pawn, true, hediff) * GenDate.TicksPerDay;
            if (gain > 0f && (1f - record.immunity) / gain < days)
            {
                continue;
            }
            ticks = System.Math.Min(ticks, (long)(days * GenDate.TicksPerDay));
        }
        return ticks;
    }

    private static bool Carer(Pawn carer, Pawn patient)
    {
        return carer != patient && carer.Awake() && PawnPick.Fits(carer, WorkTypeDefOf.Doctor) && carer.workSettings.GetPriority(WorkTypeDefOf.Doctor) > 0
            && !PawnUtility.PlayerForcedJobNowOrSoon(carer) && !Minds.PostureSeam.Engaged(carer);
    }

    internal static bool Attended(Map map, Pawn patient, Job except = null)
    {
        return map.mapPawns.FreeColonistsSpawned.Any(c => c != patient && c.jobs != null && (CareTarget(c.CurJob) == patient
            || c.jobs.jobQueue.Any(queued => queued.job != except && CareTarget(queued.job) == patient)));
    }

    private static Pawn CareTarget(Job job) => IsTreatJob(job?.def) ? (job.def == JobDefOf.FeedPatient ? job.targetB : job.targetA).Pawn : null;

    private static bool Treating(Pawn doctor)
    {
        return IsTreatJob(doctor.CurJobDef) || doctor.jobs.jobQueue.Any(queued => IsTreatJob(queued.job.def));
    }

    private static bool IsTreatJob(JobDef def)
    {
        return def == JobDefOf.Rescue || def == JobDefOf.TendPatient || def == JobDefOf.FeedPatient;
    }

    internal static bool HasMedicalBed(Map map)
    {
        return map.listerBuildings.allBuildingsColonist.OfType<Building_Bed>().Any(bed => bed.Medical && bed.def.building.bed_humanlike && !bed.ForPrisoners);
    }

    internal static string PlaceMedicalSpot(Map map, IntVec3 anchor, ColonyMindComponent state, int now, int pawnId)
    {
        medicalSpot ??= DefDatabase<ThingDef>.GetNamedSilentFail(MedicalSpotDef);
        if (medicalSpot == null)
        {
            return null;
        }
        foreach ((IntVec3 cell, Rot4 rot, string where) in SpotPlacement.Cells(map, anchor, state, medicalSpot))
        {
            if (GenAdj.OccupiedRect(cell, rot, medicalSpot.size).Cells.Any(c => !c.InBounds(map) || BuildPlanner.HasConstruction(map, c) || !c.Standable(map) || c.GetFirstItem(map) != null))
            {
                continue;
            }
            if (BuildService.Spawn(state, medicalSpot, cell, rot, MedicalSpotKind, pawnId, now) is Building_Bed bed)
            {
                bed.Medical = true;
                return where;
            }
        }
        return null;
    }

    internal static int Release(Map map, ColonyMindComponent state)
    {
        Area area = RetreatArea(map, state);
        int freed = 0;
        if (area != null)
        {
            foreach (Pawn colonist in ColonyNeeds.ColonistsOf(map))
            {
                if (colonist.playerSettings != null && colonist.playerSettings.AreaRestrictionInPawnCurrentMap == area)
                {
                    colonist.playerSettings.AreaRestrictionInPawnCurrentMap = null;
                    freed++;
                }
            }
            foreach (Pawn animal in map.mapPawns.SpawnedColonyAnimals.ToList())
            {
                if (animal.playerSettings != null && animal.playerSettings.AreaRestrictionInPawnCurrentMap == area)
                {
                    animal.playerSettings.AreaRestrictionInPawnCurrentMap = null;
                }
            }
            area.Delete();
        }
        state.retreatAreaId = -1;
        state.retreatUntil = -1;
        state.retreatBy = -1;
        state.retreatThreat = -1;
        return freed;
    }

    internal static bool RetreatOver(Map map, ColonyMindComponent state, int now)
    {
        if (state.retreatAreaId < 0)
        {
            return false;
        }
        Pawn predator = map.mapPawns.AllPawnsSpawned.FirstOrDefault(pawn => pawn.thingIDNumber == state.retreatThreat);
        if (predator == null || predator.Dead || predator.Downed)
        {
            return true;
        }
        if (Wildlife.Hostile(predator))
        {
            state.retreatUntil = System.Math.Max(state.retreatUntil, now + (int)(PlannerWeights.Crisis.RetreatHoldHours * GenDate.TicksPerHour));
            return false;
        }
        return now >= state.retreatUntil;
    }

    internal static int ReleaseStrained(Map map, ColonyMindComponent state)
    {
        Area area = RetreatArea(map, state);
        if (area == null)
        {
            return 0;
        }
        int freed = 0;
        foreach (Pawn colonist in ColonyNeeds.ColonistsOf(map).Where(pawn => pawn.playerSettings?.AreaRestrictionInPawnCurrentMap == area && Strained(map, pawn, area)))
        {
            colonist.playerSettings.AreaRestrictionInPawnCurrentMap = null;
            freed++;
        }
        return freed;
    }

    private static bool Strained(Map map, Pawn pawn, Area area)
    {
        if (pawn.health.hediffSet.HasHediff(HediffDefOf.Heatstroke) || pawn.health.hediffSet.HasHediff(HediffDefOf.Hypothermia))
        {
            return true;
        }
        return pawn.needs?.food?.CurCategory >= HungerCategory.UrgentlyHungry
            && !map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).Any(thing => thing.Spawned && area[thing.Position] && ColonyNeeds.IsFood(thing.def) && !thing.IsForbidden(Faction.OfPlayer));
    }

    private static Area_Allowed AreaFor(Map map)
    {
        if (!map.areaManager.CanMakeNewAllowed() || !map.areaManager.TryMakeNewAllowed(out Area_Allowed area))
        {
            return null;
        }
        area.SetLabel(RetreatLabel);
        foreach (Room room in map.regionGrid.AllRooms)
        {
            if (!room.ProperRoom || room.PsychologicallyOutdoors || room.Role == null || room.Role == RoomRoleDefOf.None)
            {
                continue;
            }
            foreach (IntVec3 cell in room.Cells)
            {
                area[cell] = true;
            }
        }
        foreach (Zone_Stockpile zone in map.zoneManager.AllZones.OfType<Zone_Stockpile>())
        {
            foreach (IntVec3 cell in zone.Cells.Where(cell => cell.GetThingList(map).Any(thing => ColonyNeeds.IsFood(thing.def))))
            {
                area[cell] = true;
            }
        }
        if (area.TrueCount == 0)
        {
            area.Delete();
            return null;
        }
        return area;
    }

    internal static List<Pawn> Patients(List<Pawn> colonists)
    {
        float bleed = PlannerWeights.Crisis.BleedRate;
        return colonists.Where(pawn => Living(pawn) && (pawn.health.hediffSet.BleedRateTotal > bleed || pawn.health.HasHediffsNeedingTend() || Incapacitated(pawn))).ToList();
    }

    internal static bool Incapacitated(Pawn pawn)
    {
        return pawn.Spawned && !pawn.Dead && (pawn.Downed || FeedPatientUtility.ShouldBeFed(pawn));
    }

    internal static List<Pawn> Unrested(List<Pawn> patients, List<Pawn> colonists)
    {
        WorkTypeDef rest = BedRest();
        if (rest == null) return new List<Pawn>();
        return patients.Concat(colonists.Where(pawn => pawn.Spawned && !pawn.Dead && pawn.health.hediffSet.HasImmunizableNotImmuneHediff()))
            .Distinct().Where(pawn => Authority.Able(pawn) && !pawn.Drafted && !pawn.InBed()
                && pawn.workSettings?.EverWork == true && !pawn.WorkTypeIsDisabled(rest) && pawn.workSettings.GetPriority(rest) != 1
                && HealthAIUtility.ShouldEverReceiveMedicalCareFromPlayer(pawn) && HealthAIUtility.ShouldSeekMedicalRest(pawn)).ToList();
    }

    internal static bool ArrangeRest(Pawn pawn, PawnMind mind, MindTask task, int now)
    {
        WorkTypeDef rest = BedRest();
        if (rest == null || !Authority.Able(pawn) || pawn.Drafted || pawn.workSettings?.EverWork != true || pawn.WorkTypeIsDisabled(rest)
            || PawnUtility.PlayerForcedJobNowOrSoon(pawn) || Minds.PostureSeam.Engaged(pawn)
            || !HealthAIUtility.ShouldEverReceiveMedicalCareFromPlayer(pawn) || !HealthAIUtility.ShouldSeekMedicalRest(pawn)
            || RestUtility.FindBedFor(pawn, pawn, checkSocialProperness: false) == null) return false;

        int before = pawn.workSettings.GetPriority(rest);
        if (before == 1) return true;
        if (!Priorities.Set(pawn, mind, rest, 1, now, adopt: false)) return false;

        task.work = rest.defName;
        task.set = 1;
        task.restore = before;
        Deliberation.Wake(pawn, now, urgent: true);
        return true;
    }

    internal static List<Pawn> Wards(Map map)
    {
        return map.mapPawns.PrisonersOfColonySpawned.Where(Incapacitated).ToList();
    }

    internal static bool Diseased(Pawn pawn)
    {
        return pawn.health.hediffSet.hediffs.Any(hediff => hediff.def.isInfection || hediff.def.lethalSeverity > 0f);
    }

    internal static MedicalCareCategory Care(Pawn pawn, ColonyNeeds needs)
    {
        CrisisWeights w = PlannerWeights.Crisis;
        if (TicksToDeath(pawn) < w.CareCriticalHours * GenDate.TicksPerHour)
        {
            return MedicalCareCategory.Best;
        }
        if (needs.Available(ThingDefOf.MedicineHerbal) > 0)
        {
            return MedicalCareCategory.HerbalOrWorse;
        }
        return needs.Available(ThingDefOf.MedicineIndustrial) + needs.Available(ThingDefOf.MedicineUltratech) > w.CareReserve ? MedicalCareCategory.NormalOrWorse : MedicalCareCategory.NoMeds;
    }

    internal static List<(Pawn pawn, MedicalCareCategory care)> CareDue(ColonyNeeds needs, ColonyMindComponent state)
    {
        var due = new List<(Pawn, MedicalCareCategory)>();
        if (CareOff)
        {
            return due;
        }
        MedicalCareCategory standard = Find.PlaySettings.defaultCareForColonist;
        HashSet<Pawn> patients = Patients(needs.Colonists).ToHashSet();
        foreach (Pawn pawn in needs.Colonists.Where(p => Living(p) && p.playerSettings != null))
        {
            MedicalCareCategory current = pawn.playerSettings.medCare;
            bool ours = state.careSet.TryGetValue(pawn.thingIDNumber, out int set) && set == (int)current;
            MedicalCareCategory care = patients.Contains(pawn) ? Care(pawn, needs) : standard;
            if (care != current && (ours || current == standard && patients.Contains(pawn)))
            {
                due.Add((pawn, care));
            }
        }
        return due;
    }

    internal static List<string> SetCare(ColonyNeeds needs, ColonyMindComponent state)
    {
        var changed = new List<string>();
        MedicalCareCategory standard = Find.PlaySettings.defaultCareForColonist;
        foreach ((Pawn pawn, MedicalCareCategory care) in CareDue(needs, state))
        {
            pawn.playerSettings.medCare = care;
            if (care == standard)
            {
                state.careSet.Remove(pawn.thingIDNumber);
            }
            else
            {
                state.careSet[pawn.thingIDNumber] = (int)care;
            }
            changed.Add("Minds_CareTo".Translate(pawn.LabelShort, care.GetLabel()).Resolve());
        }
        foreach (int stale in state.careSet.Where(entry => needs.Colonists.FirstOrDefault(p => p.thingIDNumber == entry.Key)?.playerSettings?.medCare is not { } now || (int)now != entry.Value).Select(entry => entry.Key).ToList())
        {
            state.careSet.Remove(stale);
        }
        return changed;
    }

    internal static WorkTypeDef BedRest()
    {
        return bedRest ??= DefDatabase<WorkTypeDef>.GetNamedSilentFail(BedRestWork);
    }

    internal static bool HerbalBilled(Map map)
    {
        return map.listerBuildings.allBuildingsColonist.OfType<IBillGiver>()
            .Any(giver => giver.BillStack != null && giver.BillStack.Bills.Any(bill => bill.recipe.ProducedThingDef == ThingDefOf.MedicineHerbal && !bill.suspended));
    }

    internal static (string bench, int healroot) Medicine(Map map, ColonyNeeds needs, Pawn doctor, ColonyMindComponent state, int now)
    {
        if (!state.cooldowns.Ready(Cooldowns.MedicineBill, now, GenDate.TicksPerDay))
        {
            return (null, 0);
        }
        foreach (Building building in map.listerBuildings.allBuildingsColonist)
        {
            if (building is not Building_WorkTable table || table.billStack == null)
            {
                continue;
            }
            RecipeDef recipe = building.def.AllRecipes.FirstOrDefault(def => def.ProducedThingDef == ThingDefOf.MedicineHerbal && def.AvailableNow);
            if (recipe == null)
            {
                continue;
            }
            BillService.Ensure(table, recipe, BillRepeatModeDefOf.TargetCount, System.Math.Max(1, needs.MedicineWanted), 0, true, false, Concerns.Hospital, doctor, state, out bool made);
            if (made)
            {
                state.cooldowns.Mark(Cooldowns.MedicineBill, now);
                return (building.def.label, 0);
            }
        }
        int plants = Healroot(map);
        if (plants > 0)
        {
            state.cooldowns.Mark(Cooldowns.MedicineBill, now);
        }
        return (null, plants);
    }

    private static int Healroot(Map map)
    {
        float radius = PlannerWeights.Supply.HealrootRadius;
        IntVec3 anchor = BuildPlanner.Anchor(map);
        int marked = 0;
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Plant))
        {
            if (thing is not Plant plant || plant.def.plant.harvestedThingDef != ThingDefOf.MedicineHerbal || plant.Position.Fogged(map) || !plant.Position.InHorDistOf(anchor, radius) || plant.YieldNow() <= 0)
            {
                continue;
            }
            if (map.designationManager.DesignationOn(plant, DesignationDefOf.HarvestPlant) != null || map.designationManager.DesignationOn(plant, DesignationDefOf.CutPlant) != null)
            {
                continue;
            }
            map.designationManager.AddDesignation(new Designation(plant, DesignationDefOf.HarvestPlant));
            marked++;
        }
        return marked;
    }

    internal static List<ThingDef> RawStock(ColonyNeeds needs)
    {
        return needs.Items.Keys.Where(def => ColonyNeeds.IsRawFood(def) && ColonyNeeds.IsFood(def) && !def.IsCorpse
            && FoodUtility.GetMeatSourceCategory(def) != MeatSourceCategory.Humanlike).ToList();
    }

    private static bool AllowsRaw(Pawn pawn, List<ThingDef> raw)
    {
        FoodPolicy policy = pawn.foodRestriction?.CurrentFoodPolicy;
        return policy == null || raw.Any(def => policy.Allows(def) && pawn.WillEat(def));
    }

    internal static bool RawOpen(ColonyNeeds needs)
    {
        List<ThingDef> raw = RawStock(needs);
        return raw.Count == 0 || needs.Colonists.All(pawn => AllowsRaw(pawn, raw));
    }

    internal static int RawFood(ColonyNeeds needs, ColonyMindComponent state, int now)
    {
        FoodRestrictionDatabase database = Current.Game?.foodRestrictionDatabase;
        List<ThingDef> raw = RawStock(needs);
        if (database == null || raw.Count == 0)
        {
            return 0;
        }
        FoodPolicy policy = database.AllFoodRestrictions.OrderByDescending(candidate => raw.Count(candidate.Allows)).FirstOrDefault(candidate => raw.Any(candidate.Allows));
        int changed = 0;
        foreach (Pawn colonist in needs.Colonists)
        {
            if (policy != null && colonist.foodRestriction != null && colonist.foodRestriction.CurrentFoodPolicy != policy && !AllowsRaw(colonist, raw))
            {
                colonist.foodRestriction.CurrentFoodPolicy = policy;
                changed++;
            }
        }
        state.cooldowns.Mark(Cooldowns.RawFood, now);
        return changed;
    }

    internal static bool HasMealStockpile(Map map, ColonyMindComponent state)
    {
        var zones = new HashSet<int>(map.zoneManager.AllZones.Select(zone => zone.ID));
        return state.placements.Any(placement => placement.kind == MealStockpileKind && zones.Contains(placement.zoneId));
    }

    internal static (int cells, string room) MealStockpile(Map map, ColonyMindComponent state, int now, int pawnId)
    {
        foreach (string role in new[] { RoomPlanner.Dining, RoomPlanner.Kitchen, RoomPlanner.Workshop })
        {
            PlannedRoom room = RoomPlanner.Planned(state, role);
            int cells = room == null || !RoomPlanner.Built(map, room) ? 0 : PlaceMealStockpile(map, room, state, now, pawnId);
            if (cells > 0)
            {
                return (cells, ColonyMindComponent.PlanKindLabel(role));
            }
        }
        return (0, null);
    }

    private static int PlaceMealStockpile(Map map, PlannedRoom room, ColonyMindComponent state, int now, int pawnId)
    {
        CellRect interior = room.rect.ContractedBy(1);
        if (interior.Cells.Any(cell => map.zoneManager.ZoneAt(cell) is Zone_Stockpile))
        {
            return 0;
        }
        List<IntVec3> free = interior.Cells.Where(cell => map.zoneManager.ZoneAt(cell) == null && cell.GetEdifice(map) == null).ToList();
        if (free.Count == 0)
        {
            return 0;
        }
        Zone_Stockpile zone = ZoneService.Stockpile(state, StorageSettingsPreset.DefaultStockpile,
            free.OrderBy(cell => cell.DistanceToSquared(interior.CenterCell)).Take(PlannerWeights.Crisis.MealStockpileCells), settings =>
            {
                ZoneService.Allow(settings, MealDefs(), true);
                settings.Priority = StoragePriority.Important;
            }, MealStockpileKind, free[0], pawnId, now);
        return zone?.CellCount ?? 0;
    }

    private static List<ThingDef> MealDefs()
    {
        return mealDefs ??= DefDatabase<ThingDef>.AllDefsListForReading.Where(def => def.ingestible != null && def.ingestible.IsMeal && def.ingestible.HumanEdible).ToList();
    }

    internal static Pawn NearestHauler(List<Pawn> colonists, Building stove)
    {
        return PawnPick.Best(colonists.Where(pawn => pawn.needs?.rest != null), WorkTypeDefOf.Hauling, stove?.Position);
    }
}
