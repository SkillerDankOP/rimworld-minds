using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal readonly record struct FoodLot(float Day, float Nutrition, float Expiry);

internal sealed class FoodOption
{
    internal string Kind;
    internal ThingDef Def;
    internal Zone_Growing Zone;
    internal Bill_Production Bill;
    internal int Meals;
    internal readonly List<Thing> Targets = new();
    internal readonly List<IntVec3> Cells = new();
    internal readonly List<FoodLot> Adds = new();
    internal readonly List<(float days, float nutrition)> Removes = new();
    internal readonly Dictionary<int, float> Extends = new();
    internal float Saved;
    internal float EffortTicks;
    internal float Risk;
    internal float Wipe;
    internal float Cost;
    internal float Gain;
    internal float Score;
    internal string Blocker;

    internal float Nutrition => Adds.Sum(a => a.Nutrition) - Removes.Sum(r => r.nutrition) + Saved;
}

internal sealed class FoodOutlook
{
    internal int Tick;
    internal int Hours;
    internal float[] Temp;
    internal bool[] Day;
    internal TemperatureForecast Forecast;
    internal float Window = -1f;
    internal readonly Dictionary<(ThingDef, int, int, int, int, int, int), (float ripe, float kill)> Grown = new();
}

internal sealed class FoodStanding
{
    internal Plant Plant;
    internal float Harvest;
    internal float Full;
    internal float Early;
    internal float Kill;
}

internal sealed class FoodState
{
    internal int Tick;
    internal float Consumption;
    internal float Stock;
    internal float Window;
    internal float Near;
    internal float ShortfallDays;
    internal float HorizonDays;
    internal float LossDays;
    internal float Demand;
    internal float NearDemand;
    internal float Labour;
    internal readonly List<(int skill, float speed)> Growers = new();
    internal readonly Dictionary<int, float> Queued = new();
    internal int HuntSlots;
    internal float RiskBudget;
    internal FoodOutlook Outlook;
    internal (bool outdoor, float indoor) StoreClimate = (true, 0f);
    internal float StoreExposure;
    internal readonly List<FoodLot> Lots = new();
    internal readonly List<Thing> LotThings = new();
    internal readonly List<FoodLot> Arrivals = new();
    internal readonly Dictionary<ThingDef, float> Held = new();
    internal readonly Dictionary<Zone_Growing, List<FoodStanding>> Unripe = new();
    internal readonly Dictionary<Zone_Growing, List<(float days, float nutrition)>> ZoneSow = new();
    internal readonly Dictionary<Zone_Growing, int> Unsown = new();
    internal readonly List<FoodOption> Options = new();

    internal float SowShare = 1f;

    internal float StockDays => Consumption > 0f ? Stock / Consumption : ColonyNeeds.MaxNutritionDays;
}

internal static class FoodSecurity
{
    internal const string Objective = "food_security";
    internal const string Source = "colony_food";
    internal static readonly string[] Fields = { "stock_days", "consumption", "shortfall_days", "horizon_days", "expected_days", "loss_days" };
    private const float Bin = 0.25f;
    private const float Never = float.MaxValue;
    private static readonly Dictionary<int, FoodState> cache = new();

    internal static ObjectiveSpec Spec => ObjectiveModel.Find(Objective);

    internal static FoodState Current(ColonyMindComponent state, ColonyNeeds needs, IntVec3 anchor, int now, bool fresh = false)
    {
        if (!fresh && cache.TryGetValue(state.map.uniqueID, out FoodState cached) && now - cached.Tick < PlannerWeights.Deliberation.ViewWorldTicks && now >= cached.Tick)
        {
            return cached;
        }
        FoodState food = Assess(state, needs, anchor, now);
        cache[state.map.uniqueID] = food;
        return food;
    }

    internal static float UnlockGain(Map map, ThingDef crop) => map != null && cache.TryGetValue(map.uniqueID, out FoodState food)
        && Find.TickManager.TicksGame - food.Tick < GenDate.TicksPerDay ? food.Options.Where(o => o.Kind == "unlock" && o.Def == crop).Select(o => o.Gain).DefaultIfEmpty(0f).Max() : 0f;

    internal static Dictionary<string, float> Metrics(FoodState food, float expectedDays = 0f)
    {
        var values = new Dictionary<string, float>
        {
            ["stock_days"] = Math.Min(food.StockDays, ColonyNeeds.MaxNutritionDays),
            ["consumption"] = food.Consumption,
            ["shortfall_days"] = food.ShortfallDays,
            ["horizon_days"] = food.HorizonDays,
            ["expected_days"] = expectedDays,
            ["loss_days"] = food.LossDays,
        };
        var metrics = new Dictionary<string, float>();
        foreach (ObservationBinding binding in ColonyDecisionContract.Current.Observations.Where(b => b.Source == Source))
        {
            if (values.TryGetValue(binding.Def, out float value) && float.IsFinite(value)) metrics[binding.Metric] = value;
        }
        return metrics;
    }

    private static string MetricOf(string field) => ColonyDecisionContract.Current.Observations.FirstOrDefault(b => b.Source == Source && b.Def == field)?.Metric;

    private static Dictionary<string, float> Observed(float shortfallDays, float emptyDays)
    {
        var observed = new Dictionary<string, float>();
        if (MetricOf("shortfall_days") is string shortfall) observed[shortfall] = shortfallDays;
        if (MetricOf("horizon_days") is string horizon) observed[horizon] = emptyDays;
        return observed;
    }

    private static float DemandOf(float shortfallDays, float emptyDays)
    {
        ObjectiveSpec spec = Spec;
        if (spec == null || spec.Value != MetricOf("shortfall_days")) return 0f;
        ObjectiveState objective = ObjectiveModel.State(spec, Observed(shortfallDays, emptyDays));
        return float.IsFinite(objective.Demand) ? objective.Demand : 0f;
    }

    private static float Normalized((float days, float empty, float lost) shortfall)
    {
        ObjectiveSpec spec = Spec;
        if (spec == null) return 0f;
        Dictionary<string, float> observed = Observed(shortfall.days, shortfall.empty);
        float weight = spec.WeightMetric != null && observed.TryGetValue(spec.WeightMetric, out float w)
            ? Math.Max(spec.WeightFloor, spec.WeightOffset + spec.WeightSlope * w) : 1f;
        return shortfall.days / spec.Scale * weight * spec.Weight;
    }

    internal static (float days, float empty, float lost) Shortfall(IEnumerable<FoodLot> lots, float consumption, float window)
    {
        if (consumption <= 0f) return (0f, window, 0f);
        var incoming = new List<FoodLot>();
        var debts = new List<FoodLot>();
        foreach (FoodLot lot in lots)
        {
            if (lot.Day > window || lot.Nutrition == 0f || !float.IsFinite(lot.Nutrition)) continue;
            (lot.Nutrition > 0f ? incoming : debts).Add(lot);
        }
        incoming.Sort((a, b) => a.Day.CompareTo(b.Day));
        foreach (FoodLot debt in debts)
        {
            float owed = -debt.Nutrition;
            foreach (int i in Enumerable.Range(0, incoming.Count).OrderBy(i => Math.Abs(incoming[i].Day - debt.Day) < 0.001f ? 0 : 1).ThenBy(i => incoming[i].Day < debt.Day ? 1 : 0).ThenBy(i => incoming[i].Day).ToList())
            {
                if (owed <= 0f) break;
                float take = Math.Min(owed, incoming[i].Nutrition);
                incoming[i] = incoming[i] with { Nutrition = incoming[i].Nutrition - take };
                owed -= take;
            }
        }
        var held = new List<(float expiry, float amount)>();
        float t = 0f, unmet = 0f, lost = 0f, empty = window;
        bool found = false;
        int next = 0;
        while (t < window - 0.0001f)
        {
            while (next < incoming.Count && incoming[next].Day <= t + 0.0001f)
            {
                FoodLot lot = incoming[next++];
                if (lot.Nutrition <= 0f) continue;
                if (lot.Expiry <= t + 0.0001f) { lost += lot.Nutrition; continue; }
                int at = held.FindIndex(h => h.expiry > lot.Expiry);
                held.Insert(at < 0 ? held.Count : at, (lot.Expiry, lot.Nutrition));
            }
            while (held.Count > 0 && held[0].expiry <= t + 0.0001f)
            {
                lost += held[0].amount;
                held.RemoveAt(0);
            }
            float until = window;
            if (next < incoming.Count) until = Math.Min(until, incoming[next].Day);
            if (held.Count > 0) until = Math.Min(until, held[0].expiry);
            if (until <= t) until = Math.Min(window, t + 0.001f);
            float need = consumption * (until - t);
            while (need > 0f && held.Count > 0)
            {
                float bite = Math.Min(need, held[0].amount);
                need -= bite;
                if (bite >= held[0].amount) held.RemoveAt(0);
                else held[0] = (held[0].expiry, held[0].amount - bite);
            }
            if (need > 0.0001f)
            {
                if (!found) { empty = Math.Max(0f, until - need / consumption); found = true; }
                unmet += need;
            }
            t = until;
        }
        return (unmet / consumption, empty, lost);
    }

    private static List<FoodLot> Lots(FoodState food, IEnumerable<FoodOption> chosen, bool stockOnly = false)
    {
        List<FoodOption> list = chosen.ToList();
        var lots = new List<FoodLot>(food.Lots.Count + food.Arrivals.Count);
        for (int i = 0; i < food.Lots.Count; i++)
        {
            FoodLot lot = food.Lots[i];
            foreach (FoodOption option in list)
            {
                if (option.Extends.TryGetValue(i, out float expiry) && expiry > lot.Expiry) lot = lot with { Expiry = expiry };
            }
            lots.Add(lot);
        }
        if (stockOnly) return lots;
        lots.AddRange(food.Arrivals);
        foreach (FoodOption option in list)
        {
            lots.AddRange(option.Adds);
            foreach ((float days, float nutrition) in option.Removes) lots.Add(new FoodLot(days, -nutrition, Never));
        }
        return lots;
    }

    private static (float days, float empty, float lost) With(FoodState food, IEnumerable<FoodOption> chosen, float? window = null) =>
        Shortfall(Lots(food, chosen), food.Consumption, window ?? food.Window);

    private static FoodState Assess(ColonyMindComponent state, ColonyNeeds needs, IntVec3 anchor, int now)
    {
        Map map = state.map;
        SupplyWeights weights = PlannerWeights.Supply;
        FoodOutlook outlook = Outlook(map);
        var food = new FoodState { Tick = now, Consumption = needs.DailyFoodFall, Near = weights.FoodWindowDays, Outlook = outlook };
        food.Window = SeasonWindow(map, outlook, weights.FoodWindowDays);
        List<Pawn> colonists = needs.Colonists.Where(p => p.Spawned && !p.Dead).ToList();
        if (colonists.Count == 0 || food.Consumption <= 0f) return food;
        Pawn reacher = colonists.FirstOrDefault(Authority.Able) ?? colonists[0];
        Stock(map, colonists, reacher, food);
        float workPerDay = WorkPerDay(colonists, WorkTypeDefOf.Growing, StatDefOf.PlantWorkSpeed);
        food.Growers.AddRange(colonists.Where(p => Authority.Able(p) && p.workSettings?.EverWork == true && !p.WorkTypeIsDisabled(WorkTypeDefOf.Growing))
            .Select(p => (p.skills?.GetSkill(SkillDefOf.Plants)?.Level ?? 0, Math.Max(0.1f, p.GetStatValue(StatDefOf.PlantWorkSpeed)))));
        food.SowShare = SowShare(map, food);
        Crops(map, food, workPerDay);
        Unlocking(state, food, workPerDay, now);
        Pending(map, colonists, anchor, food);
        Forage(map, colonists, anchor, food);
        (float days, float empty, float lost) shortfall = With(food, Array.Empty<FoodOption>());
        (food.ShortfallDays, food.HorizonDays, food.LossDays) = (shortfall.days, shortfall.empty, shortfall.lost / food.Consumption);
        food.Demand = DemandOf(food.ShortfallDays, food.HorizonDays);
        (float days, float empty, float lost) near = With(food, Array.Empty<FoodOption>(), food.Near);
        food.NearDemand = DemandOf(near.days, near.empty);
        food.Labour = Math.Clamp(Normalized(Shortfall(Lots(food, Array.Empty<FoodOption>(), stockOnly: true), food.Consumption, food.Window)) - Normalized(shortfall), 0f, 1f);
        if (food.ShortfallDays > 0f || food.LossDays > 0f) Options(state, anchor, colonists, food, workPerDay, now);
        if (Gym.GymBoot.Active && logged.GetValueOrDefault(map.uniqueID, -1) != now / GenDate.TicksPerHour)
        {
            logged[map.uniqueID] = now / GenDate.TicksPerHour;
            Log.Message($"{MindsMod.Tag} food day {now / (float)GenDate.TicksPerDay:0.00} sown {food.SowShare:0.00} stock {food.Stock:0.0} eating {food.Consumption:0.0} short {food.ShortfallDays:0.00} days by day {food.HorizonDays:0.0} of {food.Window:0.0} "
                + $"loss {food.LossDays:0.00} demand {food.Demand:0.00} near {food.NearDemand:0.00} labour {food.Labour:0.00} options "
                + string.Join(" ", food.Options.OrderByDescending(o => o.Score).Take(4).Select(o => $"{o.Kind}/{o.Def?.defName}:{o.Gain:0.00}:{o.Risk:0.00}/{o.Wipe:0.00}:{o.Blocker ?? "ok"}"))
                + " risky " + string.Join(" ", food.Options.Where(o => o.Kind == "hunt" && o.Risk > 0f).GroupBy(o => o.Def).Select(g => g.MaxBy(o => o.Risk))
                    .Select(o => $"{o.Def.defName}:{o.Risk:0.000}:{o.Nutrition / Math.Max(0.01f, food.Consumption):0.00}d:{o.Blocker ?? "ok"}"))
                + " expiring " + string.Join(" ", Enumerable.Range(0, food.Lots.Count).Where(i => food.Lots[i].Expiry < food.Window && food.LotThings[i] != null)
                    .GroupBy(i => food.LotThings[i].def).OrderByDescending(g => g.Sum(i => food.Lots[i].Nutrition)).Take(4)
                    .Select(g => $"{g.Key.defName}:{g.Sum(i => food.Lots[i].Nutrition):0}@{g.Min(i => food.Lots[i].Expiry):0.0}{(food.LotThings[g.First()].Position.Roofed(map) ? "r" : "o")}"))
                + " " + Census(map));
        }
        return food;
    }

    private static readonly HashSet<ThingDef> wanted = new();
    private static readonly Dictionary<int, int> logged = new();

    private static string Census(Map map)
    {
        var fields = new List<string>();
        foreach (Zone_Growing zone in map.zoneManager.AllZones.OfType<Zone_Growing>())
        {
            ThingDef crop = zone.GetPlantDefToGrow();
            List<Plant> sown = zone.Cells.Select(c => c.GetPlant(map)).Where(p => p != null && p.def == crop).ToList();
            fields.Add($"{crop?.defName ?? "none"}:{zone.CellCount}/{sown.Count}@{(sown.Count == 0 ? 0f : sown.Average(p => p.Growth)):0.00}");
        }
        string gated = string.Join(" ", BuildPlanner.LockedCrops(map).Select(c => $"{c.defName}:{Sowing.Unlockers(c).Sum(u => Acquisition.Accessible(map, u))}"));
        var wild = map.listerThings.ThingsInGroup(ThingRequestGroup.HarvestablePlant).OfType<Plant>()
            .Where(p => !p.def.plant.IsTree && p.def.plant.harvestedThingDef != null && ColonyNeeds.IsFood(p.def.plant.harvestedThingDef) && map.zoneManager.ZoneAt(p.Position) is not Zone_Growing)
            .GroupBy(p => p.def).Select(g => $"{g.Key.defName}:{g.Count(p => p.HarvestableNow)}/{g.Count()}");
        wanted.UnionWith(Acquisition.Wants(map).Select(w => Acquisition.Garment(w.Reason)).Where(g => g != null));
        string garments = string.Join(" ", wanted.OrderBy(g => g.defName, StringComparer.Ordinal).Select(g => $"{g.defName}:{Acquisition.Held(map, g)}"));
        return $"fields {string.Join(" ", fields)} gated {gated} wild {string.Join(" ", wild)} garments {garments}";
    }

    private static readonly Dictionary<int, FoodOutlook> outlooks = new();

    internal static FoodOutlook Outlook(Map map)
    {
        int now = Find.TickManager.TicksAbs;
        TemperatureForecast forecast = WeatherForecast.Of(map);
        if (outlooks.TryGetValue(map.uniqueID, out FoodOutlook known) && known.Forecast == forecast && now - known.Tick < GenDate.TicksPerHour && now >= known.Tick) return known;
        int hours = WeatherForecast.HorizonHours;
        var outlook = new FoodOutlook { Tick = now, Hours = hours, Temp = new float[hours], Day = new bool[hours], Forecast = forecast };
        float longitude = Find.WorldGrid.LongLatOf(map.Tile).x;
        for (int hour = 0; hour < hours; hour++)
        {
            int tick = now + hour * GenDate.TicksPerHour;
            outlook.Temp[hour] = forecast.At(tick);
            float day = GenDate.HourFloat(tick, longitude) / GenDate.HoursPerDay;
            outlook.Day[hour] = day >= 0.25f && day <= 0.8f;
        }
        outlooks[map.uniqueID] = outlook;
        return outlook;
    }

    private static (bool outdoor, float indoor) ClimateAt(Map map, IntVec3 cell)
    {
        Room room = cell.GetRoom(map);
        return room == null || room.UsesOutdoorTemperature ? (true, 0f) : (false, room.Temperature);
    }

    private static Func<Plant, float> frostOf;

    private static float Frost(Plant plant)
    {
        frostOf ??= AccessTools.MethodDelegate<Func<Plant, float>>(AccessTools.PropertyGetter(typeof(Plant), "LeaflessTemperatureThresh"));
        return frostOf(plant);
    }

    private static float Frost(ThingDef crop) => crop.plant.minGrowthTemperature + Plant.MaxLeaflessTemperatureOffset;

    private static (float ripe, float kill) Grow(FoodOutlook outlook, ThingDef crop, float growth, float rate, (bool outdoor, float indoor) climate, float frost, float start, float end, float reap)
    {
        var key = (crop, (int)(growth * 200f), (int)(rate * 100f), climate.outdoor ? int.MinValue : (int)(climate.indoor * 2f), (int)(frost * 2f),
            (int)(start * GenDate.HoursPerDay), (int)(reap * GenDate.HoursPerDay) * 4096 + (int)Math.Min(4095f, end));
        if (outlook.Grown.TryGetValue(key, out var known)) return known;
        float perHour = rate / (crop.plant.growDays * GenDate.HoursPerDay);
        float ripe = growth >= 1f ? start : Never;
        int last = Math.Min(outlook.Hours, (int)Math.Ceiling(Math.Min(end, ripe == Never ? end : start + reap) * GenDate.HoursPerDay) + 1);
        (float ripe, float kill) result = (ripe, Never);
        for (int hour = (int)Math.Ceiling(start * GenDate.HoursPerDay); hour < last; hour++)
        {
            float temp = climate.outdoor ? outlook.Temp[hour] : climate.indoor;
            if (climate.outdoor && temp < frost)
            {
                result = (ripe, hour / (float)GenDate.HoursPerDay);
                break;
            }
            if (ripe == Never)
            {
                if (outlook.Day[hour] && temp > crop.plant.minGrowthTemperature && temp < crop.plant.maxGrowthTemperature)
                {
                    growth += perHour * PlantUtility.GrowthRateFactorFor_Temperature(crop, temp);
                }
                if (growth >= 1f)
                {
                    ripe = (hour + 1) / (float)GenDate.HoursPerDay;
                    last = Math.Min(last, (int)Math.Ceiling((ripe + reap) * GenDate.HoursPerDay) + 1);
                }
            }
            result = (ripe, Never);
        }
        if (outlook.Grown.Count > 65536) outlook.Grown.Clear();
        outlook.Grown[key] = result;
        return result;
    }

    private static float SowHour(FoodOutlook outlook, ThingDef crop, (bool outdoor, float indoor) climate, float from, float end)
    {
        if (!climate.outdoor) return climate.indoor > crop.plant.minGrowthTemperature && climate.indoor < crop.plant.maxGrowthTemperature ? from : Never;
        int last = Math.Min(outlook.Hours, (int)Math.Ceiling(end * GenDate.HoursPerDay));
        for (int hour = (int)Math.Ceiling(from * GenDate.HoursPerDay); hour < last; hour++)
        {
            if (outlook.Temp[hour] > crop.plant.minGrowthTemperature && outlook.Temp[hour] < crop.plant.maxGrowthTemperature) return Math.Max(from, hour / (float)GenDate.HoursPerDay);
        }
        return Never;
    }

    internal static float RipeDays(Map map, ThingDef crop)
    {
        FoodOutlook outlook = Outlook(map);
        float end = outlook.Hours / (float)GenDate.HoursPerDay;
        float sow = SowHour(outlook, crop, (true, 0f), 0f, end);
        if (sow == Never) return Never;
        (float ripe, float kill) = Grow(outlook, crop, 0f, Calibration(crop) * PlantUtility.GrowthRateFactorFor_Fertility(crop, 1f), (true, 0f), Frost(crop), sow, end, 0f);
        return ripe < kill ? ripe : Never;
    }

    private static List<ThingDef> OutdoorCrops(Map map) => BuildPlanner.FoodCrops(map).Where(crop => Sowing.Available(crop, map) && Acquisition.FieldCrop(crop, map)).ToList();

    private static float SeasonWindow(Map map, FoodOutlook outlook, float near)
    {
        if (outlook.Window >= 0f) return outlook.Window;
        List<ThingDef> crops = OutdoorCrops(map);
        int year = outlook.Hours / GenDate.HoursPerDay;
        float Ripens(int day)
        {
            float best = Never;
            foreach (ThingDef crop in crops)
            {
                float sow = SowHour(outlook, crop, (true, 0f), day, day + 1f);
                if (sow == Never) continue;
                (float ripe, float kill) = Grow(outlook, crop, 0f, Calibration(crop) * PlantUtility.GrowthRateFactorFor_Fertility(crop, 1f), (true, 0f), Frost(crop), sow, year, 0f);
                if (ripe < kill && ripe < best) best = ripe;
            }
            return best;
        }
        float window = near;
        int gap = Enumerable.Range(0, year).FirstOrDefault(day => Ripens(day) == Never, -1);
        if (gap >= 0)
        {
            window = year;
            for (int day = gap + 1; day < year; day++)
            {
                float ripe = Ripens(day);
                if (ripe == Never) continue;
                window = Math.Clamp(ripe, near, year);
                break;
            }
        }
        outlook.Window = window;
        return window;
    }

    private static readonly Dictionary<int, (float growth, int tick)> seen = new();
    private static readonly Dictionary<ThingDef, (float grown, float modelled)> calibration = new();

    private static float Calibration(ThingDef crop)
    {
        (float grown, float modelled) known = calibration.GetValueOrDefault(crop);
        return known.modelled >= 1f ? Math.Clamp(known.grown / known.modelled, 0.25f, 1.5f) : 1f;
    }

    private static void Observe(Map map, Plant plant, float rate, (bool outdoor, float indoor) climate)
    {
        int abs = Find.TickManager.TicksAbs;
        int id = plant.thingIDNumber;
        if (seen.TryGetValue(id, out var last) && abs - last.tick >= GenDate.TicksPerDay && plant.Growth >= last.growth && plant.Growth < 1f)
        {
            float longitude = Find.WorldGrid.LongLatOf(map.Tile).x;
            float perHour = rate / (plant.def.plant.growDays * GenDate.HoursPerDay);
            float modelled = 0f;
            for (int tick = last.tick; tick < abs; tick += GenDate.TicksPerHour)
            {
                float temp = climate.outdoor ? Find.World.tileTemperatures.OutdoorTemperatureAt(map.Tile, tick) : climate.indoor;
                float day = GenDate.HourFloat(tick, longitude) / GenDate.HoursPerDay;
                if (day < 0.25f || day > 0.8f || temp <= plant.def.plant.minGrowthTemperature || temp >= plant.def.plant.maxGrowthTemperature) continue;
                modelled += perHour * PlantUtility.GrowthRateFactorFor_Temperature(plant.def, temp);
            }
            if (modelled > 0f)
            {
                (float grown, float modelled) total = calibration.GetValueOrDefault(plant.def);
                float keep = total.modelled > 64f ? 64f / total.modelled : 1f;
                calibration[plant.def] = (total.grown * keep + plant.Growth - last.growth, total.modelled * keep + modelled);
            }
            seen[id] = (plant.Growth, abs);
        }
        else if (!seen.ContainsKey(id) || plant.Growth < last.growth || abs < last.tick)
        {
            seen[id] = (plant.Growth, abs);
        }
    }

    private static float RotDays(FoodOutlook outlook, (bool outdoor, float indoor) climate, float ticksLeft, float from)
    {
        if (ticksLeft <= 0f) return from;
        if (!climate.outdoor)
        {
            float rate = GenTemperature.RotRateAtTemperature(climate.indoor);
            return rate <= 0f ? Never : from + ticksLeft / rate / GenDate.TicksPerDay;
        }
        for (int hour = Math.Max(0, (int)(from * GenDate.HoursPerDay)); hour < outlook.Hours; hour++)
        {
            ticksLeft -= GenTemperature.RotRateAtTemperature(outlook.Temp[hour]) * GenDate.TicksPerHour;
            if (ticksLeft <= 0f) return (hour + 1) / (float)GenDate.HoursPerDay;
        }
        return Never;
    }

    private static StatPart_EnvironmentalEffects environment;
    private static float[] offsets;

    private static float Exposure(Map map, IntVec3 cell, bool roofed)
    {
        if (offsets == null)
        {
            environment = StatDefOf.DeteriorationRate.parts?.OfType<StatPart_EnvironmentalEffects>().FirstOrDefault();
            float Read(string name) => environment == null ? 0f : (float)AccessTools.Field(typeof(StatPart_EnvironmentalEffects), name).GetValue(environment);
            offsets = new[] { Read("factorOffsetUnroofed"), Read("factorOffsetOutdoors"), Read("protectedByEdificeFactor") };
        }
        if (environment == null) return 1f;
        float factor = roofed ? 0f : offsets[0];
        Room room = cell.GetRoom(map);
        if (room != null && room.UsesOutdoorTemperature) factor += offsets[1];
        TerrainDef terrain = cell.GetTerrain(map);
        if (terrain != null) factor += terrain.extraDeteriorationFactor;
        if (SteadyEnvironmentEffects.ProtectedByEdifice(cell, map)) factor *= offsets[2];
        return factor;
    }

    private static float Rain(Map map, IntVec3 cell) => cell.Roofed(map) ? 1f : UnityEngine.Mathf.Lerp(1f, 5f, map.weatherManager.RainRate);

    private static float Expiry(Map map, FoodOutlook outlook, Thing thing)
    {
        float days = Never;
        if (thing.TryGetComp<CompRottable>() is CompRottable rot && rot.Active)
        {
            days = RotDays(outlook, ClimateAt(map, thing.PositionHeld), rot.PropsRot.TicksToRotStart - rot.RotProgress, 0f);
        }
        if (thing.Spawned && thing.def.useHitPoints && thing.def.CanEverDeteriorate)
        {
            float rate = thing.GetStatValue(StatDefOf.DeteriorationRate) / Rain(map, thing.Position);
            if (rate > 0f) days = Math.Min(days, thing.HitPoints / rate);
        }
        return days;
    }

    private static float Shelf(FoodState food, ThingDef product, float day)
    {
        if (product == null) return Never;
        float expiry = Never;
        if (product.GetCompProperties<CompProperties_Rottable>() is CompProperties_Rottable rot) expiry = RotDays(food.Outlook, food.StoreClimate, rot.TicksToRotStart, day);
        float rate = product.useHitPoints ? product.GetStatValueAbstract(StatDefOf.DeteriorationRate) * food.StoreExposure : 0f;
        if (rate > 0f) expiry = Math.Min(expiry, day + product.GetStatValueAbstract(StatDefOf.MaxHitPoints) / rate);
        return expiry;
    }

    private static void Stock(Map map, List<Pawn> colonists, Pawn reacher, FoodState food)
    {
        var allowed = new Dictionary<ThingDef, bool>();
        bool Edible(ThingDef def)
        {
            if (!allowed.TryGetValue(def, out bool ok)) allowed[def] = ok = ColonyNeeds.IsFood(def) && colonists.Any(p => p.WillEat(def));
            return ok;
        }
        Thing biggest = null;
        float most = 0f;
        void Add(Thing thing)
        {
            float nutrition = thing.GetStatValue(StatDefOf.Nutrition) * thing.stackCount;
            food.Stock += nutrition;
            food.Held[thing.def] = food.Held.GetValueOrDefault(thing.def) + nutrition;
            food.Lots.Add(new FoodLot(0f, nutrition, Expiry(map, food.Outlook, thing)));
            food.LotThings.Add(thing.Spawned ? thing : null);
            if (thing.Spawned && thing.IsInAnyStorage() && nutrition > most) (biggest, most) = (thing, nutrition);
        }
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver))
        {
            if (!thing.Spawned || thing.Position.Fogged(map) || thing.IsForbidden(Faction.OfPlayer) || thing.IsNotFresh() || !Edible(thing.def)) continue;
            if (!reacher.CanReach(thing, PathEndMode.ClosestTouch, Danger.Deadly)
                && !colonists.Where(p => p != reacher && Authority.Able(p)).Take(2).Any(p => p.CanReach(thing, PathEndMode.ClosestTouch, Danger.Deadly))) continue;
            Add(thing);
        }
        foreach (Pawn colonist in colonists)
        {
            foreach (Thing thing in colonist.inventory?.innerContainer ?? Enumerable.Empty<Thing>())
            {
                if (Edible(thing.def) && !thing.IsNotFresh()) Add(thing);
            }
        }
        IntVec3 store = biggest?.Position ?? IntVec3.Invalid;
        if (!store.IsValid)
        {
            SlotGroup group = map.haulDestinationManager.AllGroupsListForReading
                .Where(g => (g.parent is not Thing owner || owner.Faction == Faction.OfPlayer) && g.parent.HaulDestinationEnabled && g.Settings.Priority > StoragePriority.Unstored
                    && food.Held.Keys.Concat(BuildPlanner.FoodCrops(map).Select(c => c.plant.harvestedThingDef)).Any(def => def != null && g.Settings.AllowedToAccept(def)) && g.CellsList.Count > 0)
                .OrderByDescending(g => g.Settings.Priority).FirstOrDefault();
            if (group != null) store = group.CellsList[0];
        }
        if (store.IsValid)
        {
            food.StoreClimate = ClimateAt(map, store);
            food.StoreExposure = Exposure(map, store, store.Roofed(map));
        }
        else
        {
            food.StoreClimate = (true, 0f);
            food.StoreExposure = Exposure(map, reacher.Position, false);
        }
    }

    private static float WorkPerDay(List<Pawn> colonists, WorkTypeDef work, StatDef speed)
    {
        float total = colonists.Where(p => Authority.Able(p) && p.workSettings?.EverWork == true && !p.WorkTypeIsDisabled(work))
            .Sum(p => Math.Max(0.1f, p.GetStatValue(speed)));
        return Math.Max(1f, total * GenDate.TicksPerDay * PlannerWeights.Supply.WorkShare);
    }

    internal static float Yield(ThingDef plant, float growth, float health)
    {
        ThingDef product = plant.plant?.harvestedThingDef;
        if (product == null || plant.plant.harvestYield <= 0f) return 0f;
        float yield = plant.plant.harvestYield * (0.5f + 0.5f * UnityEngine.Mathf.InverseLerp(plant.plant.harvestMinGrowth, 1f, growth));
        yield *= UnityEngine.Mathf.Lerp(0.5f, 1f, health);
        if (plant.plant.harvestYieldAffectedByDifficulty) yield *= Find.Storyteller.difficulty.cropYieldFactor;
        return yield * Effect("plant", product, null);
    }

    private static float Effect(string kind, ThingDef product, Thing source)
    {
        float total = 0f;
        foreach (EffectMapping map in ColonyDecisionContract.Current.EffectMappings.Where(m => m.Kind == kind && m.Metric == MetricOf("stock_days")))
        {
            StatDef stat = DefDatabase<StatDef>.GetNamedSilentFail(map.Stat);
            StatDef yield = map.YieldStat == null ? null : DefDatabase<StatDef>.GetNamedSilentFail(map.YieldStat);
            if (stat == null || product == null) continue;
            float units = yield == null ? 1f : source != null ? source.GetStatValue(yield) : 0f;
            total += units * product.GetStatValueAbstract(stat) * map.Coefficient;
        }
        return float.IsFinite(total) ? total : 0f;
    }

    private static float BinOf(float days) => (float)Math.Ceiling(days / Bin) * Bin;

    private static void Crops(Map map, FoodState food, float workPerDay)
    {
        if (seen.Count > 65536) seen.Clear();
        var standing = new Dictionary<int, float>();
        var bins = new Dictionary<(float day, ThingDef product), float>();
        void Arrive(float days, ThingDef product, float nutrition, Zone_Growing sown = null)
        {
            if (nutrition <= 0f || days > food.Window) return;
            float day = BinOf(days);
            bins[(day, product)] = bins.GetValueOrDefault((day, product)) + nutrition;
            if (sown == null) return;
            if (!food.ZoneSow.TryGetValue(sown, out var list)) food.ZoneSow[sown] = list = new();
            list.Add((day, nutrition));
        }
        foreach ((IEnumerable<IntVec3> cells, ThingDef crop, bool sow, Zone_Growing zone) in Growers(map))
        {
            if (crop?.plant == null || crop.plant.harvestedThingDef == null || !ColonyNeeds.IsFood(crop.plant.harvestedThingDef)) continue;
            List<IntVec3> list = cells.ToList();
            float cycleLag = Lag(food, crop, list.Count, workPerDay);
            float reap = list.Count * crop.plant.harvestWork / workPerDay / 2f;
            float full = Yield(crop, 1f, 1f);
            foreach (IntVec3 cell in list)
            {
                (bool outdoor, float indoor) climate = ClimateAt(map, cell);
                float rate = PlantUtility.GrowthRateFactorFor_Fertility(crop, map.fertilityGrid.FertilityAt(cell)) * Calibration(crop);
                Plant plant = cell.GetPlant(map);
                float next;
                if (plant != null && plant.def.plant?.harvestedThingDef != null && ColonyNeeds.IsFood(plant.def.plant.harvestedThingDef) && plant.def.plant.Sowable)
                {
                    ThingDef product = plant.def.plant.harvestedThingDef;
                    if (sow && plant.def == crop) standing[plant.thingIDNumber] = crop.plant.sowWork;
                    float health = plant.MaxHitPoints > 0 ? (float)plant.HitPoints / plant.MaxHitPoints : 1f;
                    float own = PlantUtility.GrowthRateFactorFor_Fertility(plant.def, map.fertilityGrid.FertilityAt(cell)) * Calibration(plant.def);
                    Observe(map, plant, own, climate);
                    bool marked = map.designationManager.DesignationOn(plant, DesignationDefOf.HarvestPlant) != null;
                    if (marked && plant.HarvestableNow)
                    {
                        Arrive(Bin, product, Yield(plant.def, plant.Growth, health));
                        next = Bin;
                    }
                    else
                    {
                        (float ripe, float kill) = Grow(food.Outlook, plant.def, plant.Growth, own, climate, Frost(plant), 0f, food.Window, reap);
                        float harvest = ripe == Never ? Never : ripe + reap;
                        float ripeYield = plant.Blighted ? 0f : Yield(plant.def, 1f, health);
                        if (plant.Growth >= 1f) ripeYield *= Trust(plant, food.Tick, reap, ripened);
                        bool doomed = kill < harvest;
                        if (!doomed && harvest <= food.Window)
                        {
                            Arrive(harvest, product, ripeYield);
                            next = harvest;
                        }
                        else
                        {
                            next = doomed ? kill : Never;
                        }
                        if (zone != null && plant.HarvestableNow)
                        {
                            if (!food.Unripe.TryGetValue(zone, out var unripe)) food.Unripe[zone] = unripe = new();
                            unripe.Add(new FoodStanding
                            {
                                Plant = plant, Harvest = doomed || harvest > food.Window ? Never : BinOf(harvest), Full = doomed || harvest > food.Window ? 0f : ripeYield,
                                Early = Yield(plant.def, plant.Growth, health), Kill = kill,
                            });
                        }
                    }
                }
                else if (sow && crop.CanEverPlantAt(cell, map, out _, canWipePlantsExceptTree: true, writeNoReason: true).Accepted)
                {
                    food.Queued[crop.plant.sowMinSkill] = food.Queued.GetValueOrDefault(crop.plant.sowMinSkill) + crop.plant.sowWork;
                    next = SowAt(food, crop, 0f);
                    if (zone != null) food.Unsown[zone] = food.Unsown.GetValueOrDefault(zone) + 1;
                }
                else
                {
                    continue;
                }
                bool first = plant == null || plant.def != crop;
                foreach ((float day, float nutrition) in Cycles(food, crop, rate, climate, sow ? next : Never, reap, cycleLag, full))
                {
                    Arrive(day, crop.plant.harvestedThingDef, nutrition, first && zone != null ? zone : null);
                    first = false;
                }
            }
        }
        foreach (((float day, ThingDef product), float nutrition) in bins)
        {
            food.Arrivals.Add(new FoodLot(day, nutrition, Shelf(food, product, day)));
        }
        Sown(map, food, standing);
    }

    private static readonly Dictionary<int, (int tick, float backlog, float capacity, HashSet<int> plants)> sowLast = new();
    private static readonly Dictionary<int, (float done, float modelled)> sowing = new();

    private static float SowCapacity(FoodState food) => food.Growers.Sum(g => g.speed) * GenDate.TicksPerDay * PlannerWeights.Supply.WorkShare;

    private static float SowShare(Map map, FoodState food)
    {
        float prior = SowCapacity(food) * Bin;
        (float done, float modelled) known = sowing.GetValueOrDefault(map.uniqueID);
        return prior <= 0f ? 1f : Math.Max(0.01f, (known.done + prior) / (known.modelled + prior));
    }

    private static void Sown(Map map, FoodState food, Dictionary<int, float> standing)
    {
        int id = map.uniqueID;
        float backlog = food.Queued.Values.Sum();
        float capacity = SowCapacity(food);
        int span = Math.Max(1, ColonyDecisionContract.Current.AttemptTimeoutTicks);
        if (sowLast.TryGetValue(id, out var last) && food.Tick > last.tick && food.Tick - last.tick < span)
        {
            float modelled = Math.Min(last.capacity * (food.Tick - last.tick) / GenDate.TicksPerDay, last.backlog);
            float done = standing.Where(p => !last.plants.Contains(p.Key)).Sum(p => p.Value);
            if (modelled > 0f)
            {
                (float done, float modelled) total = sowing.GetValueOrDefault(id);
                float memory = last.capacity * span / GenDate.TicksPerDay;
                float keep = total.modelled > memory && memory > 0f ? memory / total.modelled : 1f;
                sowing[id] = (total.done * keep + done, total.modelled * keep + modelled);
            }
        }
        if (food.Tick != last.tick || !sowLast.ContainsKey(id)) sowLast[id] = (food.Tick, backlog, capacity, standing.Keys.ToHashSet());
    }

    private static float SowRate(FoodState food, ThingDef crop)
    {
        float speed = food.Growers.Where(g => g.skill >= crop.plant.sowMinSkill).Sum(g => g.speed);
        return speed * GenDate.TicksPerDay * PlannerWeights.Supply.WorkShare * food.SowShare;
    }

    private static float SowAt(FoodState food, ThingDef crop, float ticks)
    {
        float rate = SowRate(food, crop);
        return rate <= 0f ? Never : (food.Queued.Where(q => q.Key >= crop.plant.sowMinSkill).Sum(q => q.Value) + ticks) / rate;
    }

    private static float Lag(FoodState food, ThingDef crop, int cells, float workPerDay)
    {
        float rate = SowRate(food, crop);
        return rate <= 0f ? Never : cells * (crop.plant.sowWork / rate + crop.plant.harvestWork / workPerDay) / 2f;
    }

    private static FoodOption Field(FoodState food, ThingDef crop, string kind, float lead, int cells, float workPerDay)
    {
        float start = SowAt(food, crop, cells * crop.plant.sowWork);
        if (start == Never || lead == Never) return null;
        var option = new FoodOption { Kind = kind, Def = crop };
        float rate = PlantUtility.GrowthRateFactorFor_Fertility(crop, 1f) * Calibration(crop);
        foreach ((float day, float nutrition) in Cycles(food, crop, rate, (true, 0f), lead + start, cells * crop.plant.harvestWork / workPerDay / 2f, Lag(food, crop, cells, workPerDay), cells * Yield(crop, 1f, 1f)))
        {
            option.Adds.Add(new FoodLot(day, nutrition, Shelf(food, crop.plant.harvestedThingDef, day)));
        }
        return option.Adds.Count > 0 ? option : null;
    }

    private static IEnumerable<ThingDef> Unlocks(ColonyMindComponent state) => CapacityPlanner.Active(state).Select(e => e.attempt.Capacity?.Proposal)
        .Where(p => p?.Domain == "acquisition" && p.Targets?.FirstOrDefault()?.Kind == Acquisition.Sow && p.Nodes.Any(n => n.Action == "sow"))
        .Select(p => DefDatabase<ThingDef>.GetNamedSilentFail(p.Targets[0].Def)).Where(c => c?.plant != null);

    private static void Unlocking(ColonyMindComponent state, FoodState food, float workPerDay, int now)
    {
        int cells = PlannerWeights.Build.GrowingSize * PlannerWeights.Build.GrowingSize;
        foreach (ThingDef crop in Unlocks(state).Distinct().Where(c => !Sowing.Available(c, state.map)))
        {
            if (Acquisition.Lead(state.map, crop) is not (float work, int since)) continue;
            float lead = Math.Max(Bin, Delay(work) - (now - since) / (float)GenDate.TicksPerDay);
            if (Field(food, crop, "unlock", lead, cells, workPerDay) is FoodOption coming) food.Arrivals.AddRange(coming.Adds);
        }
    }

    private static void Forage(Map map, List<Pawn> colonists, IntVec3 anchor, FoodState food)
    {
        float speed = colonists.Where(Authority.Able).Select(p => p.GetStatValue(StatDefOf.PlantWorkSpeed)).DefaultIfEmpty(1f).Max();
        float move = colonists.Where(Authority.Able).Select(p => p.GetStatValue(StatDefOf.MoveSpeed)).DefaultIfEmpty(1f).Max();
        var bins = new Dictionary<(float day, ThingDef product), float>();
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.HarvestablePlant))
        {
            if (thing is not Plant plant || plant.def.plant.IsTree || plant.HarvestableNow || plant.Blighted || plant.def.plant.harvestedThingDef is not ThingDef product
                || !ColonyNeeds.IsFood(product) || plant.Position.Fogged(map) || !plant.Position.InHorDistOf(anchor, PlannerWeights.Supply.FoodRadius)
                || map.zoneManager.ZoneAt(plant.Position) is Zone_Growing || plant.Position.GetEdifice(map) is Building_PlantGrower || plant.IsForbidden(Faction.OfPlayer)
                || map.designationManager.DesignationOn(plant, DesignationDefOf.CutPlant) != null || !colonists.Any(p => p.WillEat(product))) continue;
            float rate = PlantUtility.GrowthRateFactorFor_Fertility(plant.def, map.fertilityGrid.FertilityAt(plant.Position)) * Calibration(plant.def);
            (float ripe, float kill) = Grow(food.Outlook, plant.def, plant.Growth, rate, ClimateAt(map, plant.Position), Frost(plant), 0f, food.Window, 0f);
            if (ripe == Never || kill < ripe) continue;
            float health = plant.MaxHitPoints > 0 ? (float)plant.HitPoints / plant.MaxHitPoints : 1f;
            float day = BinOf(ripe + Delay(plant.def.plant.harvestWork / Math.Max(0.1f, speed) + Travel(plant.Position.DistanceTo(anchor), move)));
            if (day > food.Window) continue;
            bins[(day, product)] = bins.GetValueOrDefault((day, product)) + Yield(plant.def, 1f, health);
        }
        foreach (((float day, ThingDef product), float nutrition) in bins) food.Arrivals.Add(new FoodLot(day, nutrition, Shelf(food, product, day)));
    }

    private static IEnumerable<(float day, float nutrition)> Cycles(FoodState food, ThingDef crop, float rate, (bool outdoor, float indoor) climate, float from, float reap, float lag, float yield)
    {
        float frost = Frost(crop);
        float next = from;
        for (int guard = 0; next < food.Window && guard < 64; guard++)
        {
            float start = SowHour(food.Outlook, crop, climate, next, food.Window);
            if (start >= food.Window) yield break;
            (float ripe, float kill) = Grow(food.Outlook, crop, 0f, rate, climate, frost, start, food.Window, reap);
            if (ripe == Never || kill < ripe + reap)
            {
                if (kill == Never) yield break;
                next = Math.Max(kill, start + 1f / GenDate.HoursPerDay);
                continue;
            }
            if (ripe + reap > food.Window) yield break;
            yield return (ripe + reap, yield);
            next = ripe + reap + lag;
        }
    }

    private static IEnumerable<(IEnumerable<IntVec3> cells, ThingDef crop, bool sow, Zone_Growing zone)> Growers(Map map)
    {
        foreach (Zone zone in map.zoneManager.AllZones)
        {
            if (zone is Zone_Growing growing) yield return (growing.Cells, growing.GetPlantDefToGrow(), growing.allowSow, growing);
        }
        foreach (Building_PlantGrower grower in map.listerBuildings.AllBuildingsColonistOfClass<Building_PlantGrower>())
        {
            if (grower.Spawned) yield return (grower.OccupiedRect().Cells, grower.GetPlantDefToGrow(), grower.CanAcceptSowNow(), null);
        }
    }

    private static readonly Dictionary<int, int> marked = new();

    private static readonly Dictionary<int, int> ripened = new();

    private static float Trust(Thing thing, int now, float delayDays, Dictionary<int, int> book = null)
    {
        book ??= marked;
        if (book.Count > 8192) book.Clear();
        if (!book.TryGetValue(thing.thingIDNumber, out int since) || since > now)
        {
            book[thing.thingIDNumber] = since = now;
        }
        return (now - since) / (float)GenDate.TicksPerDay > 2f * delayDays + 0.5f ? 0f : 1f;
    }

    private static void Pending(Map map, List<Pawn> colonists, IntVec3 anchor, FoodState food)
    {
        var live = map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.Hunt).Concat(map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.HarvestPlant))
            .Select(d => d.target.Thing?.thingIDNumber ?? -1).ToHashSet();
        foreach (int id in marked.Keys.Where(id => !live.Contains(id)).ToList()) marked.Remove(id);
        Hunter hunter = BestHunter(colonists, map);
        foreach (Designation designation in map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.Hunt))
        {
            if (designation.target.Thing is not Pawn animal || animal.Dead) continue;
            float meat = Effect("prey", animal.RaceProps.meatDef, animal);
            float effort = hunter == null ? GenDate.TicksPerDay : HuntEffort(hunter, animal).effort;
            float delay = Delay(effort);
            float trust = Trust(animal, food.Tick, delay);
            food.Arrivals.Add(new FoodLot(delay, meat * trust, Shelf(food, animal.RaceProps.meatDef, delay)));
        }
        float speed = colonists.Where(Authority.Able).Select(p => p.GetStatValue(StatDefOf.PlantWorkSpeed)).DefaultIfEmpty(1f).Max();
        float move = colonists.Where(Authority.Able).Select(p => p.GetStatValue(StatDefOf.MoveSpeed)).DefaultIfEmpty(1f).Max();
        foreach (Designation designation in map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.HarvestPlant))
        {
            if (designation.target.Thing is not Plant plant || plant.Map != map || map.zoneManager.ZoneAt(plant.Position) is Zone_Growing || plant.Position.GetEdifice(map) is Building_PlantGrower) continue;
            ThingDef product = plant.def.plant?.harvestedThingDef;
            if (product == null || !ColonyNeeds.IsFood(product) || !plant.HarvestableNow) continue;
            float health = plant.MaxHitPoints > 0 ? (float)plant.HitPoints / plant.MaxHitPoints : 1f;
            float delay = Delay(plant.def.plant.harvestWork / Math.Max(0.1f, speed) + Travel(plant.Position.DistanceTo(anchor), move));
            food.Arrivals.Add(new FoodLot(delay, Yield(plant.def, plant.Growth, health) * Trust(plant, food.Tick, delay), Shelf(food, product, delay)));
        }
    }

    private static float Delay(float effortTicks) => effortTicks / (GenDate.TicksPerDay * PlannerWeights.Supply.WorkShare);

    private static float Travel(float cells, float moveSpeed) => 2f * cells * 60f / Math.Max(0.1f, moveSpeed);

    private sealed class Hunter
    {
        internal Pawn Pawn;
        internal Thing Weapon;
        internal float Dps;
        internal float Damage;
        internal float Range;
        internal bool Armed;
    }

    private static Hunter BestHunter(List<Pawn> colonists, Map map)
    {
        Hunter best = null;
        foreach (Pawn pawn in colonists.Where(p => Authority.Able(p) && p.workSettings?.EverWork == true && p.equipment != null
            && !p.WorkTypeIsDisabled(WorkTypeDefOf.Hunting) && !p.WorkTagIsDisabled(WorkTags.Violent)))
        {
            if (!WorkGiver_HunterHunt.HasHuntingWeapon(pawn)) continue;
            Hunter hunter = Of(pawn, pawn.equipment.Primary, true);
            if (hunter != null && (best == null || hunter.Dps > best.Dps)) best = hunter;
        }
        if (best != null) return best;
        List<Thing> spares = map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon).Where(t => t.Spawned && SupplyPlanner.Hunts(t) && !t.IsForbidden(Faction.OfPlayer)).ToList();
        if (spares.Count == 0) return null;
        bool Takes(Pawn p, Thing spare) => EquipmentUtility.CanEquip(spare, p) && p.CanReach(spare, PathEndMode.ClosestTouch, Danger.Deadly);
        Pawn taker = colonists.Where(p => Authority.Able(p) && p.workSettings?.EverWork == true && p.equipment != null && !p.WorkTypeIsDisabled(WorkTypeDefOf.Hunting)
            && !p.WorkTagIsDisabled(WorkTags.Violent) && spares.Any(spare => Takes(p, spare)))
            .OrderByDescending(p => p.skills?.GetSkill(SkillDefOf.Shooting)?.Level ?? 0).FirstOrDefault();
        return taker == null ? null : spares.Where(spare => Takes(taker, spare)).Select(spare => Of(taker, spare, false)).Where(h => h != null)
            .OrderByDescending(h => h.Dps).FirstOrDefault();
    }

    private static Hunter Of(Pawn pawn, Thing weapon, bool armed)
    {
        VerbProperties verb = weapon?.def.Verbs.FirstOrDefault(v => v.defaultProjectile?.projectile != null);
        float dps = verb == null ? 0f : Readiness.Offence(pawn, weapon.def, weapon.Stuff, weapon, verb.range).dps;
        if (verb == null || dps <= 0f) return null;
        return new Hunter
        {
            Pawn = pawn, Weapon = weapon, Dps = dps, Armed = armed, Range = verb.range,
            Damage = Math.Max(1f, verb.defaultProjectile.projectile.GetDamageAmount(weapon)),
        };
    }

    private static (float effort, int hits) HuntEffort(Hunter hunter, Pawn animal)
    {
        float health = animal.RaceProps.body?.corePart?.def.GetMaxHealth(animal) ?? 10f;
        int hits = Math.Max(1, (int)Math.Ceiling(health / hunter.Damage));
        float kill = health / hunter.Dps * 60f;
        float walk = Travel(hunter.Pawn.Position.DistanceTo(animal.Position), hunter.Pawn.GetStatValue(StatDefOf.MoveSpeed));
        float fetch = hunter.Armed ? 0f : Travel(hunter.Pawn.Position.DistanceTo(hunter.Weapon.PositionHeld), hunter.Pawn.GetStatValue(StatDefOf.MoveSpeed));
        return (kill + walk + fetch, hits);
    }

    private const float PackRadius = 24f;
    private const float PackJoinChance = 0.5f;

    private static (float loss, float wipe) Band(float odds)
    {
        double[][] revenge = Calming.Outcomes?.Revenge;
        if (revenge == null || revenge.Length == 0) return (Readiness.Loss(odds), odds <= 1f ? 1f : 0f);
        double[] band = revenge.FirstOrDefault(r => odds < r[0]) ?? revenge[^1];
        return ((float)band[1], (float)band[2]);
    }

    private static (float loss, float wipe) Risk(Hunter hunter, Pawn animal, int hits, List<Pawn> colonists)
    {
        float chance = PawnUtility.GetManhunterOnDamageChance(animal, hunter.Pawn);
        float turns = 1f - (float)Math.Pow(1f - Math.Clamp(chance, 0f, 1f), hits);
        Fighter beast = Readiness.Of(animal, ShootTuning.MeleeRange);
        if (beast.Melee <= 0f) return (0f, 0f);
        Fighter shooter = Readiness.Of(hunter.Pawn, hunter.Range) with { Dps = hunter.Dps, Range = hunter.Range };
        if (Calming.Outcomes?.Revenge is not { Length: > 0 })
        {
            (float loss, float wipe) lone = Band(Readiness.Score(new[] { shooter }, beast.Melee, beast.Hp, ShootTuning.MeleeRange).readiness);
            return (turns * lone.loss, turns * lone.wipe);
        }
        float reach = PlannerWeights.Crisis.ReadinessRangeCells;
        List<Fighter> side = colonists.Where(p => p != hunter.Pawn && p.Spawned && !p.Downed && Authority.Able(p) && p.Position.InHorDistOf(animal.Position, reach))
            .Select(p => Readiness.Of(p, reach)).Prepend(shooter).ToList();
        bool blast = animal.RaceProps.DeathActionWorker?.DangerousInMelee == true;
        (float loss, float wipe) Lost(float melee, float hp) => Band(blast ? 0f : Readiness.Score(side, melee, hp, ShootTuning.MeleeRange).readiness);
        var kin = new HashSet<ThingDef>(animal.RaceProps.crossAggroWith ?? Enumerable.Empty<ThingDef>()) { animal.def };
        District district = animal.GetDistrict();
        List<Fighter> pack = animal.Map.mapPawns.AllPawnsSpawned.Where(p => p != animal && kin.Contains(p.def) && p.Faction == animal.Faction && !p.Dead && !p.Downed
            && p.Position.InHorDistOf(animal.Position, PackRadius) && p.GetDistrict() == district).Select(p => Readiness.Of(p, ShootTuning.MeleeRange)).ToList();
        float join = pack.Count > 0 && Find.Storyteller.difficulty.allowBigThreats ? PackJoinChance * PawnUtility.GetManhunterChanceFactorForInstigator(hunter.Pawn) : 0f;
        (float loss, float wipe) alone = Lost(beast.Melee, beast.Hp);
        (float loss, float wipe) herd = join > 0f ? Lost(beast.Melee + pack.Sum(f => f.Melee), beast.Hp + pack.Sum(f => f.Hp)) : alone;
        return (turns * ((1f - join) * alone.loss + join * herd.loss), turns * ((1f - join) * alone.wipe + join * herd.wipe));
    }

    internal static float FightLoss(List<Pawn> colonists, Pawn animal)
    {
        Fighter beast = Readiness.Of(animal, ShootTuning.MeleeRange);
        if (beast.Melee <= 0f) return 0f;
        List<Fighter> side = colonists.Where(p => p.Spawned && !p.Downed && Authority.Able(p)).Select(p => Readiness.Of(p, PlannerWeights.Crisis.ReadinessRangeCells)).ToList();
        bool blast = animal.RaceProps.DeathActionWorker?.DangerousInMelee == true;
        return Band(blast || side.Count == 0 ? 0f : Readiness.Score(side, beast.Melee, beast.Hp, ShootTuning.MeleeRange).readiness).loss;
    }

    internal static Func<Pawn, float> HuntRisk(List<Pawn> colonists, Map map)
    {
        Hunter hunter = BestHunter(colonists, map);
        return hunter == null ? null : animal => Risk(hunter, animal, HuntEffort(hunter, animal).hits, colonists).loss;
    }

    internal static Func<Pawn, float> HuntTicks(List<Pawn> colonists, Map map)
    {
        Hunter hunter = BestHunter(colonists, map);
        return hunter == null ? null : animal => HuntEffort(hunter, animal).effort;
    }

    internal static float SafeHuntLoss => Calming.Outcomes?.Revenge is { Length: > 0 } revenge ? (float)revenge.Min(band => band[1]) : 0f;

    private static float Prevented(FoodState food, IEnumerable<FoodOption> chosen, FoodOption option)
    {
        List<FoodOption> before = chosen.ToList();
        return With(food, before, food.Near).days - With(food, before.Append(option), food.Near).days;
    }

    private static bool Worth(FoodOption option, float daysPrevented) => option.Kind != "hunt" || option.Risk <= 0f
        || Calming.Outcomes?.Starvation is { } starving && option.Risk < starving.Rate * daysPrevented;

    private static FoodOption HuntOption(FoodState food, Hunter hunter, Pawn animal, List<Pawn> colonists, float budget)
    {
        float meat = Effect("prey", animal.RaceProps.meatDef, animal);
        if (meat <= 0f) return null;
        (float effort, int hits) = HuntEffort(hunter, animal);
        (float loss, float wipe) risk = Risk(hunter, animal, hits, colonists);
        var option = new FoodOption { Kind = "hunt", Def = animal.def, EffortTicks = effort, Risk = risk.loss, Wipe = risk.wipe };
        option.Targets.Add(animal);
        option.Adds.Add(new FoodLot(Delay(effort), meat, Shelf(food, animal.RaceProps.meatDef, Delay(effort))));
        if (ModsConfig.IdeologyActive)
        {
            bool innocent = HistoryEventUtility.IsKillingInnocentAnimal(hunter.Pawn, animal);
            int unwilling = colonists.Count(p => p.Ideo != null && (p.Ideo.IsVeneratedAnimal(animal)
                || innocent && !p.Ideo.MemberWillingToDo(new HistoryEvent(HistoryEventDefOf.KilledInnocentAnimal, p.Named(HistoryEventArgsNames.Doer)))));
            option.Cost = PlannerWeights.Supply.PreceptCost * unwilling / Math.Max(1, colonists.Count);
            if (hunter.Pawn.Ideo != null && (hunter.Pawn.Ideo.IsVeneratedAnimal(animal)
                || innocent && !hunter.Pawn.Ideo.MemberWillingToDo(new HistoryEvent(HistoryEventDefOf.KilledInnocentAnimal, hunter.Pawn.Named(HistoryEventArgsNames.Doer)))))
                option.Blocker = "hunter_unwilling";
        }
        if (!Worth(option, Prevented(food, Array.Empty<FoodOption>(), option))) option.Blocker ??= "risk_over_budget";
        if (!hunter.Pawn.CanReach(animal, PathEndMode.Touch, Danger.Deadly)) option.Blocker ??= "unreachable";
        return option;
    }

    private static void Options(ColonyMindComponent state, IntVec3 anchor, List<Pawn> colonists, FoodState food, float workPerDay, int now)
    {
        Map map = state.map;
        SupplyWeights weights = PlannerWeights.Supply;
        var claim = new FoodOption { Kind = "claim" };
        float claimed = 0f;
        Pawn reacher = colonists.FirstOrDefault(Authority.Able) ?? colonists[0];
        foreach (Thing thing in SupplyPlanner.Claimable(map, anchor, true).Where(t => ColonyNeeds.IsFood(t.def) && !t.IsNotFresh() && colonists.Any(p => p.WillEat(t.def))
            && reacher.CanReach(t, PathEndMode.ClosestTouch, Danger.Deadly)).Take(weights.FoodOptions))
        {
            claim.Targets.Add(thing);
            float nutrition = thing.GetStatValue(StatDefOf.Nutrition) * thing.stackCount;
            claimed += nutrition;
            claim.Adds.Add(new FoodLot(Bin, nutrition, Expiry(map, food.Outlook, thing)));
        }
        if (claimed > 0f) food.Options.Add(claim);
        (float days, float empty, float lost) afterClaim = With(food, claimed > 0f ? new[] { claim } : Array.Empty<FoodOption>(), food.Near);
        float urgency = DemandOf(afterClaim.days, afterClaim.empty);
        float budget = urgency;
        food.RiskBudget = budget;
        float wanted = food.ShortfallDays * food.Consumption;
        float radius = weights.FoodRadius * (1f + food.Demand);
        Hunter hunter = BestHunter(colonists, map);
        int hunters = colonists.Count(p => Authority.Able(p) && p.equipment != null && !p.WorkTypeIsDisabled(WorkTypeDefOf.Hunting) && WorkGiver_HunterHunt.HasHuntingWeapon(p));
        food.HuntSlots = Math.Max(0, 2 * Math.Max(1, hunters) - map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.Hunt).Count());
        if (hunter != null && food.HuntSlots > 0)
        {
            foreach (Pawn animal in map.mapPawns.AllPawnsSpawned
                .Where(a => a.RaceProps.Animal && a.Faction == null && !a.Dead && !a.Position.Fogged(map) && !a.InMentalState
                    && a.Position.InHorDistOf(anchor, radius) && map.designationManager.DesignationOn(a, DesignationDefOf.Hunt) == null)
                .OrderBy(a => a.Position.DistanceToSquared(anchor)).Take(weights.FoodOptions))
            {
                FoodOption option = HuntOption(food, hunter, animal, colonists, budget);
                if (option != null) food.Options.Add(option);
            }
        }
        float plantSpeed = colonists.Where(Authority.Able).Select(p => p.GetStatValue(StatDefOf.PlantWorkSpeed)).DefaultIfEmpty(1f).Max();
        float moveSpeed = colonists.Where(Authority.Able).Select(p => p.GetStatValue(StatDefOf.MoveSpeed)).DefaultIfEmpty(1f).Max();
        foreach (IGrouping<ThingDef, Plant> wild in Wild(map, anchor, radius).GroupBy(p => p.def))
        {
            var option = new FoodOption { Kind = "forage", Def = wild.Key };
            float nutrition = 0f;
            float far = 0f;
            foreach (Plant plant in wild.OrderBy(p => p.Position.DistanceToSquared(anchor)))
            {
                if (nutrition >= wanted || option.Targets.Count >= weights.FoodOptions) break;
                float health = plant.MaxHitPoints > 0 ? (float)plant.HitPoints / plant.MaxHitPoints : 1f;
                nutrition += Yield(plant.def, plant.Growth, health);
                option.EffortTicks += plant.def.plant.harvestWork / Math.Max(0.1f, plantSpeed);
                far = Math.Max(far, plant.Position.DistanceTo(anchor));
                option.Targets.Add(plant);
            }
            option.EffortTicks += Travel(far, moveSpeed);
            option.Adds.Add(new FoodLot(Delay(option.EffortTicks), nutrition, Shelf(food, wild.Key.plant.harvestedThingDef, Delay(option.EffortTicks))));
            if (nutrition > 0f) food.Options.Add(option);
        }
        foreach ((Zone_Growing zone, List<FoodStanding> unripe) in food.Unripe)
        {
            ThingDef product = zone.GetPlantDefToGrow()?.plant?.harvestedThingDef;
            var early = new FoodOption { Kind = "harvest", Zone = zone, Def = zone.GetPlantDefToGrow() };
            var doomed = new FoodOption { Kind = "frost", Zone = zone, Def = zone.GetPlantDefToGrow() };
            float earlyYield = 0f;
            var frostbound = new List<FoodStanding>();
            foreach (FoodStanding standing in unripe)
            {
                if (map.designationManager.DesignationOn(standing.Plant, DesignationDefOf.HarvestPlant) != null) continue;
                if (standing.Full <= 0f && standing.Kill < Never)
                {
                    frostbound.Add(standing);
                    continue;
                }
                early.Targets.Add(standing.Plant);
                earlyYield += standing.Early;
                if (standing.Full > 0f) early.Removes.Add((standing.Harvest, standing.Full));
                early.EffortTicks += standing.Plant.def.plant.harvestWork / Math.Max(0.1f, plantSpeed);
            }
            early.Adds.Add(new FoodLot(Delay(early.EffortTicks), earlyYield, Shelf(food, product, Delay(early.EffortTicks))));
            if (early.Targets.Count > 0) food.Options.Add(early);
            float all = frostbound.Sum(s => s.Plant.def.plant.harvestWork / Math.Max(0.1f, plantSpeed));
            float frostYield = 0f;
            foreach (FoodStanding standing in frostbound.Where(s => s.Kill <= Delay(all) + weights.FrostHarvestLeadDays))
            {
                doomed.Targets.Add(standing.Plant);
                frostYield += standing.Early;
                doomed.EffortTicks += standing.Plant.def.plant.harvestWork / Math.Max(0.1f, plantSpeed);
            }
            doomed.Adds.Add(new FoodLot(Delay(doomed.EffortTicks), frostYield, Shelf(food, product, Delay(doomed.EffortTicks))));
            if (doomed.Targets.Count > 0 && frostYield > 0f) food.Options.Add(doomed);
        }
        bool blocked = state.fieldBlockedTick >= 0 && now - state.fieldBlockedTick < GenDate.TicksPerHour;
        List<ThingDef> crops = OutdoorCrops(map).Where(crop => PlantUtility.GrowthSeasonNow(map, crop)).ToList();
        if (!blocked)
        {
            int cells = PlannerWeights.Build.GrowingSize * PlannerWeights.Build.GrowingSize;
            foreach (ThingDef crop in crops)
            {
                if (Field(food, crop, "sow", 0f, cells, workPerDay) is not FoodOption option) continue;
                option.EffortTicks = cells * crop.plant.sowWork / Math.Max(0.1f, plantSpeed);
                food.Options.Add(option);
            }
            HashSet<ThingDef> coming = Unlocks(state).ToHashSet();
            foreach (ThingDef crop in Acquisition.Unlockable(map).Where(c => !coming.Contains(c)))
            {
                ChainStep chain = new AcquisitionPlanner(state).Capability(crop, 0, true);
                if (chain?.Action != "sow" || Field(food, crop, "unlock", Delay(chain.Work), cells, workPerDay) is not FoodOption option) continue;
                option.EffortTicks = chain.Work + cells * crop.plant.sowWork / Math.Max(0.1f, plantSpeed);
                option.Blocker = Acquisition.Sow;
                food.Options.Add(option);
            }
        }
        foreach ((Zone_Growing zone, int unsown) in food.Unsown)
        {
            ThingDef current = zone.GetPlantDefToGrow();
            if (current == null || !state.placements.Any(p => p.kind == BuildPlanner.Growing && p.zoneId == zone.ID && p.def == current)) continue;
            List<(float days, float nutrition)> was = food.ZoneSow.GetValueOrDefault(zone) ?? new List<(float days, float nutrition)>();
            IntVec3 sample = zone.Cells.FirstOrDefault(c => c.GetPlant(map)?.def != current);
            if (!sample.IsValid) continue;
            foreach (ThingDef crop in crops.Where(c => c != current && PlantUtility.CanSowOnGrower(c, zone)))
            {
                float rate = PlantUtility.GrowthRateFactorFor_Fertility(crop, map.fertilityGrid.FertilityAt(sample)) * Calibration(crop);
                var option = new FoodOption { Kind = "restock", Zone = zone, Def = crop, EffortTicks = unsown * crop.plant.sowWork / Math.Max(0.1f, plantSpeed) };
                float sowRate = SowRate(food, crop);
                if (sowRate <= 0f) continue;
                float sowDays = unsown * crop.plant.sowWork / sowRate;
                foreach ((float day, float nutrition) in Cycles(food, crop, rate, ClimateAt(map, sample), sowDays, unsown * crop.plant.harvestWork / workPerDay / 2f, Never, unsown * Yield(crop, 1f, 1f)))
                {
                    option.Adds.Add(new FoodLot(day, nutrition, Shelf(food, crop.plant.harvestedThingDef, day)));
                }
                option.Removes.AddRange(was);
                if (option.Adds.Count > 0) food.Options.Add(option);
            }
        }
        if (Preserve(map, food, colonists) is FoodOption preserve) food.Options.Add(preserve);
        if (Store(map, food, colonists, state) is FoodOption store) food.Options.Add(store);
        foreach (FoodOption cook in CookOptions(map, state, food, colonists))
        {
            food.Options.Add(cook);
        }
        float before = Normalized((food.ShortfallDays, food.HorizonDays, 0f));
        foreach (FoodOption option in food.Options)
        {
            option.Gain = before - Normalized(With(food, new[] { option }));
            option.Score = Score(option);
        }
    }

    internal const string StoreKind = "food_store";

    private static FoodOption Store(Map map, FoodState food, List<Pawn> colonists, ColonyMindComponent state)
    {
        var lots = new List<int>();
        for (int i = 0; i < food.Lots.Count; i++)
        {
            Thing thing = food.LotThings[i];
            if (thing == null || !thing.Spawned || food.Lots[i].Expiry >= food.Window || thing.def.category != ThingCategory.Item) continue;
            if ((thing.GetSlotGroup()?.Settings.Priority ?? StoragePriority.Unstored) >= StoragePriority.Critical) continue;
            lots.Add(i);
        }
        if (lots.Count == 0) return null;
        HashSet<IntVec3> keep = BuildPlanner.InteractionCells(map);
        var free = new List<(IntVec3 cell, Room room)>();
        foreach (Room room in map.regionGrid.AllRooms)
        {
            if (room.UsesOutdoorTemperature || room.PsychologicallyOutdoors || room.IsPrisonCell || room.TouchesMapEdge || room.Fogged || room.ContainedBeds.Any()) continue;
            foreach (IntVec3 cell in room.Cells)
            {
                if (!cell.Roofed(map) || !cell.Standable(map) || cell.GetEdifice(map) != null || map.zoneManager.ZoneAt(cell) != null || keep.Contains(cell)
                    || BuildPlanner.HasConstruction(map, cell) || cell.GetFirstItem(map) != null || cell.GetTerrain(map).IsWater) continue;
                if (GenAdj.CellsAdjacentCardinal(cell, Rot4.North, IntVec2.One).Any(c => c.InBounds(map) && c.GetEdifice(map) is Building_Door)) continue;
                free.Add((cell, room));
            }
        }
        if (free.Count == 0) return null;
        float move = colonists.Where(Authority.Able).Select(p => p.GetStatValue(StatDefOf.MoveSpeed)).DefaultIfEmpty(1f).Max();
        var option = new FoodOption { Kind = "store" };
        var used = new HashSet<IntVec3>();
        foreach (int index in lots.OrderBy(i => food.Lots[i].Expiry))
        {
            Thing thing = food.LotThings[index];
            (IntVec3 cell, Room room) best = default;
            float bestExpiry = food.Lots[index].Expiry + Bin;
            float bestTravel = 0f;
            foreach ((IntVec3 cell, Room room) in free.Where(f => !used.Contains(f.cell)).OrderBy(f => f.cell.DistanceToSquared(thing.Position)).Take(32))
            {
                float travel = Delay(Travel(cell.DistanceTo(thing.Position), move));
                float expiry = travel;
                if (thing.TryGetComp<CompRottable>() is CompRottable comp && comp.Active)
                {
                    float left = comp.PropsRot.TicksToRotStart - comp.RotProgress - GenTemperature.RotRateAtTemperature(thing.AmbientTemperature) * travel * GenDate.TicksPerDay;
                    expiry = RotDays(food.Outlook, (false, room.Temperature), left, travel);
                }
                else expiry = Never;
                if (thing.def.useHitPoints && thing.def.CanEverDeteriorate)
                {
                    float rate = thing.GetStatValue(StatDefOf.DeteriorationRate) / Rain(map, thing.Position);
                    float exposure = Exposure(map, thing.Position, thing.Position.Roofed(map));
                    float there = exposure > 0f ? rate / exposure * Exposure(map, cell, true) : 0f;
                    float worn = thing.HitPoints - rate * travel;
                    if (worn <= 0f) continue;
                    if (there > 0f) expiry = Math.Min(expiry, travel + worn / there);
                }
                if (expiry > bestExpiry) (best, bestExpiry, bestTravel) = ((cell, room), expiry, travel);
            }
            if (best.room == null) continue;
            used.Add(best.cell);
            option.Extends[index] = bestExpiry;
            option.Targets.Add(thing);
            option.Cells.Add(best.cell);
            option.EffortTicks += bestTravel * GenDate.TicksPerDay * PlannerWeights.Supply.WorkShare;
        }
        if (option.Extends.Count == 0) return null;
        option.Saved = Math.Max(0f, With(food, Array.Empty<FoodOption>()).lost - With(food, new[] { option }).lost);
        return option.Saved > 0f ? option : null;
    }

    private static string Shelve(Map map, ColonyMindComponent state, FoodOption option, int now, int pawnId)
    {
        List<IntVec3> cells = option.Cells.Where(c => map.zoneManager.ZoneAt(c) == null && c.GetEdifice(map) == null && !BuildPlanner.HasConstruction(map, c)).ToList();
        List<Thing> things = option.Targets.Where(t => t.Spawned).ToList();
        if (cells.Count == 0 || things.Count == 0) return null;
        List<ThingDef> defs = things.Select(t => t.def).Distinct().ToList();
        StoragePriority above = things.Select(t => t.GetSlotGroup()?.Settings.Priority ?? StoragePriority.Unstored)
            .Concat(map.haulDestinationManager.AllGroupsListForReading
                .Where(g => g.CellsList.Count > 0 && g.Settings.Priority < StoragePriority.Critical && defs.Any(d => g.Settings.AllowedToAccept(d))
                    && (!g.CellsList[0].Roofed(map) || ClimateAt(map, g.CellsList[0]).outdoor))
                .Select(g => g.Settings.Priority))
            .Max();
        if (above >= StoragePriority.Critical) return null;
        var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(zone);
        zone.settings.filter.SetDisallowAll();
        foreach (ThingDef def in defs) zone.settings.filter.SetAllow(def, true);
        zone.settings.Priority = above + 1;
        foreach (IntVec3 cell in cells) zone.AddCell(cell);
        if (zone.CellCount == 0)
        {
            zone.Delete();
            return null;
        }
        state.Record(StoreKind, null, null, cells[0], Rot4.North, now, zone.ID, pawnId);
        return "Minds_DoStoreFood".Translate(zone.CellCount, ConcernEvaluator.Number(option.Saved)).Resolve();
    }

    private static float? roofWork;

    private static FoodOption Preserve(Map map, FoodState food, List<Pawn> colonists)
    {
        roofWork ??= typeof(JobDriver_AffectRoof).GetField("BaseWorkAmount", BindingFlags.NonPublic | BindingFlags.Static)?.GetRawConstantValue() is float work ? work : 0f;
        if (roofWork <= 0f) return null;
        float speed = colonists.Where(Authority.Able).Select(p => p.GetStatValue(StatDefOf.ConstructionSpeed)).DefaultIfEmpty(1f).Max();
        var option = new FoodOption { Kind = "preserve" };
        var cells = new HashSet<IntVec3>();
        var pending = new List<(int index, Thing thing, float rate, float roofed)>();
        for (int i = 0; i < food.Lots.Count; i++)
        {
            Thing thing = food.LotThings[i];
            if (thing == null || !thing.Spawned || thing.Position.Roofed(map) || food.Lots[i].Expiry >= food.Window || !thing.def.useHitPoints) continue;
            IntVec3 cell = thing.Position;
            if (map.areaManager.NoRoof[cell] || map.areaManager.BuildRoof[cell] || !RoofCollapseUtility.WithinRangeOfRoofHolder(cell, map)
                || !RoofCollapseUtility.ConnectedToRoofHolder(cell, map, assumeRoofAtRoot: true)) continue;
            float exposure = Exposure(map, cell, false);
            float rate = thing.GetStatValue(StatDefOf.DeteriorationRate) / Rain(map, cell);
            if (rate <= 0f || exposure <= 0f) continue;
            pending.Add((i, thing, rate, rate / exposure * Exposure(map, cell, true)));
            cells.Add(cell);
        }
        if (cells.Count == 0) return null;
        option.EffortTicks = cells.Count * roofWork.Value / Math.Max(0.1f, speed);
        float delay = Delay(option.EffortTicks);
        foreach ((int index, Thing thing, float rate, float roofed) in pending)
        {
            float worn = thing.HitPoints - rate * delay;
            if (worn <= 0f) continue;
            float rot = thing.TryGetComp<CompRottable>() is CompRottable comp && comp.Active
                ? RotDays(food.Outlook, ClimateAt(map, thing.Position), comp.PropsRot.TicksToRotStart - comp.RotProgress, 0f) : Never;
            float expiry = Math.Min(rot, roofed <= 0f ? Never : delay + worn / roofed);
            if (expiry <= food.Lots[index].Expiry + Bin) continue;
            option.Extends[index] = expiry;
            option.Targets.Add(thing);
            option.Cells.Add(thing.Position);
        }
        if (option.Extends.Count == 0) return null;
        (float days, float empty, float lost) without = With(food, Array.Empty<FoodOption>());
        (float days, float empty, float lost) with = With(food, new[] { option });
        option.Saved = Math.Max(0f, without.lost - with.lost);
        return option.Saved > 0f ? option : null;
    }

    private static float Score(FoodOption option)
    {
        float effort = option.EffortTicks / Math.Max(1f, ColonyDecisionContract.Current.Execution.EffortScaleTicks);
        return option.Gain <= 0f ? 0f : option.Gain / (1f + effort + PlannerWeights.Supply.RiskCost * option.Risk + option.Cost);
    }

    private static IEnumerable<Plant> Wild(Map map, IntVec3 anchor, float radius)
    {
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.HarvestablePlant))
        {
            if (thing is not Plant plant || plant.def.plant.IsTree || plant.def.plant.harvestedThingDef == null || !ColonyNeeds.IsFood(plant.def.plant.harvestedThingDef)
                || plant.Position.Fogged(map) || !plant.Position.InHorDistOf(anchor, radius) || !plant.HarvestableNow || plant.Blighted
                || map.zoneManager.ZoneAt(plant.Position) is Zone_Growing || plant.Position.GetEdifice(map) is Building_PlantGrower || plant.IsForbidden(Faction.OfPlayer)
                || map.designationManager.DesignationOn(plant, DesignationDefOf.HarvestPlant) != null || map.designationManager.DesignationOn(plant, DesignationDefOf.CutPlant) != null)
            {
                continue;
            }
            yield return plant;
        }
    }

    private static IEnumerable<FoodOption> CookOptions(Map map, ColonyMindComponent state, FoodState food, List<Pawn> colonists)
    {
        foreach (Building_WorkTable table in RoomPlanner.Stoves(map))
        {
            foreach (Bill_Production bill in table.billStack.Bills.OfType<Bill_Production>())
            {
                OwnedBill owned = state.Owned(bill);
                ThingDef meal = bill.recipe.ProducedThingDef;
                if (owned == null || !owned.Matches(bill) || meal?.ingestible?.IsMeal != true || bill.repeatMode != BillRepeatModeDefOf.TargetCount || bill.suspended
                    || bill.recipe.IngredientValueGetter is not IngredientValueGetter_Nutrition)
                {
                    continue;
                }
                float made = Effect("recipe", meal, null) * bill.recipe.products.Where(p => p.thingDef == meal).Sum(p => p.count);
                float used = bill.recipe.ingredients.Sum(i => i.GetBaseCount());
                if (made <= used || used <= 0f) continue;
                float raw = food.Held.Where(pair => !pair.Key.ingestible.IsMeal && bill.IsFixedOrAllowedIngredient(pair.Key)).Sum(pair => pair.Value);
                int held = MapStock.Count(map, meal);
                float shelf = Math.Min(Shelf(food, meal, 0f), food.Window);
                int cap = (int)(food.Consumption * shelf / Math.Max(0.01f, made));
                int target = Math.Min(cap, held + (int)(raw / used));
                int extra = target - Math.Max(bill.targetCount, held);
                if (extra <= 0) continue;
                StatDef speedStat = bill.recipe.workSpeedStat;
                float speed = colonists.Where(Authority.Able).Select(p => speedStat == null ? 1f : p.GetStatValue(speedStat)).DefaultIfEmpty(1f).Max();
                float effort = extra * bill.recipe.workAmount / Math.Max(0.1f, speed);
                var option = new FoodOption { Kind = "cook", Def = meal, Bill = bill, Meals = target, EffortTicks = effort };
                option.Adds.Add(new FoodLot(Delay(effort), extra * (made - used), Shelf(food, meal, Delay(effort))));
                yield return option;
            }
        }
    }

    internal static float MinimumGain(FoodState food)
    {
        float minimum = ColonyDecisionContract.Current.Execution.MinimumGain;
        return Math.Max(minimum / 4f, minimum * (1f - food.Demand));
    }

    internal static List<FoodOption> Choose(FoodState food)
    {
        var chosen = new List<FoodOption>();
        float minimum = MinimumGain(food);
        float stake = Normalized((food.ShortfallDays, food.HorizonDays, 0f));
        float current = stake;
        var open = food.Options.Where(o => o.Blocker == null).ToList();
        while (chosen.Count < PlannerWeights.Supply.FoodActions && current > 0f && open.Count > 0)
        {
            FoodOption best = null;
            foreach (FoodOption option in open)
            {
                option.Gain = current - Normalized(With(food, chosen.Append(option)));
                option.Score = Score(option);
            }
            foreach (FoodOption option in open.OrderBy(o => o.Risk > 0f))
            {
                if (best != null && option.Risk > 0f && best.Risk <= 0f) break;
                if (option.Gain >= minimum && (option.Risk <= 0f || Worth(option, Prevented(food, chosen, option)))
                    && (best == null || option.Score > best.Score)) best = option;
            }
            if (best == null) break;
            chosen.Add(best);
            open.Remove(best);
            open.RemoveAll(o => o.Kind is "sow" or "restock" && best.Kind is "sow" or "restock" || o.Kind == "cook" && o.Bill == best.Bill || o.Kind == "restock" && o.Zone == best.Zone
                || o.Kind == "hunt" && chosen.Count(c => c.Kind == "hunt") >= food.HuntSlots);
            current = Normalized(With(food, chosen));
        }
        return chosen;
    }

    internal static ResearchProjectDef ResearchFor(FoodState food, List<ResearchProjectDef> open)
    {
        if (open == null || open.Count == 0 || food.Consumption <= 0f) return null;
        (float days, float empty, float lost) left = With(food, Choose(food));
        if (left.days <= 0f) return null;
        float wintry = food.Window > food.Near ? left.days : 0f;
        float spoiled = Math.Min(left.days, left.lost / Math.Max(0.01f, food.Consumption));
        ResearchProjectDef best = null;
        float bestValue = 0f;
        foreach (ResearchProjectDef project in open.OrderBy(p => p.CostApparent).ThenBy(p => p.defName, StringComparer.Ordinal))
        {
            bool grows = false;
            bool keeps = false;
            foreach (Def def in project.UnlockedDefs)
            {
                ThingDef thing = def as ThingDef;
                if (thing?.thingClass != null && typeof(Building_PlantGrower).IsAssignableFrom(thing.thingClass)) grows = true;
                IEnumerable<ThingDef> products = def is RecipeDef recipe ? recipe.products.Select(p => p.thingDef) : thing != null ? new[] { thing } : Enumerable.Empty<ThingDef>();
                foreach (ThingDef product in products.Where(p => p != null && p.IsNutritionGivingIngestible && ColonyNeeds.IsFood(p)))
                {
                    if (Shelf(food, product, 0f) >= food.Window) keeps = true;
                }
            }
            float value = ((grows ? wintry : 0f) + (keeps ? spoiled : 0f)) / Math.Max(1f, project.CostApparent);
            if (value > bestValue) (best, bestValue) = (project, value);
        }
        return best;
    }

    internal const string Issued = "food_supply_issued";

    internal static int Free(Map map, List<Pawn> colonists)
    {
        List<Pawn> able = colonists.Where(p => Authority.Able(p) && !p.Drafted).ToList();
        List<Thing> food = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver)
            .Where(t => t.Spawned && !t.IsForbidden(Faction.OfPlayer) && ColonyNeeds.IsFood(t.def) && !t.IsNotFresh()).Take(64).ToList();
        if (able.Count < 1 || food.Count == 0) return 0;
        int marked = 0;
        foreach (Pawn pawn in able)
        {
            Room room = pawn.GetRoom();
            if (room == null || room.PsychologicallyOutdoors || room.TouchesMapEdge || food.Any(t => pawn.CanReach(t, PathEndMode.ClosestTouch, Danger.Deadly))
                || room.BorderCells.Any(c => c.GetEdifice(map) is Building b && map.designationManager.DesignationOn(b, DesignationDefOf.Deconstruct) != null)) continue;
            Thing target = food.FirstOrDefault(t => able.Any(other => other != pawn && other.CanReach(t, PathEndMode.ClosestTouch, Danger.Deadly))) ?? food[0];
            Building wall = room.BorderCells.Select(c => c.GetEdifice(map)).OfType<Building>()
                .Where(b => b.Faction == Faction.OfPlayer && b is not Building_Door && b.def.passability == Traversability.Impassable && b.DeconstructibleBy(Faction.OfPlayer).Accepted
                    && (b.Position + IntVec3.North).Standable(map) | (b.Position + IntVec3.South).Standable(map) | (b.Position + IntVec3.East).Standable(map) | (b.Position + IntVec3.West).Standable(map))
                .OrderBy(b => b.Position.DistanceToSquared(target.Position)).FirstOrDefault();
            if (wall == null || map.designationManager.DesignationOn(wall, DesignationDefOf.Deconstruct) != null
                || room.BorderCells.Any(c => c.GetThingList(map).Any(t => t is Blueprint or Frame && t.def.entityDefToBuild is ThingDef { IsDoor: true } && t.Faction == Faction.OfPlayer))) continue;
            if (ClimatePreparedness.Opens(map, new[] { wall.Position }))
            {
                ColonyMindComponent state = ColonyMindComponent.For(map);
                ThingDef stuff = wall.Stuff?.stuffProps?.CanMake(ThingDefOf.Door) == true ? wall.Stuff : null;
                if (state == null || stuff == null || !BuildPlanner.TryPlace(map, ThingDefOf.Door, wall.Position, Rot4.North, stuff, "door", state, Find.TickManager.TicksGame, pawn.thingIDNumber)) continue;
            }
            else map.designationManager.AddDesignation(new Designation(wall, DesignationDefOf.Deconstruct));
            Chronicle.Add(Chronicle.Decision, pawn, ("Minds_DoBreakOut".Translate(wall.LabelShort).Resolve() + ".").CapitalizeFirst(),
                "Minds_ConcernWalledIn".Translate(room.CellCount).Resolve());
            marked++;
        }
        return marked;
    }

    internal const string Scope = "food_objective";

    private static readonly Dictionary<long, List<(int thing, float expiry, float nutrition)>> preserving = new();

    internal static string Act(Pawn pawn, PawnMind mind, ColonyView view, int now)
    {
        Map map = view.Map;
        FoodState food = Current(view.State, view.Needs, view.Anchor, now, fresh: true);
        List<FoodOption> chosen = Choose(food);
        var parts = new List<string>();
        var hunted = new List<string>();
        float deadline = ColonyDecisionContract.Current.AttemptTimeoutTicks / (float)GenDate.TicksPerDay;
        Dictionary<string, float> before = Metrics(food);
        var ranked = food.Options.OrderByDescending(o => chosen.Contains(o)).ThenByDescending(o => o.Score).Take(ColonyDecisionContract.Current.MaxCandidates).ToList();
        string shortfall = MetricOf("shortfall_days");
        List<DecisionCandidate> candidates = ranked.Select((o, i) => new DecisionCandidate
        {
            Action = $"food/{o.Kind}/{i}", Authority = pawn.thingIDNumber, Utility = o.Score, Threshold = MinimumGain(food), Feasibility = "ready",
            Reason = $"{o.Kind} {o.Def?.defName ?? "-"} x{Math.Max(1, o.Targets.Count)}: nutrition {o.Nutrition:0.0}, effort {o.EffortTicks:0}, risk {o.Risk:0.00}, wipe {o.Wipe:0.00}, gain {o.Gain:0.000}",
            Blocker = o.Blocker ?? (chosen.Contains(o) ? null : "not_chosen"),
            PredictedEffects = shortfall == null ? null : new Dictionary<string, float> { [shortfall] = With(food, new[] { o }).days },
        }).ToList();
        view.State.journal ??= new DecisionJournal();
        ColonyDecision decision = chosen.Count == 0 ? null : view.State.journal.Begin(pawn.thingIDNumber, now, before, candidates);
        if (decision != null)
        {
            decision.Scope = Scope;
        }
        foreach (FoodOption option in chosen)
        {
            string phrase = Apply(map, view, food, option, pawn, now);
            if (phrase == null) continue;
            if (option.Kind == "hunt") hunted.Add(phrase);
            else parts.Add(phrase);
            if (decision == null) continue;
            DecisionAttempt attempt = view.State.journal.Plan(decision, candidates[ranked.IndexOf(option)].Action, now);
            float expected = (option.Adds.Where(a => a.Day <= deadline).Sum(a => a.Nutrition) + option.Saved) / Math.Max(0.01f, food.Consumption);
            if (option.Kind is "preserve" or "store")
            {
                if (preserving.Count > 256) preserving.Clear();
                preserving[attempt.Id] = option.Targets.Where(t => t.Spawned).Select(t => (t.thingIDNumber, Expiry(map, food.Outlook, t), t.GetStatValue(StatDefOf.Nutrition) * t.stackCount)).ToList();
            }
            view.State.journal.Advance(attempt, "issued", now, expected > 0f ? Issued : "food_supply_beyond_deadline", Metrics(food, expected));
        }
        if (decision != null) ColonyDecisions.Emit(view.State, decision, now);
        int hunts = hunted.Count;
        if (hunts > 0) parts.Insert(0, "Minds_DoHunt".Translate(hunts).Resolve() + " (" + string.Join(", ", hunted) + ")");
        if (RoomPlanner.Planned(view.State, RoomPlanner.Greenhouse) != null)
        {
            (int basins, int sown) = RoomPlanner.GreenhouseStep(map, view.Anchor, view.Needs, view.State, now, pawn.thingIDNumber,
                BuildPlanner.ChooseCrop(map, food.Window, 1f, food.Demand > 0f, indoors: true));
            if (basins > 0) parts.Add("Minds_DoGreenhouse".Translate(basins).Resolve());
            if (sown > 0) parts.Add("Minds_DoSowGreenhouse".Translate(sown).Resolve());
        }
        if (hunts > 0)
        {
            Pawn hunter = BestHunter(view.Needs.Colonists, map)?.Pawn;
            if (hunter != null) Deliberation.Wake(hunter, now, urgent: true);
        }
        if (parts.Count > 0) cache.Remove(map.uniqueID);
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private static string Apply(Map map, ColonyView view, FoodState food, FoodOption option, Pawn pawn, int now)
    {
        switch (option.Kind)
        {
            case "hunt":
            {
                Thing animal = option.Targets[0];
                if (!animal.Spawned || map.designationManager.DesignationOn(animal, DesignationDefOf.Hunt) != null) return null;
                map.designationManager.AddDesignation(new Designation(animal, DesignationDefOf.Hunt));
                return animal.LabelShort;
            }
            case "forage":
            case "harvest":
            case "frost":
            {
                int marked = 0;
                foreach (Thing plant in option.Targets.Where(t => t.Spawned && map.designationManager.DesignationOn(t, DesignationDefOf.HarvestPlant) == null))
                {
                    map.designationManager.AddDesignation(new Designation(plant, DesignationDefOf.HarvestPlant));
                    marked++;
                }
                if (marked == 0) return null;
                return option.Kind switch
                {
                    "forage" => "Minds_DoForage".Translate(marked, ConcernEvaluator.Number(option.Nutrition)).Resolve(),
                    "frost" => "Minds_DoFrostHarvest".Translate(marked).Resolve(),
                    _ => "Minds_DoHarvest".Translate(marked).Resolve(),
                };
            }
            case "sow":
            {
                Zone_Growing zone = BuildPlanner.PlaceField(map, view.Anchor, view.State, now, pawn.thingIDNumber, food.Window, option.Def, out bool groundless);
                if (zone != null) return "Minds_DoField".Translate(zone.CellCount, zone.GetPlantDefToGrow().label).Resolve();
                if (!groundless) return null;
                (int basins, int sown) = RoomPlanner.GreenhouseStep(map, view.Anchor, view.Needs, view.State, now, pawn.thingIDNumber,
                    BuildPlanner.ChooseCrop(map, food.Window, 1f, true, indoors: true));
                return basins > 0 ? "Minds_DoGreenhouse".Translate(basins).Resolve() : sown > 0 ? "Minds_DoSowGreenhouse".Translate(sown).Resolve() : null;
            }
            case "claim":
            {
                int freed = 0;
                foreach (Thing thing in option.Targets.Where(t => t.Spawned && t.IsForbidden(Faction.OfPlayer)))
                {
                    thing.SetForbidden(false, false);
                    freed++;
                }
                return freed > 0 ? "Minds_DoClaim".Translate(freed).Resolve() : null;
            }
            case "restock":
                return BuildPlanner.Restock(map, view.State, option.Zone, option.Def) ? "Minds_DoRestock".Translate(1, option.Def.label).Resolve() : null;
            case "preserve":
            {
                int roofed = 0;
                foreach (IntVec3 cell in option.Cells.Distinct().Where(c => !c.Roofed(map) && !map.areaManager.BuildRoof[c] && !map.areaManager.NoRoof[c]))
                {
                    map.areaManager.BuildRoof[cell] = true;
                    roofed++;
                }
                return roofed > 0 ? "Minds_DoPreserve".Translate(roofed, ConcernEvaluator.Number(option.Saved)).Resolve() : null;
            }
            case "store":
                return Shelve(map, view.State, option, now, pawn.thingIDNumber);
            case "cook":
            {
                int was = option.Bill.targetCount;
                if (!RoomPlanner.RaiseTarget(view.State, option.Bill, option.Meals)) return null;
                return "Minds_DoCookMore".Translate(option.Meals - Math.Max(was, MapStock.Count(map, option.Def)), option.Def.label).Resolve();
            }
            default:
                return null;
        }
    }

    internal static string Settle(ColonyMindComponent state, DecisionAttempt attempt, int now, out Dictionary<string, float> observed)
    {
        observed = null;
        string stock = MetricOf("stock_days");
        string consumption = MetricOf("consumption");
        string shortfall = MetricOf("shortfall_days");
        string expected = MetricOf("expected_days");
        if (attempt.Observed == null || stock == null || consumption == null || shortfall == null || expected == null
            || !attempt.Observed.TryGetValue(expected, out float expectedDays) || !attempt.Observed.TryGetValue(consumption, out float eaten)
            || expectedDays <= 0f) return null;
        if (!cache.TryGetValue(state.map.uniqueID, out FoodState food) || now - food.Tick >= PlannerWeights.Deliberation.ViewWorldTicks || now < food.Tick)
        {
            food = Current(state, ColonyNeeds.Compute(state.map, ViewDirty.People | ViewDirty.Weather), BuildPlanner.Anchor(state.map), now);
        }
        observed = Metrics(food, expectedDays);
        float wanted = expectedDays * eaten;
        float elapsed = (now - attempt.Tick) / (float)GenDate.TicksPerDay;
        if (attempt.Action?.StartsWith("food/preserve/", StringComparison.Ordinal) == true || attempt.Action?.StartsWith("food/store/", StringComparison.Ordinal) == true)
        {
            if (!preserving.TryGetValue(attempt.Id, out var targets)) return null;
            float kept = 0f;
            int covered = 0;
            foreach ((int id, float expiry, float nutrition) in targets)
            {
                if (CapabilityPlanner.FindThing(state.map, id) is not Thing thing || !thing.Spawned) continue;
                if (Expiry(state.map, food.Outlook, thing) + elapsed <= expiry + Bin) continue;
                covered++;
                kept += Math.Min(nutrition, thing.GetStatValue(StatDefOf.Nutrition) * thing.stackCount);
            }
            if (kept < wanted / 2f) return null;
            preserving.Remove(attempt.Id);
            return string.Format(CultureInfo.InvariantCulture, "{0} stacks now keep longer by their own rates; {1:0.0} of {2:0.0} nutrition saved from spoiling", covered, kept, wanted);
        }
        float realized = food.Stock - attempt.Observed.GetValueOrDefault(stock) * eaten + eaten * elapsed;
        if (realized >= wanted / 2f + eaten * Bin)
        {
            return string.Format(CultureInfo.InvariantCulture, "realized {0:0.0} of {1:0.0} nutrition; shortfall {2:0.0} -> {3:0.0} days",
                realized, wanted, attempt.Observed.GetValueOrDefault(shortfall), food.ShortfallDays);
        }
        return null;
    }
}
