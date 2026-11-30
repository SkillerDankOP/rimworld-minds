using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal static class CrisisPlanner
{
    internal const string RetreatLabel = "Minds retreat";
    internal const string MealStockpileKind = "mealstockpile";
    internal const string MedicalSpotKind = "medicalspot";
    private const string BedRestWork = "PatientBedRest";
    private const string MedicalSpotDef = "SleepingSpot";

    private static List<WorkGiver_Scanner> careGivers;
    private static readonly Dictionary<(int patient, JobDef job), int> lastCare = new();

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
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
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
        ColonyView view = ColonyMindComponent.Enabled ? ColonyMindComponent.For(map)?.View(now) : null;
        if ((view?.Inputs.NutritionDays ?? ColonyNeeds.Compute(map).NutritionDays) < PlannerWeights.Supply.UrgentFoodDays)
        {
            return FoodCrisis;
        }
        if (view == null)
        {
            return null;
        }
        if (view.Climate.UnsafeHeat)
        {
            return HeatCrisis;
        }
        return view.Climate.UnsafeCold ? ColdCrisis : null;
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

    internal static JobDef Treat(Pawn doctor, Pawn patient, int now)
    {
        if (doctor.jobs == null || doctor.Drafted || Treating(doctor))
        {
            return null;
        }
        float bleed = PlannerWeights.Crisis.BleedRate;
        foreach (WorkGiver_Scanner scanner in CareGivers())
        {
            if (doctor.WorkTypeIsDisabled(scanner.def.workType) || scanner.ShouldSkip(doctor) || !scanner.HasJobOnThing(doctor, patient))
            {
                continue;
            }
            Job job = scanner.JobOnThing(doctor, patient);
            if (job == null || Recent(patient, job.def, now))
            {
                continue;
            }
            bool urgent = patient.Downed || patient.health.hediffSet.BleedRateTotal > bleed;
            if (doctor.jobs.TryTakeOrderedJob(job, JobTag.Misc, requestQueueing: !urgent))
            {
                lastCare[(patient.thingIDNumber, job.def)] = now;
                return job.def;
            }
        }
        return null;
    }

    private static bool Recent(Pawn patient, JobDef def, int now)
    {
        if (lastCare.Count > 256)
        {
            foreach (var stale in lastCare.Where(entry => now - entry.Value >= GenDate.TicksPerDay).Select(entry => entry.Key).ToList())
            {
                lastCare.Remove(stale);
            }
        }
        return lastCare.TryGetValue((patient.thingIDNumber, def), out int last) && now - last < GenDate.TicksPerHour;
    }

    internal static int DispatchCare(Map map, ColonyMindComponent state, List<Pawn> colonists, int now)
    {
        int sent = 0;
        foreach (Pawn patient in Untreated(colonists).Where(p => !Attended(map, p))
            .OrderByDescending(p => p.Downed && !p.InBed()).ThenByDescending(p => p.health.hediffSet.BleedRateTotal))
        {
            List<Pawn> carers = colonists.Where(c => Carer(c, patient))
                .OrderBy(c => c.workSettings.GetPriority(WorkTypeDefOf.Doctor)).ThenBy(c => c.Position.DistanceToSquared(patient.Position)).ToList();
            if (carers.Count > 0 && patient.Downed && !patient.InBed() && !Recent(patient, null, now)
                && RestUtility.FindBedFor(patient, carers[0], checkSocialProperness: false) == null)
            {
                lastCare[(patient.thingIDNumber, null)] = now;
                PlaceMedicalSpot(map, BuildPlanner.Anchor(map), state, now, carers[0].thingIDNumber);
            }
            foreach (Pawn carer in carers)
            {
                JobDef job = Treat(carer, patient, now);
                if (job == null)
                {
                    continue;
                }
                string phrase = job == JobDefOf.Rescue ? "Minds_DoRescue" : job == JobDefOf.FeedPatient ? "Minds_DoFeed" : "Minds_DoTend";
                Narrative.Chronicle.Add(Narrative.Chronicle.Decision, carer, phrase.Translate(patient.LabelShort).Resolve().CapitalizeFirst() + ".",
                    "Minds_ConcernPatient".Translate(patient.LabelShort).Resolve());
                sent++;
                break;
            }
        }
        return sent;
    }

    private static bool Carer(Pawn carer, Pawn patient)
    {
        return carer != patient && Authority.Able(carer) && !carer.Drafted && carer.Awake() && carer.workSettings?.EverWork == true
            && !carer.WorkTypeIsDisabled(WorkTypeDefOf.Doctor) && carer.workSettings.GetPriority(WorkTypeDefOf.Doctor) > 0
            && !PawnUtility.PlayerForcedJobNowOrSoon(carer) && !Minds.PostureSeam.Engaged(carer);
    }

    private static bool Attended(Map map, Pawn patient)
    {
        return map.mapPawns.FreeColonistsSpawned.Any(c => c != patient && c.jobs != null && ((IsTreatJob(c.CurJobDef) && c.CurJob.targetA.Thing == patient)
            || c.jobs.jobQueue.Any(queued => IsTreatJob(queued.job.def) && queued.job.targetA.Thing == patient)));
    }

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
            if (BuildPlanner.Spawn(map, medicalSpot, cell, rot, MedicalSpotKind, state, now, pawnId) is Building_Bed bed)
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
        return colonists.Where(pawn => pawn.health != null && (pawn.health.hediffSet.BleedRateTotal > bleed || pawn.health.HasHediffsNeedingTend() || Incapacitated(pawn))).ToList();
    }

    internal static bool Incapacitated(Pawn pawn)
    {
        return pawn.Spawned && !pawn.Dead && (pawn.Downed || FeedPatientUtility.ShouldBeFed(pawn));
    }

    internal static List<Pawn> Unrested(List<Pawn> patients)
    {
        WorkTypeDef rest = BedRest();
        return rest == null ? new List<Pawn>() : patients.Where(pawn => !pawn.Downed && pawn.workSettings?.EverWork == true && !pawn.WorkTypeIsDisabled(rest) && pawn.workSettings.GetPriority(rest) != 1).ToList();
    }

    internal static List<Pawn> Wards(Map map)
    {
        return map.mapPawns.PrisonersOfColonySpawned.Where(Incapacitated).ToList();
    }

    internal static bool Diseased(Pawn pawn)
    {
        return pawn.health.hediffSet.hediffs.Any(hediff => hediff.def.isInfection || hediff.def.lethalSeverity > 0f);
    }

    internal static MedicalCareCategory Care(ColonyNeeds needs)
    {
        if (needs.Available(ThingDefOf.MedicineIndustrial) > 0)
        {
            return MedicalCareCategory.NormalOrWorse;
        }
        return needs.Available(ThingDefOf.MedicineHerbal) > 0 ? MedicalCareCategory.HerbalOrWorse : MedicalCareCategory.NoMeds;
    }

    internal static List<Pawn> CareBelow(ColonyNeeds needs, ColonyMindComponent state)
    {
        MedicalCareCategory care = Care(needs);
        return needs.Colonists.Where(pawn => pawn.playerSettings != null && pawn.playerSettings.medCare < care).ToList();
    }

    internal static int RaiseCare(ColonyNeeds needs, ColonyMindComponent state)
    {
        MedicalCareCategory care = Care(needs);
        List<Pawn> below = CareBelow(needs, state);
        foreach (Pawn pawn in below)
        {
            pawn.playerSettings.medCare = care;
        }
        return below.Count;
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
        if (now - state.lastMedicineTick < GenDate.TicksPerDay)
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
            RoomPlanner.Ensure(table, recipe, BillRepeatModeDefOf.TargetCount, System.Math.Max(1, needs.MedicineWanted), 0, true, false, Concerns.Hospital, doctor, state, out bool made);
            if (made)
            {
                state.lastMedicineTick = now;
                return (building.def.label, 0);
            }
        }
        int plants = Healroot(map);
        if (plants > 0)
        {
            state.lastMedicineTick = now;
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
        state.lastRawFoodTick = now;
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
        var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(zone);
        zone.settings.filter.SetDisallowAll();
        foreach (ThingDef meal in MealDefs())
        {
            zone.settings.filter.SetAllow(meal, true);
        }
        zone.settings.Priority = StoragePriority.Important;
        foreach (IntVec3 cell in free.OrderBy(cell => cell.DistanceToSquared(interior.CenterCell)).Take(PlannerWeights.Crisis.MealStockpileCells))
        {
            zone.AddCell(cell);
        }
        if (zone.CellCount == 0)
        {
            zone.Delete();
            return 0;
        }
        state.Record(MealStockpileKind, null, null, free[0], Rot4.North, now, zone.ID, pawnId);
        return zone.CellCount;
    }

    private static List<ThingDef> MealDefs()
    {
        return mealDefs ??= DefDatabase<ThingDef>.AllDefsListForReading.Where(def => def.ingestible != null && def.ingestible.IsMeal && def.ingestible.HumanEdible).ToList();
    }

    internal static Pawn NearestHauler(List<Pawn> colonists, Building stove)
    {
        return colonists
            .Where(pawn => Authority.Able(pawn) && pawn.workSettings?.EverWork == true && pawn.needs?.rest != null && !pawn.WorkTypeIsDisabled(WorkTypeDefOf.Hauling))
            .OrderBy(pawn => Idle(pawn) ? 0 : 1)
            .ThenBy(pawn => stove == null ? 0 : pawn.Position.DistanceToSquared(stove.Position))
            .FirstOrDefault();
    }

    private static bool Idle(Pawn pawn)
    {
        return pawn.CurJob == null || pawn.CurJobDef == JobDefOf.Wait || pawn.CurJobDef == JobDefOf.Wait_Wander || pawn.CurJobDef == JobDefOf.GotoWander;
    }
}
