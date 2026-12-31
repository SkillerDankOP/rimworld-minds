using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal readonly record struct HeatSource(Thing Thing, float HeatPerSecond, float Cap, bool Working, float Fuel);

internal static class RoomFacts
{
    internal static bool Enclosed(Room room) => room != null && room.ProperRoom && !room.UsesOutdoorTemperature && !room.PsychologicallyOutdoors;

    internal static Room RoomOf(Thing thing) => thing?.Spawned == true ? thing.GetRoom() : null;

    internal static Room RoomOf(Map map, IntVec3 cell) => cell.InBounds(map) ? cell.GetRoom(map) : null;

    internal static IEnumerable<HeatSource> Heat(Room room)
    {
        if (room == null) yield break;
        foreach (Thing thing in room.ContainedAndAdjacentThings.Where(t => t.Faction == Faction.OfPlayer && RoomOf(t) == room).Distinct())
        {
            HeatSource? source = Of(thing);
            if (source != null) yield return source.Value;
        }
    }

    internal static HeatSource? Of(Thing thing)
    {
        float fuel = thing.TryGetComp<CompRefuelable>()?.Fuel ?? -1f;
        if (thing is Building_Heater heater && heater.compTempControl != null)
            return new HeatSource(thing, heater.compTempControl.Props.energyPerSecond, heater.compTempControl.targetTemperature, heater.compPowerTrader?.PowerOn == true, fuel);
        CompHeatPusher pusher = thing.TryGetComp<CompHeatPusher>();
        if (pusher == null || pusher.Props.heatPerSecond <= 0f) return null;
        return new HeatSource(thing, pusher.Props.heatPerSecond, pusher.Props.heatPushMaxTemperature, pusher.ShouldPushHeatNow, fuel);
    }

    internal static float Working(Room room) => Heat(room).Where(h => h.Working).Sum(h => h.HeatPerSecond);

    internal static bool Lit(Map map, IntVec3 cell) => map.glowGrid.GroundGlowAt(cell, false, true) > 0.3f;

    internal static float Cleanliness(Room room) => room?.GetStat(RoomStatDefOf.Cleanliness) ?? 0f;

    internal static HediffDef Frostbite => DefDatabase<HediffDef>.GetNamedSilentFail("Frostbite");
}
