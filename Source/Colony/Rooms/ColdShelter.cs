using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class ShelterAssessment
{
    internal int Tick;
    internal int Deadline = -1;
    internal float SafeMin;
    internal float Target;
    internal float Low;
    internal float StretchDays;
    internal int Sleepers;
    internal bool Safe;
    internal bool AtRisk;
    internal float WorkLeft;
    internal float WorkPerDay;
    internal float FuelNeeded;
    internal int FuelStock;
    internal PlannedRoom Room;
    internal List<Pawn> Exposed = new();

    internal float DaysLeft(int now) => Deadline < 0 ? float.PositiveInfinity : Math.Max(0f, (Deadline - now) / (float)GenDate.TicksPerDay);
}

public sealed class ShelterMemory : IExposable
{
    internal float buildShare = -1f;
    internal List<int> shed = new();

    public void ExposeData()
    {
        Scribe_Values.Look(ref buildShare, "buildShare", -1f);
        Scribe_Collections.Look(ref shed, "shed", LookMode.Value);
        shed ??= new List<int>();
    }
}

internal static class ColdShelter
{
    internal const string Kind = "shelter";
    private const string SpotDef = "SleepingSpot";
    private const float FrameWorkPerSpeedTick = 1.7f;
    private static readonly Dictionary<int, ShelterAssessment> assessed = new();
    private static readonly HashSet<JobDef> BuildJobs = new();

    static ColdShelter() => GameReset.Register(assessed.Clear);

    private static ShelterLimits Limits => CapacityContract.Current?.Shelter;

    internal static ShelterAssessment Of(Map map) => map != null && assessed.TryGetValue(map.uniqueID, out ShelterAssessment known) ? known : null;

    internal static bool AtRisk(Map map) => Of(map)?.AtRisk == true;

    internal static void Tick(ColonyMindComponent state, int now)
    {
        if (Limits == null || !RoomHeat.Modelled || !state.map.IsPlayerHome) return;
        Sample(state);
        ShelterAssessment known = Of(state.map);
        if (known != null && now >= known.Tick && now - known.Tick < Limits.AssessTicks) return;
        assessed[state.map.uniqueID] = Assess(state, now, known);
    }

    private static List<Pawn> Builders(Map map) => ColonyNeeds.ColonistsOf(map)
        .Where(p => p.workSettings?.EverWork == true && !p.WorkTypeIsDisabled(WorkTypeDefOf.Construction)).ToList();

    private static void Sample(ColonyMindComponent state)
    {
        if (BuildJobs.Count == 0) BuildJobs.UnionWith(new[] { JobDefOf.FinishFrame, JobDefOf.PlaceNoCostFrame, JobDefOf.BuildRoof });
        List<Pawn> builders = Builders(state.map);
        if (builders.Count == 0) return;
        float share = builders.Count(p => p.CurJobDef != null && BuildJobs.Contains(p.CurJobDef)) / (float)builders.Count;
        float step = Math.Min(1f, GenTicks.TickRareInterval / (float)Limits.RateWindowTicks);
        ShelterMemory memory = state.shelter;
        memory.buildShare = memory.buildShare < 0f ? share : memory.buildShare + (share - memory.buildShare) * step;
    }

    private static ShelterAssessment Assess(ColonyMindComponent state, int now, ShelterAssessment before)
    {
        Map map = state.map;
        var result = new ShelterAssessment { Tick = now };
        List<Pawn> sleepers = ColonyNeeds.ColonistsOf(map).Where(p => p.RaceProps.Humanlike).ToList();
        result.Sleepers = sleepers.Count;
        if (sleepers.Count == 0) return result;
        result.SafeMin = sleepers.Max(p => p.SafeTemperatureRange().min);
        result.Target = result.SafeMin + Limits.Margin;
        TemperatureForecast forecast = WeatherForecast.Of(map);
        int abs = Find.TickManager.TicksAbs;
        int hours = Math.Min(WeatherForecast.HorizonHours, (int)(Limits.HorizonDays * GenDate.HoursPerDay));
        int cold = 0;
        result.Low = float.MaxValue;
        for (int hour = 0; hour < hours; hour++)
        {
            float outside = forecast.At(abs + hour * GenDate.TicksPerHour);
            if (outside >= result.SafeMin) continue;
            if (result.Deadline < 0) result.Deadline = now + hour * GenDate.TicksPerHour;
            cold++;
            result.Low = Math.Min(result.Low, outside);
        }
        if (result.Deadline < 0) return result;
        result.StretchDays = Math.Min(Limits.StretchCapDays, cold / (float)GenDate.HoursPerDay);
        var safeRooms = new Dictionary<Room, bool>();
        bool Safe(Room room) => room != null && (safeRooms.TryGetValue(room, out bool known) ? known : safeRooms[room] = Holds(room, result.Target, result.Low));
        result.Exposed = sleepers.Where(p => !Safe(RoomFacts.RoomOf(p.ownership?.OwnedBed))).ToList();
        List<HeatSource> burning = safeRooms.Where(p => p.Value).SelectMany(p => RoomFacts.Heat(p.Key)).Where(h => h.Fuel >= 0f).ToList();
        result.FuelNeeded = burning.Sum(h => h.Thing.TryGetComp<CompRefuelable>().Props.fuelConsumptionRate) * (result.StretchDays + Limits.FuelReserveDays) - burning.Sum(h => h.Fuel);
        result.FuelStock = Wood(map);
        result.Safe = result.Exposed.Count == 0 && result.FuelNeeded <= result.FuelStock;
        if (result.Safe) return result;
        result.Room = state.rooms.Where(r => r.role == BuildPlanner.Barracks)
            .OrderByDescending(r => sleepers.Count(p => p.ownership?.OwnedBed is Building_Bed bed && r.rect.Contains(bed.Position)))
            .ThenByDescending(r => RoomPlanner.Built(map, r)).ThenByDescending(r => r.bedSlots.Count).ThenBy(r => r.tick).FirstOrDefault();
        result.WorkLeft = result.Room == null ? Estimate(sleepers.Count) : Remaining(map, result.Room, result);
        List<Pawn> builders = Builders(map);
        float share = Math.Max(Limits.MinBuildShare, state.shelter.buildShare);
        result.WorkPerDay = builders.Sum(p => p.GetStatValue(StatDefOf.ConstructionSpeed)) * FrameWorkPerSpeedTick * GenDate.TicksPerDay * share;
        float workDays = result.WorkPerDay <= 0f ? float.PositiveInfinity : result.WorkLeft / result.WorkPerDay;
        result.AtRisk = before?.AtRisk == true || result.DaysLeft(now) < workDays * Limits.WorkSafety + Limits.LeadDays;
        return result;
    }

    internal static bool Warm(Room room)
    {
        ShelterAssessment risk = Of(room?.Map);
        return risk == null || risk.Deadline < 0 || Holds(room, risk.Target, risk.Low);
    }

    internal static bool Holds(Room room, float target, float low)
    {
        if (!RoomFacts.Enclosed(room)) return false;
        float heat = RoomFacts.Heat(room).Where(h => h.Cap >= target && (h.Fuel > 0f || h.Fuel < 0f && h.Working)).Sum(h => h.HeatPerSecond);
        return heat >= RoomHeat.Need(room, target, low);
    }

    internal static int Wood(Map map) => map.listerThings.ThingsOfDef(ThingDefOf.WoodLog)
        .Where(t => t.Spawned && !t.IsForbidden(Faction.OfPlayer) && !t.Position.Fogged(map)).Sum(t => t.stackCount);

    private static float Work(ThingDef def, ThingDef stuff = null) => def == null ? 0f : def.GetStatValueAbstract(StatDefOf.WorkToBuild, stuff);

    private static float Estimate(int sleepers)
    {
        int side = (int)Math.Ceiling(Math.Sqrt(sleepers * Limits.CellsPerSleeper));
        return BuildPlanner.Perimeter(BuildPlanner.WithWalls(side), BuildPlanner.WithWalls(side)) * Work(ThingDefOf.Wall, ThingDefOf.WoodLog)
            + side * side * RoofWork + sleepers * Work(ThingDefOf.Bed, ThingDefOf.WoodLog) + Work(Campfire);
    }

    private static float Remaining(Map map, PlannedRoom room, ShelterAssessment result)
    {
        float left = 0f;
        foreach (IntVec3 cell in room.rect.Cells.Where(c => c.InBounds(map)))
        {
            foreach (Thing thing in cell.GetThingList(map).Where(t => t.Position == cell && t.Faction == Faction.OfPlayer))
            {
                if (thing is Frame frame) left += frame.WorkLeft;
                else if (thing is Blueprint_Build blueprint) left += Work(blueprint.def.entityDefToBuild as ThingDef, blueprint.stuffToUse);
            }
            bool edge = cell.x == room.rect.minX || cell.x == room.rect.maxX || cell.z == room.rect.minZ || cell.z == room.rect.maxZ;
            if (edge && cell != room.door && !SitePlan.HasWall(map, cell) && cell.GetEdifice(map) == null && !BuildPlanner.HasConstruction(map, cell)) left += Work(ThingDefOf.Wall, ThingDefOf.WoodLog);
            if (!edge && !cell.Roofed(map)) left += RoofWork;
        }
        int beds = RoomPlanner.ThingsInside(map, room).Count(t => t.def.IsBed || ColonyNeeds.BuildsBed(t.def.entityDefToBuild));
        left += Math.Max(0, result.Sleepers - beds) * Work(ThingDefOf.Bed, ThingDefOf.WoodLog);
        if (!RoomPlanner.ThingsInside(map, room).Any(t => RoomHeat.Option(t.def.entityDefToBuild as ThingDef ?? t.def, 0f) != null)) left += Work(Campfire);
        return left;
    }

    private static readonly float RoofWork = HarmonyLib.AccessTools.Field(typeof(JobDriver_AffectRoof), "BaseWorkAmount")?.GetRawConstantValue() is float work ? work : 0f;

    private static ThingDef Campfire => DefDatabase<ThingDef>.GetNamedSilentFail("Campfire");

    internal static string Secure(ColonyView view, Pawn pawn, int now)
    {
        Map map = view.Map;
        ColonyMindComponent state = view.State;
        ShelterAssessment risk = Of(map);
        if (risk == null || !risk.AtRisk || Limits == null || !state.cooldowns.Ready(Cooldowns.Shelter, now, Limits.SecureTicks)) return null;
        state.cooldowns.Mark(Cooldowns.Shelter, now);
        int id = pawn.thingIDNumber;
        bool planned = risk.Room == null;
        PlannedRoom room = risk.Room ?? RoomPlanner.PlanRoom(map, view.Anchor, view.Needs, BuildPlanner.Barracks, state, now, id, risk.Sleepers);
        if (room == null) return null;
        ThingDef stuff = WallStuff(map, room, view.Needs);
        int walls = planned ? room.rect.EdgeCells.Count(c => BuildPlanner.HasConstruction(map, c)) : Repair(map, room, stuff, state, now, id);
        int roof = Roof(map, room);
        int beds = Beds(map, room, view.Needs, risk, state, now, id);
        int heat = PlaceHeat(map, room, risk.Target, risk.Low, risk.StretchDays, state, now, id, Kind);
        bool fuel = Fuel(map, room, risk);
        int moved = Claim(map, room, risk);
        int lent = Lend(view, pawn, room, now);
        risk.Tick = now - Limits.AssessTicks;
        if (walls + roof + beds + heat + moved + lent == 0 && !fuel) return null;
        return "Minds_DoColdShelter".Translate(risk.Sleepers, risk.DaysLeft(now).ToString("0.#"), walls, roof, beds, heat, lent).Resolve();
    }

    private static ThingDef WallStuff(Map map, PlannedRoom room, ColonyNeeds needs)
    {
        ThingDef built = room.rect.EdgeCells.Select(c => c.InBounds(map) ? c.GetEdifice(map) : null).FirstOrDefault(b => b?.def == ThingDefOf.Wall)?.Stuff;
        return built ?? SitePlan.WallStuffOrder(map, new[] { needs.StoneStuff, ThingDefOf.WoodLog, ThingDefOf.Steel }).FirstOrDefault(s => s?.stuffProps?.CanMake(ThingDefOf.Wall) == true);
    }

    private static int Repair(Map map, PlannedRoom room, ThingDef stuff, ColonyMindComponent state, int now, int id)
    {
        if (stuff == null) return 0;
        int placed = 0;
        foreach (IntVec3 cell in room.rect.EdgeCells.Where(c => c.InBounds(map) && c.GetEdifice(map) == null && !SitePlan.HasWall(map, c) && !BuildPlanner.HasConstruction(map, c)))
        {
            string refusal = cell == room.door ? "door" : BuildService.Check(state, ThingDefOf.Wall, stuff, cell, Rot4.North, Kind, now);
            if (refusal == null && BuildService.Place(state, ThingDefOf.Wall, stuff, cell, Rot4.North, Kind, id, now) != null) placed++;
            else if (refusal is "door" or "cuts_reach" && BuildService.Place(state, ThingDefOf.Door, stuff, cell, Rot4.North, Kind, id, now) != null) placed++;
        }
        return placed;
    }

    private static int Roof(Map map, PlannedRoom room)
    {
        int marked = 0;
        foreach (IntVec3 cell in room.rect.ContractedBy(1).Cells.Where(c => c.InBounds(map) && !c.Roofed(map) && !map.areaManager.BuildRoof[c] && !map.areaManager.NoRoof[c]))
        {
            map.areaManager.BuildRoof[cell] = true;
            marked++;
        }
        return marked;
    }

    private static int Beds(Map map, PlannedRoom room, ColonyNeeds needs, ShelterAssessment risk, ColonyMindComponent state, int now, int id)
    {
        List<Building_Bed> inside = RoomPlanner.ThingsInside(map, room).OfType<Building_Bed>().Where(b => !b.Medical).ToList();
        int pending = RoomPlanner.ThingsInside(map, room).Count(t => t is Blueprint or Frame && ColonyNeeds.BuildsBed(t.def.entityDefToBuild));
        int housed = risk.Exposed.Count(p => inside.Contains(p.ownership?.OwnedBed));
        int free = inside.Sum(b => b.SleepingSlotsCount - b.OwnersForReading.Count);
        int wanted = risk.Exposed.Count - housed - free - pending;
        int placed = 0;
        foreach (IntVec3 slot in room.bedSlots.Where(s => BuildPlanner.SlotFree(map, s, room.bedRot)))
        {
            if (placed >= wanted) break;
            (ThingDef bed, ThingDef bedStuff) = BuildPlanner.BedFor(map, needs);
            if (bed != null && BuildService.Place(state, bed, bedStuff, slot, room.bedRot, "bed", id, now) != null) placed++;
        }
        ThingDef spot = DefDatabase<ThingDef>.GetNamedSilentFail(SpotDef);
        CellRect interior = room.rect.ContractedBy(1);
        IntVec3 entry = room.door + Rot4.FromIntVec3(room.door - interior.ClosestCellTo(room.door)).Opposite.FacingCell;
        foreach (IntVec3 cell in interior.Cells.OrderBy(c => c.DistanceToSquared(interior.CenterCell)).ThenBy(c => c.x).ThenBy(c => c.z))
        {
            if (spot == null || placed >= wanted) break;
            CellRect footprint = GenAdj.OccupiedRect(cell, room.bedRot, spot.size);
            if (!footprint.Cells.All(c => interior.Contains(c) && c != entry && c.Standable(map) && c.GetEdifice(map) == null && !BuildPlanner.HasConstruction(map, c)
                    && room.bedSlots.All(s => !GenAdj.OccupiedRect(s, room.bedRot, ThingDefOf.Bed.size).Contains(c)))) continue;
            if (BuildService.Spawn(state, spot, cell, room.bedRot, "bed", id, now) != null) placed++;
        }
        return placed;
    }

    private static List<HeatOption> HeatOptions(float days)
    {
        float effortScale = Math.Max(1f, ColonyDecisionContract.Current.Execution.EffortScaleTicks);
        float valueScale = Math.Max(1f, PlannerWeights.Build.ClimateValueScale);
        var options = new List<HeatOption>();
        foreach (ThingDef def in DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.category == ThingCategory.Building && d.BuildableByPlayer && d.IsResearchFinished
            && BuildPlanner.Buildable(d) && d.GetCompProperties<CompProperties_Power>() == null).OrderBy(d => d.defName, StringComparer.Ordinal))
        {
            CompProperties_Refuelable fuel = def.GetCompProperties<CompProperties_Refuelable>();
            if (fuel != null && !fuel.fuelFilter.Allows(ThingDefOf.WoodLog)) continue;
            ThingDef stuff = def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null;
            float value = def.CostListAdjusted(stuff, false).Sum(c => c.count * c.thingDef.BaseMarketValue) + (fuel?.fuelConsumptionRate ?? 0f) * days * ThingDefOf.WoodLog.BaseMarketValue;
            HeatOption? option = RoomHeat.Option(def, 1f + Work(def, stuff) / effortScale + value / valueScale);
            if (option != null) options.Add(option.Value);
        }
        return options;
    }

    internal static int PlaceHeat(Map map, PlannedRoom room, float target, float low, float days, ColonyMindComponent state, int now, int id, string kind)
    {
        CellRect interior = room.rect.ContractedBy(1);
        Room live = RoomFacts.RoomOf(map, interior.CenterCell);
        float need = RoomFacts.Enclosed(live) && interior.Contains(live.Cells.First())
            ? RoomHeat.Need(live, target, low)
            : RoomHeat.Need(RoomHeat.Loss(interior.Area, RoomHeat.EdgeCells(interior.Width, interior.Height), 0f), interior.Area, target, low);
        float have = RoomPlanner.ThingsInside(map, room).Sum(t => t is Blueprint or Frame
            ? RoomHeat.Option(t.def.entityDefToBuild as ThingDef, 0f)?.Heat ?? 0f
            : RoomFacts.Of(t) is HeatSource h && h.Cap >= target ? h.HeatPerSecond : 0f);
        List<HeatOption> options = HeatOptions(days);
        (HeatOption option, int count)? pick = RoomHeat.Pick(options, need - have, target, Limits.MaxHeatDevices);
        if (pick == null && need > have && options.Count > 0)
            pick = (options.Where(o => o.Cap >= target).DefaultIfEmpty(options[0]).OrderByDescending(o => o.Heat).First(), Limits.MaxHeatDevices);
        return pick == null ? 0 : PlaceInside(map, room, pick.Value.option.Def, pick.Value.count, state, now, id, kind);
    }

    internal static int PlaceInside(Map map, PlannedRoom room, ThingDef def, int count, ColonyMindComponent state, int now, int id, string kind)
    {
        CellRect interior = room.rect.ContractedBy(1);
        ThingDef stuff = def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null;
        IntVec3 entry = room.door + Rot4.FromIntVec3(room.door - interior.ClosestCellTo(room.door)).Opposite.FacingCell;
        int placed = 0;
        foreach (IntVec3 cell in interior.Cells.OrderBy(c => c.DistanceToSquared(interior.CenterCell)).ThenBy(c => c.x).ThenBy(c => c.z))
        {
            if (placed >= count) break;
            foreach (Rot4 rot in new[] { Rot4.North, Rot4.East, Rot4.South, Rot4.West })
            {
                CellRect footprint = GenAdj.OccupiedRect(cell, rot, def.size);
                bool clear = footprint.Cells.All(c => interior.Contains(c) && c != entry && room.bedSlots.All(s => !GenAdj.OccupiedRect(s, room.bedRot, ThingDefOf.Bed.size).Contains(c)));
                if (!clear || def.hasInteractionCell && !interior.Contains(ThingUtility.InteractionCellWhenAt(def, cell, rot, map))) continue;
                if (BuildService.Place(state, def, stuff, cell, rot, kind, id, now) == null) continue;
                placed++;
                break;
            }
        }
        if (placed == 0) state.Skip(kind, "no_site_inside", now);
        return placed;
    }

    private static bool Fuel(Map map, PlannedRoom room, ShelterAssessment risk)
    {
        float perDay = RoomPlanner.ThingsInside(map, room).Select(t => (t.def.entityDefToBuild as ThingDef ?? t.def).GetCompProperties<CompProperties_Refuelable>())
            .Where(f => f != null && f.fuelFilter.Allows(ThingDefOf.WoodLog)).Sum(f => f.fuelConsumptionRate);
        int missing = (int)Math.Ceiling(perDay * (risk.StretchDays + Limits.FuelReserveDays)) - Wood(map);
        if (missing <= 0) return false;
        Acquisition.Want(map, new[] { ThingDefOf.WoodLog }, missing, Kind + ":fuel");
        return true;
    }

    private static int Claim(Map map, PlannedRoom room, ShelterAssessment risk)
    {
        Room live = RoomFacts.RoomOf(map, room.rect.ContractedBy(1).CenterCell);
        if (!Holds(live, risk.Target, risk.Low)) return 0;
        int moved = 0;
        foreach (Pawn sleeper in risk.Exposed.Where(p => RoomFacts.RoomOf(p.ownership?.OwnedBed) != live))
        {
            Building_Bed bed = live.ContainedBeds.FirstOrDefault(b => !b.Medical && b.Faction == Faction.OfPlayer && b.AnyUnownedSleepingSlot && Sleep.CanClaim(sleeper, b));
            if (bed != null && sleeper.ownership.ClaimBedIfNonMedical(bed)) moved++;
        }
        return moved;
    }

    private static int Lend(ColonyView view, Pawn asker, PlannedRoom room, int now)
    {
        WorkTypeDef work = WorkTypeDefOf.Construction;
        NarrativeComponent minds = NarrativeComponent.Instance;
        if (minds == null) return 0;
        int lent = 0;
        int span = Delegation.Hours(PlannerWeights.Deliberation.TaskHours);
        foreach (Pawn builder in PawnPick.Ranked(view.Needs.Colonists, work, room.rect.CenterCell).Take(Limits.LendBuilders))
        {
            PawnMind mind = minds.MindOf(builder, true);
            int was = builder.workSettings.GetPriority(work);
            if (mind == null || was == 1 || mind.tasks.Any(t => t.kind == Concerns.Shelter && t.work == work.defName && t.Open(now))
                || !Priorities.Set(builder, mind, work, 1, now, adopt: false)) continue;
            mind.tasks.Add(new MindTask
            {
                kind = Concerns.Shelter, work = work.defName, from = asker.thingIDNumber, fromName = asker.LabelShort, reason = "-", created = now, until = now + span,
                done = true, set = 1, restore = was,
            });
            lent++;
        }
        return lent;
    }
}
