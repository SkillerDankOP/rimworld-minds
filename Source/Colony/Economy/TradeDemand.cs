using System.Collections.Generic;
using System.Linq;
using Verse;

namespace WaylithMinds.Colony.Economy;

internal interface ITradeDemand
{
    int Wanted(Map map, ThingDef def);
}

internal static class TradeDemand
{
    private static readonly List<ITradeDemand> lanes = new();

    internal static void Register(ITradeDemand lane)
    {
        if (!lanes.Contains(lane)) lanes.Add(lane);
    }

    internal static int Wanted(Map map, ThingDef def) => lanes.Sum(lane => System.Math.Max(0, lane.Wanted(map, def)));
}
