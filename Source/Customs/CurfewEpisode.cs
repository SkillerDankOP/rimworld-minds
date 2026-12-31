using System.Collections.Generic;
using Verse;

namespace WaylithMinds.Customs;

public sealed class CurfewEpisode : IExposable
{
    internal List<int> restricted = new();
    internal Dictionary<int, int> breaches = new();
    internal int lastThreat = -1;
    internal int custom = -1;
    internal string danger;

    public void ExposeData()
    {
        Scribe_Collections.Look(ref restricted, "curfewed", LookMode.Value);
        Scribe_Collections.Look(ref breaches, "curfewBreaches", LookMode.Value, LookMode.Value);
        Scribe_Values.Look(ref lastThreat, "curfewQuiet", -1);
        Scribe_Values.Look(ref custom, "curfewCustom", -1);
        Scribe_Values.Look(ref danger, "curfewDanger");
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            restricted ??= new List<int>();
            breaches ??= new Dictionary<int, int>();
        }
    }
}
