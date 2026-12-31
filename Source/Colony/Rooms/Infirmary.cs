using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal static class Infirmary
{
    internal const string Kind = "infirmary";

    private static InfirmaryLimits Limits => CapacityContract.Current?.Infirmary;

    internal static bool Proper(Building_Bed bed)
    {
        Room room = RoomFacts.RoomOf(bed);
        return bed.Medical && Limits != null && RoomFacts.Enclosed(room) && RoomFacts.Lit(bed.Map, bed.Position)
            && RoomFacts.Cleanliness(room) >= Limits.MinCleanliness && RoomFacts.Heat(room).Any();
    }

    internal static bool Ready(Map map) => map.listerBuildings.AllBuildingsColonistOfClass<Building_Bed>().Any(Proper);

    private static bool Sheltered(Building_Bed bed) => RoomFacts.Enclosed(RoomFacts.RoomOf(bed))
        && GenAdj.OccupiedRect(bed).Cells.All(cell => cell.Roofed(bed.Map));

    private static bool Ordinary(Building_Bed bed) => bed.Spawned && bed.Faction == Faction.OfPlayer
        && ColonyNeeds.IsColonistBed(bed) && !bed.ForSlaves && !bed.IsForbidden(Faction.OfPlayer) && Sheltered(bed);

    internal static bool CanMark(ColonyMindComponent state, Building_Bed bed)
    {
        return Ordinary(bed) && bed.def.building.bed_canBeMedical && bed.OwnersForReading.Count == 0
            && !state.cooldowns.Marked(Cooldowns.InfirmaryBed, bed.thingIDNumber)
            && !state.map.reservationManager.IsReserved(bed) && !state.map.physicalInteractionReservationManager.IsReserved(bed)
            && Enumerable.Range(0, bed.SleepingSlotsCount).All(slot => bed.GetCurOccupant(slot) == null);
    }

    internal static bool MarkMedical(ColonyMindComponent state, Building_Bed bed, int now)
    {
        if (!CanMark(state, bed)) return false;
        int slots = state.map.listerBuildings.AllBuildingsColonistOfClass<Building_Bed>().Where(Ordinary).Sum(b => b.SleepingSlotsCount);
        if (slots - bed.SleepingSlotsCount < ColonyNeeds.ColonistsOf(state.map).Count) return false;
        bed.Medical = true;
        state.cooldowns.Mark(Cooldowns.InfirmaryBed, now, bed.thingIDNumber);
        return true;
    }

    internal static Building_Bed Best(Map map, Pawn patient = null) => map.listerBuildings.AllBuildingsColonistOfClass<Building_Bed>()
        .Where(bed => Proper(bed) && bed.AnyUnoccupiedSleepingSlot && (patient == null || RestUtility.CanUseBedNow(bed, patient, false)))
        .OrderBy(bed => patient == null ? 0 : bed.Position.DistanceToSquared(patient.Position)).ThenBy(bed => bed.thingIDNumber).FirstOrDefault();

    internal static IntVec3 Quarters(ColonyMindComponent state)
    {
        List<PlannedRoom> homes = state.rooms.Where(r => r.role is BuildPlanner.Barracks or RoomPlanner.Bedroom).ToList();
        return homes.Count == 0 ? IntVec3.Invalid : new IntVec3((int)homes.Average(r => r.rect.CenterCell.x), 0, (int)homes.Average(r => r.rect.CenterCell.z));
    }

    internal static bool Near(ColonyMindComponent state, CellRect rect)
    {
        if (SettlementPlanner.District(state.map, RoomPlanner.Hospital) is CellRect medical)
        {
            return medical.ExpandedBy(SettlementConfig.Current.Plan.PathCells).Contains(rect.CenterCell);
        }
        IntVec3 quarters = Quarters(state);
        return !quarters.IsValid || Limits == null || rect.ClosestCellTo(quarters).DistanceTo(quarters) <= Limits.NearQuarters;
    }

    internal static void Tick(ColonyMindComponent state, int now)
    {
        Map map = state.map;
        if (Limits == null || !ColonyMindComponent.Enabled || !map.IsPlayerHome || !state.cooldowns.Ready(Cooldowns.Infirmary, now, (int)Limits.FitTicks)) return;
        state.cooldowns.Mark(Cooldowns.Infirmary, now);
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map).ToList();
        ProvideShelteredBed(state, colonists, now);
        if (ColdShelter.AtRisk(map)) return;
        Pawn actor = PawnPick.Best(colonists, WorkTypeDefOf.Construction);
        if (actor == null) return;
        int fitted = Fit(map, colonists, state, now, actor.thingIDNumber);
        if (fitted > 0)
            DecisionRecord.Write(actor, Concerns.Hospital, "Minds_DoFitInfirmary".Translate(fitted).Resolve(), "Minds_FitInfirmaryReason".Translate().Resolve());
    }

    private static void ProvideShelteredBed(ColonyMindComponent state, List<Pawn> colonists, int now)
    {
        List<Pawn> patients = colonists.Where(p => p.Spawned && HealthAIUtility.ShouldSeekMedicalRest(p)
            && HealthAIUtility.ShouldEverReceiveMedicalCareFromPlayer(p)).ToList();
        if (patients.Count == 0) return;
        List<Building_Bed> beds = state.map.listerBuildings.AllBuildingsColonistOfClass<Building_Bed>().ToList();
        patients.RemoveAll(patient => beds.Any(bed => bed.Medical && Sheltered(bed) && Accessible(bed, patient, colonists)));
        if (patients.Count == 0) return;
        Building_Bed available = RoomPlanner.UnmarkedHospitalBeds(state.map, state)
            .FirstOrDefault(bed => patients.Any(patient => Accessible(bed, patient, colonists)));
        bool fallback = available == null;
        if (fallback)
        {
            if (beds.Any(bed => state.cooldowns.Marked(Cooldowns.InfirmaryFallback, bed.thingIDNumber))
                || colonists.Any(pawn => pawn.ownership?.OwnedBed is not Building_Bed owned || !Ordinary(owned))) return;
            available = beds.Where(bed => CanMark(state, bed) && InPlannedBarracks(state, bed))
                .OrderBy(bed => bed.thingIDNumber).FirstOrDefault(bed => patients.Any(patient => Accessible(bed, patient, colonists)));
        }
        if (available == null || !MarkMedical(state, available, now)) return;
        if (fallback) state.cooldowns.Mark(Cooldowns.InfirmaryFallback, now, available.thingIDNumber);
        if ((PawnPick.Best(colonists, WorkTypeDefOf.Doctor) ?? colonists.FirstOrDefault(Authority.Able)) is Pawn actor)
        {
            DecisionRecord.Write(actor, Concerns.Hospital, "Minds_DoShelteredCareBed".Translate(available.LabelShort).Resolve(),
                "Minds_ShelteredCareBedReason".Translate().Resolve());
        }
        state.Dirty(ViewDirty.World | ViewDirty.People);
    }

    private static bool InPlannedBarracks(ColonyMindComponent state, Building_Bed bed)
    {
        return state.rooms.Any(room => room.role == BuildPlanner.Barracks && room.rect.ContractedBy(1).Contains(bed.Position))
            && state.placements.Any(placed => placed.kind == "bed" && placed.cell == bed.Position
                && placed.def == bed.def && placed.stuff == bed.Stuff && placed.rot == bed.Rotation);
    }

    private static bool Accessible(Building_Bed bed, Pawn patient, List<Pawn> colonists)
    {
        if (!patient.SafeTemperatureRange().Includes(bed.Position.GetTemperature(bed.Map))
            || bed.IsForbidden(patient) || !RestUtility.CanUseBedNow(bed, patient, false)) return false;
        if (patient.CurrentBed() == bed) return true;
        if (!patient.Downed) return patient.CanReserveAndReach(bed, PathEndMode.OnCell, Danger.Some);
        return colonists.Any(carer => Authority.Able(carer) && !carer.Drafted && !bed.IsForbidden(carer)
            && carer.CanReach(patient, PathEndMode.Touch, Danger.Some) && carer.CanReserveAndReach(bed, PathEndMode.OnCell, Danger.Some));
    }

    private static int Fit(Map map, List<Pawn> colonists, ColonyMindComponent state, int now, int pawnId)
    {
        int placed = 0;
        foreach (PlannedRoom room in state.rooms.Where(r => r.role == RoomPlanner.Hospital && RoomPlanner.Built(map, r)))
        {
            List<IntVec3> inside = room.rect.ContractedBy(1).Cells.Where(c => c.InBounds(map)).ToList();
            Renovation.Home(map, inside);
            if (!inside.Any(c => RoomFacts.Lit(map, c)) && !RoomPlanner.ThingsInside(map, room).Any(t => (t.def.entityDefToBuild as ThingDef ?? t.def).GetCompProperties<CompProperties_Glower>() != null)
                && Lamp(map) is ThingDef lamp)
                placed += ColdShelter.PlaceInside(map, room, lamp, 1, state, now, pawnId, Kind);
            float target = colonists.Count == 0 ? Limits.MinTemperature : Math.Max(Limits.MinTemperature, colonists.Max(p => p.ComfortableTemperatureRange().min));
            float low = Low(map);
            if (low < target) placed += ColdShelter.PlaceHeat(map, room, target, low, Limits.FuelDays, state, now, pawnId, Kind);
        }
        return placed;
    }

    private static float Low(Map map)
    {
        TemperatureForecast forecast = WeatherForecast.Of(map);
        int abs = Find.TickManager.TicksAbs;
        int hours = Math.Min(WeatherForecast.HorizonHours, (int)(Limits.HorizonDays * GenDate.HoursPerDay));
        return Enumerable.Range(0, hours).Min(h => forecast.At(abs + h * GenDate.TicksPerHour));
    }

    private static ThingDef Lamp(Map map)
    {
        bool powered = map.powerNetManager.AllNetsListForReading.Any(net => net.HasActivePowerSource);
        return DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.category == ThingCategory.Building && d.BuildableByPlayer && d.IsResearchFinished && BuildPlanner.Buildable(d)
                && d.GetCompProperties<CompProperties_Glower>() is CompProperties_Glower glow && glow.glowRadius >= Limits.LampRadius && !DarklightUtility.IsDarklight(glow.glowColor.ToColor)
                && (d.GetCompProperties<CompProperties_Power>() == null || powered) && d.size == IntVec2.One)
            .OrderBy(d => d.CostListAdjusted(GenStuff.DefaultStuffFor(d), false).Sum(c => c.count * c.thingDef.BaseMarketValue)).ThenBy(d => d.defName, StringComparer.Ordinal).FirstOrDefault();
    }
}
