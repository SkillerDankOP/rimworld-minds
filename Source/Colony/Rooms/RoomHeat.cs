using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal readonly record struct HeatOption(ThingDef Def, float Heat, float Cap, float Cost);

internal static class RoomHeat
{
    private const int TicksPerPush = 60;
    private static readonly float ThinRate = Constant("ThinRoofEqualizeRate");
    private static readonly float OpenRate = Constant("NoRoofEqualizeRate");

    private static float Constant(string name) => AccessTools.Field(typeof(RoomTempTracker), name)?.GetRawConstantValue() is float value ? value : float.NaN;

    internal static bool Modelled => float.IsFinite(ThinRate) && float.IsFinite(OpenRate);

    internal static int EdgeCells(int width, int depth) => 2 * (width + depth);

    internal static float Loss(int cells, float edgeCells, float openShare) =>
        cells <= 0 ? 0f : (1f - openShare) * ThinRate + openShare * OpenRate + RoomTempTracker.WallEqualizeFactor * edgeCells / cells;

    internal static float Need(float loss, int cells, float target, float outside, float drive = 0f) =>
        Math.Max(0f, (target - outside) * loss - drive) * TicksPerPush * cells;

    internal static float Need(Room room, float target, float outside)
    {
        if (room == null || room.CellCount <= 0) return float.PositiveInfinity;
        CellRect bounds = CellRect.FromCellList(room.Cells);
        return Need(Loss(room.CellCount, EdgeCells(bounds.Width, bounds.Height), room.OpenRoofCount / (float)room.CellCount), room.CellCount, target, outside);
    }

    internal static HeatOption? Option(ThingDef def, float cost)
    {
        CompProperties_HeatPusher pusher = def?.GetCompProperties<CompProperties_HeatPusher>();
        if (pusher != null && pusher.heatPerSecond > 0f) return new HeatOption(def, pusher.heatPerSecond, pusher.heatPushMaxTemperature, cost);
        CompProperties_TempControl control = def?.GetCompProperties<CompProperties_TempControl>();
        if (control != null && control.energyPerSecond > 0f && typeof(Building_Heater).IsAssignableFrom(def.thingClass))
            return new HeatOption(def, control.energyPerSecond, float.PositiveInfinity, cost);
        return null;
    }

    internal static (HeatOption option, int count)? Pick(IEnumerable<HeatOption> options, float need, float target, int max)
    {
        if (need <= 0f) return null;
        (HeatOption option, int count)? best = null;
        foreach (HeatOption option in options.Where(o => o.Heat > 0f && o.Cap >= target))
        {
            int count = (int)Math.Ceiling(need / option.Heat);
            if (count > max) continue;
            if (best == null || count * option.Cost < best.Value.count * best.Value.option.Cost) best = (option, count);
        }
        return best;
    }
}
