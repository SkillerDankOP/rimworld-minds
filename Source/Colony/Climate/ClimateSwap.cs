using Verse;

namespace WaylithMinds.Colony;

public class ClimateSwap : IExposable
{
    internal Building Old;
    internal ThingDef Def;
    internal ThingDef Stuff;
    internal IntVec3 Cell;
    internal Rot4 Rot;
    internal int PawnId;
    internal int Until;

    public void ExposeData()
    {
        Scribe_References.Look(ref Old, "old");
        Scribe_Defs.Look(ref Def, "def");
        Scribe_Defs.Look(ref Stuff, "stuff");
        Scribe_Values.Look(ref Cell, "cell");
        Scribe_Values.Look(ref Rot, "rot");
        Scribe_Values.Look(ref PawnId, "pawnId");
        Scribe_Values.Look(ref Until, "until");
    }
}
