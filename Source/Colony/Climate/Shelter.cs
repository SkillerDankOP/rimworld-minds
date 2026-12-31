using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace WaylithMinds.Colony;

internal sealed class ShelterRow
{
    internal Thing Thing;
    internal float Value;
    internal float HpPerDay;
    internal float RotPerDay;
    internal float Loss;
    internal float Avoidable;
    internal float WearSaving;
}

internal sealed class ShelterCensus
{
    internal int Tick = -1;
    internal List<ShelterRow> Rows = new();
    internal float Loss;
    internal float Avoidable;
}

internal static class Shelter
{
    private static StatPart_EnvironmentalEffects part;
    private static float unroofedOffset;
    private static float outdoorsOffset;
    private static float edificeFactor = 1f;
    private static bool resolved;
    private static readonly Dictionary<int, ShelterCensus> census = new();

    static Shelter() => GameReset.Register(census.Clear);

    private static void Resolve()
    {
        if (resolved) return;
        resolved = true;
        part = StatDefOf.DeteriorationRate.parts?.OfType<StatPart_EnvironmentalEffects>().FirstOrDefault();
        if (part == null) return;
        float Read(string name) => (float)AccessTools.Field(typeof(StatPart_EnvironmentalEffects), name).GetValue(part);
        unroofedOffset = Read("factorOffsetUnroofed");
        outdoorsOffset = Read("factorOffsetOutdoors");
        edificeFactor = Read("protectedByEdificeFactor");
    }

    internal static float Factor(Map map, IntVec3 cell, ThingDef def, bool roofed, bool outdoors, bool edifice)
    {
        Resolve();
        if (part == null || !def.deteriorateFromEnvironmentalEffects) return 1f;
        float factor = (roofed ? 0f : unroofedOffset) + (outdoors ? outdoorsOffset : 0f);
        TerrainDef terrain = cell.InBounds(map) ? cell.GetTerrain(map) : null;
        if (terrain != null) factor += terrain.extraDeteriorationFactor;
        if (!roofed) factor *= Mathf.Lerp(1f, 5f, map.weatherManager.RainRate);
        return edifice ? factor * edificeFactor : factor;
    }

    internal static float BaseRate(Thing thing) => thing.def.useHitPoints && thing.def.CanEverDeteriorate
        ? thing.def.GetStatValueAbstract(StatDefOf.DeteriorationRate, thing.Stuff) : 0f;

    internal static float HpPerDayAt(Thing thing, Map map, IntVec3 cell, bool shelf)
    {
        Room room = cell.GetRoom(map);
        return BaseRate(thing) * Factor(map, cell, thing.def, cell.Roofed(map), room == null || room.UsesOutdoorTemperature, shelf || SteadyEnvironmentEffects.ProtectedByEdifice(cell, map));
    }

    internal static bool Protects(Thing thing, Map map, IntVec3 cell, bool shelf, float cut)
    {
        float now = SteadyEnvironmentEffects.FinalDeteriorationRate(thing);
        if (now <= 0f || HpPerDayAt(thing, map, cell, shelf) > now * (1f - cut)) return false;
        return thing.TryGetComp<CompRottable>() is not { Active: true, Stage: RotStage.Fresh }
            || GenTemperature.RotRateAtTemperature(GenTemperature.GetTemperatureForCell(cell, map))
                <= GenTemperature.RotRateAtTemperature(thing.AmbientTemperature);
    }

    internal static ShelterRow Row(Thing thing, Map map)
    {
        float value = thing.MarketValue * thing.stackCount;
        if (value <= 0f) return null;
        var row = new ShelterRow { Thing = thing, Value = value };
        if (thing.def.useHitPoints && thing.HitPoints > 0)
        {
            row.HpPerDay = SteadyEnvironmentEffects.FinalDeteriorationRate(thing);
            row.Loss = value * row.HpPerDay / thing.HitPoints;
            if (thing.def.deteriorateFromEnvironmentalEffects)
            {
                IntVec3 cell = thing.Position;
                bool outdoors = cell.GetRoom(map)?.UsesOutdoorTemperature == true;
                bool edifice = SteadyEnvironmentEffects.ProtectedByEdifice(cell, map);
                bool roofed = cell.Roofed(map);
                float currentFactor = Factor(map, cell, thing.def, roofed, outdoors, edifice);
                float roofFactor = Factor(map, cell, thing.def, true, outdoors, edifice);
                float protectedFactor = Factor(map, IntVec3.Invalid, thing.def, true, false, true);
                if (currentFactor > 0f)
                {
                    row.Avoidable = row.Loss * Mathf.Clamp01(1f - roofFactor / currentFactor);
                    row.WearSaving = row.Loss * Mathf.Clamp01(1f - protectedFactor / currentFactor);
                }
            }
        }
        if (thing.TryGetComp<CompRottable>() is CompRottable rot && rot.Active && rot.Stage == RotStage.Fresh)
        {
            float rate = GenTemperature.RotRateAtTemperature(thing.AmbientTemperature);
            float left = rot.PropsRot.TicksToRotStart - rot.RotProgress;
            if (rate > 0f && left > 0f)
            {
                row.RotPerDay = rate * GenDate.TicksPerDay / rot.PropsRot.TicksToRotStart;
                row.Loss += value * rate * GenDate.TicksPerDay / left;
            }
        }
        return row.Loss > 0f ? row : null;
    }

    internal static ShelterCensus Census(Map map, int now)
    {
        if (census.TryGetValue(map.uniqueID, out ShelterCensus known) && known.Tick >= 0 && now - known.Tick < GenTicks.TickRareInterval && now >= known.Tick) return known;
        var result = new ShelterCensus { Tick = now };
        IntVec3 anchor = BuildPlanner.Anchor(map);
        float radius = PlannerWeights.Supply.ClaimRadius;
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).Take(CapacityContract.Current?.MaxMapThings ?? 4096))
        {
            if (!thing.Spawned || thing is Corpse || thing.def.category != ThingCategory.Item || !thing.def.EverStorable(false) || thing.Position.Fogged(map)
                || !(StorageCapacity.InColony(map, thing.Position) || thing.Position.InHorDistOf(anchor, radius))) continue;
            ShelterRow row = Row(thing, map);
            if (row == null) continue;
            result.Rows.Add(row);
            result.Loss += row.Loss;
            result.Avoidable += row.Avoidable;
        }
        result.Rows = result.Rows.OrderByDescending(r => r.Avoidable).ThenBy(r => r.Thing.thingIDNumber).ToList();
        census[map.uniqueID] = result;
        return result;
    }

    internal static void Fill(ConcernInputs c, Map map, int now)
    {
        ShelterCensus found = Census(map, now);
        c.ShelterLoss = found.Avoidable;
        ShelterRow worst = found.Rows.FirstOrDefault(r => r.Avoidable > 0f);
        c.ShelterReason = worst == null ? null : "Minds_ConcernProtect".Translate(found.Avoidable.ToString("0.0"), worst.Thing.LabelShort,
            worst.Thing.HitPoints, worst.Thing.MaxHitPoints, worst.HpPerDay.ToString("0.0")).Resolve().StripTags();
    }

    internal static Dictionary<string, object> Report(Map map, string def)
    {
        ShelterCensus found = Census(map, Find.TickManager.TicksGame);
        if (def != null)
        {
            found = new ShelterCensus { Tick = found.Tick, Loss = found.Loss, Avoidable = found.Avoidable };
            foreach (Thing thing in map.listerThings.AllThings.Where(t => t.def.defName == def && t.Spawned))
                found.Rows.Add(Row(thing, map) ?? new ShelterRow { Thing = thing, Value = thing.MarketValue * thing.stackCount });
        }
        ColonyMindComponent state = ColonyMindComponent.For(map);
        CapacityObservation storage = state == null || CapacityContract.Current == null ? null : new StorageCapacity().Observe(state, Find.TickManager.TicksGame);
        return new Dictionary<string, object>
        {
            ["storage"] = storage == null ? null : new Dictionary<string, object>
            {
                ["deficit"] = storage.Deficit,
                ["required"] = storage.RequiredSlots,
                ["awaiting"] = storage.AwaitingHaul,
                ["policy_blocked"] = storage.PolicyBlocked,
                ["truncated"] = storage.Truncated,
                ["blocker"] = storage.Blocker,
                ["sheltered"] = storage.Targets.Count(t => t.Value.HasValue),
                ["targets"] = storage.Targets.Count,
            },
            ["loss"] = Math.Round(found.Loss, 3),
            ["avoidable"] = Math.Round(found.Avoidable, 3),
            ["items"] = found.Rows.Take(64).Select(r => new Dictionary<string, object>
            {
                ["id"] = r.Thing.thingIDNumber,
                ["def"] = r.Thing.def.defName,
                ["count"] = r.Thing.stackCount,
                ["hp"] = r.Thing.HitPoints,
                ["max_hp"] = r.Thing.MaxHitPoints,
                ["pos"] = new[] { r.Thing.Position.x, r.Thing.Position.z },
                ["roofed"] = r.Thing.Position.Roofed(map),
                ["stored"] = StoreUtility.IsInValidStorage(r.Thing),
                ["priority"] = r.Thing.Position.GetSlotGroup(map)?.Settings.Priority.ToString(),
                ["hp_per_day"] = Math.Round(r.HpPerDay, 3),
                ["rot_per_day"] = Math.Round(r.RotPerDay, 3),
                ["value"] = Math.Round(r.Value, 1),
                ["loss"] = Math.Round(r.Loss, 3),
                ["avoidable"] = Math.Round(r.Avoidable, 3),
                ["storage_state"] = def != null && state != null ? StorageCapacity.Why(state, r.Thing, Find.TickManager.TicksGame) : null,
            }).ToList(),
        };
    }
}
