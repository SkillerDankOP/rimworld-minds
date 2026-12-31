using Verse;
using Verse.AI;
using WaylithMinds.Colony;

namespace WaylithMinds.Minds;

public class ThinkNode_MindsThreatResponse : ThinkNode_JobGiver
{
    protected override Job TryGiveJob(Pawn pawn)
    {
        if (Compat.Refusal.Blocked)
        {
            return null;
        }
        Job response = MentalCrisis.Respond(pawn);
        if (response != null)
        {
            return response;
        }
        if (!PostureSeam.ColonistQualifies(pawn))
        {
            return ThreatResponse.Respond(pawn) ?? Wildlife.Respond(pawn) ?? PostureSeam.Fetch(pawn);
        }
        return CeBridge.Suppressed(pawn) ? PostureSeam.WhileSuppressed(pawn) : PostureSeam.EntryJob(pawn, this);
    }
}
