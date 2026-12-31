using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Colony;

namespace WaylithMinds.Minds;

internal static class Rally
{
    internal static List<Pawn> Raiders(Pawn pawn)
    {
        var found = new List<Pawn>();
        foreach (IAttackTarget target in pawn.Map.attackTargetsCache.GetPotentialTargetsFor(pawn))
        {
            if (target.Thing is Pawn { Downed: false } foe && foe.RaceProps.Humanlike && !target.ThreatDisabled(pawn))
            {
                found.Add(foe);
            }
        }
        return found;
    }

    internal static bool Outnumbered(Pawn pawn, List<Pawn> raiders)
    {
        int near = raiders.Count(foe => foe.Position.InHorDistOf(pawn.Position, Resolve.W.RallyCells));
        int fighters = pawn.Map.mapPawns.FreeColonistsSpawned.Count(p => !p.Downed && !p.InMentalState && !p.WorkTagIsDisabled(WorkTags.Violent)
            && p.Position.InHorDistOf(pawn.Position, Resolve.W.RallyCells));
        return near > fighters * Resolve.W.RallyOdds;
    }

    private static List<Pawn> Pressed(Pawn pawn, List<Pawn> raiders, float foeCells)
    {
        return raiders.Count == 0 || Outnumbered(pawn, raiders) ? new List<Pawn>() : pawn.Map.mapPawns.FreeColonistsSpawned.Where(p => p != pawn && !p.Downed && !p.InMentalState && !p.WorkTagIsDisabled(WorkTags.Violent)
            && p.Position.InHorDistOf(pawn.Position, Resolve.W.RallyCells) && raiders.Any(foe => foe.Position.InHorDistOf(p.Position, foeCells))).ToList();
    }

    internal static bool Called(Pawn pawn)
    {
        return !pawn.WorkTagIsDisabled(WorkTags.Violent) && pawn.CurJobDef != JobDefOf.TendPatient && !ThreatResponse.Holds(pawn)
            && Pressed(pawn, Raiders(pawn), PostureObservation.ThreatRadius).Count > 0;
    }

    internal static Pawn Attacker(Pawn pawn)
    {
        List<Pawn> raiders = Raiders(pawn);
        List<Pawn> pressed = Pressed(pawn, raiders, Resolve.W.PressCells);
        return raiders.Where(foe => pressed.Any(p => p.Position.InHorDistOf(foe.Position, Resolve.W.PressCells)) && pawn.CanReach(foe, PathEndMode.Touch, Danger.Deadly))
            .OrderBy(foe => foe.Position.DistanceToSquared(pawn.Position)).FirstOrDefault();
    }

    internal static IntVec3 Side(Pawn pawn)
    {
        Pawn ally = Pressed(pawn, Raiders(pawn), PostureObservation.ThreatRadius).OrderBy(p => p.Position.DistanceToSquared(pawn.Position)).FirstOrDefault();
        return ally == null || ally.Position.InHorDistOf(pawn.Position, Resolve.W.GuardCells) ? IntVec3.Invalid : PostureActions.ReachableNear(pawn, ally.Position);
    }
}
