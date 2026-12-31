using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal static class PrisonPlan
{
    internal const string SpotKind = "prisonspot";
    private const string SpotDef = "SleepingSpot";

    internal static List<Pawn> Capturable(Map map)
    {
        return map.mapPawns.AllPawnsSpawned.Where(pawn => pawn.Spawned && !pawn.Dead && pawn.Downed && pawn.RaceProps.Humanlike
            && pawn.Faction != null && pawn.Faction != Faction.OfPlayer && pawn.HostFaction != Faction.OfPlayer
            && pawn.guest?.Recruitable != false && !pawn.IsPrisoner && !pawn.IsSlave).ToList();
    }

    internal static List<Pawn> Unasked(Map map)
    {
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        Pawn warden = Warden(colonists) ?? colonists.FirstOrDefault();
        return map.mapPawns.PrisonersOfColonySpawned.Where(pawn => pawn.guest != null && pawn.guest.Recruitable
            && pawn.guest.ExclusiveInteractionMode != Society.Captives.Choose(warden, pawn, out _, out _)).ToList();
    }

    internal static bool HasSpot(Map map)
    {
        return map.listerBuildings.allBuildingsColonist.OfType<Building_Bed>().Any(bed => bed.ForPrisoners && bed.def.building.bed_humanlike);
    }

    internal static Building_Bed Spot(Map map)
    {
        return map.listerBuildings.allBuildingsColonist.OfType<Building_Bed>().FirstOrDefault(bed => bed.ForPrisoners && bed.def.building.bed_humanlike);
    }

    internal static bool RestoreCell(Map map)
    {
        Building_Bed spot = Spot(map);
        if (spot == null || spot.Position.IsInPrisonCell(map))
        {
            return false;
        }
        spot.Position.GetRoom(map)?.Notify_RoomShapeChanged();
        return spot.Position.IsInPrisonCell(map);
    }

    internal static string PlaceSpot(Map map, IntVec3 anchor, ColonyMindComponent state, int now, int pawnId)
    {
        ThingDef spot = DefDatabase<ThingDef>.GetNamedSilentFail(SpotDef);
        if (spot == null)
        {
            return null;
        }
        foreach (Room room in map.regionGrid.AllRooms.Where(room => room.ProperRoom && !room.IsHuge && room.Cells.Any(cell => cell.DistanceToEdge(map) > 3))
            .OrderBy(room => room.Cells.Any(cell => cell.GetEdifice(map) is Building_Bed) ? 1 : 0)
            .ThenBy(room => room.Cells.First().DistanceToSquared(anchor)))
        {
            if (room.IsPrisonCell || SupportsColonyUse(map, room))
            {
                continue;
            }
            foreach (IntVec3 cell in room.Cells.OrderBy(cell => cell.DistanceToSquared(anchor)))
            {
                if (!cell.Standable(map) || cell.GetFirstItem(map) != null || map.thingGrid.ThingsAt(cell).Any(thing => thing is Building || thing is Blueprint || thing is Frame))
                {
                    continue;
                }
                if (BuildService.Spawn(state, spot, cell, Rot4.North, SpotKind, pawnId, now) is Building_Bed placed)
                {
                    placed.ForPrisoners = true;
                    room.Notify_RoomShapeChanged();
                    return room.Role?.label ?? "the colony";
                }
            }
        }
        Log.Warning($"{MindsMod.Tag} no room took a prisoner spot: {map.regionGrid.AllRooms.Count(room => room.ProperRoom && !room.IsHuge)} rooms");
        return null;
    }

    private static bool SupportsColonyUse(Map map, Room room)
    {
        var stores = new HashSet<SlotGroup>();
        foreach (IntVec3 cell in room.Cells)
        {
            SlotGroup store = map.haulDestinationManager.SlotGroupAt(cell);
            if (store != null && stores.Add(store) && store.parent.HaulDestinationEnabled
                && (store.parent is not Thing owner || owner.Faction == Faction.OfPlayer)
                && store.Settings.Priority > StoragePriority.Unstored && store.Settings.filter.AllowedThingDefs.Any(ColonyNeeds.IsFood))
            {
                return true;
            }
            foreach (Thing thing in cell.GetThingList(map))
            {
                if (ColonyNeeds.IsFood(thing.def) && thing.IngestibleNow && !thing.IsDessicated() && !thing.IsForbidden(Faction.OfPlayer))
                {
                    return true;
                }
                if (thing.Faction != Faction.OfPlayer) continue;
                if (thing is Building_Bed bed && (bed.ForPrisoners || bed.Medical || bed.AnyOccupants || bed.OwnersForReading.Count > 0)
                    || thing is Building_NutrientPasteDispenser || thing is Building_WorkTable table && RoomPlanner.Cooks(table))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal static Pawn Arrestor(Map map, List<Pawn> colonists, Pawn victim, Pawn preferred)
    {
        foreach (Pawn candidate in new[] { preferred, Authority.ForWork(WorkTypeDefOf.Warden, colonists)?.Pawn }.Where(p => p != null).Distinct())
        {
            if (CanCapture(candidate, victim))
            {
                return candidate;
            }
        }
        return PawnPick.Best(colonists.Where(pawn => CanCapture(pawn, victim)), WorkTypeDefOf.Warden, victim.Position);
    }

    internal static bool CanCapture(Pawn arrestor, Pawn victim)
    {
        return arrestor != null && arrestor.jobs != null && !arrestor.Drafted && arrestor.Spawned && !arrestor.Downed
            && arrestor.workSettings?.EverWork == true && !arrestor.WorkTypeIsDisabled(WorkTypeDefOf.Warden)
            && CaptureUtility.TryGetBed(arrestor, victim, out Thing _)
            && arrestor.CanReserveAndReach(victim, PathEndMode.OnCell, Danger.Deadly);
    }

    internal static Pawn Warden(List<Pawn> colonists)
    {
        return Authority.ForWork(WorkTypeDefOf.Warden, colonists)?.Pawn;
    }


    internal static bool Arresting(Pawn pawn)
    {
        return pawn?.jobs != null && (pawn.CurJobDef == JobDefOf.Arrest || pawn.CurJobDef == JobDefOf.Capture
            || pawn.jobs.jobQueue.Any(queued => queued.job.def == JobDefOf.Arrest || queued.job.def == JobDefOf.Capture));
    }

    internal static bool Arrest(Pawn arrestor, Pawn victim)
    {
        if (arrestor == null || arrestor.jobs == null || arrestor.Drafted || !arrestor.Spawned || arrestor.Downed || victim == null)
        {
            return false;
        }
        if (Arresting(arrestor))
        {
            return false;
        }
        if (!victim.CanBeCaptured())
        {
            Log.Warning($"{MindsMod.Tag} capture refused: {victim.LabelShort} cannot be captured");
            return false;
        }
        if (!CaptureUtility.TryGetBed(arrestor, victim, out Thing bed) || !arrestor.CanReserveAndReach(victim, PathEndMode.OnCell, Danger.Deadly))
        {
            return false;
        }
        Job job = JobMaker.MakeJob(victim.CanBeArrestedBy(arrestor) ? JobDefOf.Arrest : JobDefOf.Capture, victim, bed);
        job.count = 1;
        return arrestor.jobs.TryTakeOrderedJob(job, JobTag.Misc);
    }

    internal static int Open(Map map)
    {
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        Pawn warden = Warden(colonists) ?? colonists.FirstOrDefault();
        int opened = 0;
        foreach (Pawn pawn in Unasked(map))
        {
            PrisonerInteractionModeDef mode = Society.Captives.Choose(warden, pawn, out string choice, out string reason);
            pawn.guest.SetExclusiveInteraction(mode);
            DecisionRecord.Write(warden, Society.Captives.WardenKind,
                ("Minds_DoWarden_" + choice).Translate(pawn.LabelShort).Resolve(), reason);
            NarrativeComponent.Count("warden:" + choice);
            opened += mode == PrisonerInteractionModeDefOf.AttemptRecruit ? 1 : 0;
        }
        return opened;
    }

    internal static int Wanted(ColonyMindComponent state, int colonists)
    {
        int perStage = System.Math.Max(1, PlannerWeights.Stage.ColonistsPerStage);
        int stage = System.Math.Min(Stage.Max, Stage.Reached(state) + 1);
        return System.Math.Min(Stage.Max * perStage, System.Math.Max(colonists + 1, stage * perStage));
    }
}
