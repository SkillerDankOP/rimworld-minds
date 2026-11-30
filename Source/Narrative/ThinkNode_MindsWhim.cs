using System;
using Verse;
using Verse.AI;

namespace WaylithMinds.Narrative;

public class ThinkNode_MindsWhim : ThinkNode_JobGiver
{
    protected override Job TryGiveJob(Pawn pawn)
    {
        if (Compat.Refusal.Blocked)
        {
            return null;
        }
        try
        {
            return Whims.TryGiveJob(pawn);
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} whim for {pawn} failed: {e}", 0x4d1e21);
            return null;
        }
    }
}
