using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace WaylithMinds.Colony;

internal sealed class TemperatureForecast
{
    internal int Tick;
    internal float? Constant;
    internal PlanetTile Tile;
    internal float[] Offset = Array.Empty<float>();
    internal string Signature;

    internal float At(int absTick) => Constant ?? Find.World.tileTemperatures.OutdoorTemperatureAt(Tile, absTick) + OffsetAt(absTick);

    internal float OffsetAt(int absTick)
    {
        if (Offset.Length == 0) return 0f;
        long hour = ((long)absTick - Tick) / GenDate.TicksPerHour;
        return Offset[(int)Math.Clamp(hour, 0L, Offset.Length - 1L)];
    }
}

internal static class WeatherForecast
{
    private static readonly Dictionary<int, TemperatureForecast> forecasts = new();

    static WeatherForecast() => GameReset.Register(forecasts.Clear);

    internal static int HorizonHours => GenDate.DaysPerYear * GenDate.HoursPerDay;

    internal static TemperatureForecast Of(Map map)
    {
        int now = Find.TickManager.TicksAbs;
        List<GameCondition> conditions = Conditions(map);
        string signature = string.Join(",", conditions.Select(c => $"{c.def.defName}:{c.startTick}:{(c.Permanent ? -1 : c.Duration)}"));
        if (forecasts.TryGetValue(map.uniqueID, out TemperatureForecast known) && now >= known.Tick && now - known.Tick < GenDate.TicksPerHour
            && known.Signature == signature) return known;
        var forecast = new TemperatureForecast { Tick = now, Tile = map.Tile, Signature = signature };
        if (map.Biome.constantOutdoorTemperature.HasValue || map.IsPocketMap) forecast.Constant = map.mapTemperature.OutdoorTemp;
        else
        {
            forecast.Offset = new float[HorizonHours];
            foreach (GameCondition condition in conditions) Add(forecast.Offset, condition);
        }
        forecasts[map.uniqueID] = forecast;
        return forecast;
    }

    private static List<GameCondition> Conditions(Map map)
    {
        var managers = new List<GameConditionManager>();
        for (GameConditionManager manager = map.gameConditionManager; manager != null && !managers.Contains(manager); manager = manager.Parent) managers.Add(manager);
        var found = managers.SelectMany(m => m.ActiveConditions).Where(c => c.CanApplyOnMap(map)).ToList();
        foreach (object item in Find.Storyteller?.incidentQueue ?? new IncidentQueue())
        {
            if (Scheduled(item as QueuedIncident, managers) is GameCondition planned && planned.CanApplyOnMap(map)) found.Add(planned);
        }
        return found;
    }

    private static GameCondition Scheduled(QueuedIncident queued, List<GameConditionManager> managers)
    {
        IncidentDef def = queued?.FiringIncident?.def;
        IncidentParms parms = queued?.FiringIncident?.parms;
        if (def?.Worker is not IncidentWorker_MakeGameCondition maker || parms?.target?.GameConditionManager is not GameConditionManager manager
            || !managers.Contains(manager)) return null;
        try
        {
            GameConditionDef conditionDef = maker.GetGameConditionDef(parms);
            if (conditionDef?.conditionClass == null || managers.Any(m => m.ConditionIsActive(conditionDef))) return null;
            var condition = (GameCondition)Activator.CreateInstance(conditionDef.conditionClass);
            condition.def = conditionDef;
            condition.gameConditionManager = manager;
            condition.startTick = queued.FireTick;
            condition.Duration = Mathf.Max(1, Mathf.RoundToInt(def.durationDays.Average * GenDate.TicksPerDay));
            if (condition is GameCondition_TemperatureOffset offset) offset.tempOffset = conditionDef.temperatureOffset;
            return condition;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void Add(float[] into, GameCondition condition)
    {
        int start = condition.startTick;
        int passed = Find.TickManager.TicksGame - start;
        long left = condition.Permanent ? long.MaxValue : condition.TicksLeft;
        try
        {
            for (int hour = 0; hour < into.Length; hour++)
            {
                int ahead = hour * GenDate.TicksPerHour;
                if (ahead >= left) break;
                if (passed + ahead < 0) continue;
                condition.startTick = start - ahead;
                float offset = condition.TemperatureOffset();
                if (float.IsFinite(offset)) into[hour] += offset;
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            condition.startTick = start;
        }
    }
}
