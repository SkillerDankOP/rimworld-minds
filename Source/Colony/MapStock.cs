using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal static class MapStock
{
    internal static int Count(Map map, ThingDef def)
    {
        if (map == null || def == null) return 0;
        if (def.CountAsResource) return map.resourceCounter.GetCount(def);
        return map.listerThings.ThingsOfDef(def).Where(thing => thing.Spawned && !thing.IsForbidden(Faction.OfPlayer)).Sum(thing => thing.stackCount);
    }
}
