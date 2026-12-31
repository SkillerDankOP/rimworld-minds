using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

public sealed class SiteLedger : MapComponent
{
    internal const string Storage = "storage";
    internal const string Farm = "farm";
    internal const string Outside = "outside";

    private sealed class Track
    {
        internal int Id;
        internal WorkTypeDef Work;
        internal int Moving;
        internal List<string> Keys;
    }

    private readonly Dictionary<int, Track> tracks = new();
    internal Dictionary<string, float> trips = new();
    internal Dictionary<string, float> tripTicks = new();
    internal float weightDays;
    internal float haulTicks;
    internal float workTicks;
    internal float otherTicks;
    internal int haulJobs;
    internal int workJobs;
    internal int otherJobs;
    internal float disturbed;
    internal float sleeping;
    internal int sowJobs;
    internal int harvestJobs;
    internal int firstHarvestTick = -1;
    private float[] traffic;

    internal float DisturbedShare => sleeping <= 0f ? 0f : disturbed / sleeping;
    private int lastHour = -1;

    public SiteLedger(Map map) : base(map)
    {
    }

    internal static SiteLedger For(Map map) => map?.GetComponent<SiteLedger>();

    internal float MovingTicksPerDay => traffic == null ? 0f : traffic.Sum() * Math.Max(1, PlannerWeights.Site.SampleTicks) / Math.Max(weightDays, 1f / GenDate.HoursPerDay);

    internal float Traffic(IntVec3 cell) => traffic == null || !cell.InBounds(map) ? 0f : traffic[map.cellIndices.CellToIndex(cell)];

    internal float Rate(string a, string b) => trips.TryGetValue(Pair(a, b), out float n) ? n / Math.Max(weightDays, 1f / GenDate.HoursPerDay) : 0f;

    internal IEnumerable<(string other, float perDay)> Links(string key)
    {
        float days = Math.Max(weightDays, 1f / GenDate.HoursPerDay);
        foreach (KeyValuePair<string, float> pair in trips)
        {
            int bar = pair.Key.IndexOf('|');
            string a = pair.Key.Substring(0, bar);
            string b = pair.Key.Substring(bar + 1);
            if (a == key && b != key)
            {
                yield return (b, pair.Value / days);
            }
            else if (b == key && a != key)
            {
                yield return (a, pair.Value / days);
            }
        }
    }

    internal static string Pair(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? a + "|" + b : b + "|" + a;

    public override void MapComponentTick()
    {
        if (!PlannerWeights.Ready)
        {
            return;
        }
        int every = Math.Max(1, PlannerWeights.Site.SampleTicks);
        int now = Find.TickManager.TicksGame;
        if (now % every != 0)
        {
            return;
        }
        traffic ??= new float[map.cellIndices.NumGridCells];
        if (now / GenDate.TicksPerHour != lastHour)
        {
            Decay(now);
        }
        ColonyMindComponent state = ColonyMindComponent.For(map);
        foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned)
        {
            Job job = pawn.CurJob;
            tracks.TryGetValue(pawn.thingIDNumber, out Track track);
            if (track?.Id != job?.loadID)
            {
                if (track != null)
                {
                    Close(track);
                }
                if (job != null && (job.def == JobDefOf.Sow || job.def == JobDefOf.Harvest || job.def == JobDefOf.HarvestDesignated))
                {
                    bool sow = job.def == JobDefOf.Sow;
                    sowJobs += sow ? 1 : 0;
                    harvestJobs += sow ? 0 : 1;
                    firstHarvestTick = sow || firstHarvestTick >= 0 ? firstHarvestTick : now;
                }
                track = job == null ? null : new Track { Id = job.loadID, Work = job.workGiverDef?.workType, Keys = KeysOf(map, state, pawn, job) };
                if (track == null)
                {
                    tracks.Remove(pawn.thingIDNumber);
                }
                else
                {
                    tracks[pawn.thingIDNumber] = track;
                }
            }
            if (track != null && pawn.pather != null && pawn.pather.Moving)
            {
                track.Moving += every;
                traffic[map.cellIndices.CellToIndex(pawn.Position)] += 1f;
            }
            if (!pawn.Awake() && pawn.needs?.mood != null && pawn.CurrentBed() is Building_Bed bed && bed.GetRoom() is Room room && !room.PsychologicallyOutdoors
                && room.ContainedBeds.Count() <= 2)
            {
                sleeping += 1f;
                disturbed += pawn.needs.mood.thoughts.memories.GetFirstMemoryOfDef(ThoughtDefOf.SleepDisturbed) != null ? 1f : 0f;
            }
        }
    }

    private void Decay(int now)
    {
        int hour = now / GenDate.TicksPerHour;
        int hours = lastHour < 0 ? 0 : Math.Max(0, hour - lastHour);
        lastHour = hour;
        if (hours == 0)
        {
            return;
        }
        float keep = Mathf.Exp(-hours / Math.Max(1f, PlannerWeights.Site.DecayDays * GenDate.HoursPerDay));
        foreach (string key in trips.Keys.ToList())
        {
            trips[key] *= keep;
            tripTicks[key] = tripTicks.GetValueOrDefault(key) * keep;
        }
        for (int i = 0; i < traffic.Length; i++)
        {
            traffic[i] *= keep;
        }
        weightDays = weightDays * keep + (float)hours / GenDate.HoursPerDay;
        sleeping *= keep;
        disturbed *= keep;
        var present = new HashSet<int>(map.mapPawns.FreeColonistsSpawned.Select(pawn => pawn.thingIDNumber));
        foreach (int gone in tracks.Keys.Where(id => !present.Contains(id)).ToList())
        {
            tracks.Remove(gone);
        }
    }

    private void Close(Track track)
    {
        WorkTypeDef work = track.Work;
        if (work == WorkTypeDefOf.Hauling)
        {
            haulJobs++;
            haulTicks += track.Moving;
        }
        else if (work != null)
        {
            workJobs++;
            workTicks += track.Moving;
        }
        else
        {
            otherJobs++;
            otherTicks += track.Moving;
        }
        int segments = track.Keys.Count - 1;
        for (int i = 0; i < segments; i++)
        {
            string key = Pair(track.Keys[i], track.Keys[i + 1]);
            trips[key] = trips.GetValueOrDefault(key) + 1f;
            tripTicks[key] = tripTicks.GetValueOrDefault(key) + (float)track.Moving / segments;
        }
    }

    private static List<string> KeysOf(Map map, ColonyMindComponent state, Pawn pawn, Job job)
    {
        var targets = new List<LocalTargetInfo> { pawn.Position };
        if (job.targetQueueB != null)
        {
            targets.AddRange(job.targetQueueB);
        }
        targets.Add(job.targetA);
        if (job.targetQueueA != null)
        {
            targets.AddRange(job.targetQueueA);
        }
        targets.Add(job.targetB);
        targets.Add(job.targetC);
        var keys = new List<string>();
        foreach (LocalTargetInfo target in targets)
        {
            if (!target.IsValid || (target.HasThing && (target.Thing.MapHeld != map || !target.Thing.SpawnedOrAnyParentSpawned)))
            {
                continue;
            }
            IntVec3 cell = target.HasThing ? target.Thing.PositionHeld : target.Cell;
            if (!cell.InBounds(map))
            {
                continue;
            }
            string key = SitePlan.KeyAt(map, state, cell, target.Thing);
            if (keys.Count == 0 || keys[keys.Count - 1] != key)
            {
                keys.Add(key);
            }
        }
        return keys;
    }

    public override void ExposeData()
    {
        Scribe_Collections.Look(ref trips, "trips", LookMode.Value, LookMode.Value);
        Scribe_Collections.Look(ref tripTicks, "tripTicks", LookMode.Value, LookMode.Value);
        Scribe_Values.Look(ref weightDays, "weightDays");
        Scribe_Values.Look(ref haulTicks, "haulTicks");
        Scribe_Values.Look(ref workTicks, "workTicks");
        Scribe_Values.Look(ref otherTicks, "otherTicks");
        Scribe_Values.Look(ref haulJobs, "haulJobs");
        Scribe_Values.Look(ref workJobs, "workJobs");
        Scribe_Values.Look(ref otherJobs, "otherJobs");
        Scribe_Values.Look(ref sleeping, "sleeping");
        Scribe_Values.Look(ref disturbed, "disturbed");
        Scribe_Values.Look(ref sowJobs, "sowJobs");
        Scribe_Values.Look(ref harvestJobs, "harvestJobs");
        Scribe_Values.Look(ref firstHarvestTick, "firstHarvestTick", -1);
        trips ??= new Dictionary<string, float>();
        tripTicks ??= new Dictionary<string, float>();
    }
}

internal static partial class SitePlan
{
    internal static string KeyAt(Map map, ColonyMindComponent state, IntVec3 cell, Thing thing)
    {
        switch (thing)
        {
            case Building_WorkTable table:
                return RoomPlanner.Cooks(table) || table.def.AllRecipes.Any(RoomPlanner.ButcherRecipe) ? RoomPlanner.Kitchen : RoomPlanner.RoleOf(table.def);
            case Building_Bed bed when bed.Medical:
                return RoomPlanner.Hospital;
            case Building building when building.def.surfaceType == SurfaceType.Eat:
                return RoomPlanner.Dining;
        }
        PlannedRoom planned = state?.rooms.FirstOrDefault(room => room.rect.ContractedBy(1).Contains(cell));
        if (planned != null)
        {
            return planned.role;
        }
        if (thing is Building_Bed)
        {
            return RoomPlanner.Bedroom;
        }
        if (cell.GetSlotGroup(map) != null)
        {
            return SiteLedger.Storage;
        }
        if (map.zoneManager.ZoneAt(cell) is Zone_Growing || cell.GetEdifice(map) is Building_PlantGrower)
        {
            return SiteLedger.Farm;
        }
        return SiteLedger.Outside;
    }

    private sealed class Facts
    {
        internal int Tick = -1;
        internal int Rooms = -1;
        internal IntVec3 Core;
        internal CellRect Block;
        internal float[] CoreField;
        internal float[] EdgeField;
        internal float StepTicks;
        internal float BuildSpeed = 1f;
        internal List<IntVec3> Approaches = new();
        internal int Buildable;
        internal int Fertile;
        internal int Water;
        internal int Overhead;
        internal int RockFaces;
        internal int Roofed;
    }

    private static readonly Dictionary<int, Facts> facts = new();
    private static readonly Dictionary<(int map, string key), (int tick, float[] field)> fields = new();

    static SitePlan() => GameReset.Register(() =>
    {
        facts.Clear();
        fields.Clear();
    });

    private static SiteWeights W => PlannerWeights.Site;

    private static string lastSite;

    internal static string LastSite => lastSite;

    internal static IntVec3 Core(Map map) => FactsOf(map).Core;

    internal static CellRect Block(Map map) => FactsOf(map).Block;

    internal static float TrafficAt(Map map, IntVec3 cell) => SiteLedger.For(map)?.Traffic(cell) ?? 0f;

    internal static bool Growth(Map map, IntVec3 cell)
    {
        Facts known = FactsOf(map);
        return known.Block.ExpandedBy(Math.Max(0, W.ReserveRing)).Contains(cell);
    }

    private static Facts FactsOf(Map map)
    {
        ColonyMindComponent state = ColonyMindComponent.For(map);
        int now = Find.TickManager.TicksGame;
        int rooms = state?.rooms.Count ?? 0;
        if (facts.TryGetValue(map.uniqueID, out Facts known) && known.Rooms == rooms && now >= known.Tick && now - known.Tick < W.RefreshHours * GenDate.TicksPerHour)
        {
            return known;
        }
        known = new Facts { Tick = now, Rooms = rooms };
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        known.StepTicks = colonists.Count == 0 ? 13f : colonists.Average(pawn => pawn.TicksPerMoveCardinal);
        known.BuildSpeed = colonists.Count == 0 ? 1f : colonists.Max(pawn => pawn.GetStatValue(StatDefOf.ConstructionSpeed));
        if (rooms > 0)
        {
            CellRect block = state.rooms[0].rect;
            foreach (PlannedRoom room in state.rooms)
            {
                block = CellRect.FromLimits(Math.Min(block.minX, room.rect.minX), Math.Min(block.minZ, room.rect.minZ), Math.Max(block.maxX, room.rect.maxX), Math.Max(block.maxZ, room.rect.maxZ));
            }
            known.Block = block;
            known.Core = block.CenterCell;
        }
        else
        {
            List<IntVec3> built = map.listerBuildings.allBuildingsColonist.Where(b => b.def.building?.isNaturalRock != true).Select(b => b.Position).ToList();
            known.Core = built.Count == 0 ? BuildPlanner.Anchor(map)
                : new IntVec3(built.Select(c => c.x).OrderBy(x => x).ElementAt(built.Count / 2), 0, built.Select(c => c.z).OrderBy(z => z).ElementAt(built.Count / 2));
            known.Block = CellRect.SingleCell(known.Core);
        }
        if (SettlementPlanner.Core(map) is IntVec3 planned)
        {
            known.Core = planned;
        }
        known.CoreField = Field(map, new[] { known.Core }, known.StepTicks, float.MaxValue);
        var edges = new List<IntVec3>();
        foreach (IntVec3 cell in CellRect.WholeMap(map).EdgeCells)
        {
            if (map.pathing.Normal.pathGrid.WalkableFast(cell))
            {
                edges.Add(cell);
            }
        }
        known.EdgeField = Field(map, edges, known.StepTicks, float.MaxValue);
        known.Approaches = edges.Where(cell => known.CoreField[map.cellIndices.CellToIndex(cell)] < float.MaxValue)
            .OrderBy(cell => known.CoreField[map.cellIndices.CellToIndex(cell)]).Take(3).ToList();
        foreach (IntVec3 cell in map.AllCells)
        {
            if (cell.GetTerrain(map).IsWater)
            {
                known.Water++;
            }
            else if (cell.GetFertility(map) >= 1f)
            {
                known.Fertile++;
            }
            RoofDef roof = cell.GetRoof(map);
            if (roof != null)
            {
                known.Roofed++;
                known.Overhead += roof.isThickRoof ? 1 : 0;
            }
            Building edifice = cell.GetEdifice(map);
            if (edifice?.def.building?.isNaturalRock == true)
            {
                known.RockFaces += GenAdj.CardinalDirections.Any(d => (cell + d).InBounds(map) && (cell + d).Standable(map)) ? 1 : 0;
            }
            else if (edifice == null && cell.Standable(map) && GenConstruct.CanBuildOnTerrain(ThingDefOf.Wall, cell, map, Rot4.North))
            {
                known.Buildable++;
            }
        }
        facts[map.uniqueID] = known;
        return known;
    }

    internal static float[] Field(Map map, IEnumerable<IntVec3> sources, float stepTicks, float limit)
    {
        int count = map.cellIndices.NumGridCells;
        var cost = new float[count];
        Array.Fill(cost, float.MaxValue);
        var queue = new PriorityQueue<int, float>();
        PathGrid grid = map.pathing.Normal.pathGrid;
        foreach (IntVec3 source in sources)
        {
            if (!source.InBounds(map))
            {
                continue;
            }
            int index = map.cellIndices.CellToIndex(source);
            cost[index] = 0f;
            queue.Enqueue(index, 0f);
        }
        while (queue.TryDequeue(out int index, out float at))
        {
            if (at > cost[index] || at > limit)
            {
                continue;
            }
            IntVec3 cell = map.cellIndices.IndexToCell(index);
            for (int i = 0; i < 8; i++)
            {
                IntVec3 next = cell + GenAdj.AdjacentCells[i];
                if (!next.InBounds(map))
                {
                    continue;
                }
                int j = map.cellIndices.CellToIndex(next);
                int pathCost = grid.Cost(next);
                if (pathCost >= PathGrid.ImpassableCost)
                {
                    continue;
                }
                bool diagonal = i >= 4;
                if (diagonal && (!grid.WalkableFast(new IntVec3(next.x, 0, cell.z)) || !grid.WalkableFast(new IntVec3(cell.x, 0, next.z))))
                {
                    continue;
                }
                float step = at + (diagonal ? stepTicks * 1.41421f : stepTicks) + pathCost;
                if (step < cost[j])
                {
                    cost[j] = step;
                    queue.Enqueue(j, step);
                }
            }
        }
        return cost;
    }

    private static List<IntVec3> CellsOf(Map map, ColonyMindComponent state, string key)
    {
        var cells = new List<IntVec3>();
        switch (key)
        {
            case SiteLedger.Storage:
                foreach (SlotGroup group in map.haulDestinationManager.AllGroupsListForReading)
                {
                    cells.AddRange(group.CellsList.Take(64));
                }
                break;
            case SiteLedger.Farm:
                foreach (Zone_Growing zone in map.zoneManager.AllZones.OfType<Zone_Growing>())
                {
                    cells.AddRange(zone.Cells.Take(64));
                }
                break;
            case SiteLedger.Outside:
                break;
            default:
                foreach (PlannedRoom room in state.rooms.Where(room => room.role == key))
                {
                    cells.Add(room.door);
                }
                foreach (Building building in map.listerBuildings.allBuildingsColonist)
                {
                    if ((building is Building_WorkTable || building is Building_Bed || building.def.surfaceType == SurfaceType.Eat) && KeyAt(map, state, building.Position, building) == key)
                    {
                        cells.Add(building.InteractionCell.InBounds(map) && building.def.hasInteractionCell ? building.InteractionCell : building.Position);
                    }
                }
                break;
        }
        return cells;
    }

    private static float[] KeyField(Map map, ColonyMindComponent state, string key)
    {
        int now = Find.TickManager.TicksGame;
        if (fields.TryGetValue((map.uniqueID, key), out var known) && now >= known.tick && now - known.tick < GenDate.TicksPerHour)
        {
            return known.field;
        }
        List<IntVec3> cells = CellsOf(map, state, key);
        Facts site = FactsOf(map);
        float[] field = cells.Count == 0 ? null : Field(map, cells, site.StepTicks, Math.Max(1f, W.FieldRadius) * site.StepTicks * 3f);
        if (fields.Count > 256)
        {
            fields.Clear();
        }
        fields[(map.uniqueID, key)] = (now, field);
        return field;
    }

    internal static float TravelTicks(Map map, ColonyMindComponent state, string role, IntVec3 at)
    {
        SiteLedger ledger = SiteLedger.For(map);
        Facts site = FactsOf(map);
        int index = map.cellIndices.CellToIndex(at);
        float cap = Math.Max(1f, W.FieldRadius) * site.StepTicks * 3f;
        float total = 0f;
        float weight = 0f;
        foreach ((string other, float perDay) in ledger?.Links(role) ?? Enumerable.Empty<(string, float)>())
        {
            float[] field = other == SiteLedger.Outside ? null : KeyField(map, state, other);
            if (field == null)
            {
                continue;
            }
            total += perDay * Math.Min(field[index], cap);
            weight += perDay;
        }
        if (weight <= 0f)
        {
            float mean = ledger == null || ledger.trips.Count == 0 ? 1f : ledger.trips.Values.Sum() / Math.Max(ledger.weightDays, 1f / GenDate.HoursPerDay) / ledger.trips.Count;
            total = mean * Math.Min(site.CoreField[index], cap);
        }
        return total * W.HorizonDays;
    }

    internal static float StorageRank(Map map, IntVec3 cell)
    {
        ColonyMindComponent state = ColonyMindComponent.For(map);
        return state == null || !cell.InBounds(map) ? 0f : TravelTicks(map, state, SiteLedger.Storage, cell);
    }

    internal static IEnumerable<IntVec3> Order(Map map, string role, IEnumerable<IntVec3> cells)
    {
        ColonyMindComponent state = ColonyMindComponent.For(map);
        if (state == null)
        {
            return cells;
        }
        return cells.Where(c => c.InBounds(map)).OrderBy(c => TravelTicks(map, state, role, c));
    }

    internal static float NoiseTicks(Map map, IntVec3 at)
    {
        SiteLedger ledger = SiteLedger.For(map);
        if (ledger == null)
        {
            return 0f;
        }
        float heard = 0f;
        foreach (IntVec3 cell in GenRadial.RadialCellsAround(at, W.ClamorRadius, true))
        {
            heard += ledger.Traffic(cell);
        }
        return heard / Math.Max(ledger.weightDays, 1f / GenDate.HoursPerDay) * ledger.DisturbedShare * W.NoiseTicks * W.HorizonDays;
    }

    private static bool Sleeps(string role) => role == BuildPlanner.Barracks || role == RoomPlanner.Bedroom;

    private static bool WallLike(Map map, IntVec3 cell, bool includePlanned = true)
    {
        foreach (Thing thing in cell.GetThingList(map))
        {
            if (!includePlanned && thing is Blueprint or Frame)
            {
                continue;
            }
            ThingDef def = thing is Blueprint or Frame ? thing.def.entityDefToBuild as ThingDef : thing.def;
            if (def != null && thing.Faction == Faction.OfPlayer && !def.IsDoor && def.passability == Traversability.Impassable && def.holdsRoof && def.category == ThingCategory.Building)
            {
                return true;
            }
        }
        return false;
    }

    internal static bool HasWall(Map map, IntVec3 cell, bool includePlanned = true) => WallLike(map, cell, includePlanned) || Rock(map, cell);

    internal static bool Rock(Map map, IntVec3 cell) => cell.InBounds(map) && cell.GetEdifice(map) is Mineable rock && rock.def.building.isNaturalRock;

    private static Func<IntVec3, Map, int> straightToUnroofed;
    private static Func<IntVec3, Map, float> mountainousness;

    internal static float InfestationRisk(Map map, IntVec3 cell)
    {
        if (!cell.Roofed(map) || !cell.GetRoof(map).isThickRoof)
        {
            return 0f;
        }
        straightToUnroofed ??= HarmonyLib.AccessTools.MethodDelegate<Func<IntVec3, Map, int>>(HarmonyLib.AccessTools.Method(typeof(InfestationCellFinder), "StraightLineDistToUnroofed"));
        mountainousness ??= HarmonyLib.AccessTools.MethodDelegate<Func<IntVec3, Map, float>>(HarmonyLib.AccessTools.Method(typeof(InfestationCellFinder), "GetMountainousnessScoreAt"));
        return Mathf.InverseLerp(0f, W.InfestationOpenCells, straightToUnroofed(cell, map)) * mountainousness(cell, map);
    }

    internal static float MineTicks(Map map, Mineable rock) => MineTicks(map, rock.def);

    private static float MineTicks(Map map, ThingDef rock)
    {
        float speed = ColonyNeeds.ColonistsOf(map).Select(p => p.GetStatValue(StatDefOf.MiningSpeed)).DefaultIfEmpty(1f).Max();
        return Mathf.Ceil(rock.BaseMaxHitPoints / Math.Max(1f, W.RockDamagePerHit)) * JobDriver_Mine.BaseTicksBetweenPickHits / Math.Max(0.1f, speed);
    }

    internal static float MaterialTicks(Map map, ThingDef material)
    {
        float best = float.MaxValue;
        foreach (ThingDef def in DefDatabase<ThingDef>.AllDefsListForReading)
        {
            if (def.building?.isNaturalRock == true && def.building.mineableThing != null && def.mineable)
            {
                ThingDef yielded = def.building.mineableThing;
                float drop = Math.Max(0.01f, def.building.mineableDropChance);
                if (yielded == material)
                {
                    best = Math.Min(best, MineTicks(map, def) / Math.Max(1f, def.building.EffectiveMineableYield * drop));
                }
                else if (SupplyPlanner.BlockRecipe(yielded) is (RecipeDef recipe, int blocks) && recipe != null && blocks > 0 && recipe.ProducedThingDef == material)
                {
                    best = Math.Min(best, (MineTicks(map, def) / drop + recipe.WorkAmountTotal(null)) / blocks);
                }
            }
            else if (def.plant != null && def.plant.IsTree && def.plant.harvestedThingDef == material && def.plant.harvestYield > 0f)
            {
                best = Math.Min(best, def.plant.harvestWork / def.plant.harvestYield);
            }
        }
        return best == float.MaxValue ? 0f : best;
    }

    internal static bool MineAllowed(Map map, IntVec3 cell)
    {
        ColonyMindComponent state = ColonyMindComponent.For(map);
        if (state != null && state.rooms.Any(room => room.rect.EdgeCells.Contains(cell)))
        {
            return false;
        }
        foreach (IntVec3 near in GenRadial.RadialCellsAround(cell, RoofCollapseUtility.RoofMaxSupportDistance, false))
        {
            if (!near.InBounds(map) || !near.Roofed(map) || !near.Walkable(map))
            {
                continue;
            }
            bool held = GenRadial.RadialCellsAround(near, RoofCollapseUtility.RoofMaxSupportDistance, true)
                .Any(c => c != cell && c.InBounds(map) && c.GetEdifice(map) is Building b && b.def.holdsRoof);
            if (!held)
            {
                return false;
            }
        }
        return true;
    }

    private static bool OnPlannedEdge(ColonyMindComponent state, IntVec3 cell) =>
        state.rooms.Any(room => room.rect.EdgeCells.Contains(cell) && room.door != cell);

    private static bool InsidePlanned(ColonyMindComponent state, IntVec3 cell) =>
        state.rooms.Any(room => room.rect.ContractedBy(1).Contains(cell));

    private static bool DoorApproach(ColonyMindComponent state, IntVec3 cell) =>
        state.rooms.Any(room => room.door == cell || Outward(room.rect, room.door) == cell);

    internal static IntVec3 Outward(CellRect rect, IntVec3 door) =>
        door.z == rect.maxZ ? door + IntVec3.North : door.z == rect.minZ ? door + IntVec3.South : door.x == rect.minX ? door + IntVec3.West : door + IntVec3.East;

    internal static IntVec3 Inward(CellRect rect, IntVec3 door) =>
        door.z == rect.maxZ ? door + IntVec3.South : door.z == rect.minZ ? door + IntVec3.North : door.x == rect.minX ? door + IntVec3.East : door + IntVec3.West;

    private static IEnumerable<CellRect> Candidates(Map map, ColonyMindComponent state, string role, int width, int height, IntVec3 core)
    {
        var seen = new HashSet<CellRect>();
        foreach (CellRect ruin in SettlementPlanner.RuinRooms(map, role, width, height))
        {
            if (seen.Add(ruin))
            {
                yield return ruin;
            }
        }
        if (SettlementPlanner.District(map, role) is CellRect home)
        {
            foreach ((int w, int h) in width == height ? new[] { (width, height) } : new[] { (width, height), (height, width) })
            {
                for (int x = home.minX; x <= home.maxX - w + 1; x++)
                {
                    for (int z = home.minZ; z <= home.maxZ - h + 1; z++)
                    {
                        var c = new CellRect(x, z, w, h);
                        if (seen.Add(c))
                        {
                            yield return c;
                        }
                    }
                }
            }
        }
        foreach ((int w, int h) in width == height ? new[] { (width, height) } : new[] { (width, height), (height, width) })
        {
            foreach (PlannedRoom room in state.rooms)
            {
                CellRect r = room.rect;
                for (int z = r.minZ - h + 3; z <= r.maxZ - 2; z++)
                {
                    foreach (CellRect c in new[] { new CellRect(r.maxX, z, w, h), new CellRect(r.minX - w + 1, z, w, h) })
                    {
                        if (seen.Add(c))
                        {
                            yield return c;
                        }
                    }
                }
                for (int x = r.minX - w + 3; x <= r.maxX - 2; x++)
                {
                    foreach (CellRect c in new[] { new CellRect(x, r.maxZ, w, h), new CellRect(x, r.minZ - h + 1, w, h) })
                    {
                        if (seen.Add(c))
                        {
                            yield return c;
                        }
                    }
                }
            }
        }
        int cells = GenRadial.NumCellsInRadius(PlannerWeights.Build.RoomSearchRadius);
        var faces = new List<(IntVec3 face, IntVec3 open)>();
        for (int i = 0; i < cells && faces.Count < W.CandidateLimit / 10; i++)
        {
            IntVec3 cell = core + GenRadial.RadialPattern[i];
            if (!cell.InBounds(map) || cell.Fogged(map) || !Rock(map, cell))
            {
                continue;
            }
            foreach (IntVec3 step in GenAdj.CardinalDirections)
            {
                if ((cell + step).InBounds(map) && (cell + step).Standable(map))
                {
                    faces.Add((cell, step));
                    break;
                }
            }
        }
        foreach ((IntVec3 face, IntVec3 open) in faces)
        {
            foreach ((int w, int h) in width == height ? new[] { (width, height) } : new[] { (width, height), (height, width) })
            {
                CellRect c = open == IntVec3.South ? new CellRect(face.x - w / 2, face.z - 1, w, h)
                    : open == IntVec3.North ? new CellRect(face.x - w / 2, face.z + 2 - h, w, h)
                    : open == IntVec3.West ? new CellRect(face.x - 1, face.z - h / 2, w, h)
                    : new CellRect(face.x + 2 - w, face.z - h / 2, w, h);
                if (seen.Add(c))
                {
                    yield return c;
                }
            }
        }
        for (int i = 0; i < cells; i++)
        {
            IntVec3 center = core + GenRadial.RadialPattern[i];
            CellRect c = new CellRect(center.x - width / 2, center.z - height / 2, width, height);
            if (seen.Add(c))
            {
                yield return c;
            }
        }
    }

    internal static bool RoomSite(Map map, ColonyMindComponent state, string role, int width, int height, ThingDef stuff, Func<CellRect, IntVec3, bool> accepts,
        out CellRect rect, out IntVec3 door, out IntVec3 entranceRock)
    {
        rect = default;
        door = entranceRock = IntVec3.Invalid;
        Facts site = FactsOf(map);
        float wallWork = ThingDefOf.Wall.GetStatValueAbstract(StatDefOf.WorkToBuild, stuff) / Math.Max(0.1f, site.BuildSpeed)
            + ThingDefOf.Wall.CostListAdjusted(stuff, false).Sum(cost => cost.count * MaterialTicks(map, cost.thingDef));
        var cellOk = new Dictionary<IntVec3, bool>();
        bool Interior(IntVec3 cell)
        {
            if (!cellOk.TryGetValue(cell, out bool ok))
            {
                cellOk[cell] = ok = BuildPlanner.BuildCell(map, cell, stuff, state, true);
            }
            return ok;
        }
        var miners = new Lazy<Pawn[]>(() => ColonyNeeds.ColonistsOf(map)
            .Where(p => PawnPick.Fits(p, WorkTypeDefOf.Mining) && p.workSettings.GetPriority(WorkTypeDefOf.Mining) > 0
                && (p.Ideo == null || p.Ideo.MemberWillingToDo(new HistoryEvent(HistoryEventDefOf.Mined, p.Named(HistoryEventArgsNames.Doer)))))
            .ToArray());
        var mineCost = new Dictionary<ThingDef, float>();
        float DigTicks(Mineable rock)
        {
            if (!mineCost.TryGetValue(rock.def, out float ticks))
            {
                mineCost[rock.def] = ticks = MineTicks(map, rock);
            }
            return ticks;
        }
        bool allowNotch = role is RoomPlanner.Workshop or RoomPlanner.Recreation or RoomPlanner.Dining;
        var notches = new Dictionary<(IntVec3 rock, IntVec3 approach), bool>();
        var scored = new List<(float score, bool misfit, CellRect rect, IntVec3 door, IntVec3 witness)>();
        int carved = 0;
        float bestCarve = float.MaxValue;
        int valid = 0;
        foreach (CellRect candidate in Candidates(map, state, role, width, height, site.Core))
        {
            if (valid >= W.CandidateLimit)
            {
                break;
            }
            CellRect insideRoom = candidate.ContractedBy(1);
            if (!candidate.InBounds(map) || candidate.Cells.Any(cell => cell.Fogged(map)) || SettlementPlanner.Beyond(map, candidate)
                || insideRoom.Cells.Any(cell => InsidePlanned(state, cell)
                    || !(Interior(cell) || RoomStone(map, cell) && miners.Value.Length > 0
                        && !BuildPlanner.HasConstruction(map, cell) && cell.GetZone(map) == null && !DoorApproach(state, cell))))
            {
                continue;
            }
            int shared = 0;
            bool fits = true;
            foreach (IntVec3 cell in candidate.EdgeCells)
            {
                if ((OnPlannedEdge(state, cell) && WallLike(map, cell))
                    || (Rock(map, cell) && !InsidePlanned(state, cell)
                        && map.designationManager.DesignationAt(cell, DesignationDefOf.Mine) == null
                        && map.designationManager.DesignationAt(cell, DesignationDefOf.MineVein) == null)
                    || SiteSurvey.Ruin(map, cell))
                {
                    shared++;
                }
                else if (!Interior(cell) || InsidePlanned(state, cell) || DoorApproach(state, cell))
                {
                    fits = false;
                    break;
                }
            }
            if (!fits || state.rooms.Any(room => room.rect.Overlaps(candidate.ExpandedBy(1)) && !room.rect.EdgeCells.Any(candidate.EdgeCells.Contains)))
            {
                continue;
            }
            float trees = 0f;
            float fertile = 0f;
            float carve = 0f;
            float roof = 0f;
            float risk = 0f;
            float reach = 0f;
            foreach (IntVec3 cell in candidate)
            {
                Plant plant = cell.GetPlant(map);
                trees += plant?.def.plant.IsTree == true ? plant.def.plant.harvestWork : 0f;
                fertile += cell.GetFertility(map);
                if (!insideRoom.Contains(cell))
                {
                    continue;
                }
                if (cell.GetEdifice(map) is Mineable rock && rock.def.building.isNaturalRock)
                {
                    carve += DigTicks(rock) * (SupplyPlanner.BlockRecipe(rock.def.building.mineableThing).recipe == null ? 1f : 1f - rock.def.building.mineableDropChance);
                }
                else if (!cell.Roofed(map))
                {
                    roof += W.RoofWork / Math.Max(0.1f, site.BuildSpeed);
                }
                risk += InfestationRisk(map, cell);
                reach = Math.Max(reach, candidate.EdgeCells.Min(edge => edge.DistanceTo(cell)));
            }
            if (carve > 0f && reach > RoofCollapseUtility.RoofMaxSupportDistance)
            {
                continue;
            }
            float misfit = SettlementPlanner.Misfit(map, role, candidate);
            float build = (candidate.EdgeCells.Count() - shared) * wallWork + trees + fertile * W.FertileCellTicks + carve + roof + risk * W.InfestationTicks + misfit;
            float best = float.MaxValue;
            IntVec3 bestDoor = IntVec3.Invalid;
            IntVec3 bestWitness = IntVec3.Invalid;
            foreach (IntVec3 cell in candidate.EdgeCells)
            {
                bool corner = (cell.x == candidate.minX || cell.x == candidate.maxX) && (cell.z == candidate.minZ || cell.z == candidate.maxZ);
                if (corner || OnPlannedEdge(state, cell) || Rock(map, cell) || SiteSurvey.Ruin(map, cell) && !cell.GetEdifice(map).def.IsDoor)
                {
                    continue;
                }
                IntVec3 outside = Outward(candidate, cell);
                if (!outside.InBounds(map) || outside.Fogged(map) || BuildPlanner.HasConstruction(map, outside)
                    || state.rooms.Any(room => room.rect.Contains(outside)))
                {
                    continue;
                }
                IntVec3 witness = outside;
                float excavation = 0f;
                if (!outside.Walkable(map))
                {
                    if (!allowNotch || !RoomStone(map, outside) || DoorApproach(state, outside))
                    {
                        continue;
                    }
                    witness = outside + (outside - cell);
                    var key = (outside, witness);
                    if (!notches.TryGetValue(key, out bool feasible))
                    {
                        feasible = EntranceNotch(map, state, outside, witness, miners.Value);
                        notches.Add(key, feasible);
                    }
                    if (!feasible)
                    {
                        continue;
                    }
                    excavation = DigTicks((Mineable)outside.GetEdifice(map));
                }
                float travel = excavation + TravelTicks(map, state, role, witness) + (Sleeps(role) ? NoiseTicks(map, witness) : 0f);
                if (travel < best)
                {
                    best = travel;
                    bestDoor = cell;
                    bestWitness = witness;
                }
            }
            if (!bestDoor.IsValid)
            {
                continue;
            }
            valid++;
            scored.Add((build + best, misfit > 0f, candidate, bestDoor, bestWitness));
            if (carve > 0f || bestWitness != Outward(candidate, bestDoor))
            {
                carved++;
                bestCarve = Math.Min(bestCarve, build + best);
            }
        }
        var inside = scored.Where(e => !e.misfit).ToList();
        lastSite = $"{role} {valid} valid, {carved} carving, best {(scored.Count == 0 ? 0f : scored.Min(e => e.score)):0}, best carving {(carved == 0 ? 0f : bestCarve):0}, "
            + $"{inside.Count} in district best {(inside.Count == 0 ? 0f : inside.Min(e => e.score)):0}";
        int tried = 0;
        foreach ((float _, bool _, CellRect candidate, IntVec3 at, IntVec3 witness) in scored.OrderBy(entry => entry.misfit).ThenBy(entry => entry.score))
        {
            if (tried++ >= W.CandidateLimit / 10)
            {
                break;
            }
            IntVec3 outside = Outward(candidate, at);
            if (witness != outside && candidate.ContractedBy(1).Cells.Any(cell => Rock(map, cell) && !ClearOfRoof(map, cell)))
            {
                continue;
            }
            if (BuildService.Seals(map, candidate, witness) || state.rooms.Any(room => candidate.ExpandedBy(1).Contains(Outward(room.rect, room.door)) && BuildService.Seals(map, candidate, Outward(room.rect, room.door))))
            {
                continue;
            }
            if (accepts == null || accepts(candidate, at))
            {
                rect = candidate;
                door = at;
                if (witness != outside)
                {
                    entranceRock = outside;
                }
                SettlementPlanner.Placed(state, role, rect, Find.TickManager.TicksGame);
                return true;
            }
        }
        return false;
    }

    private static bool RoomStone(Map map, IntVec3 cell)
    {
        if (!Rock(map, cell) || cell.GetEdifice(map) is not Mineable { def.building.mineableThing: ThingDef drop })
        {
            return false;
        }
        return drop.thingCategories?.Any(category => category.defName == "StoneChunks") == true;
    }

    private static bool ClearOfRoof(Map map, IntVec3 cell) =>
        !GenRadial.RadialCellsAround(cell, RoofCollapseUtility.RoofMaxSupportDistance, true)
            .Any(c => c.InBounds(map) && (c.Fogged(map) || c.Roofed(map)));

    private static bool EntranceNotch(Map map, ColonyMindComponent state, IntVec3 rock, IntVec3 approach, Pawn[] miners)
    {
        return miners.Length > 0 && !rock.InNoBuildEdgeArea(map) && rock.GetZone(map) == null
            && !SiteSearch.Reserved(rock, state) && !SiteSearch.InteractionCells(map).Contains(rock)
            && approach.InBounds(map) && !approach.Fogged(map) && approach.Standable(map)
            && !BuildPlanner.HasConstruction(map, approach)
            && !map.designationManager.AllDesignationsAt(rock).Any(d => d.def != DesignationDefOf.Mine && d.def != DesignationDefOf.MineVein)
            && ClearOfRoof(map, rock)
            && miners.Any(pawn => !rock.IsForbidden(pawn) && !approach.IsForbidden(pawn)
                && pawn.CanReach(approach, PathEndMode.OnCell, Danger.Some));
    }

    internal static IEnumerable<ThingDef> WallStuffOrder(Map map, IEnumerable<ThingDef> defaults)
    {
        ColonyMindComponent state = ColonyMindComponent.For(map);
        var counts = new Dictionary<ThingDef, int>();
        foreach (PlannedRoom room in state?.rooms ?? new List<PlannedRoom>())
        {
            foreach (IntVec3 cell in room.rect.EdgeCells)
            {
                foreach (Thing thing in cell.InBounds(map) ? cell.GetThingList(map) : new List<Thing>())
                {
                    ThingDef stuff = thing is Blueprint_Build blueprint ? blueprint.stuffToUse : thing is Frame frame ? frame.Stuff : thing.def == ThingDefOf.Wall ? thing.Stuff : null;
                    if (stuff != null && thing.Faction == Faction.OfPlayer)
                    {
                        counts[stuff] = counts.GetValueOrDefault(stuff) + 1;
                    }
                }
            }
        }
        List<ThingDef> listed = defaults.ToList();
        ThingDef main = counts.Count == 0 ? null : counts.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key.defName, StringComparer.Ordinal).First().Key;
        return main == null ? listed : new[] { main }.Concat(listed.Where(def => def != main));
    }

    internal static IEnumerable<PlannedRoom> RankRooms(Map map, ColonyMindComponent state, ThingDef bench, IEnumerable<PlannedRoom> rooms)
    {
        string role = RoomPlanner.RoleOf(bench);
        return rooms.OrderBy(room => room.role == role ? 0 : 1).ThenBy(room => TravelTicks(map, state, role, room.door));
    }

    internal static IEnumerable<IntVec3> OutdoorCells(Map map, string role, bool deep = false)
    {
        ColonyMindComponent state = ColonyMindComponent.For(map);
        Facts site = FactsOf(map);
        CellRect ring = site.Block.ExpandedBy(Math.Max(1, W.ReserveRing));
        float radius = PlannerWeights.Build.SearchRadius + Math.Max(site.Block.Width, site.Block.Height) / 2f;
        IEnumerable<IntVec3> cells = GenRadial.RadialCellsAround(site.Core, Math.Min(radius, GenRadial.MaxRadialPatternRadius - 1f), true)
            .Where(c => c.InBounds(map) && !ring.Contains(c) && (state == null || !DoorApproach(state, c)));
        if (deep)
        {
            CellRect near = ring.ExpandedBy(Math.Max(1, W.ReserveRing));
            return cells.Where(near.Contains).OrderByDescending(c => Math.Min(site.EdgeField[map.cellIndices.CellToIndex(c)], 1e6f)).ThenBy(c => site.CoreField[map.cellIndices.CellToIndex(c)]);
        }
        if (SettlementPlanner.District(map, role) is CellRect home)
        {
            return home.Cells.Where(c => c.InBounds(map) && (state == null || !DoorApproach(state, c) && !InsidePlanned(state, c)))
                .OrderBy(c => state == null ? c.DistanceToSquared(home.CenterCell) : TravelTicks(map, state, role, c))
                .Concat(cells.Where(c => !home.Contains(c) && !SettlementPlanner.Reserved(map, role, c)).OrderBy(c => state == null ? 0f : TravelTicks(map, state, role, c)));
        }
        return state == null ? cells : cells.OrderBy(c => TravelTicks(map, state, role, c));
    }

    private static List<Dictionary<string, object>> Fields(Map map)
    {
        ColonyMindComponent state = ColonyMindComponent.For(map);
        float[] storage = state == null ? null : KeyField(map, state, SiteLedger.Storage);
        float[] kitchen = state == null ? null : KeyField(map, state, RoomPlanner.Kitchen);
        var rows = new List<Dictionary<string, object>>();
        foreach (Zone_Growing zone in map.zoneManager.AllZones.OfType<Zone_Growing>())
        {
            List<IntVec3> cells = zone.Cells.ToList();
            if (cells.Count == 0)
            {
                continue;
            }
            ThingDef crop = zone.GetPlantDefToGrow();
            IntVec3 mid = new IntVec3((int)cells.Average(c => c.x), 0, (int)cells.Average(c => c.z));
            IntVec3 at = cells.OrderBy(c => c.DistanceToSquared(mid)).First();
            int index = map.cellIndices.CellToIndex(at);
            List<Plant> plants = cells.Select(c => c.GetPlant(map)).Where(p => p != null && p.def == crop).ToList();
            rows.Add(new Dictionary<string, object>
            {
                ["crop"] = crop?.defName,
                ["cells"] = cells.Count,
                ["fertility"] = Math.Round(cells.Average(c => c.GetFertility(map)), 2),
                ["sown"] = plants.Count,
                ["ripe"] = plants.Count(p => p.HarvestableNow),
                ["growth"] = plants.Count == 0 ? 0.0 : Math.Round(plants.Average(p => p.Growth), 2),
                ["storage_ticks"] = storage == null || storage[index] == float.MaxValue ? -1.0 : Math.Round(storage[index]),
                ["kitchen_ticks"] = kitchen == null || kitchen[index] == float.MaxValue ? -1.0 : Math.Round(kitchen[index]),
            });
        }
        return rows;
    }

    internal static Dictionary<string, object> Zones(Map map)
    {
        Facts site = FactsOf(map);
        return new Dictionary<string, object>
        {
            ["core"] = new[] { site.Core.x, site.Core.z },
            ["block"] = new[] { site.Block.minX, site.Block.minZ, site.Block.maxX, site.Block.maxZ },
            ["approaches"] = site.Approaches.Select(c => new[] { c.x, c.z }).ToList(),
            ["buildable"] = site.Buildable,
            ["fertile"] = site.Fertile,
            ["water"] = site.Water,
            ["overhead"] = site.Overhead,
            ["rock_faces"] = site.RockFaces,
            ["roofed"] = site.Roofed,
            ["step_ticks"] = Math.Round(site.StepTicks, 2),
        };
    }

    internal static Dictionary<string, object> Report(Map map)
    {
        SiteLedger ledger = SiteLedger.For(map);
        ColonyMindComponent state = ColonyMindComponent.For(map);
        var approaches = (state?.rooms ?? new List<PlannedRoom>()).Select(room => Outward(room.rect, room.door)).ToHashSet();
        var pendingNotches = (state?.placements ?? new List<PlannedPlacement>())
            .Where(p => p.kind == "carve" && approaches.Contains(p.cell)).Select(p => p.cell).ToHashSet();
        var rooms = new List<Dictionary<string, object>>();
        foreach (Room room in map.regionGrid.AllRooms.Where(room => room.ProperRoom && !room.PsychologicallyOutdoors && !room.IsDoorway && room.Role != null && room.Role != RoomRoleDefOf.None))
        {
            rooms.Add(new Dictionary<string, object>
            {
                ["role"] = room.Role.defName,
                ["cells"] = room.CellCount,
                ["impressiveness"] = Math.Round(room.GetStat(RoomStatDefOf.Impressiveness), 2),
                ["space"] = Math.Round(room.GetStat(RoomStatDefOf.Space), 2),
                ["beauty"] = Math.Round(room.GetStat(RoomStatDefOf.Beauty), 2),
            });
        }
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        var walls = new Dictionary<string, int>();
        foreach (Building wall in map.listerBuildings.allBuildingsColonist.Where(b => b.def == ThingDefOf.Wall))
        {
            string stuff = wall.Stuff?.defName ?? "none";
            walls[stuff] = walls.GetValueOrDefault(stuff) + 1;
        }
        float days = Math.Max(ledger?.weightDays ?? 0f, 1f / GenDate.HoursPerDay);
        return new Dictionary<string, object>
        {
            ["haul_jobs"] = ledger?.haulJobs ?? 0,
            ["haul_walk_ticks"] = ledger == null || ledger.haulJobs == 0 ? 0.0 : Math.Round(ledger.haulTicks / ledger.haulJobs, 1),
            ["work_jobs"] = ledger?.workJobs ?? 0,
            ["work_walk_ticks"] = ledger == null || ledger.workJobs == 0 ? 0.0 : Math.Round(ledger.workTicks / ledger.workJobs, 1),
            ["other_jobs"] = ledger?.otherJobs ?? 0,
            ["other_walk_ticks"] = ledger == null || ledger.otherJobs == 0 ? 0.0 : Math.Round(ledger.otherTicks / ledger.otherJobs, 1),
            ["mood"] = colonists.Count == 0 ? 0.0 : Math.Round(colonists.Average(p => p.needs?.mood?.CurLevelPercentage ?? 0f), 3),
            ["colonists"] = colonists.Count,
            ["rooms"] = rooms,
            ["mean_impressiveness"] = rooms.Count == 0 ? 0.0 : Math.Round(rooms.Average(r => (double)r["impressiveness"]), 2),
            ["mean_space"] = rooms.Count == 0 ? 0.0 : Math.Round(rooms.Average(r => (double)r["space"]), 2),
            ["walls_by_stuff"] = walls,
            ["zones"] = Zones(map),
            ["sleep_disturbed_share"] = Math.Round(ledger?.DisturbedShare ?? 0f, 3),
            ["last_site"] = lastSite,
            ["carved"] = ColonyMindComponent.For(map)?.placements.Count(p => p.kind == "carve") ?? 0,
            ["carve_left"] = map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.Mine).Count(d =>
                pendingNotches.Contains(d.target.Cell) || state?.rooms.Any(room => room.rect.Contains(d.target.Cell)) == true),
            ["sow_jobs"] = ledger?.sowJobs ?? 0,
            ["harvest_jobs"] = ledger?.harvestJobs ?? 0,
            ["first_harvest_day"] = ledger == null || ledger.firstHarvestTick < 0 ? -1.0 : Math.Round((double)ledger.firstHarvestTick / GenDate.TicksPerDay, 2),
            ["fields"] = Fields(map),
            ["planned"] = (ColonyMindComponent.For(map)?.rooms ?? new List<PlannedRoom>()).Select(room => $"{room.role} {room.rect.minX},{room.rect.minZ} {room.rect.Width}x{room.rect.Height}").ToList(),
            ["links"] = ledger == null ? new List<string>() : ledger.trips.OrderByDescending(pair => pair.Value).Take(16)
                .Select(pair => $"{pair.Key} {pair.Value / days:0.0}/day {ledger.tripTicks.GetValueOrDefault(pair.Key) / Math.Max(pair.Value, 1f):0} ticks").ToList(),
        };
    }

    internal static Dictionary<string, object> Camera(Map map, float size)
    {
        var cells = map.listerBuildings.allBuildingsColonist.Select(b => b.Position)
            .Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Where(t => t.Faction == Faction.OfPlayer).Select(t => t.Position)).ToList();
        IntVec3 center = cells.Count == 0 ? BuildPlanner.Anchor(map)
            : new IntVec3(cells.Select(c => c.x).OrderBy(x => x).ElementAt(cells.Count / 2), 0, cells.Select(c => c.z).OrderBy(z => z).ElementAt(cells.Count / 2));
        if (Current.Game.CurrentMap != map)
        {
            Current.Game.CurrentMap = map;
        }
        foreach (Window window in Find.WindowStack.Windows.ToList())
        {
            Find.WindowStack.TryRemove(window, false);
        }
        Find.CameraDriver.SetRootPosAndSize(center.ToVector3Shifted(), size);
        return new Dictionary<string, object> { ["x"] = center.x, ["z"] = center.z, ["size"] = Find.CameraDriver.RootSize };
    }
}
