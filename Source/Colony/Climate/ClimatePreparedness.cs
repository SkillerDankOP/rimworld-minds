using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal readonly record struct ClimateSource(float Rate, float Cap, int Until = int.MaxValue);

internal sealed class ClimatePlace
{
    internal int Key;
    internal Room Room;
    internal bool Outdoor;
    internal int Cells = 1;
    internal float Loss;
    internal float Deep;
    internal float Drive;
    internal float Residual;
    internal readonly List<ClimateSource> Sources = new();
    internal float[] Temperature;

    internal ClimatePlace With(ClimateSource? extra, ClimatePlace roofed)
    {
        ClimatePlace basis = roofed ?? this;
        var copy = new ClimatePlace
        {
            Key = Key, Room = Room, Outdoor = basis.Outdoor, Cells = basis.Cells, Loss = basis.Loss, Deep = basis.Deep,
            Drive = basis.Drive, Residual = roofed == null ? Residual : 0f,
        };
        copy.Sources.AddRange(Sources);
        if (extra.HasValue) copy.Sources.Add(extra.Value);
        return copy;
    }
}

internal sealed class ClimatePawn
{
    internal Pawn Pawn;
    internal float Min;
    internal float Max;
    internal float Safe;
    internal Dictionary<string, float> Observed;
    internal List<(int key, float share)> Sleep;
    internal List<(int key, float share)> Awake;
    internal readonly bool[] Asleep = new bool[GenDate.HoursPerDay];
    internal float Cold;
    internal float Heat;
    internal string Worn;
    internal readonly Dictionary<(float min, float max, int from), float> Improved = new();
    internal readonly Dictionary<ThingDef, bool> Wearable = new();
}

internal sealed class ClimateOption
{
    internal string Kind;
    internal ThingDef Def;
    internal ThingDef Stuff;
    internal Thing Target;
    internal RecipeDef Recipe;
    internal ResearchProjectDef Project;
    internal int Room = int.MinValue;
    internal IntVec3 Cell = IntVec3.Invalid;
    internal Rot4 Rot = Rot4.North;
    internal ThingDef Plant;
    internal float Days;
    internal float RefuelPerDay;
    internal float Refuel;
    internal float Crowd;
    internal List<IntVec3> Roof;
    internal ClimatePlace Alt;
    internal readonly Dictionary<int, ClimatePlace> Also = new();
    internal bool Needed;
    internal readonly Dictionary<int, (float min, float max)> Comfort = new();
    internal int Count = 1;
    internal float EffortTicks;
    internal float Value;
    internal float DelayTicks;
    internal float Gain;
    internal float Score;
    internal float After;
    internal string Blocker;
    internal WorkTypeDef Work;
    internal ClimateOption Unlocks;
}

internal sealed class ClimateState
{
    internal int Tick;
    internal int Start;
    internal int Step = GenDate.TicksPerDay;
    internal int Samples;
    internal float[] Outdoor = Array.Empty<float>();
    internal int[] Hours = Array.Empty<int>();
    internal readonly Dictionary<int, ClimatePlace> Places = new();
    internal readonly List<ClimatePawn> Pawns = new();
    internal readonly List<ClimateOption> Options = new();
    internal readonly Dictionary<(int room, ThingDef def), (IntVec3 cell, Rot4 rot)> Spots = new();
    internal readonly Dictionary<ThingDef, (float need, List<ThingDef> kinds)> Fuel = new();
    internal float Cold;
    internal float Heat;
    internal int First = -1;
    internal float Demand;
    internal bool UnsafeCold;
    internal bool UnsafeHeat;
    internal ResearchProjectDef Wanted;

    internal float Exposure => Cold + Heat;
    internal float HorizonDays => Samples * Step / (float)GenDate.TicksPerDay;
    internal float Lead => First < 0 ? HorizonDays : First * Step / (float)GenDate.TicksPerDay;
}

internal static class ClimatePreparedness
{
    internal const string Objective = "climate_preparedness";
    internal const string Source = "climate";
    internal const string Scope = "climate_objective";
    internal const string Issued = "climate_preparation_issued";
    internal const string Kind = "climate";
    internal static readonly string[] Fields = { "exposure", "cold", "heat", "lead_days", "expected" };
    private const float DeepRock = 15f;
    private const int Remembered = 48;
    private static readonly Dictionary<int, ClimateState> cache = new();
    private static readonly Dictionary<(int map, int start, int now), ClimateState> windows = new();
    private static readonly Dictionary<int, Queue<IntVec3>> seen = new();

    static ClimatePreparedness()
    {
        GameReset.Register(() =>
        {
            cache.Clear();
            windows.Clear();
            seen.Clear();
            censusDay.Clear();
            burning.Clear();
            comforts.Clear();
            planned.Clear();
            lifetimes.Clear();
            heated.Clear();
            bare.Clear();
            remembered.Clear();
        });
    }

    private static bool Toggled(Map map, Building building, int now) => ColonyMindComponent.For(map) is ColonyMindComponent state
        && !state.cooldowns.Ready(Cooldowns.ClimateToggle, now, GenDate.TicksPerDay, building.thingIDNumber);
    private const float CoolerExhaustShare = 1.25f;
    private const float CoolerEfficiencyFloor = 40f;
    private const float CoolerEfficiencySpan = 130f;
    private const float ExposureTolerance = 0.01f;
    private static readonly AccessTools.FieldRef<CompFlickable, bool> WantSwitchOn = AccessTools.FieldRefAccess<CompFlickable, bool>("wantSwitchOn");
    private static readonly float ThinRate = Constant(typeof(RoomTempTracker), "ThinRoofEqualizeRate");
    private static readonly float NoRoofRate = Constant(typeof(RoomTempTracker), "NoRoofEqualizeRate");
    private static readonly float DeepRate = Constant(typeof(RoomTempTracker), "DeepEqualizeFractionPerTick");
    private static readonly float UndergroundRate = Constant(typeof(RoomTempTracker), "UndergroundEqualizeFractionPerTick");
    private static readonly float RoofWork = Constant(typeof(JobDriver_AffectRoof), "BaseWorkAmount");
    private static List<ThingDef> sources;
    private static List<(RecipeDef recipe, ThingDef product)> garments;
    private static int defsSeen = -1;

    private static float Constant(Type type, string name) => AccessTools.Field(type, name)?.GetRawConstantValue() is float value ? value : float.NaN;

    private static bool Modelled => float.IsFinite(ThinRate) && float.IsFinite(NoRoofRate) && float.IsFinite(DeepRate) && float.IsFinite(UndergroundRate);

    internal static ObjectiveSpec Spec => ObjectiveModel.Find(Objective);

    private static ObjectiveSpec Thermal => ObjectiveModel.Find(CapabilityPlanner.Thermal);

    internal static ClimateState Current(ColonyMindComponent state, ColonyNeeds needs, int now, bool fresh = false)
    {
        if (!fresh && cache.TryGetValue(state.map.uniqueID, out ClimateState cached) && now >= cached.Tick && now - cached.Tick < PlannerWeights.Deliberation.ViewWorldTicks)
        {
            return cached;
        }
        ClimateState climate;
        try { climate = Assess(state, needs, now, Find.TickManager.TicksAbs, true); }
        catch (Exception error)
        {
            Log.ErrorOnce($"{MindsMod.Tag} climate assessment failed: {error}", 0x3c11a8);
            climate = new ClimateState { Tick = now, Start = Find.TickManager.TicksAbs };
        }
        cache[state.map.uniqueID] = climate;
        return climate;
    }

    internal static Dictionary<int, (float cold, float heat)> Exposure(Map map)
    {
        var exposed = new Dictionary<int, (float cold, float heat)>();
        if (!cache.TryGetValue(map.uniqueID, out ClimateState climate)) return exposed;
        foreach (ClimatePawn person in climate.Pawns.Where(p => p.Cold + p.Heat > 0f)) exposed[person.Pawn.thingIDNumber] = (person.Cold, person.Heat);
        return exposed;
    }

    internal static void Track(Map map)
    {
        foreach (Pawn pawn in ColonyNeeds.ColonistsOf(map))
        {
            if (!pawn.Spawned || pawn.Awake() == false || pawn.CurrentBed() != null) continue;
            if (!seen.TryGetValue(pawn.thingIDNumber, out Queue<IntVec3> cells)) seen[pawn.thingIDNumber] = cells = new Queue<IntVec3>();
            cells.Enqueue(pawn.Position);
            while (cells.Count > Remembered) cells.Dequeue();
        }
        if (seen.Count > 4096) seen.Clear();
        Replace(map);
        if (Gym.GymBoot.Active) Census(map);
    }

    private static readonly Dictionary<int, int> censusDay = new();

    private static void Census(Map map)
    {
        int day = Find.TickManager.TicksGame / GenDate.TicksPerDay;
        if (censusDay.TryGetValue(map.uniqueID, out int last) && last == day) return;
        censusDay[map.uniqueID] = day;
        var rooms = new Dictionary<string, int>();
        int stoves = 0;
        int lamps = 0;
        var placed = new HashSet<(ThingDef def, IntVec3 cell)>(ColonyMindComponent.For(map)?.placements.Where(p => p.kind == Kind && p.def != null).Select(p => (p.def, p.cell))
            ?? Enumerable.Empty<(ThingDef, IntVec3)>());
        foreach (Thing thing in map.listerThings.AllThings.Where(t => t.Spawned && t.Faction == Faction.OfPlayer && (t is Building || t is Blueprint_Build || t is Frame)))
        {
            ThingDef def = thing.def.entityDefToBuild as ThingDef ?? thing.def;
            if (!Emits(def) || def.GetCompProperties<CompProperties_Power>()?.PowerConsumption < 0f) continue;
            if (!placed.Contains((def, thing.Position)))
            {
                if (def.thingClass != null && typeof(IBillGiver).IsAssignableFrom(def.thingClass)) stoves++;
                else if (def.GetCompProperties<CompProperties_Glower>() != null) lamps++;
                continue;
            }
            IntVec3 cell = Cooler(def) ? thing.Position + IntVec3.South.RotatedBy(thing.Rotation) : thing.Position;
            Room room = cell.InBounds(map) ? RoomAt(map, cell) : null;
            string key = room == null ? "none" : $"{room.Role?.defName ?? "None"}#{room.ID}";
            rooms[key] = rooms.GetValueOrDefault(key) + 1;
        }
        var grids = new List<string>();
        foreach (PowerNet net in map.powerNetManager.AllNetsListForReading)
        {
            int generators = net.powerComps.Count(c => c is CompPowerPlant);
            int consumers = net.powerComps.Count(c => c is not CompPowerPlant);
            if (generators + consumers + net.batteryComps.Count > 0) grids.Add($"{generators}g/{consumers}c/{net.batteryComps.Count}b");
        }
        Log.Message($"{MindsMod.Tag} climate census day {day}: rooms {rooms.Count} devices {rooms.Values.Sum()} most {(rooms.Count == 0 ? 0 : rooms.Values.Max())} "
            + $"[{string.Join(", ", rooms.OrderByDescending(p => p.Value).Select(p => $"{p.Key}={p.Value}"))}] other stoves {stoves} lamps {lamps} grids [{string.Join(", ", grids)}]");
    }

    private static string MetricOf(string field) => ColonyDecisionContract.Current.Observations.FirstOrDefault(b => b.Source == Source && b.Def == field)?.Metric;

    internal static Dictionary<string, float> Metrics(ClimateState climate, float? expected = null)
    {
        var values = new Dictionary<string, float>
        {
            ["exposure"] = climate.Exposure, ["cold"] = climate.Cold, ["heat"] = climate.Heat, ["lead_days"] = climate.Lead, ["expected"] = expected ?? climate.Exposure,
        };
        var metrics = new Dictionary<string, float>();
        foreach (ObservationBinding binding in ColonyDecisionContract.Current.Observations.Where(b => b.Source == Source))
        {
            if (values.TryGetValue(binding.Def, out float value) && float.IsFinite(value)) metrics[binding.Metric] = value;
        }
        return metrics;
    }

    private static Dictionary<string, float> Observed(float exposure, float lead)
    {
        var observed = new Dictionary<string, float>();
        if (MetricOf("exposure") is string e) observed[e] = exposure;
        if (MetricOf("lead_days") is string l) observed[l] = lead;
        return observed;
    }

    private static float DemandOf(float exposure, float lead)
    {
        ObjectiveSpec spec = Spec;
        if (spec == null || spec.Value != MetricOf("exposure")) return 0f;
        ObjectiveState objective = ObjectiveModel.State(spec, Observed(exposure, lead));
        return float.IsFinite(objective.Demand) ? objective.Demand : 0f;
    }

    private static float Normalized(float exposure, float lead)
    {
        ObjectiveSpec spec = Spec;
        if (spec == null) return 0f;
        Dictionary<string, float> observed = Observed(exposure, lead);
        float weight = spec.WeightMetric != null && observed.TryGetValue(spec.WeightMetric, out float w)
            ? Math.Max(spec.WeightFloor, spec.WeightOffset + spec.WeightSlope * w) : 1f;
        return exposure / spec.Scale * weight * spec.Weight;
    }

    internal static float MinimumGain(ClimateState climate)
    {
        float minimum = ColonyDecisionContract.Current.Execution.MinimumGain;
        return Math.Max(minimum / 4f, minimum * (1f - climate.Demand));
    }

    private static ClimateState Assess(ColonyMindComponent state, ColonyNeeds needs, int now, int start, bool options, List<Pawn> colonists = null)
    {
        Map map = state.map;
        ObjectiveSpec spec = Spec;
        var climate = new ClimateState { Tick = now, Start = start };
        colonists ??= needs?.Colonists;
        if (spec == null || !Modelled || colonists == null)
        {
            if (!Modelled) Log.ErrorOnce($"{MindsMod.Tag} room temperature constants are missing; climate preparedness is off", 0x3c11a7);
            return climate;
        }
        Window(map, spec, climate);
        foreach (Pawn pawn in colonists.Where(p => p.Spawned && !p.Dead && p.Map == map && p.RaceProps.Humanlike))
        {
            climate.Pawns.Add(Person(map, climate, pawn));
        }
        foreach (ClimatePlace place in climate.Places.Values) place.Temperature = Series(climate, place);
        int day = GenDate.TicksPerDay / climate.Step;
        foreach (ClimatePawn person in climate.Pawns)
        {
            (person.Cold, person.Heat, int first) = Expose(climate, person, null, null, out bool unsafeCold, out bool unsafeHeat, day);
            climate.Cold += person.Cold;
            climate.Heat += person.Heat;
            if (first >= 0 && (climate.First < 0 || first < climate.First)) climate.First = first;
            climate.UnsafeCold |= unsafeCold;
            climate.UnsafeHeat |= unsafeHeat;
        }
        climate.UnsafeCold |= ColdShelter.AtRisk(map);
        climate.Demand = DemandOf(climate.Exposure, climate.Lead);
        if (options && climate.Exposure > 0f)
        {
            long clock = System.Diagnostics.Stopwatch.GetTimestamp();
            Options(state, needs, climate);
            if (Gym.GymBoot.Active && now % GenDate.TicksPerHour == 0)
            {
                double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - clock) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                Log.Message($"{MindsMod.Tag} climate cold {climate.Cold:0.0} heat {climate.Heat:0.0} degree-days, first in {climate.Lead:0.0} of {climate.HorizonDays:0} days, demand {climate.Demand:0.00}, {ms:0} ms, options "
                    + string.Join(" ", climate.Options.OrderByDescending(o => o.Score).Take(5).Select(o => $"{o.Kind}/{o.Def?.defName ?? o.Project?.defName}:{o.Gain:0.00}:{o.Blocker ?? "ok"}")));
            }
        }
        return climate;
    }

    private static void Window(Map map, ObjectiveSpec spec, ClimateState climate)
    {
        climate.Step = Math.Max(1, GenDate.TicksPerDay / Math.Max(1, PlannerWeights.Build.ColdRiskSamplesPerDay));
        climate.Samples = Math.Max(1, spec.HorizonTicks / climate.Step);
        Forecast(map, climate);
    }

    private static void Forecast(Map map, ClimateState climate)
    {
        float longitude = Find.WorldGrid.LongLatOf(map.Tile).x;
        TemperatureForecast forecast = WeatherForecast.Of(map);
        climate.Outdoor = new float[climate.Samples];
        climate.Hours = new int[climate.Samples];
        for (int i = 0; i < climate.Samples; i++)
        {
            int tick = climate.Start + i * climate.Step;
            climate.Hours[i] = GenDate.HourOfDay(tick, longitude);
            climate.Outdoor[i] = forecast.At(tick);
        }
    }

    private static ClimatePawn Person(Map map, ClimateState climate, Pawn pawn)
    {
        FloatRange comfort = pawn.ComfortableTemperatureRange();
        var person = new ClimatePawn
        {
            Pawn = pawn, Min = comfort.min, Max = comfort.max, Safe = comfort.min - pawn.SafeTemperatureRange().min, Observed = ObjectiveModel.Observe(pawn),
        };
        bool scheduled = false;
        for (int hour = 0; hour < GenDate.HoursPerDay; hour++)
        {
            person.Asleep[hour] = pawn.timetable?.GetAssignment(hour) == TimeAssignmentDefOf.Sleep;
            scheduled |= person.Asleep[hour];
        }
        if (!scheduled)
        {
            ScheduleWeights schedule = PlannerWeights.Schedule;
            for (int i = 0; i < schedule.SleepHours; i++) person.Asleep[(schedule.SleepStart + i) % GenDate.HoursPerDay] = true;
        }
        Building_Bed bed = pawn.ownership?.OwnedBed;
        if (bed?.Spawned == true && bed.Map == map) person.Sleep = new() { (PlaceOf(map, climate, bed.Position), 1f) };
        Building_Bed lying = pawn.CurrentBed();
        if (lying != null && lying != bed && (lying.Medical || HealthAIUtility.ShouldSeekMedicalRest(pawn)))
        {
            person.Sleep = new() { (PlaceOf(map, climate, lying.Position), 1f) };
            person.Awake = person.Sleep;
            return person;
        }
        IEnumerable<IntVec3> cells = seen.TryGetValue(pawn.thingIDNumber, out Queue<IntVec3> queue) && queue.Count > 0 ? queue : new[] { pawn.Position };
        var counts = new Dictionary<int, int>();
        int total = 0;
        foreach (IntVec3 cell in cells.Where(c => c.InBounds(map)))
        {
            int key = PlaceOf(map, climate, cell);
            counts[key] = counts.GetValueOrDefault(key) + 1;
            total++;
        }
        person.Awake = counts.Select(pair => (pair.Key, pair.Value / (float)Math.Max(1, total))).ToList();
        if (person.Awake.Count == 0) person.Awake.Add((PlaceOf(map, climate, pawn.Position), 1f));
        return person;
    }

    private static Room RoomAt(Map map, IntVec3 cell)
    {
        Room room = cell.GetRoom(map);
        if (room?.IsDoorway != true) return room;
        foreach (IntVec3 step in GenAdj.CardinalDirections)
        {
            Room next = (cell + step).InBounds(map) ? (cell + step).GetRoom(map) : null;
            if (next != null && !next.IsDoorway) return next;
        }
        return room;
    }

    private static int PlaceOf(Map map, ClimateState climate, IntVec3 cell)
    {
        Room room = RoomAt(map, cell);
        int key = room == null || room.TouchesMapEdge ? -1 : room.ID;
        if (!climate.Places.ContainsKey(key)) climate.Places[key] = Place(map, climate, key < 0 ? null : room);
        return key;
    }

    private static bool RoofPending(Map map, Room room) => room != null && room.UsesOutdoorTemperature && !room.TouchesMapEdge
        && room.Cells.Where(c => !c.Roofed(map)).All(c => map.areaManager.BuildRoof[c] && !map.areaManager.NoRoof[c] && RoofCollapseUtility.WithinRangeOfRoofHolder(c, map, true));

    private static ClimatePlace Place(Map map, ClimateState climate, Room room, bool roofed = false)
    {
        roofed |= RoofPending(map, room);
        var place = new ClimatePlace { Key = room?.ID ?? -1, Room = room, Outdoor = room == null || room.UsesOutdoorTemperature && !roofed };
        if (room == null) return place;
        if (!place.Outdoor) Coefficients(map, new HashSet<IntVec3>(room.Cells), roofed, place);
        Sources(map, room, place.Sources);
        if (!place.Outdoor && !roofed && climate.Start == Find.TickManager.TicksAbs)
        {
            place.Residual = room.Temperature - Steady(place, map.mapTemperature.OutdoorTemp, Find.TickManager.TicksAbs);
        }
        return place;
    }

    private static void Coefficients(Map map, HashSet<IntVec3> inside, bool roofed, ClimatePlace place)
    {
        int cells = Math.Max(1, inside.Count);
        float thick = 0f;
        float none = 0f;
        float wall = 0f;
        float drive = 0f;
        float outdoor = map.mapTemperature.OutdoorTemp;
        foreach (IntVec3 cell in inside)
        {
            RoofDef roof = cell.GetRoof(map);
            if (roof == null) none += roofed ? 0f : 1f;
            else if (roof.isThickRoof) thick++;
            foreach (IntVec3 step in GenAdj.CardinalDirections)
            {
                IntVec3 beyond = cell + step * 2;
                if (!beyond.InBounds(map) || inside.Contains(beyond) || inside.Contains(cell + step)) continue;
                if (GenAdj.CardinalDirections.Any(d => inside.Contains(beyond + d))) continue;
                Room other = beyond.GetRoom(map);
                if (other == null) wall += 0.5f;
                else
                {
                    wall += 1f;
                    if (!other.UsesOutdoorTemperature) drive += other.Temperature - outdoor;
                }
            }
        }
        thick /= cells;
        none /= cells;
        float thin = Math.Max(0f, 1f - thick - none);
        float factor = RoomTempTracker.WallEqualizeFactor / cells;
        place.Cells = cells;
        place.Loss = Math.Max(1e-7f, thin * ThinRate + none * NoRoofRate + factor * wall);
        place.Drive = factor * drive;
        place.Deep = thick * (map.generatorDef?.isUnderground == true ? UndergroundRate : DeepRate);
    }

    private static void Sources(Map map, Room room, List<ClimateSource> into)
    {
        List<ClimateSwap> swaps = Swaps(map);
        foreach (ClimateSwap swap in swaps.Where(s => s.Def != null && s.Cell.InBounds(map) && RoomAt(map, s.Cell) == room)) into.AddRange(SourcesOf(map, swap.Def, swap.Cell, swap.Rot, room, null));
        foreach (Thing thing in room.ContainedAndAdjacentThings)
        {
            if (swaps.Any(s => s.Old == thing)) continue;
            ThingDef def = thing.def.entityDefToBuild as ThingDef ?? thing.def;
            bool pending = thing is Blueprint_Build || thing is Frame;
            if (def.comps == null || (pending || thing is Building) == false || thing.Faction != Faction.OfPlayer) continue;
            if (!pending && !Working(map, thing)) continue;
            foreach (ClimateSource source in SourcesOf(map, def, thing.Position, thing.Rotation, room, pending ? null : thing)) into.Add(source);
        }
    }

    private static bool Working(Map map, Thing thing)
    {
        CompRefuelable fuel = thing.TryGetComp<CompRefuelable>();
        if (fuel != null && !fuel.HasFuel && !(fuel.allowAutoRefuel && fuel.Props.fuelFilter?.AllowedThingDefs.Any(d => MapStock.Count(map, d) > 0) == true)) return false;
        CompPowerTrader power = thing.TryGetComp<CompPowerTrader>();
        if (power != null && !power.PowerOn) return false;
        CompHeatPusher pusher = thing.TryGetComp<CompHeatPusher>();
        return pusher == null || pusher.enabled;
    }

    private static bool Cooler(ThingDef def) => def.thingClass != null && typeof(Building_Cooler).IsAssignableFrom(def.thingClass);

    private static readonly Dictionary<int, (int tick, float rate, Dictionary<ThingDef, float> stock)> burning = new();

    private static int Planned(Map map, ThingDef def)
    {
        CompProperties_Refuelable fuel = def.GetCompProperties<CompProperties_Refuelable>();
        if (fuel == null || fuel.fuelConsumptionRate <= 0f || fuel.consumeFuelOnlyWhenUsed) return int.MaxValue;
        int now = Find.TickManager.TicksGame;
        if (!burning.TryGetValue(map.uniqueID, out var known) || known.tick != now)
        {
            known = (now, map.listerBuildings.allBuildingsColonist.Select(b => b.TryGetComp<CompRefuelable>())
                .Where(c => c != null && c.allowAutoRefuel && c.Props.fuelConsumptionRate > 0f).Sum(c => c.Props.fuelConsumptionRate), new Dictionary<ThingDef, float>());
            burning[map.uniqueID] = known;
        }
        if (!known.stock.TryGetValue(def, out float stock)) known.stock[def] = stock = fuel.fuelFilter?.AllowedThingDefs.Sum(d => MapStock.Count(map, d)) ?? 0f;
        float days = fuel.fuelCapacity * fuel.initialFuelPercent / fuel.fuelConsumptionRate + stock / (known.rate + fuel.fuelConsumptionRate);
        double until = Find.TickManager.TicksAbs + (double)days * GenDate.TicksPerDay;
        return until >= int.MaxValue ? int.MaxValue : (int)until;
    }

    private static int Until(Map map, Thing built, bool fed)
    {
        CompRefuelable fuel = built?.TryGetComp<CompRefuelable>();
        if (fuel == null || fuel.Props.fuelConsumptionRate <= 0f) return int.MaxValue;
        float days = fuel.Fuel / fuel.Props.fuelConsumptionRate;
        if (fed)
        {
            float stock = fuel.Props.fuelFilter?.AllowedThingDefs.Sum(d => MapStock.Count(map, d)) ?? 0f;
            float rate = map.listerBuildings.allBuildingsColonist.Select(b => b.TryGetComp<CompRefuelable>())
                .Where(c => c != null && c.allowAutoRefuel && c.Props.fuelConsumptionRate > 0f).Sum(c => c.Props.fuelConsumptionRate);
            days += stock / Math.Max(fuel.Props.fuelConsumptionRate, rate);
        }
        double until = Find.TickManager.TicksAbs + (double)days * GenDate.TicksPerDay;
        return until >= int.MaxValue ? int.MaxValue : (int)until;
    }

    private static IEnumerable<ClimateSource> SourcesOf(Map map, ThingDef def, IntVec3 cell, Rot4 rot, Room room, Thing built)
    {
        int until = built != null ? Until(map, built, built.TryGetComp<CompRefuelable>()?.allowAutoRefuel == true) : Planned(map, def);
        CompProperties_HeatPusher pusher = def.GetCompProperties<CompProperties_HeatPusher>();
        if (pusher != null && pusher.heatPerSecond != 0f && RoomAt(map, cell) == room)
        {
            yield return new ClimateSource(pusher.heatPerSecond, pusher.heatPerSecond > 0f ? pusher.heatPushMaxTemperature : pusher.heatPushMinTemperature, until);
        }
        CompProperties_TempControl control = def.GetCompProperties<CompProperties_TempControl>();
        if (control == null || control.energyPerSecond == 0f) yield break;
        float target = built?.TryGetComp<CompTempControl>()?.TargetTemperature ?? control.defaultTargetTemperature;
        if (Cooler(def))
        {
            IntVec3 cold = cell + IntVec3.South.RotatedBy(rot);
            IntVec3 hot = cell + IntVec3.North.RotatedBy(rot);
            if (cold.InBounds(map) && cold.GetRoom(map) == room) yield return new ClimateSource(control.energyPerSecond, target, until);
            else if (hot.InBounds(map) && hot.GetRoom(map) == room)
                yield return new ClimateSource(-control.energyPerSecond * CoolerExhaustShare, Math.Max(target, CoolerEfficiencyFloor) + CoolerEfficiencySpan, until);
        }
        else if (RoomAt(map, cell) == room)
        {
            yield return new ClimateSource(control.energyPerSecond, target, until);
        }
    }

    private static float Steady(ClimatePlace place, float outdoor, int tick)
    {
        ClimateSource[] heats = place.Sources.Where(s => s.Rate > 0f).OrderBy(s => s.Cap).ToArray();
        ClimateSource[] cools = place.Sources.Where(s => s.Rate < 0f).OrderByDescending(s => s.Cap).ToArray();
        return Steady(place, outdoor, tick, heats, cools);
    }

    private static float Steady(ClimatePlace place, float outdoor, int tick, ClimateSource[] heats, ClimateSource[] cools)
    {
        if (place.Outdoor) return outdoor;
        float scale = 1f / (GenTicks.TicksPerRealSecond * place.Cells);
        float k = place.Loss;
        float basis = outdoor + place.Drive / k;
        double total = 0d;
        foreach (ClimateSource source in heats) if (tick < source.Until) total += source.Rate;
        float sum = (float)total * scale;
        float t = basis + sum / k;
        foreach (ClimateSource source in heats)
        {
            if (tick >= source.Until) continue;
            if (t <= source.Cap) break;
            float rest = sum - source.Rate * scale;
            float lower = basis + rest / k;
            if (lower <= source.Cap) { t = Math.Max(basis, source.Cap); break; }
            sum = rest;
            t = lower;
        }
        double cooling = 0d;
        foreach (ClimateSource source in cools) if (tick < source.Until) cooling += source.Rate;
        float chill = (float)cooling * scale;
        float c = t + chill / k;
        foreach (ClimateSource source in cools)
        {
            if (tick >= source.Until) continue;
            if (c >= source.Cap) break;
            float rest = chill - source.Rate * scale;
            float upper = t + rest / k;
            if (upper >= source.Cap) { c = Math.Min(t, source.Cap); break; }
            chill = rest;
            c = upper;
        }
        if (place.Deep > 0f && c > DeepRock) c = (k * c + place.Deep * DeepRock) / (k + place.Deep);
        return c;
    }

    private static float[] Series(ClimateState climate, ClimatePlace place)
    {
        var series = new float[climate.Samples];
        int nowAbs = Find.TickManager.TicksAbs;
        ClimateSource[] heats = place.Sources.Where(s => s.Rate > 0f).OrderBy(s => s.Cap).ToArray();
        ClimateSource[] cools = place.Sources.Where(s => s.Rate < 0f).OrderByDescending(s => s.Cap).ToArray();
        for (int i = 0; i < climate.Samples; i++)
        {
            int tick = climate.Start + i * climate.Step;
            float t = Steady(place, climate.Outdoor[i], tick, heats, cools);
            int elapsed = tick - nowAbs;
            if (place.Residual != 0f && elapsed >= 0) t += place.Residual * (float)Math.Exp(-(place.Loss + place.Deep) * elapsed);
            series[i] = t;
        }
        return series;
    }

    private static (float cold, float heat, int first) Expose(ClimateState climate, ClimatePawn person, Dictionary<int, (float min, float max, int from)> comfort,
        Dictionary<int, (ClimatePlace place, int from)> rooms, out bool unsafeCold, out bool unsafeHeat, int soon = 0)
    {
        unsafeCold = unsafeHeat = false;
        float dt = climate.Step / (float)GenDate.TicksPerDay;
        float cold = 0f;
        float heat = 0f;
        int first = -1;
        (float min, float max, int from) shifted = default;
        bool shift = comfort != null && comfort.TryGetValue(person.Pawn.thingIDNumber, out shifted);
        for (int i = 0; i < climate.Samples; i++)
        {
            float min = shift && i >= shifted.from ? shifted.min : person.Min;
            float max = shift && i >= shifted.from ? shifted.max : person.Max;
            List<(int key, float share)> places = person.Asleep[climate.Hours[i]] && person.Sleep != null ? person.Sleep : person.Awake;
            foreach ((int key, float share) in places)
            {
                float t = rooms != null && rooms.TryGetValue(key, out var alt) && i >= alt.from ? alt.place.Temperature[i] : climate.Places[key].Temperature[i];
                float below = Math.Max(0f, min - t);
                float above = Math.Max(0f, t - max);
                cold += share * below * dt;
                heat += share * above * dt;
                if (first < 0 && below + above > 0f) first = i;
                if (i < soon)
                {
                    unsafeCold |= below > person.Safe;
                    unsafeHeat |= above > person.Safe;
                }
            }
        }
        return (cold, heat, first);
    }

    private sealed class ExposureTable
    {
        internal ClimateState Climate;
        internal int[] SleepKeys, AwakeKeys;
        internal float[] SleepShares, AwakeShares;
        internal float[][] SleepTemps, AwakeTemps;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ClimatePawn, ExposureTable> exposureTables = new();

    private static ExposureTable TableOf(ClimateState climate, ClimatePawn person)
    {
        if (exposureTables.TryGetValue(person, out ExposureTable table) && table.Climate == climate) return table;
        table = new ExposureTable { Climate = climate };
        if (person.Sleep != null)
        {
            table.SleepKeys = person.Sleep.Select(p => p.key).ToArray();
            table.SleepShares = person.Sleep.Select(p => p.share).ToArray();
            table.SleepTemps = person.Sleep.Select(p => climate.Places[p.key].Temperature).ToArray();
        }
        table.AwakeKeys = person.Awake.Select(p => p.key).ToArray();
        table.AwakeShares = person.Awake.Select(p => p.share).ToArray();
        table.AwakeTemps = person.Awake.Select(p => climate.Places[p.key].Temperature).ToArray();
        exposureTables.AddOrUpdate(person, table);
        return table;
    }

    internal static bool ExactExposure = System.Environment.GetEnvironmentVariable("MINDS_EXACT") == "1";

    private static (float cold, float heat, int first) ExposeFast(ClimateState climate, ClimatePawn person, Dictionary<int, (float min, float max, int from)> comfort,
        Dictionary<int, (ClimatePlace place, int from)> rooms)
    {
        if (ExactExposure) return Expose(climate, person, comfort, rooms, out _, out _);
        ExposureTable table = TableOf(climate, person);
        float dt = climate.Step / (float)GenDate.TicksPerDay;
        float cold = 0f;
        float heat = 0f;
        int first = -1;
        (float min, float max, int from) shifted = default;
        bool shift = comfort != null && comfort.TryGetValue(person.Pawn.thingIDNumber, out shifted);
        bool anyRoom = rooms != null && rooms.Count > 0;
        for (int i = 0; i < climate.Samples; i++)
        {
            float min = shift && i >= shifted.from ? shifted.min : person.Min;
            float max = shift && i >= shifted.from ? shifted.max : person.Max;
            bool asleep = person.Asleep[climate.Hours[i]] && person.Sleep != null;
            int[] keys = asleep ? table.SleepKeys : table.AwakeKeys;
            float[] shares = asleep ? table.SleepShares : table.AwakeShares;
            float[][] temps = asleep ? table.SleepTemps : table.AwakeTemps;
            for (int j = 0; j < keys.Length; j++)
            {
                float share = shares[j];
                float t = anyRoom && rooms.TryGetValue(keys[j], out var alt) && i >= alt.from ? alt.place.Temperature[i] : temps[j][i];
                float below = Math.Max(0f, min - t);
                float above = Math.Max(0f, t - max);
                cold += share * below * dt;
                heat += share * above * dt;
                if (first < 0 && below + above > 0f) first = i;
            }
        }
        return (cold, heat, first);
    }

    private static (float exposure, float lead) Evaluate(ClimateState climate, IEnumerable<ClimateOption> chosen)
    {
        var comfort = new Dictionary<int, (float min, float max, int from)>();
        var rooms = new Dictionary<int, (ClimatePlace place, int from)>();
        foreach (ClimateOption option in chosen)
        {
            ClimateOption effect = option.Unlocks ?? option;
            int from = (int)Math.Ceiling(option.DelayTicks / climate.Step);
            foreach (var pair in effect.Comfort) comfort[pair.Key] = (pair.Value.min, pair.Value.max, from);
            if (effect.Alt != null) rooms[effect.Room] = (effect.Alt, from);
            foreach (var pair in effect.Also) rooms[pair.Key] = (pair.Value, from);
        }
        float total = 0f;
        int first = -1;
        foreach (ClimatePawn person in climate.Pawns)
        {
            (float cold, float heat, int f) = ExposeFast(climate, person, comfort, rooms);
            total += cold + heat;
            if (f >= 0 && (first < 0 || f < first)) first = f;
        }
        return (total, first < 0 ? climate.HorizonDays : first * climate.Step / (float)GenDate.TicksPerDay);
    }

    internal static float GarmentGain(ClimateState climate, Map map, ThingDef garment, ThingDef stuff, float leadTicks)
    {
        int stocked = map.listerThings.ThingsOfDef(garment).Count(t => t.Spawned && !t.IsForbidden(Faction.OfPlayer));
        var wearer = climate.Pawns.Where(p => p.Cold + p.Heat > 0f && Wearable(p, garment, null))
            .Select(p => (person: p, comfort: Comfort(p, garment, stuff, null)))
            .Where(w => w.comfort != null).Select(w => (w.person, comfort: w.comfort.Value, gain: Improvement(climate, w.person, w.comfort.Value, 0)))
            .Where(w => w.gain > 0f).OrderByDescending(w => w.gain).Skip(stocked).FirstOrDefault();
        if (wearer.person == null) return 0f;
        var option = new ClimateOption { Kind = "craft", Def = garment, Stuff = stuff, DelayTicks = leadTicks };
        option.Comfort[wearer.person.Pawn.thingIDNumber] = wearer.comfort;
        return Math.Max(0f, Gain(climate, new[] { option }, out _));
    }

    internal static float GainFrom(ColonyMindComponent state, ClimateOption option, float leadTicks, int now)
    {
        int start = (Find.TickManager.TicksAbs + (int)Math.Min(leadTicks, int.MaxValue / 4)) / GenDate.TicksPerHour * GenDate.TicksPerHour;
        int hour = now / GenDate.TicksPerHour * GenDate.TicksPerHour;
        float delay = option.DelayTicks;
        try
        {
            if (windows.Count > 64) windows.Clear();
            if (!windows.TryGetValue((state.map.uniqueID, start, hour), out ClimateState later))
                windows[(state.map.uniqueID, start, hour)] = later = Assess(state, state.View(now).Needs, now, start, false);
            option.DelayTicks = 0f;
            return Math.Max(0f, Gain(later, new[] { option }, out _));
        }
        catch (Exception error)
        {
            Log.ErrorOnce($"{MindsMod.Tag} climate window assessment failed: {error}", 0x3c11a9);
            return 0f;
        }
        finally { option.DelayTicks = delay; }
    }

    private static float Gain(ClimateState climate, IEnumerable<ClimateOption> chosen, out float after)
    {
        (float exposure, float lead) = Evaluate(climate, chosen);
        after = exposure;
        return Normalized(climate.Exposure, climate.Lead) - Normalized(exposure, lead);
    }

    private static float Score(ClimateOption option)
    {
        float effort = option.EffortTicks / Math.Max(1f, ColonyDecisionContract.Current.Execution.EffortScaleTicks);
        float value = option.Value / Math.Max(1f, PlannerWeights.Build.ClimateValueScale);
        return option.Gain <= 0f ? 0f : option.Gain / (1f + effort + value + option.Crowd);
    }

    private static float Delay(float effortTicks) => effortTicks / Math.Max(0.01f, PlannerWeights.Supply.WorkShare);

    private static void Options(ColonyMindComponent state, ColonyNeeds needs, ClimateState climate)
    {
        Map map = state.map;
        List<Pawn> able = climate.Pawns.Select(p => p.Pawn).Where(Authority.Able).ToList();
        Wear(state, climate);
        Craft(map, needs, climate, able, false, null);
        Build(map, needs, climate, able, false, null);
        Research(map, needs, climate, able);
        foreach (ClimateOption option in climate.Options)
        {
            option.Gain = Gain(climate, new[] { option }, out option.After);
            option.Score = Score(option);
        }
        Supply(map, needs, climate);
        int now = Find.TickManager.TicksGame;
        foreach (ClimateOption option in climate.Options.Where(o => o.Blocker == null))
        {
            if (!state.cooldowns.Ready(Cooldowns.Climate, now, Hours(PlannerWeights.Build.ClimateRetryHours), Key(option))) option.Blocker = "retry_wait";
            else if (option.Kind == "wear" && !state.cooldowns.Ready(Cooldowns.ClimateWear, now, Hours(PlannerWeights.Build.ClimateWearHours), WearKey(option))) option.Blocker = "worn_recently";
        }
        int keep = Math.Max(1, PlannerWeights.Build.ClimateOptions);
        if (climate.Options.Count > keep)
        {
            List<ClimateOption> kept = climate.Options.OrderByDescending(o => o.Blocker == null).ThenByDescending(o => o.Score).Take(keep).ToList();
            climate.Options.Clear();
            climate.Options.AddRange(kept);
        }
        climate.Wanted = climate.Options.Where(o => o.Kind == "research" && o.Blocker is null or "research_busy" && o.Gain >= MinimumGain(climate))
            .OrderByDescending(o => o.Score).FirstOrDefault()?.Project;
    }

    private static int Hours(float hours) => (int)(hours * GenDate.TicksPerHour);

    private static int Key(ClimateOption option) => GenText.StableStringHash(Encode(option, 0));

    internal static bool HeatedRoom(Map map) => !ColdShelter.AtRisk(map);

    internal static bool Undresses(Pawn pawn, ThingDef replacing, Apparel removing, int now)
    {
        ColonyMindComponent state = pawn.MapHeld == null ? null : ColonyMindComponent.For(pawn.MapHeld);
        if (state == null || pawn.apparel == null) return false;
        int span = Hours(PlannerWeights.Build.ClimateWearHours);
        IEnumerable<Apparel> lost = removing != null ? new[] { removing } : replacing == null ? Enumerable.Empty<Apparel>() : ObjectiveModel.Conflicts(pawn, replacing);
        return lost.Any(a => a != null && !state.cooldowns.Ready(Cooldowns.ClimateDressed, now, span, a.thingIDNumber));
    }

    private static int WearKey(ClimateOption option) => GenText.StableStringHash(option.Comfort.Keys.First() + "/" + option.Def?.defName);

    private static void Supply(Map map, ColonyNeeds needs, ClimateState climate)
    {
        float minimum = MinimumGain(climate);
        ClimateOption build = climate.Options.Where(o => o.Kind is "heat" or "cool" && o.Blocker is "materials" or "no_fuel" && o.Gain >= minimum)
            .OrderByDescending(o => o.Score).FirstOrDefault();
        if (build != null)
        {
            foreach (ThingDefCountClass cost in build.Def.CostListAdjusted(build.Stuff, false).Where(c => needs.Available(c.thingDef) < c.count))
            {
                Acquisition.Want(map, new[] { cost.thingDef }, cost.count, "climate_build:" + cost.thingDef.defName);
            }
        }
        ClimateOption powered = climate.Options.Where(o => o.Blocker == null && o.Gain >= minimum && o.Plant != null).OrderByDescending(o => o.Score).FirstOrDefault();
        foreach (ClimateOption chosen in new[] { build, powered }.Where(o => o != null))
        {
            foreach (ThingDef burner in new[] { chosen.Kind is "heat" or "cool" ? chosen.Def : null, chosen.Plant }.Where(d => d != null))
            {
                CompProperties_Refuelable burns = burner.GetCompProperties<CompProperties_Refuelable>();
                List<ThingDef> kinds = burns?.fuelFilter?.AllowedThingDefs.OrderBy(d => d.BaseMarketValue).ThenBy(d => d.defName, StringComparer.Ordinal).ToList();
                if (kinds == null || kinds.Count == 0 || burns.fuelConsumptionRate <= 0f) continue;
                float before = climate.Fuel.TryGetValue(kinds[0], out var known) ? known.need : 0f;
                climate.Fuel[kinds[0]] = (before + burns.fuelConsumptionRate * climate.HorizonDays, kinds);
            }
        }
        foreach (KeyValuePair<ThingDef, (float need, List<ThingDef> kinds)> fuel in climate.Fuel)
        {
            Acquisition.Want(map, fuel.Value.kinds, (int)Math.Ceiling(fuel.Value.need), "climate_fuel:" + fuel.Key.defName);
        }
    }

    private static IEnumerable<StatDef> ApparelStats => ColonyDecisionContract.Current.EffectMappings.Where(m => m.Kind == "apparel")
        .Select(m => DefDatabase<StatDef>.GetNamedSilentFail(m.Stat)).Where(s => s != null).Distinct();

    private static readonly Dictionary<(int pawn, string worn, float min, float max, ThingDef def, ThingDef stuff), (float min, float max)?> comforts = new();

    private static (float min, float max)? Comfort(ClimatePawn person, ThingDef def, ThingDef stuff, Thing thing)
    {
        if (thing != null) return Projected(person, def, stuff, thing);
        person.Worn ??= string.Join(",", person.Pawn.apparel?.WornApparel.Select(a => a.thingIDNumber.ToString(CultureInfo.InvariantCulture)) ?? Enumerable.Empty<string>())
            + "|" + string.Join(",", person.Observed.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value.ToString("R", CultureInfo.InvariantCulture)));
        var key = (person.Pawn.thingIDNumber, person.Worn, person.Min, person.Max, def, stuff);
        if (comforts.TryGetValue(key, out var known)) return known;
        if (comforts.Count > 8192) comforts.Clear();
        return comforts[key] = Projected(person, def, stuff, null);
    }

    private static (float min, float max)? Projected(ClimatePawn person, ThingDef def, ThingDef stuff, Thing thing)
    {
        ObjectiveSpec thermal = Thermal;
        if (thermal?.LowerMetric == null || thermal.UpperMetric == null || !person.Observed.ContainsKey(thermal.LowerMetric) || !person.Observed.ContainsKey(thermal.UpperMetric)) return null;
        var proposal = new CapabilityProposal { Actor = person.Pawn.thingIDNumber, Action = "stock", Product = def.defName, Stuff = stuff?.defName };
        foreach (StatDef stat in ApparelStats) proposal.Effects[stat.defName] = thing != null ? thing.GetStatValue(stat) : def.GetStatValueAbstract(stat, stuff);
        Dictionary<string, float> after = !ExactProjection && ThermalOnlyMapped(thermal) ? ThermalProject(person.Pawn, proposal, person.Observed, thermal)
            : ObjectiveModel.Project(person.Pawn, proposal, person.Observed);
        return (person.Min + after[thermal.LowerMetric] - person.Observed[thermal.LowerMetric], person.Max + after[thermal.UpperMetric] - person.Observed[thermal.UpperMetric]);
    }

    internal static Dictionary<string, object> Replay(ColonyMindComponent state, int now)
    {
        ColonyNeeds needs = ColonyNeeds.Compute(state.map);
        ClimateState had = cache.TryGetValue(state.map.uniqueID, out ClimateState cached) ? cached : null;
        List<string> exact, fast;
        ExactProjection = ExactExposure = true;
        comforts.Clear();
        try { exact = Describe(Current(state, needs, now, fresh: true)); }
        finally { ExactProjection = ExactExposure = false; }
        comforts.Clear();
        fast = Describe(Current(state, needs, now, fresh: true));
        if (had != null) cache[state.map.uniqueID] = had;
        int first = Enumerable.Range(0, Math.Min(exact.Count, fast.Count)).FirstOrDefault(i => exact[i] != fast[i], -1);
        return new Dictionary<string, object>
        {
            ["identical"] = exact.SequenceEqual(fast), ["entries"] = exact.Count, ["fast_entries"] = fast.Count,
            ["first_difference"] = first < 0 ? null : $"{exact[first]} | {fast[first]}",
        };
    }

    private static List<string> Describe(ClimateState climate)
    {
        var lines = new List<string> { $"climate {climate.Cold:R} {climate.Heat:R} {climate.Demand:R} {climate.Lead:R} {climate.Wanted?.defName}" };
        lines.AddRange(climate.Pawns.Select(p => $"pawn {p.Pawn.thingIDNumber} {p.Cold:R} {p.Heat:R}"));
        lines.AddRange(climate.Options.Select(o => $"option {o.Kind} {o.Def?.defName} {o.Stuff?.defName} {o.Project?.defName} {o.Count} {o.Blocker} {o.Gain:R} {o.Score:R} {o.After:R} "
            + string.Join(",", o.Comfort.OrderBy(c => c.Key).Select(c => $"{c.Key}:{c.Value.min:R}/{c.Value.max:R}"))));
        lines.AddRange(climate.Fuel.OrderBy(f => f.Key.defName).Select(f => $"fuel {f.Key.defName} {f.Value.need:R}"));
        return lines;
    }

    internal static bool ExactProjection = System.Environment.GetEnvironmentVariable("MINDS_EXACT") == "1";
    private static ColonyDecisionContract thermalChecked;
    private static bool thermalOnly;

    private static bool ThermalOnlyMapped(ObjectiveSpec thermal)
    {
        ColonyDecisionContract contract = ColonyDecisionContract.Current;
        if (thermalChecked != contract)
        {
            thermalChecked = contract;
            thermalOnly = !contract.Observations.Any(b => (b.Source == "temperature" || b.Source == Readiness.Source) && (b.Metric == thermal.LowerMetric || b.Metric == thermal.UpperMetric));
        }
        return thermalOnly;
    }

    private static Dictionary<string, float> ThermalProject(Pawn pawn, CapabilityProposal proposal, Dictionary<string, float> observed, ObjectiveSpec thermal)
    {
        var after = new Dictionary<string, float>
        {
            [thermal.LowerMetric] = observed[thermal.LowerMetric],
            [thermal.UpperMetric] = observed[thermal.UpperMetric],
        };
        ThingDef def = proposal.Product == null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(proposal.Product);
        string kind = ObjectiveModel.KindOf(proposal);
        foreach (EffectMapping map in ColonyDecisionContract.Current.EffectMappings.Where(m => m.Kind == kind))
        {
            if (map.Metric != thermal.LowerMetric && map.Metric != thermal.UpperMetric) continue;
            if (!proposal.Effects.TryGetValue(map.Stat, out float value)) continue;
            if (kind == "apparel" && proposal.Action != "remove_apparel")
            {
                StatDef stat = DefDatabase<StatDef>.GetNamedSilentFail(map.Stat);
                if (stat == null) continue;
                value -= ObjectiveModel.Conflicts(pawn, def).Sum(a => a.GetStatValue(stat));
            }
            after[map.Metric] = (map.Mode == "replace" ? 0f : after.GetValueOrDefault(map.Metric)) + value * map.Coefficient;
        }
        return after;
    }

    private static bool Wearable(ClimatePawn person, ThingDef def, Thing thing)
    {
        if (thing != null) return Fits(person, def, thing);
        if (person.Wearable.TryGetValue(def, out bool known)) return known;
        return person.Wearable[def] = Fits(person, def, null);
    }

    private static bool Fits(ClimatePawn person, ThingDef def, Thing thing)
    {
        Pawn pawn = person.Pawn;
        if (pawn.apparel == null || !ApparelUtility.HasPartsToWear(pawn, def) || def.apparel?.developmentalStageFilter.Has(pawn.DevelopmentalStage) != true) return false;
        if (thing is Apparel apparel && !apparel.PawnCanWear(pawn)) return false;
        if (pawn.outfits?.CurrentApparelPolicy?.filter.Allows(def) == false) return false;
        List<Apparel> conflicts = ObjectiveModel.Conflicts(pawn, def).ToList();
        return !conflicts.Any(a => pawn.outfits?.forcedHandler.IsForced(a) == true) && (Readiness.Armour(def) || !conflicts.Any(a => Readiness.Armour(a.def)));
    }

    private static float Improvement(ClimateState climate, ClimatePawn person, (float min, float max) comfort, int from)
    {
        if (person.Improved.TryGetValue((comfort.min, comfort.max, from), out float known)) return known;
        var shifted = new Dictionary<int, (float min, float max, int from)> { [person.Pawn.thingIDNumber] = (comfort.min, comfort.max, from) };
        (float cold, float heat, _) = ExposeFast(climate, person, shifted, null);
        float side = person.Cold >= person.Heat ? person.Cold - cold : person.Heat - heat;
        return person.Improved[(comfort.min, comfort.max, from)] = Math.Min(side, person.Cold + person.Heat - cold - heat);
    }

    private static void Wear(ColonyMindComponent state, ClimateState climate)
    {
        Map map = state.map;
        var claimed = CapabilityPlanner.Active(state).SelectMany(e => e.attempt.Execution.Resources).ToHashSet();
        foreach (Pawn colonist in climate.Pawns.Select(p => p.Pawn))
        {
            if (colonist.CurJobDef == JobDefOf.Wear && colonist.CurJob.targetA.Thing != null) claimed.Add(colonist.CurJob.targetA.Thing.thingIDNumber);
            foreach (QueuedJob queued in colonist.jobs?.jobQueue ?? new JobQueue())
            {
                if (queued.job.def == JobDefOf.Wear && queued.job.targetA.Thing != null) claimed.Add(queued.job.targetA.Thing.thingIDNumber);
            }
        }
        List<Apparel> stock = map.listerThings.ThingsInGroup(ThingRequestGroup.Apparel).OfType<Apparel>()
            .Where(a => a.Spawned && !a.Position.Fogged(map) && !a.IsForbidden(Faction.OfPlayer) && !a.IsBurning() && !claimed.Contains(a.thingIDNumber) && ApparelStats.Any(s => a.GetStatValue(s) > 0f))
            .Take(ColonyDecisionContract.Current.Discovery.MaxMapThings).ToList();
        foreach (ClimatePawn person in climate.Pawns.Where(p => p.Cold + p.Heat > 0f && !CapabilityPlanner.Holds(state, p.Pawn)))
        {
            Pawn pawn = person.Pawn;
            var best = new List<ClimateOption>();
            foreach (Apparel apparel in stock)
            {
                if (!Wearable(person, apparel.def, apparel) || Comfort(person, apparel.def, apparel.Stuff, apparel) is not { } comfort
                    || Improvement(climate, person, comfort, 0) <= 0f || !pawn.CanReach(apparel, PathEndMode.ClosestTouch, Danger.Some) || !pawn.CanReserve(apparel)) continue;
                float travel = pawn.Position.DistanceTo(apparel.Position) * GenTicks.TicksPerRealSecond / Math.Max(0.1f, pawn.GetStatValue(StatDefOf.MoveSpeed));
                var option = new ClimateOption { Kind = "wear", Def = apparel.def, Stuff = apparel.Stuff, Target = apparel, EffortTicks = travel, DelayTicks = travel };
                option.Comfort[pawn.thingIDNumber] = comfort;
                best.Add(option);
            }
            climate.Options.AddRange(best.OrderByDescending(o => Improvement(climate, person, o.Comfort[pawn.thingIDNumber], 0)).Take(2));
        }
    }

    private static void Bind()
    {
        if (defsSeen == DefDatabase<ThingDef>.AllDefsListForReading.Count && sources != null) return;
        CapabilityIndex.Ensure();
        sources = DefDatabase<ThingDef>.AllDefsListForReading
            .Where(def => def.category == ThingCategory.Building && def.BuildableByPlayer && def.blueprintDef != null && BuildPlanner.Buildable(def)
                && (def.GetCompProperties<CompProperties_HeatPusher>()?.heatPerSecond is float heat && heat != 0f
                    || def.GetCompProperties<CompProperties_TempControl>()?.energyPerSecond is float energy && energy != 0f))
            .OrderBy(def => def.defName, StringComparer.Ordinal).ToList();
        List<StatDef> stats = ApparelStats.ToList();
        garments = DefDatabase<ThingDef>.AllDefsListForReading.Where(def => def.apparel != null && stats.Any(s => CapabilityIndex.Declares(def, s)))
            .SelectMany(def => CapabilityIndex.Recipes(def).Select(recipe => (recipe, def))).OrderBy(p => p.recipe.defName, StringComparer.Ordinal).ToList();
        defsSeen = DefDatabase<ThingDef>.AllDefsListForReading.Count;
    }

    private static bool Unlocked(List<ResearchProjectDef> prerequisites, ResearchProjectDef single, ResearchProjectDef assume)
    {
        bool Done(ResearchProjectDef p) => p == null || p.IsFinished || p == assume;
        return Done(single) && (prerequisites == null || prerequisites.All(Done));
    }

    private static bool Requires(List<ResearchProjectDef> prerequisites, ResearchProjectDef single, ResearchProjectDef project)
        => single == project || prerequisites?.Contains(project) == true;

    private static void Craft(Map map, ColonyNeeds needs, ClimateState climate, List<Pawn> able, bool hypothetical, ResearchProjectDef assume, List<ClimateOption> into = null)
    {
        Bind();
        into ??= climate.Options;
        ColonyMindComponent state = ColonyMindComponent.For(map);
        int now = Find.TickManager.TicksGame;
        List<ClimatePawn> exposed = climate.Pawns.Where(p => p.Cold + p.Heat > 0f && (hypothetical || state == null
            || state.cooldowns.Ready(Cooldowns.ClimateCraft, now, Hours(PlannerWeights.Build.ClimateWearHours), p.Pawn.thingIDNumber))).ToList();
        if (exposed.Count == 0) return;
        List<Building> benches = map.listerBuildings.allBuildingsColonist.Where(b => b is IBillGiver giver && giver.BillStack != null).ToList();
        if (!hypothetical && state != null)
        {
            foreach (IBillGiver giver in benches.Cast<IBillGiver>())
            {
                foreach (Bill_Production done in giver.BillStack.Bills.OfType<Bill_Production>().Where(b => b.repeatMode == BillRepeatModeDefOf.RepeatCount && b.repeatCount <= 0
                    && state.Owned(b)?.kind == Kind).ToList()) giver.BillStack.Delete(done);
            }
        }
        foreach ((RecipeDef recipe, ThingDef product) in garments)
        {
            if (!exposed.Any(person => Wearable(person, product, null))) continue;
            HashSet<ThingDef> users = CapabilityIndex.Users(recipe);
            ThingDef unlocks = assume == null ? null : users.Where(d => d.BuildableByPlayer && Requires(d.researchPrerequisites, null, assume) && Unlocked(d.researchPrerequisites, null, assume)
                && d.CostListAdjusted(GenStuff.DefaultStuffFor(d), false).All(c => needs.Available(c.thingDef) >= c.count)).OrderBy(d => d.GetStatValueAbstract(StatDefOf.WorkToBuild, GenStuff.DefaultStuffFor(d))).FirstOrDefault();
            bool open = assume == null ? recipe.AvailableNow
                : (Requires(recipe.researchPrerequisites, recipe.researchPrerequisite, assume) || unlocks != null) && Unlocked(recipe.researchPrerequisites, recipe.researchPrerequisite, assume)
                    && recipe.memePrerequisitesAny == null && recipe.factionPrerequisiteTags == null && !recipe.fromIdeoBuildingPreceptOnly;
            if (!open) continue;
            Building bench = benches.FirstOrDefault(b => users.Contains(b.def) && ((IBillGiver)b).CurrentlyUsableForBills() && !b.IsBurning()
                && ((IBillGiver)b).BillStack.Count < BillStack.MaxCount && (assume != null || recipe.AvailableOnNow(b)));
            ThingDef giverDef = bench?.def ?? unlocks;
            bool pending = benches.Any(b => ((IBillGiver)b).BillStack.Bills.Any(bill => bill.recipe == recipe && !bill.suspended && bill.ShouldDoNow()));
            WorkTypeDef work = giverDef == null ? null : CapabilityIndex.WorkGivers.Where(w => w.fixedBillGiverDefs?.Contains(giverDef) == true
                && (recipe.requiredGiverWorkType == null || w.workType == recipe.requiredGiverWorkType)).Select(w => w.workType).FirstOrDefault(w => w != null);
            List<Pawn> crafters = work == null ? new List<Pawn>() : able.Where(p => p.workSettings?.EverWork == true && !p.WorkTypeIsDisabled(work) && recipe.PawnSatisfiesSkillRequirements(p)).ToList();
            IEnumerable<ThingDef> stuffs = product.MadeFromStuff
                ? needs.Items.Keys.Where(s => s.stuffProps?.CanMake(product) == true && recipe.fixedIngredientFilter?.Allows(s) != false).OrderBy(s => s.defName, StringComparer.Ordinal).Take(8)
                : new ThingDef[] { null };
            int stocked = map.listerThings.ThingsOfDef(product).Count(t => t.Spawned && !t.IsForbidden(Faction.OfPlayer));
            bool afforded = false;
            foreach (ThingDef stuff in stuffs)
            {
                (int afford, float value) = Ingredients(recipe, stuff, needs);
                var wearers = new List<(ClimatePawn person, (float min, float max) comfort, float gain)>();
                foreach (ClimatePawn person in exposed)
                {
                    if (!Wearable(person, product, null) || Comfort(person, product, stuff, null) is not { } comfort) continue;
                    float gain = Improvement(climate, person, comfort, 0);
                    if (gain > 0f) wearers.Add((person, comfort, gain));
                }
                int wanted = wearers.Count == 0 ? 0 : Math.Min(wearers.Count, Economy.Production.Open(map, product, stuff));
                if (wanted <= 0) continue;
                afforded |= afford > 0;
                int count = Math.Max(1, Math.Min(wanted, Math.Max(1, afford)));
                float speed = crafters.Count == 0 ? 1f : crafters.Max(p => recipe.workSpeedStat == null ? 1f : Math.Max(0.1f, p.GetStatValue(recipe.workSpeedStat)));
                var option = new ClimateOption
                {
                    Kind = "craft", Def = product, Stuff = stuff, Recipe = recipe, Target = bench, Count = count, Work = work,
                    EffortTicks = count * recipe.WorkAmountForStuff(stuff) / speed + (bench == null && unlocks != null ? unlocks.GetStatValueAbstract(StatDefOf.WorkToBuild, GenStuff.DefaultStuffFor(unlocks)) : 0f),
                    Value = count * value + (bench == null && unlocks != null ? unlocks.CostListAdjusted(GenStuff.DefaultStuffFor(unlocks), false).Sum(c => c.count * c.thingDef.BaseMarketValue) : 0f),
                };
                option.DelayTicks = Delay(option.EffortTicks);
                foreach (var wearer in wearers.OrderByDescending(w => w.gain).Take(count)) option.Comfort[wearer.person.Pawn.thingIDNumber] = wearer.comfort;
                option.Blocker = giverDef == null ? "no_bench" : pending ? "bill_pending" : crafters.Count == 0 ? "no_crafter" : afford <= 0 ? "materials" : null;
                if (hypothetical && option.Blocker != null) continue;
                into.Add(option);
            }
            if (!hypothetical && !afforded && product.MadeFromStuff) WantStuff(map, climate, exposed, recipe, product, stocked);
        }
    }

    private static readonly Dictionary<ThingDef, List<ThingDef>> stuffFor = new();

    private static void WantStuff(Map map, ClimateState climate, List<ClimatePawn> exposed, RecipeDef recipe, ThingDef product, int stocked)
    {
        if (!stuffFor.TryGetValue(product, out List<ThingDef> candidates))
        {
            stuffFor[product] = candidates = DefDatabase<ThingDef>.AllDefsListForReading.Where(s => s.IsStuff && s.stuffProps.CanMake(product)
                    && recipe.fixedIngredientFilter?.Allows(s) != false && recipe.ingredients.Any(i => i.filter.Allows(s)))
                .OrderBy(s => s.BaseMarketValue).ThenBy(s => s.defName, StringComparer.Ordinal).ToList();
        }
        var wanted = new List<ThingDef>();
        int most = CapacityContract.Current?.Acquisition?.MaxAlternatives ?? 0;
        foreach (ThingDef stuff in candidates)
        {
            if (wanted.Count >= most) break;
            int fits = exposed.Count(person => Wearable(person, product, null) && Comfort(person, product, stuff, null) is { } comfort && Improvement(climate, person, comfort, 0) > 0f);
            if (fits > stocked) wanted.Add(stuff);
        }
        if (wanted.Count == 0) return;
        IngredientCount ingredient = recipe.ingredients.First(i => i.filter.Allows(wanted[0]));
        Acquisition.Want(map, wanted, Math.Max(1, ingredient.CountRequiredOfFor(wanted[0], recipe)), "garment:" + product.defName);
    }

    private static (int count, float value) Ingredients(RecipeDef recipe, ThingDef stuff, ColonyNeeds needs)
    {
        int count = int.MaxValue;
        float value = 0f;
        foreach (IngredientCount ingredient in recipe.ingredients)
        {
            IEnumerable<ThingDef> allowed = stuff != null && ingredient.filter.Allows(stuff) ? new[] { stuff } : ingredient.filter.AllowedThingDefs;
            ThingDef best = null;
            int bestCount = 0;
            int need = 1;
            foreach (ThingDef def in allowed)
            {
                int required = Math.Max(1, ingredient.CountRequiredOfFor(def, recipe));
                int items = needs.Available(def) / required;
                if (best == null || items > bestCount) { best = def; bestCount = items; need = required; }
            }
            if (best == null) return (0, 0f);
            count = Math.Min(count, bestCount);
            value += need * best.BaseMarketValue;
        }
        return (count == int.MaxValue ? 0 : count, value);
    }

    private static IEnumerable<ClimatePlace> Occupied(ClimateState climate)
    {
        var keys = new HashSet<int>();
        foreach (ClimatePawn person in climate.Pawns.Where(p => p.Cold + p.Heat > 0f))
        {
            foreach ((int key, float _) in (person.Sleep ?? new()).Concat(person.Awake)) keys.Add(key);
        }
        return keys.Where(k => k >= 0 && climate.Places[k].Room != null).Select(k => climate.Places[k]);
    }

    private static void Build(Map map, ColonyNeeds needs, ClimateState climate, List<Pawn> able, bool hypothetical, ResearchProjectDef assume, List<ClimateOption> into = null)
    {
        Bind();
        into ??= climate.Options;
        List<Pawn> builders = able.Where(p => p.workSettings?.EverWork == true && !p.WorkTypeIsDisabled(WorkTypeDefOf.Construction)).ToList();
        float speed = builders.Count == 0 ? 1f : builders.Max(p => Math.Max(0.1f, p.GetStatValue(StatDefOf.ConstructionSpeed)));
        foreach (ClimatePlace place in Occupied(climate).ToList())
        {
            Room room = place.Room;
            List<ClimatePawn> inside = climate.Pawns.Where(p => (p.Sleep ?? new()).Concat(p.Awake).Any(x => x.key == place.Key)).ToList();
            bool cold = inside.Any(p => p.Cold > 0f);
            bool hot = inside.Any(p => p.Heat > 0f);
            ClimatePlace roofed = null;
            List<IntVec3> roof = null;
            if (place.Outdoor)
            {
                roof = room.Cells.Where(c => !c.Roofed(map)).ToList();
                if (roof.Count == 0 || roof.Any(c => !RoofCollapseUtility.WithinRangeOfRoofHolder(c, map, true) || map.areaManager.NoRoof[c])) continue;
                roofed = Place(map, climate, room, roofed: true);
                if (assume == null)
                {
                    var bare = new ClimateOption { Kind = "roof", Room = place.Key, Roof = roof, Cell = roof[0], Work = WorkTypeDefOf.Construction, EffortTicks = roof.Count * RoofWork / speed };
                    bare.Alt = place.With(null, roofed);
                    bare.Alt.Temperature = Series(climate, bare.Alt);
                    bare.DelayTicks = Delay(bare.EffortTicks);
                    bare.Blocker = builders.Count == 0 ? "no_builder" : roof.Any(c => map.areaManager.BuildRoof[c]) ? "roof_pending" : null;
                    into.Add(bare);
                }
            }
            if (assume == null)
            {
                Power(map, needs, climate, place, builders, speed, into);
                Feed(map, climate, place, into);
                Switch(map, climate, place, into);
            }
            var dormant = new HashSet<bool>(room.ContainedAndAdjacentThings.OfType<Building>().Where(b => b.Spawned && b.Faction == Faction.OfPlayer && !Working(map, b)
                    && SourcesOf(map, b.def, b.Position, b.Rotation, room, b).Any())
                .Select(b => Heats(b.def).Any()));
            foreach (ThingDef def in sources)
            {
                bool open = assume == null ? def.IsResearchFinished : Requires(def.researchPrerequisites, null, assume) && Unlocked(def.researchPrerequisites, null, assume);
                if (!open) continue;
                bool heats = def.GetCompProperties<CompProperties_HeatPusher>()?.heatPerSecond > 0f || def.GetCompProperties<CompProperties_TempControl>()?.energyPerSecond > 0f;
                if (heats ? !cold : !hot) continue;
                ThingDef stuff = def.MadeFromStuff ? needs.Items.Keys.Where(s => s.stuffProps?.CanMake(def) == true && needs.Available(s) >= def.CostStuffCount)
                    .OrderBy(s => s.BaseMarketValue).ThenBy(s => s.defName, StringComparer.Ordinal).FirstOrDefault() : null;
                if (def.MadeFromStuff && stuff == null) continue;
                var key = (room.ID, def);
                if (!climate.Spots.TryGetValue(key, out (IntVec3 cell, Rot4 rot) spot))
                {
                    var known = (map.uniqueID, room.ID, def);
                    int now = Find.TickManager.TicksGame;
                    if (!remembered.TryGetValue(known, out var last) || (last.cell.IsValid ? !Free(map, def, last.cell, last.rot, stuff)
                        : now < last.tick || now - last.tick >= PlannerWeights.Deliberation.ViewWorldTicks))
                    {
                        int budget = ColonyDecisionContract.Current.Discovery.MaxPlacementChecks;
                        (IntVec3 found, Rot4 turned) = Spot(map, room, def, stuff, ref budget);
                        if (remembered.Count > 4096) remembered.Clear();
                        remembered[known] = last = (found, turned, now);
                    }
                    climate.Spots[key] = spot = (last.cell, last.rot);
                }
                else if (spot.cell.IsValid && !Free(map, def, spot.cell, spot.rot, stuff))
                {
                    int budget = ColonyDecisionContract.Current.Discovery.MaxPlacementChecks;
                    climate.Spots[key] = spot = Spot(map, room, def, stuff, ref budget);
                }
                (IntVec3 cell, Rot4 rot) = spot;
                Building replaced = null;
                if (!cell.IsValid && heats && !Cooler(def)) (replaced, cell, rot) = Upgrade(map, room, def, stuff);
                var option = new ClimateOption { Kind = heats ? "heat" : "cool", Def = def, Stuff = stuff, Room = place.Key, Cell = cell, Rot = rot, Roof = roof, Work = WorkTypeDefOf.Construction, Target = replaced };
                List<ClimateSource> added = cell.IsValid ? SourcesOf(map, def, cell, rot, room, null).ToList() : new();
                option.Alt = place.With(null, roofed);
                if (replaced != null)
                {
                    foreach (ClimateSource source in SourcesOf(map, replaced.def, replaced.Position, replaced.Rotation, room, replaced)) option.Alt.Sources.Remove(source);
                }
                option.Alt.Sources.AddRange(added);
                option.Alt.Temperature = Series(climate, option.Alt);
                bool affordable = def.CostListAdjusted(stuff, false).All(c => needs.Available(c.thingDef) >= c.count);
                option.Value = def.CostListAdjusted(stuff, false).Sum(c => c.count * c.thingDef.BaseMarketValue);
                option.EffortTicks = def.GetStatValueAbstract(StatDefOf.WorkToBuild, stuff) / speed + (roof?.Count ?? 0) * RoofWork / speed
                    + (replaced == null ? 0f : replaced.GetStatValue(StatDefOf.WorkToBuild) / speed);
                CompProperties_Refuelable fuel = def.GetCompProperties<CompProperties_Refuelable>();
                ThingDef fuelDef = fuel?.fuelFilter?.AllowedThingDefs.Where(d => needs.Available(d) > 0).OrderBy(d => d.BaseMarketValue).FirstOrDefault();
                if (fuel != null) option.Value += fuel.fuelConsumptionRate * climate.HorizonDays * (fuelDef ?? fuel.fuelFilter?.AnyAllowedDef)?.BaseMarketValue ?? 0f;
                if (cell.IsValid)
                {
                    float stride = Stride(able);
                    option.RefuelPerDay = RefuelTicks(map, def, cell, stride);
                    option.Refuel = option.RefuelPerDay * NeededDays(climate, place);
                    option.EffortTicks += Haul(map, def, stuff, cell, stride) + option.Refuel;
                    option.Crowd = Crowding(map, room, def, cell, 1, inside.Count, climate.Pawns.Count);
                }
                float draw = def.GetCompProperties<CompProperties_Power>()?.PowerConsumption ?? 0f;
                bool supplied = true;
                if (draw > 0f)
                {
                    option.Days = NeededDays(climate, place);
                    option.Plant = PowerGrid.PowerPlantFor(map, draw, out supplied, option.Days);
                    if (option.Plant != null)
                    {
                        affordable &= option.Plant.CostListAdjusted(null, false).All(c => needs.Available(c.thingDef) >= c.count + def.CostListAdjusted(stuff, false).Where(d => d.thingDef == c.thingDef).Sum(d => d.count));
                        option.Value += option.Plant.CostListAdjusted(null, false).Sum(c => c.count * c.thingDef.BaseMarketValue);
                        option.EffortTicks += option.Plant.GetStatValueAbstract(StatDefOf.WorkToBuild) / speed;
                    }
                }
                option.DelayTicks = Delay(option.EffortTicks);
                option.Blocker = !cell.IsValid || added.Count == 0 ? "no_placement" : builders.Count == 0 || !builders.Any(b => b.skills?.GetSkill(SkillDefOf.Construction).Level >= def.constructionSkillPrerequisite) ? "no_builder"
                    : !affordable ? "materials" : fuel != null && fuelDef == null ? "no_fuel" : !supplied && option.Plant == null ? "no_power"
                    : replaced == null && dormant.Contains(heats) ? "dormant_source" : null;
                if (hypothetical && option.Blocker != null) continue;
                into.Add(option);
            }
            if (!hypothetical && inside.Count > 0) Rank(map, needs, climate, place, inside, into.Where(o => o.Room == place.Key && Device(o) && o.Blocker == null).ToList(), into);
        }
    }

    private static void Rank(Map map, ColonyNeeds needs, ClimateState climate, ClimatePlace place, List<ClimatePawn> inside, List<ClimateOption> devices, List<ClimateOption> into)
    {
        if (devices.Count == 0) return;
        ClimateState life = Lifetime(map);
        float dt = life.Step / (float)GenDate.TicksPerDay;
        float min = inside.Max(p => p.Min);
        float max = inside.Min(p => p.Max);
        ClimatePlace basis = place.With(null, null);
        basis.Residual = 0f;
        float[] bare = Series(life, basis);
        float effortScale = Math.Max(1f, ColonyDecisionContract.Current.Execution.EffortScaleTicks);
        float valueScale = Math.Max(1f, PlannerWeights.Build.ClimateValueScale);
        foreach (IGrouping<string, ClimateOption> kind in devices.GroupBy(o => o.Kind))
        {
            bool cold = kind.Key == "heat";
            float Gap(float[] series) => series.Sum(t => cold ? Math.Max(0f, min - t) : Math.Max(0f, t - max)) * dt;
            float open = Gap(bare);
            float needed = bare.Count(t => cold ? t < min : t > max) * dt;
            ClimateOption best = null;
            (int count, float cost) bestPlan = (int.MaxValue, float.MaxValue);
            foreach (ClimateOption option in kind)
            {
                ClimatePlace alt = option.Alt.With(null, null);
                alt.Residual = 0f;
                float closed = open - Gap(Series(life, alt));
                if (closed <= ExposureTolerance) continue;
                HeatOption? heat = cold ? RoomHeat.Option(option.Def, 0f) : null;
                if (heat?.Cap < min) { option.Blocker = "too_weak"; continue; }
                int count = heat == null ? Math.Max(1, (int)Math.Ceiling(open / closed - ExposureTolerance))
                    : Math.Max(1, (int)Math.Ceiling(RoomHeat.Need(place.Loss, place.Cells, min, bare.Min()) / heat.Value.Heat));
                if (count > PlannerWeights.Build.ClimateMaxDevices)
                {
                    option.Blocker = "too_weak";
                    continue;
                }
                ThingDef fuel = option.Def.GetCompProperties<CompProperties_Refuelable>()?.fuelFilter?.AllowedThingDefs.OrderBy(d => d.BaseMarketValue).FirstOrDefault();
                float burn = (option.Def.GetCompProperties<CompProperties_Refuelable>()?.fuelConsumptionRate ?? 0f) * needed * (fuel?.BaseMarketValue ?? 0f);
                float value = option.Def.CostListAdjusted(option.Stuff, false).Sum(c => c.count * c.thingDef.BaseMarketValue) + burn
                    + (option.Plant?.CostListAdjusted(null, false).Sum(c => c.count * c.thingDef.BaseMarketValue) ?? 0f);
                float work = option.EffortTicks - option.Refuel + option.RefuelPerDay * needed;
                float crowd = Crowding(map, place.Room, option.Def, option.Cell, count, inside.Count, climate.Pawns.Count);
                float cost = count * (1f + work / effortScale + value / valueScale) + crowd;
                if (cost < bestPlan.cost) (best, bestPlan) = (option, (count, cost));
            }
            if (best == null) continue;
            foreach (ClimateOption option in kind.Where(o => o != best)) option.Blocker ??= "outranked";
            float span = life.Samples * dt;
            float Lead(float delayTicks) => Math.Max(0f, 1f - delayTicks / GenDate.TicksPerDay / Math.Max(1f, span));
            float deviceRate = bestPlan.cost <= 0f ? 0f : open * Lead(best.DelayTicks) / bestPlan.cost;
            (string blocker, float rate, ClimateOption plan) winner = (null, deviceRate, null);
            float apparelClosed = 0f;
            float apparelCost = 0f;
            foreach (ClimatePawn person in inside)
            {
                float Own(float bound) => bare.Sum(t => cold ? Math.Max(0f, bound - t) : Math.Max(0f, t - bound)) * dt;
                ClimateOption wear = climate.Options.Where(o => o.Kind is "wear" or "craft" && o.Blocker == null && o.Comfort.ContainsKey(person.Pawn.thingIDNumber))
                    .OrderByDescending(o => cold ? person.Min - o.Comfort[person.Pawn.thingIDNumber].min : o.Comfort[person.Pawn.thingIDNumber].max - person.Max).FirstOrDefault();
                if (wear == null) continue;
                (float low, float high) shifted = wear.Comfort[person.Pawn.thingIDNumber];
                apparelClosed += (Own(cold ? person.Min : person.Max) - Own(cold ? shifted.low : shifted.high)) * Lead(wear.DelayTicks);
                apparelCost += (1f + wear.EffortTicks / effortScale + wear.Value / valueScale) / Math.Max(1, wear.Comfort.Count);
            }
            if (apparelCost > 0f && apparelClosed / apparelCost > winner.rate) winner = ("apparel_first", apparelClosed / apparelCost, null);
            float bedroomRate = 0f;
            List<ClimatePawn> sleepers = inside.Where(p => p.Sleep?.Any(s => s.key == place.Key) == true).ToList();
            if (cold && sleepers.Count > 1 && place.Room?.Role != RoomRoleDefOf.Bedroom && ColonyMindComponent.For(map) is ColonyMindComponent state && needs != null
                && !state.rooms.Any(r => r.role == RoomPlanner.Bedroom && !RoomPlanner.Built(map, r)) && RoomPlanner.CanStart(map, state, Find.TickManager.TicksGame)
                && RoomPlanner.DesignFor(RoomPlanner.Bedroom, map, needs, out _, 1) is RoomPlanner.Design bedroom)
            {
                float build = bedroom.Pieces.Where(p => !p.Reserve).Sum(p => p.Count * p.Def.CostListAdjusted(p.Stuff, false).Sum(c => c.count * c.thingDef.BaseMarketValue))
                    + BuildPlanner.Perimeter(BuildPlanner.WithWalls(bedroom.Width), BuildPlanner.WithWalls(bedroom.Depth)) * ThingDefOf.Wall.CostListAdjusted(bedroom.WallStuff, false).Sum(c => c.count * c.thingDef.BaseMarketValue);
                ThingDef heater = bedroom.Pieces.FirstOrDefault(p => p.Reserve)?.Def;
                float heat = heater == null ? 0f : heater.CostListAdjusted(GenStuff.DefaultStuffFor(heater), false).Sum(c => c.count * c.thingDef.BaseMarketValue)
                    + (heater.GetCompProperties<CompProperties_Refuelable>()?.fuelConsumptionRate ?? 0f) * needed;
                float work = bedroom.Pieces.Sum(p => p.Count * p.Def.GetStatValueAbstract(StatDefOf.WorkToBuild, p.Stuff))
                    + BuildPlanner.Perimeter(BuildPlanner.WithWalls(bedroom.Width), BuildPlanner.WithWalls(bedroom.Depth)) * ThingDefOf.Wall.GetStatValueAbstract(StatDefOf.WorkToBuild, bedroom.WallStuff);
                ClimatePawn mover = sleepers.OrderByDescending(p => p.Min).First();
                float asleep = mover.Asleep.Count(a => a) / (float)GenDate.HoursPerDay;
                float closed = bare.Sum(t => Math.Max(0f, mover.Min - t)) * dt * asleep * Lead(Delay(work));
                float cost = 1f + Delay(work) / effortScale + (build + heat) / valueScale;
                bedroomRate = closed / cost;
                if (closed / cost > winner.rate)
                {
                    var room = new ClimateOption { Kind = "room", Room = place.Key, Cell = place.Room.Cells.First(), Alt = place, Needed = true, EffortTicks = work, Value = build + heat,
                        Target = mover.Pawn.ownership?.OwnedBed ?? (Thing)mover.Pawn,
                        DelayTicks = Delay(work), Work = WorkTypeDefOf.Construction };
                    winner = ("too_big_to_heat", closed / cost, room);
                }
            }
            if (Gym.GymBoot.Active && planned.Add((map.uniqueID, place.Key, kind.Key, Find.TickManager.TicksGame / GenDate.TicksPerDay)))
            {
                Log.Message(string.Format(CultureInfo.InvariantCulture, "{0} climate plan {1}#{2} {3}: devices {4}x{5} rate {6:0.000}, apparel rate {7:0.000}, bedroom rate {8:0.000}, winner {9}",
                    MindsMod.Tag, place.Room?.Role?.defName ?? "None", place.Key, kind.Key, bestPlan.count, best.Def.defName, deviceRate,
                    apparelCost > 0f ? apparelClosed / apparelCost : 0f, bedroomRate, winner.blocker ?? "devices"));
            }
            if (winner.blocker == null) continue;
            foreach (ClimateOption option in kind) option.Blocker = winner.blocker;
            if (winner.plan != null) into.Add(winner.plan);
        }
    }

    private static readonly HashSet<(int map, int room, string kind, int day)> planned = new();

    private const float StandableSpace = 1.4f;
    private const float WalkableSpace = 0.5f;
    private static readonly AccessTools.FieldRef<Room, DefMap<RoomStatDef, float>> RoomStats = AccessTools.FieldRefAccess<Room, DefMap<RoomStatDef, float>>("stats");

    private static float Stride(List<Pawn> able) => able.Count == 0 ? 1f : able.Average(p => p.TicksPerMoveCardinal);

    private static float Reach(Map map, ThingDef item, IntVec3 cell)
    {
        float best = float.MaxValue;
        foreach (Thing thing in map.listerThings.ThingsOfDef(item))
        {
            if (thing.Spawned && !thing.IsForbidden(Faction.OfPlayer)) best = Math.Min(best, thing.Position.DistanceTo(cell));
        }
        return best < float.MaxValue ? best : cell.DistanceTo(BuildPlanner.Anchor(map));
    }

    private static float RefuelTicks(Map map, ThingDef def, IntVec3 cell, float stride)
    {
        CompProperties_Refuelable fuel = def.GetCompProperties<CompProperties_Refuelable>();
        ThingDef item = fuel?.fuelFilter?.AllowedThingDefs.OrderBy(d => d.BaseMarketValue).ThenBy(d => d.defName, StringComparer.Ordinal).FirstOrDefault();
        if (item == null || fuel.fuelConsumptionRate <= 0f || fuel.consumeFuelOnlyWhenUsed) return 0f;
        float perTrip = Math.Max(1e-3f, fuel.fuelCapacity * (1f - fuel.autoRefuelPercent));
        return fuel.fuelConsumptionRate / perTrip * (JobDriver_Refuel.RefuelingDuration + 2f * stride * Reach(map, item, cell));
    }

    private static float Haul(Map map, ThingDef def, ThingDef stuff, IntVec3 cell, float stride)
    {
        return def.CostListAdjusted(stuff, false).Sum(c => (float)Math.Ceiling(c.count / (float)Math.Max(1, c.thingDef.stackLimit)) * 2f * stride * Reach(map, c.thingDef, cell));
    }

    private static float Crowding(Map map, Room room, ThingDef def, IntVec3 cell, int count, int occupants, int colonists)
    {
        if (room == null || room.PsychologicallyOutdoors || occupants == 0 || count <= 0 || !cell.IsValid || !cell.InBounds(map)) return 0f;
        ThoughtDef thought = room.Role == RoomRoleDefOf.Bedroom ? ThoughtDefOf.SleptInBedroom : room.Role == RoomRoleDefOf.Barracks ? ThoughtDefOf.SleptInBarracks : null;
        float margin = ObjectiveModel.PawnObjectives.FirstOrDefault(o => o.Value == "mood")?.Margin ?? 0f;
        if (thought?.stages == null || thought.stages.Count == 0 || !(margin > 0f)) return 0f;
        float now = cell.Standable(map) ? StandableSpace : cell.WalkableByNormal(map) ? WalkableSpace : 0f;
        float after = def.passability == Traversability.Standable ? now : def.passability == Traversability.PassThroughOnly ? Math.Min(now, WalkableSpace) : 0f;
        float lost = (now - after) * count;
        if (lost <= 0f) return 0f;
        DefMap<RoomStatDef, float> stats = RoomStats(room);
        float space = stats[RoomStatDefOf.Space];
        float before = room.GetStat(RoomStatDefOf.Impressiveness);
        float later;
        stats[RoomStatDefOf.Space] = Math.Max(0f, space - lost);
        try { later = RoomStatDefOf.Impressiveness.Worker.GetScore(room); }
        finally { stats[RoomStatDefOf.Space] = space; }
        float Mood(float score) => thought.stages[Math.Clamp(RoomStatDefOf.Impressiveness.GetScoreStageIndex(score), 0, thought.stages.Count - 1)]?.baseMoodEffect ?? 0f;
        float loss = Mood(before) - Mood(later);
        return loss <= 0f ? 0f : loss * occupants / Math.Max(1, colonists) / 100f / margin;
    }

    private static float NeededDays(ClimateState climate, ClimatePlace place)
    {
        List<ClimatePawn> inside = climate.Pawns.Where(p => (p.Sleep ?? new()).Concat(p.Awake).Any(x => x.key == place.Key)).ToList();
        int samples = 0;
        for (int i = 0; i < climate.Samples; i++)
        {
            if (inside.Any(p => Excess(p, place.Temperature[i]) > 0f)) samples++;
        }
        return samples * climate.Step / (float)GenDate.TicksPerDay;
    }

    private static void Power(Map map, ColonyNeeds needs, ClimateState climate, ClimatePlace place, List<Pawn> builders, float speed, List<ClimateOption> into)
    {
        foreach (Building building in place.Room.ContainedAndAdjacentThings.OfType<Building>().Where(b => b.Faction == Faction.OfPlayer))
        {
            CompPowerTrader power = building.TryGetComp<CompPowerTrader>();
            if (power == null || power.PowerOn || building.TryGetComp<CompFlickable>()?.SwitchIsOn == false || building.IsBrokenDown()) continue;
            List<ClimateSource> added = SourcesOf(map, building.def, building.Position, building.Rotation, place.Room, building).ToList();
            if (added.Count == 0) continue;
            var option = new ClimateOption { Kind = "power", Def = building.def, Target = building, Room = place.Key, Cell = building.Position, Work = WorkTypeDefOf.Construction };
            option.Alt = place.With(null, null);
            option.Alt.Sources.AddRange(added);
            option.Alt.Temperature = Series(climate, option.Alt);
            Touch(map, climate, option, building, true);
            option.Days = NeededDays(climate, place);
            option.Plant = PowerGrid.PowerPlantFor(map, power.Props.PowerConsumption, out bool supplied, option.Days);
            if (option.Plant != null)
            {
                option.Value = option.Plant.CostListAdjusted(null, false).Sum(c => c.count * c.thingDef.BaseMarketValue);
                option.EffortTicks = option.Plant.GetStatValueAbstract(StatDefOf.WorkToBuild) / speed;
            }
            option.DelayTicks = Delay(option.EffortTicks);
            bool affordable = option.Plant == null || option.Plant.CostListAdjusted(null, false).All(c => needs.Available(c.thingDef) >= c.count);
            option.Blocker = builders.Count == 0 ? "no_builder" : !supplied && option.Plant == null ? "no_power" : !affordable ? "materials" : null;
            into.Add(option);
        }
    }

    private static void Feed(Map map, ClimateState climate, ClimatePlace place, List<ClimateOption> into)
    {
        ColonyMindComponent state = ColonyMindComponent.For(map);
        foreach (Building building in place.Room.ContainedAndAdjacentThings.OfType<Building>().Where(b => b.Faction == Faction.OfPlayer && b.Spawned))
        {
            CompRefuelable fuel = building.TryGetComp<CompRefuelable>();
            if (fuel == null || fuel.Props.fuelConsumptionRate <= 0f || fuel.Props.consumeFuelOnlyWhenUsed || building is IBillGiver) continue;
            List<ClimateSource> own = SourcesOf(map, building.def, building.Position, building.Rotation, place.Room, building).ToList();
            if (own.Count == 0) continue;
            ClimatePlace bare = place.With(null, null);
            foreach (ClimateSource source in own) bare.Sources.Remove(source);
            ClimatePlace fed = bare.With(null, null);
            fed.Sources.AddRange(own.Select(source => source with { Until = int.MaxValue }));
            float[] running = Series(climate, fed);
            float[] unlit = Series(climate, bare);
            int hours = Harms(climate, running, unlit);
            if (hours > 0) Burn(climate, fuel, hours);
            bool idled = state?.climateIdled.Contains(building.thingIDNumber) == true;
            if (!fuel.allowAutoRefuel && !idled || Toggled(map, building, climate.Tick)) continue;
            var option = new ClimateOption { Kind = fuel.allowAutoRefuel ? "idle" : "fuel", Def = building.def, Target = building, Room = place.Key, Cell = building.Position };
            if (!fuel.allowAutoRefuel && fuel.Props.fuelFilter?.AllowedThingDefs.Any(d => MapStock.Count(map, d) > 0) != true) continue;
            option.Alt = place.With(null, null);
            int until = Until(map, building, !fuel.allowAutoRefuel);
            foreach (ClimateSource source in own)
            {
                option.Alt.Sources.Remove(source);
                if (until > Find.TickManager.TicksAbs) option.Alt.Sources.Add(source with { Until = until });
            }
            option.Alt.Temperature = Series(climate, option.Alt);
            bool idle = option.Kind == "idle";
            option.Needed = hours > 0;
            if (idle && option.Needed) continue;
            into.Add(option);
        }
    }

    private static int Harms(ClimateState climate, float[] with, float[] without)
    {
        int samples = 0;
        for (int i = 0; i < Math.Min(with.Length, without.Length); i++)
        {
            if (climate.Pawns.Any(p => Excess(p, without[i]) > Excess(p, with[i]) + ExposureTolerance)) samples++;
        }
        return samples;
    }

    private static void Burn(ClimateState climate, CompRefuelable fuel, int samples)
    {
        List<ThingDef> kinds = fuel.Props.fuelFilter?.AllowedThingDefs.OrderBy(d => d.BaseMarketValue).ThenBy(d => d.defName, StringComparer.Ordinal).ToList();
        if (kinds == null || kinds.Count == 0) return;
        float days = samples * climate.Step / (float)GenDate.TicksPerDay;
        float need = Math.Max(0f, fuel.Props.fuelConsumptionRate * days - fuel.Fuel);
        if (need <= 0f) return;
        float before = climate.Fuel.TryGetValue(kinds[0], out var known) ? known.need : 0f;
        climate.Fuel[kinds[0]] = (before + need, kinds);
    }

    private static bool Harm(ClimateState climate, float[] with, float[] without)
    {
        if (with == null || without == null) return true;
        for (int i = 0; i < Math.Min(with.Length, without.Length); i++)
        {
            if (climate.Pawns.Any(p => Excess(p, without[i]) > Excess(p, with[i]) + ExposureTolerance)) return true;
        }
        return false;
    }

    internal static bool Depends(Map map, Thing building)
    {
        if (building is not { Spawned: true }) return false;
        if (!cache.TryGetValue(map.uniqueID, out ClimateState climate) || climate.Pawns.Count == 0) return true;
        foreach (ClimatePlace place in climate.Places.Values.Where(p => p.Room != null && p.Temperature != null))
        {
            List<ClimateSource> own = SourcesOf(map, building.def, building.Position, building.Rotation, place.Room, building).ToList();
            if (own.Count == 0) continue;
            ClimatePlace without = place.With(null, null);
            foreach (ClimateSource source in own) without.Sources.Remove(source);
            if (Harm(climate, place.Temperature, Series(climate, without))) return true;
        }
        return false;
    }

    private static float Excess(ClimatePawn person, float t) => Math.Max(0f, person.Min - t) + Math.Max(0f, t - person.Max);

    private static IEnumerable<ClimateSource> Heats(ThingDef def)
    {
        CompProperties_HeatPusher pusher = def?.GetCompProperties<CompProperties_HeatPusher>();
        if (pusher != null && pusher.heatPerSecond > 0f) yield return new ClimateSource(pusher.heatPerSecond, pusher.heatPushMaxTemperature);
        CompProperties_TempControl control = def?.GetCompProperties<CompProperties_TempControl>();
        if (control != null && control.energyPerSecond > 0f && !Cooler(def)) yield return new ClimateSource(control.energyPerSecond, control.defaultTargetTemperature);
    }

    private static readonly Dictionary<int, ClimateState> lifetimes = new();

    private static ClimateState Lifetime(Map map)
    {
        int hour = Find.TickManager.TicksAbs / GenDate.TicksPerHour;
        if (lifetimes.TryGetValue(map.uniqueID, out ClimateState known) && known.Tick == hour) return known;
        var climate = new ClimateState { Tick = hour, Start = Find.TickManager.TicksAbs };
        climate.Step = Math.Max(1, GenDate.TicksPerDay / Math.Max(1, PlannerWeights.Build.ColdRiskSamplesPerDay));
        climate.Samples = Math.Max(1, (int)((long)WeatherForecast.HorizonHours * GenDate.TicksPerHour / climate.Step));
        Forecast(map, climate);
        lifetimes[map.uniqueID] = climate;
        return climate;
    }

    internal static ThingDef HeatFor(Map map, List<Pawn> colonists, int cells, IEnumerable<ThingDef> planned)
    {
        List<Pawn> people = colonists?.Where(p => p.Spawned && !p.Dead && p.RaceProps.Humanlike).ToList();
        if (Spec == null || !Modelled || people == null || people.Count == 0 || cells <= 0 || map == null) return null;
        ClimateState climate = Lifetime(map);
        float min = people.Max(p => p.ComfortableTemperatureRange().min);
        List<ClimateSource> present = planned.SelectMany(Heats).ToList();
        string memo = string.Join(";", present.Select(s => s.Rate.ToString(CultureInfo.InvariantCulture) + "@" + s.Cap.ToString(CultureInfo.InvariantCulture)).OrderBy(s => s, StringComparer.Ordinal));
        var asked = (map.uniqueID, climate.Tick, cells, min, memo);
        if (heated.TryGetValue(asked, out ThingDef answered)) return answered;
        if (heated.Count > 1024) heated.Clear();
        return heated[asked] = Heater(climate, cells, min, present);
    }

    private static readonly Dictionary<(int map, int hour, int cells, float min, string present), ThingDef> heated = new();

    private static ThingDef Heater(ClimateState climate, int cells, float min, List<ClimateSource> present)
    {
        int side = (int)Math.Ceiling(Math.Sqrt(cells));
        var place = new ClimatePlace { Cells = cells, Loss = Math.Max(1e-7f, ThinRate + RoomTempTracker.WallEqualizeFactor / cells * 4 * side) };
        place.Sources.AddRange(present);
        float dt = climate.Step / (float)GenDate.TicksPerDay;
        float Gap(ClimatePlace p) => Series(climate, p).Sum(t => Math.Max(0f, min - t)) * dt;
        float gap = Gap(place);
        if (gap <= ExposureTolerance) return null;
        Bind();
        List<ThingDef> heats = sources.Where(d => Heats(d).Any()).ToList();
        List<ThingDef> open = heats.Where(d => d.IsResearchFinished).ToList();
        float effortScale = Math.Max(1f, ColonyDecisionContract.Current.Execution.EffortScaleTicks);
        float valueScale = Math.Max(1f, PlannerWeights.Build.ClimateValueScale);
        float need = RoomHeat.Need(place.Loss, cells, min, Series(climate, place).DefaultIfEmpty(min).Min());
        var options = (open.Count > 0 ? open : heats).Select(def => (def, stuff: GenStuff.DefaultStuffFor(def))).Select(d => RoomHeat.Option(d.def,
            1f + d.def.GetStatValueAbstract(StatDefOf.WorkToBuild, d.stuff) / effortScale + d.def.CostListAdjusted(d.stuff, false).Sum(c => c.count * c.thingDef.BaseMarketValue) / valueScale));
        return RoomHeat.Pick(options.Where(o => o != null).Select(o => o.Value), need, min, PlannerWeights.Build.ClimateMaxDevices)?.option.Def;
    }

    private static readonly Dictionary<int, ClimateState> bare = new();

    private static ClimateState Settled(Map map)
    {
        ColonyMindComponent state = map == null ? null : ColonyMindComponent.For(map);
        if (state == null || Spec == null || !Modelled) return null;
        int now = Find.TickManager.TicksGame;
        ClimateState climate = cache.TryGetValue(map.uniqueID, out ClimateState cached) && now >= cached.Tick && now - cached.Tick < PlannerWeights.Deliberation.ViewWorldTicks ? cached : null;
        if (climate == null && (!bare.TryGetValue(map.uniqueID, out climate) || climate.Tick != now))
        {
            bare[map.uniqueID] = climate = Assess(state, null, now, Find.TickManager.TicksAbs, false, ColonyNeeds.ColonistsOf(map));
        }
        return climate.Pawns.Count == 0 ? null : climate;
    }

    internal static bool Divides(Map map, Room room, ICollection<IntVec3> wall)
    {
        ClimateState climate = room == null || wall == null || wall.Count == 0 ? null : Settled(map);
        if (climate == null || !climate.Places.TryGetValue(room.ID, out ClimatePlace whole) || whole.Outdoor) return false;
        var left = new HashSet<IntVec3>(room.Cells.Where(c => !wall.Contains(c)));
        var halves = new List<HashSet<IntVec3>>();
        while (left.Count > 0)
        {
            IntVec3 start = left.First();
            var half = new HashSet<IntVec3> { start };
            var frontier = new Queue<IntVec3>();
            frontier.Enqueue(start);
            left.Remove(start);
            while (frontier.Count > 0)
            {
                IntVec3 cell = frontier.Dequeue();
                foreach (IntVec3 next in GenAdj.CardinalDirections.Select(d => cell + d).Where(left.Contains).ToList())
                {
                    left.Remove(next);
                    half.Add(next);
                    frontier.Enqueue(next);
                }
            }
            halves.Add(half);
        }
        if (halves.Count < 2) return false;
        var places = new List<ClimatePlace>();
        foreach (HashSet<IntVec3> half in halves)
        {
            var place = new ClimatePlace { Key = room.ID };
            Coefficients(map, half, false, place);
            places.Add(place);
        }
        int Side(IntVec3 cell) => halves.FindIndex(h => h.Contains(cell) || GenAdj.CardinalDirections.Any(d => h.Contains(cell + d)));
        foreach (Thing thing in room.ContainedAndAdjacentThings)
        {
            ThingDef def = thing.def.entityDefToBuild as ThingDef ?? thing.def;
            bool pending = thing is Blueprint_Build || thing is Frame;
            if (def.comps == null || (pending || thing is Building) == false || thing.Faction != Faction.OfPlayer || !pending && !Working(map, thing)) continue;
            int side = Side(thing.Position);
            if (side >= 0) places[side].Sources.AddRange(SourcesOf(map, def, thing.Position, thing.Rotation, room, pending ? null : thing));
        }
        foreach (ClimatePlace place in places) place.Temperature = Series(climate, place);
        ClimatePlace settled = whole.With(null, null);
        settled.Residual = 0f;
        settled.Temperature = Series(climate, settled);
        ClimatePlace coldest = places.OrderBy(p => p.Temperature.Average()).First();
        var before = new Dictionary<int, (ClimatePlace place, int from)> { [room.ID] = (settled, 0) };
        float added = 0f;
        foreach (ClimatePawn person in climate.Pawns.Where(p => (p.Sleep ?? new()).Concat(p.Awake).Any(x => x.key == room.ID)))
        {
            Building_Bed bed = person.Pawn.ownership?.OwnedBed;
            int side = bed?.Spawned == true && bed.Map == map ? Side(bed.Position) : -1;
            var after = new Dictionary<int, (ClimatePlace place, int from)> { [room.ID] = (side >= 0 ? places[side] : coldest, 0) };
            (float coldBefore, float heatBefore, _) = Expose(climate, person, null, before, out _, out _);
            (float coldAfter, float heatAfter, _) = Expose(climate, person, null, after, out _, out _);
            added += coldAfter + heatAfter - coldBefore - heatBefore;
        }
        return added > ExposureTolerance;
    }

    internal static bool Opens(Map map, ICollection<IntVec3> removed)
    {
        if (removed == null || removed.Count == 0) return false;
        ClimateState climate = Settled(map);
        if (climate == null) return false;
        var rooms = new HashSet<Room>();
        bool open = false;
        foreach (IntVec3 cell in removed)
        {
            foreach (IntVec3 next in GenAdj.CardinalDirections.Select(d => cell + d).Where(c => !removed.Contains(c)))
            {
                if (!next.InBounds(map)) { open = true; continue; }
                if (next.GetDoor(map) != null || next.GetEdifice(map)?.def.passability == Traversability.Impassable) continue;
                Room room = RoomAt(map, next);
                if (room == null || room.TouchesMapEdge || room.UsesOutdoorTemperature) open = true;
                else rooms.Add(room);
            }
        }
        List<int> used = rooms.Select(r => r.ID).Where(climate.Places.ContainsKey).ToList();
        if (used.Count == 0 || !open && rooms.Count < 2) return false;
        var merged = new ClimatePlace { Key = used[0], Outdoor = open };
        if (!open)
        {
            var cells = new HashSet<IntVec3>(removed);
            foreach (Room room in rooms)
            {
                cells.AddRange(room.Cells);
                Sources(map, room, merged.Sources);
            }
            Coefficients(map, cells, false, merged);
        }
        merged.Temperature = Series(climate, merged);
        var before = new Dictionary<int, (ClimatePlace place, int from)>();
        var after = new Dictionary<int, (ClimatePlace place, int from)>();
        foreach (int key in used)
        {
            ClimatePlace settled = climate.Places[key].With(null, null);
            settled.Residual = 0f;
            settled.Temperature = Series(climate, settled);
            before[key] = (settled, 0);
            after[key] = (merged, 0);
        }
        float added = 0f;
        foreach (ClimatePawn person in climate.Pawns)
        {
            (float coldBefore, float heatBefore, _) = Expose(climate, person, null, before, out _, out _);
            (float coldAfter, float heatAfter, _) = Expose(climate, person, null, after, out _, out _);
            added += coldAfter + heatAfter - coldBefore - heatBefore;
        }
        return added > ExposureTolerance;
    }

    private static void Touch(Map map, ClimateState climate, ClimateOption option, Building building, bool add)
    {
        foreach (ClimatePlace other in climate.Places.Values.Where(p => p.Room != null && p.Key != option.Room).ToList())
        {
            List<ClimateSource> own = SourcesOf(map, building.def, building.Position, building.Rotation, other.Room, building).ToList();
            if (own.Count == 0) continue;
            ClimatePlace alt = other.With(null, null);
            foreach (ClimateSource source in own)
            {
                if (add) alt.Sources.Add(source);
                else alt.Sources.Remove(source);
            }
            alt.Temperature = Series(climate, alt);
            option.Also[other.Key] = alt;
        }
    }

    private static void Switch(Map map, ClimateState climate, ClimatePlace place, List<ClimateOption> into)
    {
        ColonyMindComponent state = ColonyMindComponent.For(map);
        foreach (Building building in place.Room.ContainedAndAdjacentThings.OfType<Building>().Where(b => b.Faction == Faction.OfPlayer && b.Spawned))
        {
            CompFlickable flick = building.TryGetComp<CompFlickable>();
            CompPowerTrader power = building.TryGetComp<CompPowerTrader>();
            if (flick == null || power == null || building.TryGetComp<CompRefuelable>() != null || flick.WantsFlick()) continue;
            bool on = flick.SwitchIsOn;
            if (on ? !power.PowerOn : state?.climateIdled.Contains(building.thingIDNumber) != true) continue;
            if (Toggled(map, building, climate.Tick)) continue;
            List<ClimateSource> own = SourcesOf(map, building.def, building.Position, building.Rotation, place.Room, building).ToList();
            var option = new ClimateOption { Kind = on ? "off" : "on", Def = building.def, Target = building, Room = place.Key, Cell = building.Position };
            option.Alt = place.With(null, null);
            foreach (ClimateSource source in own)
            {
                if (on) option.Alt.Sources.Remove(source);
                else option.Alt.Sources.Add(source);
            }
            option.Alt.Temperature = Series(climate, option.Alt);
            Touch(map, climate, option, building, !on);
            if (own.Count == 0 && option.Also.Count == 0) continue;
            into.Add(option);
        }
    }

    private static readonly Dictionary<(int map, int room, ThingDef def), (IntVec3 cell, Rot4 rot, int tick)> remembered = new();

    private static float Output(ThingDef def) => Heats(def).Sum(s => s.Rate);

    private static (Building old, IntVec3 cell, Rot4 rot) Upgrade(Map map, Room room, ThingDef def, ThingDef stuff)
    {
        float output = Output(def);
        Rot4[] rots = def.rotatable ? new[] { def.defaultPlacingRot, def.defaultPlacingRot.Rotated(RotationDirection.Clockwise), def.defaultPlacingRot.Opposite,
            def.defaultPlacingRot.Rotated(RotationDirection.Counterclockwise) } : new[] { def.defaultPlacingRot };
        IEnumerable<Building> weaker = room.ContainedAndAdjacentThings.OfType<Building>().Where(b => b.Spawned && b.Faction == Faction.OfPlayer && b is not IBillGiver && b.def != def
                && Output(b.def) < output && b.DeconstructibleBy(Faction.OfPlayer).Accepted && map.designationManager.DesignationOn(b, DesignationDefOf.Deconstruct) == null
                && SourcesOf(map, b.def, b.Position, b.Rotation, room, b).Any())
            .OrderBy(b => Output(b.def)).ThenBy(b => b.thingIDNumber);
        foreach (Building old in weaker)
        {
            foreach (Rot4 rot in rots)
            {
                if (!BuildService.Placeable(map, def, old.Position, rot, stuff, old) || !SourcesOf(map, def, old.Position, rot, room, null).Any()) continue;
                if (def.passability == Traversability.Impassable && !BuildService.KeepsReach(map, GenAdj.OccupiedRect(old.Position, rot, def.size))) continue;
                return (old, old.Position, rot);
            }
        }
        return (null, IntVec3.Invalid, Rot4.North);
    }

    private static List<ClimateSwap> Swaps(Map map) => ColonyMindComponent.For(map)?.climateSwaps ?? new List<ClimateSwap>();

    private static void Replace(Map map)
    {
        List<ClimateSwap> list = Swaps(map);
        if (list.Count == 0) return;
        ColonyMindComponent state = ColonyMindComponent.For(map);
        int now = Find.TickManager.TicksGame;
        foreach (ClimateSwap pending in list.ToList())
        {
            if (pending.Def == null)
            {
                list.Remove(pending);
                continue;
            }
            bool gone = pending.Old == null || pending.Old.Destroyed || !pending.Old.Spawned || pending.Old.Map != map;
            if (!gone && map.designationManager.DesignationOn(pending.Old, DesignationDefOf.Deconstruct) == null || now > pending.Until)
            {
                list.Remove(pending);
                continue;
            }
            if (gone && state != null)
            {
                BuildService.Place(state, pending.Def, pending.Stuff, pending.Cell, pending.Rot, Kind, pending.PawnId, now);
                list.Remove(pending);
            }
        }
    }

    private static HashSet<IntVec3> BedSlots(Map map, Room room)
    {
        var cells = new HashSet<IntVec3>();
        ColonyMindComponent state = ColonyMindComponent.For(map);
        IntVec3 any = room.Cells.FirstOrDefault();
        foreach (PlannedRoom planned in state?.rooms.Where(r => r.rect.Contains(any)) ?? Enumerable.Empty<PlannedRoom>())
        {
            foreach (IntVec3 slot in planned.bedSlots) cells.AddRange(GenAdj.OccupiedRect(slot, planned.bedRot, ThingDefOf.Bed.size).Cells);
        }
        return cells;
    }

    private static (IntVec3 cell, Rot4 rot) Spot(Map map, Room room, ThingDef def, ThingDef stuff, ref int budget)
    {
        if (Cooler(def))
        {
            var inside = new HashSet<IntVec3>(room.Cells);
            foreach (IntVec3 cell in room.BorderCells.Where(c => c.InBounds(map) && !inside.Contains(c)).Distinct())
            {
                foreach (Rot4 rot in new[] { Rot4.North, Rot4.East, Rot4.South, Rot4.West })
                {
                    if (--budget < 0) return (IntVec3.Invalid, Rot4.North);
                    IntVec3 cold = cell + IntVec3.South.RotatedBy(rot);
                    IntVec3 hot = cell + IntVec3.North.RotatedBy(rot);
                    if (inside.Contains(cold) && hot.InBounds(map) && hot.GetRoom(map) is Room other && other != room && other.UsesOutdoorTemperature
                        && !BuildPlanner.HasConstruction(map, cell) && BuildService.Placeable(map, def, cell, rot, stuff))
                    {
                        return (cell, rot);
                    }
                }
            }
            return (IntVec3.Invalid, Rot4.North);
        }
        IntVec3 center = room.ExtentsClose.CenterCell;
        Rot4[] rots = def.rotatable ? new[] { def.defaultPlacingRot, def.defaultPlacingRot.Rotated(RotationDirection.Clockwise), def.defaultPlacingRot.Opposite,
            def.defaultPlacingRot.Rotated(RotationDirection.Counterclockwise) } : new[] { def.defaultPlacingRot };
        bool edifice = def.IsEdifice();
        HashSet<IntVec3> beds = edifice ? BedSlots(map, room) : new HashSet<IntVec3>();
        foreach (IntVec3 cell in room.Cells.Where(c => !beds.Contains(c) && !(edifice && c.GetEdifice(map) != null)).OrderBy(c => GenAdj.CardinalDirections.Any(d => (c + d).InBounds(map) && (c + d).GetDoor(map) != null))
            .ThenBy(c => SitePlan.TrafficAt(map, c)).ThenBy(c => c.DistanceToSquared(center)))
        {
            foreach (Rot4 rot in rots)
            {
                if (--budget < 0) return (IntVec3.Invalid, Rot4.North);
                if (GenAdj.OccupiedRect(cell, rot, def.size).Cells.Any(c => Holds(map, c))) continue;
                if (BuildService.Refusal(map, def, cell, rot, stuff) == null && SourcesOf(map, def, cell, rot, room, null).Any()) return (cell, rot);
            }
        }
        return (IntVec3.Invalid, Rot4.North);
    }

    private static bool Free(Map map, ThingDef def, IntVec3 cell, Rot4 rot, ThingDef stuff) => Cooler(def)
        ? BuildService.Placeable(map, def, cell, rot, stuff)
        : !GenAdj.OccupiedRect(cell, rot, def.size).Cells.Any(c => Holds(map, c)) && BuildService.Placeable(map, def, cell, rot, stuff);

    private static bool Emits(ThingDef def) => def?.GetCompProperties<CompProperties_HeatPusher>()?.heatPerSecond is float heat && heat != 0f
        || def?.GetCompProperties<CompProperties_TempControl>()?.energyPerSecond is float energy && energy != 0f;

    private static bool Holds(Map map, IntVec3 cell) => cell.InBounds(map) && cell.GetThingList(map).Any(t => t.Faction == Faction.OfPlayer
        && (t is Building || t is Blueprint_Build || t is Frame) && Emits(t.def.entityDefToBuild as ThingDef ?? t.def))
        || Swaps(map).Any(s => s.Def != null && GenAdj.OccupiedRect(s.Cell, s.Rot, s.Def.size).Contains(cell));

    private static void Research(Map map, ColonyNeeds needs, ClimateState climate, List<Pawn> able)
    {
        List<Building_ResearchBench> benches = Colony.Research.Benches(map);
        ColonyMindComponent state = ColonyMindComponent.For(map);
        Colony.Research.BenchPlan plan = benches.Count == 0 && state != null && !Colony.Research.BenchPending(map) ? Colony.Research.Plan(map, needs, state) : null;
        if (benches.Count == 0 && plan == null) return;
        List<Pawn> researchers = able.Where(p => p.workSettings?.EverWork == true && !p.WorkTypeIsDisabled(WorkTypeDefOf.Research)).ToList();
        if (researchers.Count == 0) return;
        float bench = plan != null ? Math.Max(0.1f, plan.Def.GetStatValueAbstract(StatDefOf.ResearchSpeedFactor, plan.Stuff))
            : benches.Max(b => Math.Max(0.1f, b.GetStatValue(StatDefOf.ResearchSpeedFactor)));
        float build = plan == null ? 0f : plan.Def.GetStatValueAbstract(StatDefOf.WorkToBuild, plan.Stuff) / Math.Max(0.1f, able.Max(p => p.GetStatValue(StatDefOf.ConstructionSpeed)));
        float points = ResearchManager.ResearchPointsPerWorkTick * Find.Storyteller.difficulty.researchSpeedFactor;
        float speed = researchers.Max(p => Math.Max(0.1f, p.GetStatValue(StatDefOf.ResearchSpeed))) * bench * points;
        ResearchProjectDef current = Find.ResearchManager.GetProject();
        IEnumerable<ResearchProjectDef> projects = plan == null ? Colony.Research.Available(benches)
            : DefDatabase<ResearchProjectDef>.AllDefsListForReading.Where(p => p.baseCost > 0f && p.knowledgeCategory == null && p.CanStartNow
                && p.requiredResearchBuilding == null && p.requiredResearchFacilities.NullOrEmpty());
        foreach (ResearchProjectDef project in projects.Where(p => !p.IsFinished).OrderBy(p => p.defName, StringComparer.Ordinal))
        {
            var unlocked = new List<ClimateOption>();
            Craft(map, needs, climate, able, true, project, unlocked);
            Build(map, needs, climate, able, true, project, unlocked);
            if (unlocked.Count == 0) continue;
            float ticks = (project.CostApparent - project.ProgressApparent) / Math.Max(1e-6f, speed) + build;
            foreach (ClimateOption option in unlocked)
            {
                option.DelayTicks += Delay(ticks);
                option.Gain = Gain(climate, new[] { option }, out option.After);
                option.EffortTicks += ticks;
                option.Score = Score(option);
            }
            ClimateOption best = unlocked.OrderByDescending(o => o.Score).First();
            if (best.Gain <= 0f) continue;
            climate.Options.Add(new ClimateOption
            {
                Kind = "research", Project = project, Def = best.Def, Unlocks = best, Work = WorkTypeDefOf.Research, EffortTicks = best.EffortTicks, Value = best.Value, DelayTicks = best.DelayTicks,
                Blocker = current == project ? "research_pending" : current != null ? "research_busy" : null,
            });
        }
    }

    internal static bool CanAct(Pawn pawn, ClimateOption option)
    {
        if (option.Work == null) return true;
        if (pawn.workSettings?.EverWork != true || pawn.WorkTypeIsDisabled(option.Work)) return false;
        if (option.Kind == "craft") return option.Recipe.PawnSatisfiesSkillRequirements(pawn);
        if (option.Work == WorkTypeDefOf.Construction && option.Def != null) return pawn.skills?.GetSkill(SkillDefOf.Construction).Level >= option.Def.constructionSkillPrerequisite;
        return true;
    }

    private static bool Device(ClimateOption option) => option.Kind is "heat" or "cool";

    private static bool Open(ClimateOption option, float minimum) => option.Blocker == null
        && (option.Kind == "idle" ? option.Gain >= 0f : option.Needed || (Device(option) ? option.Score : option.Gain) >= minimum);

    internal static int OpenOptions(ClimateState climate)
    {
        float minimum = MinimumGain(climate);
        return climate.Options.Count(o => Open(o, minimum));
    }

    internal static Authority.Holder Holder(ColonyView view, Pawn pawn)
    {
        ClimateState climate = view.Climate;
        float minimum = MinimumGain(climate);
        List<ClimateOption> open = climate.Options.Where(o => Open(o, minimum)).ToList();
        if (open.Count == 0) return null;
        if (Authority.Able(pawn) && open.Any(o => CanAct(pawn, o))) return new Authority.Holder { Pawn = pawn };
        WorkTypeDef work = open.OrderByDescending(o => o.Score).First().Work;
        List<Pawn> able = view.Needs.Colonists.Where(p => Authority.Able(p) && open.Any(o => CanAct(p, o))).ToList();
        Pawn other = work == null ? able.OrderBy(p => p.thingIDNumber).FirstOrDefault() : PawnPick.Best(able, work) ?? able.OrderBy(p => p.thingIDNumber).FirstOrDefault();
        return other == null ? null : new Authority.Holder { Pawn = other };
    }

    internal static List<ClimateOption> Choose(ClimateState climate, Pawn actor)
    {
        var chosen = new List<ClimateOption>();
        float minimum = MinimumGain(climate);
        int actions = Math.Max(1, PlannerWeights.Build.ClimateActions);
        var open = climate.Options.Where(o => o.Blocker == null && (actor == null || CanAct(actor, o))).ToList();
        List<ClimateOption> research = open.Where(o => o.Kind == "research").ToList();
        open.RemoveAll(o => o.Kind == "research");
        float current = Normalized(climate.Exposure, climate.Lead);
        float before = current;
        while (chosen.Count < actions && current > 0f && open.Count > 0)
        {
            ClimateOption best = null;
            float bestScore = 0f;
            foreach (ClimateOption option in open)
            {
                float gain = Gain(climate, chosen.Append(option), out _) - (before - current);
                float effort = option.EffortTicks / Math.Max(1f, ColonyDecisionContract.Current.Execution.EffortScaleTicks);
                float score = gain / (1f + effort + option.Value / Math.Max(1f, PlannerWeights.Build.ClimateValueScale) + option.Crowd);
                if ((Device(option) ? score : gain) >= minimum && (best == null || score > bestScore)) { best = option; bestScore = score; }
            }
            if (best == null) break;
            chosen.Add(best);
            open.Remove(best);
            open.RemoveAll(o => Conflicts(o, best));
            current = before - Gain(climate, chosen, out _);
        }
        if (current >= minimum && chosen.Count < actions && research.Count > 0)
        {
            ClimateOption best = research.Where(o => o.Gain >= minimum).OrderByDescending(o => o.Score).FirstOrDefault();
            if (best != null) chosen.Add(best);
        }
        IEnumerable<ClimateOption> needed = climate.Options.Where(o => o.Needed && o.Blocker == null && !chosen.Contains(o) && (actor == null || CanAct(actor, o)));
        foreach (ClimateOption idle in needed.Concat(open.Where(o => o.Kind == "idle")).ToList())
        {
            if (idle.Needed ? chosen.Any(c => c.Target == idle.Target) : chosen.Count >= 2 * actions || chosen.Any(c => Conflicts(c, idle))) continue;
            float marginal = Gain(climate, chosen.Append(idle), out _) - Gain(climate, chosen, out _);
            if (idle.Needed || marginal >= 0f) chosen.Add(idle);
        }
        return chosen;
    }

    private static bool Conflicts(ClimateOption a, ClimateOption b)
    {
        if (a.Target != null && a.Target == b.Target) return true;
        if (a.Room != int.MinValue && a.Room == b.Room) return true;
        if (a.Also.ContainsKey(b.Room) || b.Also.ContainsKey(a.Room) || a.Also.Keys.Any(b.Also.ContainsKey)) return true;
        if (a.Recipe != null && a.Recipe == b.Recipe) return true;
        return a.Comfort.Keys.Any(b.Comfort.ContainsKey);
    }

    private static string Encode(ClimateOption option, int index)
    {
        (int a, int b) = option.Kind switch
        {
            "wear" => (option.Comfort.Keys.First(), option.Target.thingIDNumber),
            "craft" => (Made(option.Target?.Map, option.Def), option.Count),
            "research" => (0, 0),
            _ => (option.Cell.x, option.Cell.z),
        };
        string def = option.Kind == "research" ? option.Project.defName : option.Def?.defName ?? "-";
        return string.Format(CultureInfo.InvariantCulture, "climate/{0}/{1}/{2}/{3}/{4}", option.Kind, index, def, a, b);
    }

    private static int Made(Map map, ThingDef def)
    {
        if (map == null || def == null) return 0;
        return map.listerThings.ThingsOfDef(def).Count + ColonyNeeds.ColonistsOf(map).Sum(p => p.apparel?.WornApparel.Count(a => a.def == def) ?? 0);
    }

    private static string Describe(ClimateOption option) => option.Kind == "room"
        ? string.Format(CultureInfo.InvariantCulture, "Too big to heat: warming the bedroom instead; {0} {1} cells, effort {2:0}, value {3:0}, starts in {4:0.0} days",
            option.Alt?.Room?.Role?.label ?? "room", option.Alt?.Cells ?? 0, option.EffortTicks, option.Value, option.DelayTicks / GenDate.TicksPerDay)
        : string.Format(CultureInfo.InvariantCulture,
        "{0} {1}{2}: gain {3:0.000}, exposure after {4:0.0} degree-days, effort {5:0}, value {6:0}, starts in {7:0.0} days, room {8} {9}",
        option.Kind, option.Project?.defName ?? option.Def?.defName ?? "-", option.Stuff == null ? "" : "/" + option.Stuff.defName,
        option.Gain, option.After, option.EffortTicks, option.Value, option.DelayTicks / GenDate.TicksPerDay,
        option.Room == int.MinValue ? "-" : option.Room.ToString(CultureInfo.InvariantCulture), option.Alt?.Room?.Role?.defName ?? "-");

    internal static string Act(Pawn pawn, Narrative.PawnMind mind, ColonyView view, int now)
    {
        Map map = view.Map;
        ClimateState climate = Current(view.State, view.Needs, now, fresh: true);
        List<ClimateOption> chosen = Choose(climate, pawn);
        if (chosen.Count == 0)
        {
            float minimum = MinimumGain(climate);
            foreach (ClimateOption open in climate.Options.Where(o => Open(o, minimum))) view.State.cooldowns.Mark(Cooldowns.Climate, now, Key(open));
            cache.Remove(map.uniqueID);
            return null;
        }
        Dictionary<string, float> before = Metrics(climate);
        string exposure = MetricOf("exposure");
        var ranked = climate.Options.OrderByDescending(o => chosen.Contains(o)).ThenByDescending(o => o.Score).Take(ColonyDecisionContract.Current.MaxCandidates).ToList();
        List<DecisionCandidate> candidates = ranked.Select((o, i) => new DecisionCandidate
        {
            Action = Encode(o, i), Authority = pawn.thingIDNumber, Utility = o.Score, Threshold = MinimumGain(climate), Feasibility = "ready",
            Reason = Describe(o), Blocker = o.Blocker ?? (chosen.Contains(o) ? null : CanAct(pawn, o) ? "not_chosen" : "actor_unable"),
            PredictedEffects = exposure == null ? null : new Dictionary<string, float> { [exposure] = o.After },
        }).ToList();
        view.State.journal ??= new DecisionJournal();
        ColonyDecision decision = view.State.journal.Begin(pawn.thingIDNumber, now, before, candidates);
        if (decision != null) decision.Scope = Scope;
        var parts = new List<string>();
        foreach (ClimateOption option in chosen)
        {
            string phrase = Apply(map, view, option, pawn, Season(climate, option).Translate().Resolve(), now);
            if (phrase == null)
            {
                view.State.cooldowns.Mark(Cooldowns.Climate, now, Key(option));
                continue;
            }
            if (option.Kind == "wear")
            {
                view.State.cooldowns.Mark(Cooldowns.ClimateWear, now, WearKey(option));
                view.State.cooldowns.Mark(Cooldowns.ClimateDressed, now, option.Target.thingIDNumber);
            }
            parts.Add(phrase);
            if (option.Kind is "craft" or "research") Lend(pawn, mind, option.Work, view.Needs.Colonists, now);
            if (decision == null) continue;
            DecisionAttempt attempt = view.State.journal.Plan(decision, candidates[ranked.IndexOf(option)].Action, now);
            view.State.journal.Advance(attempt, "issued", now, Issued, Metrics(climate, Evaluate(climate, new[] { option }).exposure));
        }
        if (decision != null) ColonyDecisions.Emit(view.State, decision, now);
        cache.Remove(map.uniqueID);
        view.State.Dirty(ViewDirty.World);
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private static string Season(ClimateState climate, ClimateOption option)
    {
        ClimateOption effect = option.Unlocks ?? option;
        bool cold = effect.Alt != null ? effect.Alt.Sources.Sum(s => s.Rate) >= (climate.Places.TryGetValue(effect.Room, out ClimatePlace place) ? place.Sources.Sum(s => s.Rate) : 0f)
            : effect.Comfort.Any(pair => climate.Pawns.FirstOrDefault(p => p.Pawn.thingIDNumber == pair.Key) is ClimatePawn person && pair.Value.min < person.Min);
        return cold ? "Minds_ClimateCold" : "Minds_ClimateHeat";
    }

    private static void Lend(Pawn pawn, Narrative.PawnMind mind, WorkTypeDef work, List<Pawn> colonists, int now)
    {
        if (mind == null || work == null || pawn.workSettings?.EverWork != true || pawn.WorkTypeIsDisabled(work)) return;
        if (colonists.Any(p => Authority.Able(p) && p.workSettings?.EverWork == true && !p.WorkTypeIsDisabled(work) && p.workSettings.GetPriority(work) == 1)) return;
        int was = pawn.workSettings.GetPriority(work);
        if (was == 1 || mind.tasks.Any(t => t.kind == Concerns.Climate && t.work == work.defName && t.Open(now)) || !Priorities.Set(pawn, mind, work, 1, now, adopt: false)) return;
        int span = Delegation.Hours(PlannerWeights.Deliberation.TaskHours);
        mind.tasks.Add(new Narrative.MindTask
        {
            kind = Concerns.Climate, work = work.defName, from = pawn.thingIDNumber, fromName = pawn.LabelShort, reason = "-", created = now, until = now + span, done = true, set = 1, restore = was,
        });
    }

    private static string RoomLabel(Map map, ClimateOption option)
    {
        Room room = option.Cell.IsValid && option.Cell.InBounds(map) ? RoomAt(map, option.Cell) : null;
        if (room == null && option.Alt?.Room != null) room = option.Alt.Room;
        return room?.Role != null && room.Role != RoomRoleDefOf.None ? room.GetRoomRoleLabel() : "Minds_PlanKind_room".Translate().Resolve();
    }

    private static string Apply(Map map, ColonyView view, ClimateOption option, Pawn pawn, string season, int now)
    {
        ColonyMindComponent state = view.State;
        switch (option.Kind)
        {
            case "wear":
            {
                Pawn wearer = view.Needs.Colonists.FirstOrDefault(p => p.thingIDNumber == option.Comfort.Keys.First());
                if (wearer == null || option.Target is not Apparel apparel || !apparel.Spawned || apparel.IsForbidden(wearer) || !CapabilityPlanner.CanInterrupt(wearer)
                    || !wearer.CanReserveAndReach(apparel, PathEndMode.ClosestTouch, Danger.Some)) return null;
                Job job = JobMaker.MakeJob(JobDefOf.Wear, apparel);
                bool issued = wearer.jobs.TryTakeOrderedJob(job, JobTag.Misc, requestQueueing: true);
                job.playerForced = false;
                return issued ? "Minds_DoClimateWear".Translate(wearer.LabelShort, apparel.LabelShort, season).Resolve() : null;
            }
            case "craft":
            {
                if (option.Target is not IBillGiver giver) return null;
                Bill_Production bill = BillService.Counted(giver, option.Recipe, option.Count, made =>
                {
                    if (option.Stuff == null) return;
                    foreach (ThingDef other in made.ingredientFilter.AllowedThingDefs.Where(d => d.IsStuff && d != option.Stuff).ToList()) made.ingredientFilter.SetAllow(other, false);
                });
                if (bill == null) return null;
                BillService.Own(state, bill, Kind, pawn);
                foreach (int wearer in option.Comfort.Keys) state.cooldowns.Mark(Cooldowns.ClimateCraft, now, wearer);
                return "Minds_DoClimateCraft".Translate(option.Count, option.Def.label, season).Resolve();
            }
            case "heat":
            case "cool":
            {
                bool placed = Cooler(option.Def) ? PlaceInWall(map, option, state, now, pawn.thingIDNumber)
                    : option.Target is Building old ? Retire(map, old, option, now, pawn.thingIDNumber)
                    : BuildService.Place(state, option.Def, option.Stuff, option.Cell, option.Rot, Kind, pawn.thingIDNumber, now) != null;
                if (!placed) return null;
                if (option.Roof != null) foreach (IntVec3 cell in option.Roof) map.areaManager.BuildRoof[cell] = true;
                float draw = option.Def.GetCompProperties<CompProperties_Power>()?.PowerConsumption ?? 0f;
                if (draw > 0f)
                {
                    ThingDef plant = PowerGrid.PowerPlantFor(map, option.Target is Building ? draw : 0f, out _, option.Days);
                    PowerGrid.Connect(map, state, view.Needs, option.Cell, plant, now, pawn.thingIDNumber);
                }
                return "Minds_DoClimateBuild".Translate(option.Def.label, RoomLabel(map, option), season).Resolve();
            }
            case "roof":
            {
                int marked = 0;
                foreach (IntVec3 cell in option.Roof.Where(c => !c.Roofed(map) && !map.areaManager.BuildRoof[c]))
                {
                    map.areaManager.BuildRoof[cell] = true;
                    marked++;
                }
                return marked > 0 ? "Minds_DoClimateRoof".Translate(marked, RoomLabel(map, option)).Resolve() : null;
            }
            case "power":
            {
                ThingDef plant = PowerGrid.PowerPlantFor(map, 0f, out bool supplied, option.Days);
                if (plant == null && !supplied) return null;
                int conduits = PowerGrid.Connect(map, state, view.Needs, option.Cell, plant, now, pawn.thingIDNumber);
                return conduits > 0 || plant != null && conduits >= 0 ? "Minds_DoClimatePower".Translate(option.Def.label).Resolve() : null;
            }
            case "idle":
            case "fuel":
            {
                CompRefuelable fuel = option.Target is { Spawned: true } ? option.Target.TryGetComp<CompRefuelable>() : null;
                bool feed = option.Kind == "fuel";
                if (fuel == null || fuel.allowAutoRefuel == feed) return null;
                fuel.allowAutoRefuel = feed;
                state.cooldowns.Mark(Cooldowns.ClimateToggle, now, option.Target.thingIDNumber);
                if (feed) state.climateIdled.Remove(option.Target.thingIDNumber);
                else if (!state.climateIdled.Contains(option.Target.thingIDNumber)) state.climateIdled.Add(option.Target.thingIDNumber);
                return (feed ? "Minds_DoClimateFeed" : "Minds_DoClimateIdle").Translate(option.Target.LabelShort, season).Resolve();
            }
            case "off":
            case "on":
            {
                CompFlickable flick = option.Target is { Spawned: true } ? option.Target.TryGetComp<CompFlickable>() : null;
                bool on = option.Kind == "on";
                if (flick == null || flick.SwitchIsOn == on || flick.WantsFlick()) return null;
                WantSwitchOn(flick) = on;
                FlickUtility.UpdateFlickDesignation(option.Target);
                state.cooldowns.Mark(Cooldowns.ClimateToggle, now, option.Target.thingIDNumber);
                if (on) state.climateIdled.Remove(option.Target.thingIDNumber);
                else if (!state.climateIdled.Contains(option.Target.thingIDNumber)) state.climateIdled.Add(option.Target.thingIDNumber);
                return (on ? "Minds_DoClimateOn" : "Minds_DoClimateOff").Translate(option.Target.LabelShort, season).Resolve();
            }
            case "room":
            {
                PlannedRoom planned = RoomPlanner.PlanRoom(map, BuildPlanner.Anchor(map), view.Needs, RoomPlanner.Bedroom, state, now, pawn.thingIDNumber, 1);
                return planned == null ? null : "Minds_DoRoom".Translate(RoomRoleDefOf.Bedroom.label).Resolve();
            }
            case "research":
            {
                if (!Colony.Research.Idle) return null;
                if (Colony.Research.Benches(map).Count == 0 && !Colony.Research.BenchPending(map)
                    && Colony.Research.PlaceBench(map, view.Needs, state, now, pawn.thingIDNumber) == null) return null;
                Find.ResearchManager.SetCurrentProject(option.Project);
                return Find.ResearchManager.GetProject() == option.Project ? "Minds_DoClimateResearch".Translate(option.Project.label, option.Def?.label ?? "-", season).Resolve() : null;
            }
            default:
                return null;
        }
    }

    private static bool Retire(Map map, Building old, ClimateOption option, int now, int pawnId)
    {
        if (!old.Spawned || old.Map != map || map.designationManager.DesignationOn(old, DesignationDefOf.Deconstruct) != null
            || !BuildService.Placeable(map, option.Def, option.Cell, option.Rot, option.Stuff, old)) return false;
        if (ColonyMindComponent.For(map) is not ColonyMindComponent state) return false;
        map.designationManager.AddDesignation(new Designation(old, DesignationDefOf.Deconstruct));
        state.climateSwaps.Add(new ClimateSwap { Old = old, Def = option.Def, Stuff = option.Stuff, Cell = option.Cell, Rot = option.Rot, PawnId = pawnId, Until = now + ColonyDecisionContract.Current.AttemptTimeoutTicks });
        return true;
    }

    private static bool PlaceInWall(Map map, ClimateOption option, ColonyMindComponent state, int now, int pawnId)
    {
        return BuildService.Place(state, option.Def, option.Stuff, option.Cell, option.Rot, Kind, pawnId, now) != null;
    }

    private static string Evidence(Map map, string kind, ThingDef def, ResearchProjectDef project, int a, int b)
    {
        switch (kind)
        {
            case "wear":
                return ColonyNeeds.ColonistsOf(map).FirstOrDefault(p => p.thingIDNumber == a)?.apparel?.WornApparel.Any(x => x.thingIDNumber == b) == true ? "worn" : null;
            case "craft":
                return Made(map, def) > a ? "made" : null;
            case "heat":
            case "cool":
            case "power":
            {
                var cell = new IntVec3(a, 0, b);
                Thing built = cell.InBounds(map) ? cell.GetThingList(map).FirstOrDefault(t => t.def == def && t is Building) : null;
                return built != null && Working(map, built) ? "built_and_working" : null;
            }
            case "roof":
            {
                var cell = new IntVec3(a, 0, b);
                Room room = cell.InBounds(map) ? cell.GetRoom(map) : null;
                return room != null && !room.UsesOutdoorTemperature ? "roofed" : null;
            }
            case "idle":
            case "fuel":
            {
                var cell = new IntVec3(a, 0, b);
                CompRefuelable fuel = cell.InBounds(map) ? cell.GetThingList(map).FirstOrDefault(t => t.def == def && t is Building)?.TryGetComp<CompRefuelable>() : null;
                return fuel == null ? null : kind == "idle" ? fuel.allowAutoRefuel ? null : "refuel_stopped" : fuel.allowAutoRefuel && Working(map, fuel.parent) ? "refuelled" : null;
            }
            case "off":
            case "on":
            {
                var cell = new IntVec3(a, 0, b);
                CompFlickable flick = cell.InBounds(map) ? cell.GetThingList(map).FirstOrDefault(t => t.def == def && t is Building)?.TryGetComp<CompFlickable>() : null;
                return flick == null ? null : kind == "off" ? flick.SwitchIsOn ? null : "switched_off" : flick.SwitchIsOn ? "switched_on" : null;
            }
            case "research":
                return project?.IsFinished == true ? "researched" : null;
            case "room":
                return ColonyMindComponent.For(map)?.rooms.Any(r => r.role == RoomPlanner.Bedroom && RoomPlanner.Built(map, r)) == true ? "bedroom_built" : null;
            default:
                return null;
        }
    }

    internal static string Settle(ColonyMindComponent state, DecisionAttempt attempt, int now, out Dictionary<string, float> observed)
    {
        observed = null;
        string[] parts = attempt.Action?.Split('/');
        string exposure = MetricOf("exposure");
        string expected = MetricOf("expected");
        if (parts == null || parts.Length != 6 || parts[0] != Kind || exposure == null || expected == null || attempt.Observed == null
            || !attempt.Observed.TryGetValue(exposure, out float before) || !attempt.Observed.TryGetValue(expected, out float predicted)
            || !int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int a)
            || !int.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out int b)) return null;
        Map map = state.map;
        string kind = parts[1];
        ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(parts[3]);
        ResearchProjectDef project = kind == "research" ? DefDatabase<ResearchProjectDef>.GetNamedSilentFail(parts[3]) : null;
        string evidence = Evidence(map, kind, def, project, a, b);
        if (evidence == null) return null;
        int start = attempt.Tick + Find.TickManager.TicksAbs - Find.TickManager.TicksGame;
        if (windows.Count > 64) windows.Clear();
        if (!windows.TryGetValue((map.uniqueID, start, now), out ClimateState after))
        {
            windows[(map.uniqueID, start, now)] = after = Assess(state, state.View(now).Needs, now, start, false);
        }
        observed = Metrics(after, predicted);
        float realized = before - after.Exposure;
        float tolerance = ColonyDecisionContract.Current.Execution.MinimumGain * (Spec?.Scale ?? 1f);
        if (kind is "research" or "idle" or "room" ? realized >= -tolerance : realized > 0f && realized >= (before - predicted) / 2f)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}; exposure over the same window {1:0.0} -> {2:0.0} degree-days, predicted {3:0.0}",
                evidence, before, after.Exposure, predicted);
        }
        return null;
    }
}
