using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal static class ZoneService
{
    internal static Zone_Stockpile Stockpile(ColonyMindComponent state, StorageSettingsPreset preset, IEnumerable<IntVec3> cells, Action<StorageSettings> configure,
        string kind, IntVec3 at, int actor, int now)
    {
        var zone = new Zone_Stockpile(preset, state.map.zoneManager);
        state.map.zoneManager.RegisterZone(zone);
        configure?.Invoke(zone.settings);
        Grow(zone, cells);
        if (zone.CellCount == 0)
        {
            zone.Delete();
            return null;
        }
        state.Record(kind, null, null, at.IsValid ? at : zone.Cells.First(), Rot4.North, now, zone.ID, actor);
        return zone;
    }

    internal static Zone_Growing Field(ColonyMindComponent state, IEnumerable<IntVec3> cells, ThingDef plant, string kind, IntVec3 at, int actor, int now)
    {
        var zone = new Zone_Growing(state.map.zoneManager);
        state.map.zoneManager.RegisterZone(zone);
        Grow(zone, cells);
        if (zone.CellCount == 0 || !PlantUtility.CanSowOnGrower(plant, zone))
        {
            zone.Delete();
            return null;
        }
        zone.SetPlantDefToGrow(plant);
        state.Record(kind, plant, null, at.IsValid ? at : zone.Cells.First(), Rot4.North, now, zone.ID, actor);
        return zone;
    }

    internal static void Grow(Zone zone, IEnumerable<IntVec3> cells)
    {
        Map map = zone.Map;
        foreach (IntVec3 cell in cells)
        {
            if (Designator_ZoneAdd.IsZoneableCell(cell, map).Accepted && map.zoneManager.ZoneAt(cell) == null)
            {
                zone.AddCell(cell);
            }
        }
    }

    internal static void Remove(Zone zone)
    {
        if (zone?.zoneManager != null) zone.Delete();
    }

    internal static void Allow(StorageSettings settings, IEnumerable<ThingDef> defs, bool only)
    {
        if (only)
        {
            settings.filter.SetDisallowAll(null, DefDatabase<SpecialThingFilterDef>.AllDefsListForReading.Where(sf => !settings.filter.Allows(sf)).ToList());
        }
        foreach (ThingDef def in defs)
        {
            settings.filter.SetAllow(def, true);
        }
    }
}
