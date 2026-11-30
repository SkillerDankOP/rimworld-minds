using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal static class ThreatGate
{
    internal const string CloseHostiles = "close_hostiles";
    internal const string ColonyUnderThreat = "colony_under_threat";
    internal const string Mustered = "threat_response";

    internal static string Blocker(Pawn pawn)
    {
        if (pawn?.Spawned != true) return "actor_unavailable";
        if (ThreatResponse.Holds(pawn)) return Mustered;
        if (pawn.mindState?.anyCloseHostilesRecently == true) return CloseHostiles;
        return pawn.Map.dangerWatcher.DangerRating == StoryDanger.High ? ColonyUnderThreat : null;
    }
}
