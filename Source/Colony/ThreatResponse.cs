using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using WaylithMinds.Minds;

namespace WaylithMinds.Colony;

internal sealed class KnownThreat
{
    internal Pawn Pawn;
    internal string Kind;
    internal string Group;
    internal string Source;
    internal int Known;
    internal int Seen = -1;
    internal IntVec3 Cell;
    internal int CellTick;
    internal float Cells = float.PositiveInfinity;
    internal float Eta = float.PositiveInfinity;
    internal float Attack;
    internal Pawn Prey;
    internal int Assessed = -1;
    internal IntVec3 Home = IntVec3.Invalid;
    internal int ClosestTick = -1;
}

internal sealed class Sleeper
{
    internal Thing Thing;
    internal float Radius;
    internal int Known;
    internal Fighter Fighter;
}

internal sealed class ThreatAssignment
{
    internal Pawn Pawn;
    internal string Role;
    internal IntVec3 Cell;
    internal Thing Weapon;
    internal Thing Armour;
}

internal sealed class ThreatPlan
{
    internal string Group;
    internal string Kind;
    internal string Option = ThreatResponse.Ignore;
    internal int Tick;
    internal int Threats;
    internal string Label;
    internal float Eta;
    internal float LossIgnore;
    internal float LossPlan;
    internal float Odds;
    internal float Attack;
    internal IntVec3 Lead = IntVec3.Invalid;
    internal List<(IntVec3 cell, float cover, IntVec3 kill)> Cells;
    internal string Where;
    internal Room Room;
    internal Pawn Target;
    internal string Why;
    internal readonly Dictionary<int, ThreatAssignment> Pawns = new();
    internal bool Acts => Option != ThreatResponse.Ignore;
    internal int Count(string role) => Pawns.Values.Count(a => a.Role == role);
}

internal sealed class ThreatRecord
{
    internal string Group;
    internal string Kind;
    internal string Faction;
    internal string Source;
    internal int Known;
    internal int Letter = -1;
    internal int Sighted = -1;
    internal float EtaAtKnown = -1f;
    internal int Planned = -1;
    internal string Option;
    internal int Acted = -1;
    internal string FirstAction;
    internal int Contact = -1;
    internal int Colonists = -1;
    internal int Fighters = -1;
    internal int Positioned = -1;
    internal int InPlace = -1;
    internal float LossIgnore = -1f;
    internal float LossPlan = -1f;
    internal float Odds = -1f;
    internal float Attack;
    internal string Reason;
    internal string Why;
    internal readonly List<Pawn> Watched = new();
    internal readonly HashSet<Pawn> Hostiles = new();
    internal readonly HashSet<int> Downed = new();
    internal readonly HashSet<int> Killed = new();
    internal int FirstCount = -1;
    internal int FirstTick = -1;
    internal readonly List<string> ContactJobs = new();
}

public class ThreatResponseComponent : MapComponent
{
    internal readonly Dictionary<int, KnownThreat> Known = new();
    internal readonly Dictionary<string, ThreatRecord> Open = new();
    internal readonly List<Dictionary<string, object>> Closed = new();
    internal readonly Dictionary<int, (Pawn pawn, Job job)> Issued = new();
    internal readonly HashSet<Building_Door> Doors = new();
    internal ThreatPlan Plan;
    internal int Dropped;
    internal float[] Dist;
    internal float[] BaseDist;
    internal int[] Parent;
    internal IntVec3 Base = IntVec3.Invalid;
    internal readonly Dictionary<int, Sleeper> Sleepers = new();
    internal int ZoneKey;
    internal int ZoneCells;
    internal float GroupLoss;
    internal float SleeperRisk;
    internal float Outlook => GroupLoss + SleeperRisk;

    public ThreatResponseComponent(Map map) : base(map)
    {
    }

    public override void MapComponentTick()
    {
        try
        {
            ThreatResponse.Tick(this, Find.TickManager.TicksGame);
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} threat response failed: {e}", 0x7e5a01);
        }
    }
}

internal static class ThreatResponse
{
    internal const string Raider = "raider";
    internal const string Predator = "predator";
    internal const string Sight = "sight";
    internal const string LetterSource = "letter";
    internal const string Ignore = "ignore";
    internal const string Muster = "muster";
    internal const string Hold = "hold";
    internal const string Shelter = "shelter";
    internal const string Hunt = "hunt";
    internal const string Avoid = "avoid";
    internal const string StrikeOption = "strike";
    internal static readonly bool Striking = Environment.GetEnvironmentVariable("MINDS_THREAT_STRIKE") == "1";
    internal const string AvoidLabel = "Minds avoid";
    internal const string Fight = "fight";

    internal static readonly bool Acting = Environment.GetEnvironmentVariable("MINDS_THREAT_RESPONSE") != "0";

    private static readonly AccessTools.FieldRef<Building_Door, bool> holdOpen = AccessTools.FieldRefAccess<Building_Door, bool>("holdOpenInt");
    private static float sightRange = -1f;

    private readonly record struct Foe(float Dps, float Hp, float Range);

    private sealed class Slot
    {
        internal Pawn Pawn;
        internal Fighter Fighter;
        internal IntVec3 Cell;
        internal float Cover;
        internal float Late;
        internal bool Exposed;
        internal Thing Weapon;
        internal Thing Armour;
    }

    private static IntVec3 Base(Map map)
    {
        IntVec3 anchor = BuildPlanner.Anchor(map);
        Pawn colonist = Colonists(map).FirstOrDefault();
        if (colonist == null)
        {
            return anchor;
        }
        PathGrid grid = map.pathing.Normal.pathGrid;
        int count = GenRadial.NumCellsInRadius(GenRadial.MaxRadialPatternRadius - 1f);
        for (int i = 0; i < count; i++)
        {
            IntVec3 c = anchor + GenRadial.RadialPattern[i];
            if (c.InBounds(map) && grid.WalkableFast(c) && colonist.CanReach(c, PathEndMode.OnCell, Danger.Deadly))
            {
                return c;
            }
        }
        return colonist.Position;
    }

    internal static ThreatResponseComponent For(Map map) => map?.GetComponent<ThreatResponseComponent>();

    private static bool Ready(Map map) => map != null && map.IsPlayerHome && Faction.OfPlayer != null && ColonyMindComponent.Enabled;

    internal static float SightRange
    {
        get
        {
            if (sightRange < 0f)
            {
                sightRange = DefDatabase<ThingDef>.AllDefsListForReading.Where(Readiness.Weapon).SelectMany(d => d.Verbs ?? new List<VerbProperties>())
                    .Where(v => !v.IsMeleeAttack && v.range > 0f).Select(v => v.range).DefaultIfEmpty(ShootTuning.MeleeRange).Max();
            }
            return sightRange;
        }
    }

    internal static string Classify(Pawn pawn)
    {
        if (pawn == null || !pawn.Spawned || pawn.Dead || pawn.Downed || pawn.Faction == Faction.OfPlayer || pawn.IsPrisoner || pawn.RaceProps == null)
        {
            return null;
        }
        if (pawn.RaceProps.Animal)
        {
            return pawn.Faction == null && pawn.RaceProps.predator && !pawn.InMentalState && !Wildlife.Hostile(pawn) ? Predator : null;
        }
        bool potential = GenHostility.IsPotentialThreat(pawn) || !pawn.Awake() && pawn.GetComp<CompCanBeDormant>()?.Awake != false && !pawn.ThreatDisabled(null);
        return pawn.HostileTo(Faction.OfPlayer) && potential ? Raider : null;
    }

    internal static bool Owns(Pawn pawn) => Acting && pawn?.Faction != null && pawn.Faction != Faction.OfPlayer && pawn.RaceProps?.Animal != true
        && PlannerWeights.Ready && ColonyMindComponent.Enabled;

    internal static void Tick(ThreatResponseComponent s, int now)
    {
        if (!PlannerWeights.Ready || now % Math.Max(1, PlannerWeights.Threat.IntervalTicks) != 0)
        {
            return;
        }
        if (!Ready(s.map))
        {
            Stand(s);
            Zone(s, null);
            return;
        }
        Perceive(s, now);
        Watch(s, now);
        bool assess = now % Math.Max(1, PlannerWeights.Threat.AssessTicks) == 0;
        if (assess)
        {
            Sleep(s, now);
        }
        if (assess)
        {
            s.SleeperRisk = SleeperLoss(s);
        }
        if (s.Known.Count == 0)
        {
            Stand(s);
            s.GroupLoss = 0f;
            if (assess)
            {
                Zone(s, Hazards(s, now));
            }
            return;
        }
        Forecast(s, now);
        Adopt(s, Choose(s, now), now);
        if (assess)
        {
            Zone(s, Hazards(s, now));
        }
        if (Acting)
        {
            Dispatch(s, now);
        }
    }

    private static void Stand(ThreatResponseComponent s)
    {
        s.Plan = null;
        Release(s, null);
        Doors(s, null);
    }

    private static void Perceive(ThreatResponseComponent s, int now)
    {
        Map map = s.map;
        float range = SightRange;
        List<Pawn> seers = Colonists(map).Where(p => p.Awake() && p.health.capacities.GetLevel(PawnCapacityDefOf.Sight) > 0f).ToList();
        IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
        for (int i = 0; i < pawns.Count; i++)
        {
            Pawn pawn = pawns[i];
            string kind = Classify(pawn);
            if (kind == null)
            {
                continue;
            }
            bool seen = seers.Any(seer => pawn.Position.InHorDistOf(seer.Position, range * seer.health.capacities.GetLevel(PawnCapacityDefOf.Sight)) && seer.CanSee(pawn));
            if (!seen && !s.Known.ContainsKey(pawn.thingIDNumber))
            {
                continue;
            }
            KnownThreat t = Know(s, pawn, kind, Sight, now);
            if (!seen)
            {
                continue;
            }
            t.Seen = now;
            t.Cell = pawn.Position;
            t.CellTick = now;
            ThreatRecord record = RecordFor(s, t, now);
            if (record.Sighted < 0)
            {
                record.Sighted = now;
            }
        }
        foreach (KnownThreat t in s.Known.Values.ToList())
        {
            if (t.Pawn.Map != map || Classify(t.Pawn) != t.Kind)
            {
                s.Known.Remove(t.Pawn.thingIDNumber);
            }
        }
    }

    internal static void Letter(Letter letter)
    {
        if (letter?.lookTargets?.targets == null || Current.ProgramState != ProgramState.Playing || !PlannerWeights.Ready)
        {
            return;
        }
        int now = Find.TickManager.TicksGame;
        foreach (IGrouping<Map, Pawn> stated in letter.lookTargets.targets.Select(t => t.Thing).OfType<Pawn>().Where(p => Classify(p) == Raider).GroupBy(p => p.Map))
        {
            ThreatResponseComponent s = For(stated.Key);
            if (s == null || !Ready(stated.Key))
            {
                continue;
            }
            var factions = stated.Select(p => p.Faction).ToHashSet();
            foreach (Pawn pawn in stated.Key.mapPawns.AllPawnsSpawned.Where(p => factions.Contains(p.Faction) && Classify(p) == Raider).Concat(stated).Distinct().ToList())
            {
                ThreatRecord record = RecordFor(s, Know(s, pawn, Raider, LetterSource, now), now);
                if (record.Letter < 0)
                {
                    record.Letter = now;
                }
            }
        }
    }

    private static KnownThreat Know(ThreatResponseComponent s, Pawn pawn, string kind, string source, int now)
    {
        if (s.Known.TryGetValue(pawn.thingIDNumber, out KnownThreat known))
        {
            return known;
        }
        string group = kind == Raider ? "raid:" + (pawn.Faction?.loadID.ToString(CultureInfo.InvariantCulture) ?? "none") : "predator:" + pawn.thingIDNumber.ToString(CultureInfo.InvariantCulture);
        var t = new KnownThreat { Pawn = pawn, Kind = kind, Group = group, Source = source, Known = now, Cell = pawn.Position, CellTick = now };
        s.Known[pawn.thingIDNumber] = t;
        RecordFor(s, t, now).Hostiles.Add(pawn);
        return t;
    }

    private static ThreatRecord RecordFor(ThreatResponseComponent s, KnownThreat t, int now)
    {
        if (s.Open.TryGetValue(t.Group, out ThreatRecord record))
        {
            return record;
        }
        record = new ThreatRecord { Group = t.Group, Kind = t.Kind, Faction = t.Pawn.Faction?.Name ?? t.Pawn.KindLabel, Source = t.Source, Known = now };
        record.Watched.AddRange(Colonists(s.map));
        s.Open[t.Group] = record;
        return record;
    }

    private static void Watch(ThreatResponseComponent s, int now)
    {
        float radius = PostureObservation.ThreatRadius;
        List<Pawn> colonists = Colonists(s.map);
        foreach (ThreatRecord record in s.Open.Values.ToList())
        {
            foreach (Pawn pawn in record.Watched)
            {
                if (pawn.Dead)
                {
                    record.Killed.Add(pawn.thingIDNumber);
                }
                else if (pawn.Downed)
                {
                    record.Downed.Add(pawn.thingIDNumber);
                }
            }
            List<Pawn> live = s.Known.Values.Where(t => t.Group == record.Group).Select(t => t.Pawn).ToList();
            if (record.Contact < 0 && live.Any(h => colonists.Any(c => c.Position.InHorDistOf(h.Position, radius))))
            {
                Contact(s, record, colonists, live, now);
            }
            if (live.Count == 0)
            {
                Close(s, record, now, record.Kind == Predator && record.Hostiles.Any(Wildlife.Hostile) ? "hostile" : "gone");
            }
        }
    }

    private static void Contact(ThreatResponseComponent s, ThreatRecord record, List<Pawn> colonists, List<Pawn> live, int now)
    {
        float needed = PlannerWeights.Threat.PositionCover;
        record.Contact = now;
        record.Colonists = colonists.Count;
        record.Fighters = record.Positioned = record.InPlace = 0;
        ThreatPlan plan = s.Plan?.Group == record.Group && s.Plan.Acts ? s.Plan : null;
        foreach (Pawn pawn in colonists)
        {
            Pawn nearest = live.MinBy(h => h.Position.DistanceToSquared(pawn.Position));
            bool fighter = Capable(pawn);
            bool inside = Indoors(pawn);
            record.Fighters += fighter ? 1 : 0;
            if (pawn.Position.InHorDistOf(nearest.Position, PostureObservation.ThreatRadius))
            {
                record.ContactJobs.Add((pawn.CurJobDef?.defName ?? "none") + "/" + (pawn.CurJob?.workGiverDef?.defName ?? "-"));
            }
            if (fighter ? (inside || CoverUtility.CalculateOverallBlockChance(pawn, nearest.Position, s.map) >= needed) && !pawn.pather.Moving : inside)
            {
                record.Positioned++;
            }
            if (plan != null && plan.Pawns.TryGetValue(pawn.thingIDNumber, out ThreatAssignment a) && pawn.Position.InHorDistOf(a.Cell, 1.5f))
            {
                record.InPlace++;
            }
        }
    }

    private static void Close(ThreatResponseComponent s, ThreatRecord r, int now, string end)
    {
        s.Open.Remove(r.Group);
        s.Closed.Add(new Dictionary<string, object>
        {
            ["group"] = r.Group, ["kind"] = r.Kind, ["faction"] = r.Faction, ["source"] = r.Source, ["acting"] = Acting,
            ["known"] = r.Known, ["letter"] = r.Letter, ["sighted"] = r.Sighted, ["eta_at_known"] = Math.Round(r.EtaAtKnown, 2), ["threats"] = r.Hostiles.Count,
            ["planned"] = r.Planned, ["option"] = r.Option, ["acted"] = r.Acted, ["first_action"] = r.FirstAction,
            ["contact"] = r.Contact, ["colonists"] = r.Colonists, ["fighters"] = r.Fighters, ["positioned"] = r.Positioned, ["in_place"] = r.InPlace,
            ["loss_ignore"] = Math.Round(r.LossIgnore, 4), ["loss_plan"] = Math.Round(r.LossPlan, 4), ["odds"] = Math.Round(r.Odds, 3), ["attack"] = Math.Round(r.Attack, 3),
            ["reason"] = r.Reason, ["why"] = r.Why,
            ["colonists_killed"] = r.Killed.Count, ["colonists_downed"] = r.Downed.Count(id => !r.Killed.Contains(id)),
            ["hostiles_killed"] = r.Hostiles.Count(p => p.Dead), ["hostiles_downed"] = r.Hostiles.Count(p => !p.Dead && p.Downed),
            ["ended"] = now, ["end"] = end, ["contact_jobs"] = r.ContactJobs.ToList(),
        });
        while (s.Closed.Count > Math.Max(1, PlannerWeights.Threat.LogLimit))
        {
            s.Closed.RemoveAt(0);
            s.Dropped++;
        }
    }

    private static void Forecast(ThreatResponseComponent s, int now)
    {
        Map map = s.map;
        CellIndices cells = map.cellIndices;
        IntVec3 anchor = s.Base = Base(map);
        float radius = PostureObservation.ThreatRadius;
        s.Dist = Flood(map, Colonists(map).Select(p => p.Position).Append(anchor), s.Known.Values.Select(t => cells.CellToIndex(t.Cell)).ToHashSet(), s.Dist, null);
        foreach (KnownThreat t in s.Known.Values)
        {
            float path = s.Dist[cells.CellToIndex(t.Cell)];
            t.Cells = float.IsFinite(path) ? path : t.Cell.DistanceTo(anchor);
            float speed = Math.Max(0.1f, t.Pawn.GetStatValue(StatDefOf.MoveSpeed));
            t.Eta = Math.Max(0f, (t.Cells - radius) / speed - (now - t.CellTick) / (float)GenTicks.TicksPerRealSecond);
            if (t.ClosestTick < 0 || !t.Cell.InHorDistOf(t.Home, PlannerWeights.Threat.RoamCells))
            {
                (t.Home, t.ClosestTick) = (t.Cell, now);
            }
            if (s.Open.TryGetValue(t.Group, out ThreatRecord record) && record.EtaAtKnown < 0f)
            {
                record.EtaAtKnown = t.Eta;
            }
            if (t.Kind == Predator && (t.Assessed < 0 || now - t.Assessed >= PlannerWeights.Threat.AssessTicks))
            {
                Assess(t, now);
            }
        }
    }

    private static void Assess(KnownThreat t, int now)
    {
        Pawn predator = t.Pawn;
        t.Assessed = now;
        t.Prey = null;
        t.Attack = 0f;
        Need_Food food = predator.needs?.food;
        if (food == null)
        {
            return;
        }
        Thing source;
        Rand.PushState(Gen.HashCombineInt(predator.thingIDNumber, now));
        try
        {
            FoodUtility.TryFindBestFoodSourceFor(predator, predator, food.CurCategory == HungerCategory.Starving, out source, out _, canRefillDispenser: true,
                canUseInventory: true, canUsePackAnimalInventory: true, allowForbidden: false, allowCorpse: true, allowSociallyImproper: false, allowHarvest: predator.IsWildMan());
        }
        finally
        {
            Rand.PopState();
        }
        if (source is not Pawn prey || !prey.IsFreeColonist || prey.Map != predator.Map)
        {
            return;
        }
        t.Prey = prey;
        float want = predator.RaceProps.FoodLevelPercentageWantEat;
        float fall = food.FoodFallPerTick;
        float ticks = food.CurLevelPercentage < want ? 0f : fall > 0f ? (food.CurLevelPercentage - want) * food.MaxLevel / fall : float.PositiveInfinity;
        float horizon = PlannerWeights.Threat.PredatorHorizonHours * GenDate.TicksPerHour;
        t.Attack = horizon > 0f ? Mathf.Clamp01(1f - ticks / horizon) : 0f;
    }

    private static float[] Flood(Map map, IEnumerable<IntVec3> sources, HashSet<int> targets, float[] dist, int[] parent)
    {
        CellIndices cells = map.cellIndices;
        int n = cells.NumGridCells;
        if (dist == null || dist.Length != n)
        {
            dist = new float[n];
        }
        Array.Fill(dist, float.PositiveInfinity);
        if (parent != null)
        {
            Array.Fill(parent, -1);
        }
        PathGrid grid = map.pathing.Normal.pathGrid;
        var queue = new PriorityQueue<int, float>();
        foreach (IntVec3 c in sources)
        {
            if (!c.InBounds(map))
            {
                continue;
            }
            int i = cells.CellToIndex(c);
            if (dist[i] > 0f)
            {
                dist[i] = 0f;
                queue.Enqueue(i, 0f);
            }
        }
        while (targets.Count > 0 && queue.TryDequeue(out int index, out float d))
        {
            if (d > dist[index])
            {
                continue;
            }
            targets.Remove(index);
            IntVec3 c = cells.IndexToCell(index);
            for (int k = 0; k < 8; k++)
            {
                IntVec3 step = GenAdj.AdjacentCells[k];
                IntVec3 next = c + step;
                if (!next.InBounds(map))
                {
                    continue;
                }
                int j = cells.CellToIndex(next);
                bool diagonal = step.x != 0 && step.z != 0;
                if (!grid.WalkableFast(j) || diagonal && (!grid.WalkableFast(c.x + step.x, c.z) || !grid.WalkableFast(c.x, c.z + step.z)))
                {
                    continue;
                }
                float nd = d + (diagonal ? 1.4142135f : 1f);
                if (nd >= dist[j])
                {
                    continue;
                }
                dist[j] = nd;
                if (parent != null)
                {
                    parent[j] = index;
                }
                queue.Enqueue(j, nd);
            }
        }
        return dist;
    }

    private static List<IntVec3> Approach(ThreatResponseComponent s, IntVec3 lead, IntVec3 anchor)
    {
        Map map = s.map;
        CellIndices cells = map.cellIndices;
        if (s.Parent == null || s.Parent.Length != cells.NumGridCells)
        {
            s.Parent = new int[cells.NumGridCells];
        }
        s.BaseDist = Flood(map, new[] { anchor }, new HashSet<int> { cells.CellToIndex(lead) }, s.BaseDist, s.Parent);
        var path = new List<IntVec3>();
        int at = cells.CellToIndex(lead);
        if (float.IsFinite(s.BaseDist[at]))
        {
            for (int guard = 0; at >= 0 && guard < cells.NumGridCells; guard++, at = s.Parent[at])
            {
                path.Add(cells.IndexToCell(at));
            }
            return path;
        }
        int steps = Math.Max(1, (int)lead.DistanceTo(anchor));
        for (int i = 0; i <= steps; i++)
        {
            path.Add(new IntVec3(Mathf.RoundToInt(Mathf.Lerp(lead.x, anchor.x, i / (float)steps)), 0, Mathf.RoundToInt(Mathf.Lerp(lead.z, anchor.z, i / (float)steps))));
        }
        return path;
    }

    private static bool Stationary(KnownThreat t, int now) => t.Kind == Raider && t.ClosestTick >= 0 && now - t.ClosestTick >= PlannerWeights.Threat.StationaryTicks;

    private static void Sleep(ThreatResponseComponent s, int now)
    {
        Map map = s.map;
        float range = SightRange;
        List<Pawn> seers = Colonists(map).Where(p => p.Awake() && p.health.capacities.GetLevel(PawnCapacityDefOf.Sight) > 0f).ToList();
        var present = new HashSet<int>();
        IEnumerable<Thing> things = map.listerBuildings.allBuildingsNonColonist.Cast<Thing>().Concat(map.mapPawns.AllPawnsSpawned.Where(p => p.Faction != Faction.OfPlayer));
        foreach (Thing thing in things)
        {
            if (thing is not ThingWithComps owner || owner.GetComp<CompCanBeDormant>() is not { Awake: false } || owner.GetComp<CompWakeUpDormant>() is not { } wake)
            {
                continue;
            }
            CompPawnSpawnOnWakeup spawn = owner.GetComp<CompPawnSpawnOnWakeup>();
            if (thing is Pawn pawn ? !pawn.HostileTo(Faction.OfPlayer) : spawn == null && thing.Faction?.HostileTo(Faction.OfPlayer) != true)
            {
                continue;
            }
            var props = (CompProperties_WakeUpDormant)wake.props;
            float radius = Math.Max(props.wakeUpCheckRadius, props.wakeUpOnThingConstructedRadius);
            if (radius <= 0f)
            {
                continue;
            }
            present.Add(thing.thingIDNumber);
            if (s.Sleepers.ContainsKey(thing.thingIDNumber) || !seers.Any(seer => thing.Position.InHorDistOf(seer.Position, range * seer.health.capacities.GetLevel(PawnCapacityDefOf.Sight)) && seer.CanSee(thing)))
            {
                continue;
            }
            Fighter fighter = thing is Pawn sleeping ? Readiness.Of(sleeping, PlannerWeights.Crisis.ReadinessRangeCells)
                : Readiness.ForPoints(map, spawn == null ? 0f : ((CompProperties_PawnSpawnOnWakeup)spawn.props).points.Average,
                    ((CompProperties_PawnSpawnOnWakeup)spawn?.props)?.spawnablePawnKinds?.Any(k => k.RaceProps?.Animal != true) == true);
            s.Sleepers[thing.thingIDNumber] = new Sleeper { Thing = thing, Radius = radius, Known = now, Fighter = fighter };
        }
        foreach (int id in s.Sleepers.Keys.Where(id => !present.Contains(id)).ToList())
        {
            s.Sleepers.Remove(id);
        }
    }

    private static float SleeperLoss(ThreatResponseComponent s)
    {
        if (s.Sleepers.Count == 0)
        {
            return 0f;
        }
        float dps = s.Sleepers.Values.Sum(x => x.Fighter.Best);
        var foe = new Foe(dps, s.Sleepers.Values.Sum(x => x.Fighter.Hp), dps > 0f ? s.Sleepers.Values.Sum(x => x.Fighter.Reach * x.Fighter.Best) / dps : ShootTuning.MeleeRange);
        List<Pawn> colonists = Colonists(s.map);
        var side = colonists.Where(Capable).Select(p => new Slot { Pawn = p, Fighter = Readiness.Of(p, foe.Range) }).ToList();
        return Expected(side, colonists.Where(p => !Capable(p)).Select(_ => false).ToList(), foe, out _);
    }

    private static HashSet<int> Hazards(ThreatResponseComponent s, int now)
    {
        Map map = s.map;
        CellIndices cells = map.cellIndices;
        var zone = new HashSet<int>();
        void Mark(IntVec3 centre, float radius)
        {
            int count = GenRadial.NumCellsInRadius(Math.Min(radius, GenRadial.MaxRadialPatternRadius - 1f));
            for (int i = 0; i < count; i++)
            {
                IntVec3 c = centre + GenRadial.RadialPattern[i];
                if (c.InBounds(map))
                {
                    zone.Add(cells.CellToIndex(c));
                }
            }
        }
        foreach (Sleeper sleeper in s.Sleepers.Values)
        {
            Mark(sleeper.Thing.Position, sleeper.Radius + PlannerWeights.Threat.TerritoryMarginCells);
        }
        return zone;
    }

    private static void Zone(ThreatResponseComponent s, HashSet<int> zone)
    {
        Map map = s.map;
        var area = map.areaManager.AllAreas.FirstOrDefault(a => a.Label == AvoidLabel) as Area_Allowed;
        if (zone == null || zone.Count == 0 || !Acting)
        {
            if (area != null)
            {
                foreach (Pawn pawn in ColonyNeeds.ColonistsOf(map).Where(p => p.playerSettings?.AreaRestrictionInPawnCurrentMap == area))
                {
                    pawn.playerSettings.AreaRestrictionInPawnCurrentMap = null;
                }
                area.Delete();
            }
            s.ZoneKey = s.ZoneCells = 0;
            return;
        }
        if (area == null)
        {
            if (!map.areaManager.CanMakeNewAllowed() || !map.areaManager.TryMakeNewAllowed(out area))
            {
                return;
            }
            area.SetLabel(AvoidLabel);
            s.ZoneKey = 0;
        }
        int key = zone.Aggregate(zone.Count, (h, i) => unchecked(h * 31 + i));
        if (key != s.ZoneKey)
        {
            CellIndices cells = map.cellIndices;
            for (int i = 0; i < cells.NumGridCells; i++)
            {
                area[cells.IndexToCell(i)] = !zone.Contains(i);
            }
            s.ZoneKey = key;
            s.ZoneCells = zone.Count;
        }
        if (ColonyMindComponent.For(map)?.retreatAreaId >= 0)
        {
            return;
        }
        foreach (Pawn pawn in ColonyNeeds.ColonistsOf(map).Where(p => p.Spawned && p.playerSettings != null && p.playerSettings.AreaRestrictionInPawnCurrentMap == null))
        {
            pawn.playerSettings.AreaRestrictionInPawnCurrentMap = area;
        }
    }

    internal static bool Avoids(Area area) => area?.Label == AvoidLabel;

    internal static float Outlook(Map map) => Acting && For(map) is { } s ? s.Outlook : 0f;

    private static ThreatPlan Choose(ThreatResponseComponent s, int now)
    {
        ThreatPlan best = null;
        s.GroupLoss = 0f;
        foreach (IGrouping<string, KnownThreat> group in s.Known.Values.GroupBy(t => t.Group))
        {
            List<KnownThreat> threats = group.OrderBy(t => t.Eta).ThenBy(t => t.Pawn.thingIDNumber).ToList();
            ThreatPlan previous = s.Plan?.Group == group.Key ? s.Plan : null;
            ThreatPlan plan = threats[0].Kind == Raider ? PlanRaid(s, threats, previous, now) : PlanPredator(s, threats[0], previous, now);
            s.GroupLoss += plan.LossIgnore;
            int rank = plan.Acts ? plan.Option == Avoid ? 1 : 2 : 0;
            int top = best == null ? -1 : best.Acts ? best.Option == Avoid ? 1 : 2 : 0;
            if (rank > top || rank == top && plan.LossIgnore > best.LossIgnore)
            {
                best = plan;
            }
        }
        return best;
    }

    private static ThreatPlan PlanRaid(ThreatResponseComponent s, List<KnownThreat> threats, ThreatPlan previous, int now)
    {
        Map map = s.map;
        ThreatWeights w = PlannerWeights.Threat;
        float radius = PostureObservation.ThreatRadius;
        KnownThreat lead = threats[0];
        var plan = new ThreatPlan { Group = lead.Group, Kind = Raider, Tick = now, Threats = threats.Count, Eta = lead.Eta, Label = Label(threats), Lead = lead.Cell };
        float reference = PlannerWeights.Crisis.ReadinessRangeCells;
        List<Fighter> seen = threats.Where(t => t.Seen >= 0).Select(t => Readiness.Of(t.Pawn, reference)).ToList();
        Fighter prior = seen.Count > 0 ? Mean(seen) : Readiness.Expected(map, threats.Count);
        List<Fighter> foes = threats.Select(t => t.Seen >= 0 ? Readiness.Of(t.Pawn, reference) : prior).ToList();
        float dps = foes.Sum(f => f.Best);
        var foe = new Foe(dps, foes.Sum(f => f.Hp), dps > 0f ? foes.Sum(f => f.Reach * f.Best) / dps : ShootTuning.MeleeRange);
        IntVec3 anchor = s.Base.IsValid ? s.Base : Base(map);
        List<IntVec3> approach = Approach(s, lead.Cell, anchor);
        List<IntVec3> samples = approach.Where((_, i) => i % 3 == 0).ToList();
        List<Pawn> colonists = Colonists(map);
        var vanilla = new List<Slot>();
        var others = new List<bool>();
        foreach (Pawn pawn in colonists)
        {
            bool exposed = Exposed(pawn, samples, anchor);
            if (!Capable(pawn))
            {
                others.Add(exposed);
                continue;
            }
            Fighter f = Readiness.Of(pawn, foe.Range);
            IntVec3 near = samples.Count == 0 ? lead.Cell : samples.MinBy(c => c.DistanceToSquared(pawn.Position));
            vanilla.Add(new Slot { Pawn = pawn, Fighter = f, Cover = CoverUtility.CalculateOverallBlockChance(pawn, near, map),
                Late = Math.Max(0f, pawn.Position.DistanceTo(anchor) - radius) / f.Speed, Exposed = exposed });
        }
        plan.LossIgnore = plan.LossPlan = previous?.Acts == true ? previous.LossIgnore : Expected(vanilla, others, foe, out plan.Odds);
        if (plan.LossIgnore < w.IgnoreLoss)
        {
            plan.Why = "risk_low";
            return plan;
        }
        if (threats.All(t => Stationary(t, now)))
        {
            return Strike(s, plan, threats, previous, vanilla, others, foe, anchor, now);
        }
        List<Slot> candidates = colonists.Where(p => Capable(p) && Free(p)).Select(p => new Slot { Pawn = p, Fighter = Readiness.Of(p, foe.Range) })
            .OrderByDescending(x => Math.Sqrt(x.Fighter.Best * x.Fighter.Hp)).ThenBy(x => x.Pawn.thingIDNumber).ToList();
        Arm(map, candidates, foe, plan.Eta);
        candidates = candidates.OrderByDescending(x => Math.Sqrt(x.Fighter.Best * x.Fighter.Hp)).ThenBy(x => x.Pawn.thingIDNumber).ToList();
        float reach = candidates.Count == 0 ? ShootTuning.MeleeRange : candidates.Select(x => x.Fighter.Reach).OrderBy(r => r).ElementAt(candidates.Count / 2);
        plan.Cells = previous?.Cells != null && previous.Lead.IsValid && previous.Lead.InHorDistOf(lead.Cell, w.ReplanCells) ? previous.Cells
            : Positions(s, approach, anchor, Math.Max(reach, w.PositionSpreadCells));
        plan.Lead = plan.Cells == previous?.Cells ? previous.Lead : lead.Cell;
        if (plan.Cells.Count == 0)
        {
            plan.Why = "no_position";
            return plan;
        }
        var claimed = new HashSet<IntVec3>();
        List<Room> rooms = Rooms(map);
        var shelters = new Dictionary<Pawn, IntVec3>();
        foreach (Pawn pawn in colonists.Where(p => Free(p) && Exposed(p, samples, anchor)))
        {
            IntVec3 cell = ShelterCell(map, pawn, lead.Cell, claimed, rooms);
            if (cell.IsValid)
            {
                shelters[pawn] = cell;
                claimed.Add(cell);
            }
        }
        List<Slot> side = null;
        float loss = float.PositiveInfinity;
        float odds = 0f;
        for (int k = 0; k <= Math.Min(candidates.Count, plan.Cells.Count); k++)
        {
            List<Slot> trial = Assign(candidates.Take(k), plan.Cells, plan.Eta);
            float e = Expected(trial, Remaining(colonists, trial, shelters, samples, anchor), foe, out float o);
            if (e < loss - 1e-4f)
            {
                (side, loss, odds) = (trial, e, o);
            }
        }
        if (side == null)
        {
            plan.Why = "no_side";
            return plan;
        }
        List<bool> rest = Remaining(colonists, side, shelters, samples, anchor);
        GearUp(map, side, rest, foe, plan.Eta, ref loss, ref odds);
        int sheltered = shelters.Keys.Count(p => side.All(x => x.Pawn != p));
        float hours = plan.Eta * GenTicks.TicksPerRealSecond / GenDate.TicksPerHour + w.HoldHours;
        float cost = w.LossPerPawnHour * hours * (side.Count + sheltered);
        float floor = previous?.Acts == true ? -w.MinValue : w.MinValue;
        plan.Why = string.Format(CultureInfo.InvariantCulture, "fighters {0} of {1}, sheltered {2}, loss {3:0.00} at odds {4:0.00}, cost {5:0.00}, cells {6}, best cover {7:0.00}, foe dps {8:0.0} hp {9:0} range {10:0.0}",
            side.Count, candidates.Count, sheltered, loss, odds, cost, plan.Cells.Count, plan.Cells[0].cover, foe.Dps, foe.Hp, foe.Range);
        if (plan.LossIgnore - loss - cost < floor)
        {
            return plan;
        }
        plan.LossPlan = loss;
        plan.Odds = odds;
        foreach (Slot slot in side)
        {
            plan.Pawns[slot.Pawn.thingIDNumber] = new ThreatAssignment { Pawn = slot.Pawn, Role = Fight, Cell = slot.Cell, Weapon = slot.Weapon, Armour = slot.Armour };
        }
        foreach ((Pawn pawn, IntVec3 cell) in shelters.Where(p => !plan.Pawns.ContainsKey(p.Key.thingIDNumber)))
        {
            plan.Pawns[pawn.thingIDNumber] = new ThreatAssignment { Pawn = pawn, Role = Shelter, Cell = cell };
        }
        (IntVec3 cell, float cover, IntVec3 kill) best = side.Count > 0 ? plan.Cells.First(c => c.cell == side[0].Cell) : plan.Cells[0];
        plan.Room = best.cell.GetRoom(map);
        bool inside = side.Count > 0 && plan.Room != null && !plan.Room.PsychologicallyOutdoors && plan.Room.ProperRoom;
        if (!inside)
        {
            plan.Room = null;
        }
        plan.Option = side.Count == 0 ? Shelter : inside ? Hold : Muster;
        plan.Where = side.Count == 0 ? "Minds_ThreatShelterAll".Translate(sheltered).Resolve() : Where(map, anchor, best.cell, best.kill, plan.Room);
        return plan;
    }

    private static ThreatPlan Strike(ThreatResponseComponent s, ThreatPlan plan, List<KnownThreat> threats, ThreatPlan previous, List<Slot> vanilla, List<bool> others, Foe foe, IntVec3 anchor, int now)
    {
        Map map = s.map;
        ThreatWeights w = PlannerWeights.Threat;
        s.Open.TryGetValue(plan.Group, out ThreatRecord record);
        if (record != null && record.FirstCount < 0)
        {
            (record.FirstCount, record.FirstTick) = (threats.Count, now);
        }
        float days = record == null ? 0f : (now - record.FirstTick) / (float)GenDate.TicksPerDay;
        float growth = record != null && days >= w.GrowthMinDays ? Math.Max(0f, threats.Count - record.FirstCount) / days : 0f;
        float scale = (threats.Count + growth * w.ForecastDays) / threats.Count;
        var later = new Foe(foe.Dps * scale, foe.Hp * scale, foe.Range);
        plan.LossIgnore = plan.LossPlan = previous?.Acts == true ? previous.LossIgnore : Expected(vanilla, others, later, out plan.Odds);
        plan.Why = string.Format(CultureInfo.InvariantCulture, "stationary, growth {0:0.00} a day, x{1:0.00} in {2} days", growth, scale, w.ForecastDays);
        if (!Striking || plan.LossIgnore < w.IgnoreLoss)
        {
            return plan;
        }
        List<Pawn> colonists = Colonists(map);
        float reachTime = w.HoldHours * GenDate.TicksPerHour / (float)GenTicks.TicksPerRealSecond;
        List<Slot> candidates = colonists.Where(p => Capable(p) && Free(p)).Select(p => new Slot { Pawn = p, Fighter = Readiness.Of(p, foe.Range) }).ToList();
        Arm(map, candidates, foe, reachTime);
        candidates = candidates.OrderByDescending(x => Math.Sqrt(x.Fighter.Best * x.Fighter.Hp)).ThenBy(x => x.Pawn.thingIDNumber).ToList();
        List<IntVec3> approach = Approach(s, threats[0].Cell, anchor);
        float reach = candidates.Count == 0 ? ShootTuning.MeleeRange : candidates.Select(x => x.Fighter.Reach).OrderBy(r => r).ElementAt(candidates.Count / 2);
        IntVec3 rally = approach[Math.Min(approach.Count - 1, Math.Max(0, (int)reach - 2))];
        List<IntVec3> cells = GenRadial.RadialCellsAround(rally, w.PositionSpreadCells, true).Where(c => c.InBounds(map) && c.Standable(map)).Take(candidates.Count).ToList();
        List<Slot> side = null;
        float loss = float.PositiveInfinity, odds = 0f;
        for (int k = 1; k <= Math.Min(candidates.Count, cells.Count); k++)
        {
            List<Slot> trial = candidates.Take(k).Select((x, i) => new Slot { Pawn = x.Pawn, Fighter = x.Fighter, Weapon = x.Weapon, Cell = cells[i] }).ToList();
            float e = Expected(trial, colonists.Where(p => trial.All(x => x.Pawn != p)).Select(_ => false).ToList(), foe, out float o) + w.LossPerPawnHour * w.HoldHours * k;
            if (e < loss - 1e-4f)
            {
                (side, loss, odds) = (trial, e, o);
            }
        }
        float floor = previous?.Acts == true ? -w.MinValue : w.MinValue;
        plan.Why += string.Format(CultureInfo.InvariantCulture, "; strike {0} at odds {1:0.00} loses {2:0.00} against {3:0.00} later", side?.Count ?? 0, odds, loss, plan.LossIgnore);
        if (side == null || plan.LossIgnore - loss < floor)
        {
            return plan;
        }
        plan.LossPlan = loss;
        plan.Odds = odds;
        plan.Option = StrikeOption;
        foreach (Slot slot in side)
        {
            plan.Pawns[slot.Pawn.thingIDNumber] = new ThreatAssignment { Pawn = slot.Pawn, Role = Fight, Cell = slot.Cell, Weapon = slot.Weapon };
        }
        plan.Where = "Minds_ThreatStrike".Translate(plan.Label, Direction(anchor, threats[0].Cell)).Resolve();
        return plan;
    }

    private static List<Slot> Assign(IEnumerable<Slot> fighters, List<(IntVec3 cell, float cover, IntVec3 kill)> cells, float eta)
    {
        var result = new List<Slot>();
        int i = 0;
        foreach (Slot x in fighters)
        {
            (IntVec3 cell, float cover, _) = cells[i++];
            float travel = x.Weapon == null ? x.Pawn.Position.DistanceTo(cell) : x.Pawn.Position.DistanceTo(x.Weapon.Position) + x.Weapon.Position.DistanceTo(cell);
            result.Add(new Slot { Pawn = x.Pawn, Fighter = x.Fighter, Weapon = x.Weapon, Cell = cell, Cover = cover, Late = Math.Max(0f, travel / x.Fighter.Speed - eta) });
        }
        return result;
    }

    private static List<bool> Remaining(List<Pawn> colonists, List<Slot> side, Dictionary<Pawn, IntVec3> shelters, List<IntVec3> samples, IntVec3 anchor) =>
        colonists.Where(p => side.All(x => x.Pawn != p)).Select(p => !shelters.ContainsKey(p) && Exposed(p, samples, anchor)).ToList();

    private static float Expected(List<Slot> side, List<bool> others, Foe foe, out float odds)
    {
        bool ranged = foe.Range > ShootTuning.MeleeRange;
        var armoured = side.Select(x => ranged ? x.Fighter with { Hp = x.Fighter.Hp / Math.Max(0.05f, 1f - x.Cover) } : x.Fighter).ToList();
        float life = foe.Dps > 0f ? armoured.Sum(f => f.Hp) / foe.Dps : float.PositiveInfinity;
        var shares = side.Select(x => float.IsInfinity(life) || life <= 0f ? 1f : Mathf.Clamp01(1f - x.Late / life)).ToList();
        var engaged = armoured.Select((f, i) => f with { Dps = f.Dps * shares[i], Melee = f.Melee * shares[i] }).ToList();
        odds = Readiness.Score(engaged, foe.Dps, foe.Hp, foe.Range).readiness;
        (float loss, float wipe) = Band(odds);
        float total = 0f;
        for (int i = 0; i < side.Count; i++)
        {
            bool fights = shares[i] > 0f && (engaged[i].Dps > 0f || !ranged && engaged[i].Melee > 0f);
            total += fights || side[i].Exposed ? loss : wipe;
        }
        return total + others.Sum(exposed => exposed ? loss : wipe);
    }

    private static (float loss, float wipe) Band(float odds)
    {
        double[][] bands = Calming.Outcomes?.Revenge;
        if (bands == null || bands.Length == 0)
        {
            return (Readiness.Loss(odds), odds <= 1f ? 1f : 0f);
        }
        double Centre(int i) => i == 0 ? bands[0][0] / 2 : i == bands.Length - 1 ? bands[i - 1][0] * 1.5 : (bands[i - 1][0] + bands[i][0]) / 2;
        if (odds <= Centre(0))
        {
            return ((float)bands[0][1], (float)bands[0][2]);
        }
        for (int i = 1; i < bands.Length; i++)
        {
            double hi = Centre(i);
            if (odds > hi && i < bands.Length - 1)
            {
                continue;
            }
            double lo = Centre(i - 1);
            float t = (float)Math.Clamp((odds - lo) / Math.Max(1e-6, hi - lo), 0, 1);
            return ((float)(bands[i - 1][1] + t * (bands[i][1] - bands[i - 1][1])), (float)(bands[i - 1][2] + t * (bands[i][2] - bands[i - 1][2])));
        }
        return ((float)bands[^1][1], (float)bands[^1][2]);
    }

    private static void Arm(Map map, List<Slot> candidates, Foe foe, float eta)
    {
        var claimed = new HashSet<Thing>();
        List<Thing> weapons = map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon).Where(t => t.Spawned && Readiness.Candidate(t.def)).ToList();
        foreach (Slot slot in candidates)
        {
            Pawn pawn = slot.Pawn;
            Fighter start = slot.Fighter;
            float best = Alone(start, foe);
            float range = eta * start.Speed;
            foreach (Thing weapon in weapons.Where(t => !claimed.Contains(t) && t.Position.InHorDistOf(pawn.Position, range) && !t.IsForbidden(pawn) && EquipmentUtility.CanEquip(t, pawn))
                .OrderBy(t => t.Position.DistanceToSquared(pawn.Position)).Take(8).ToList())
            {
                (float dps, float reach, float melee) = Readiness.Offence(pawn, weapon.def, weapon.Stuff, weapon, foe.Range);
                Fighter armed = start with { Dps = dps, Range = reach, Melee = melee };
                float power = Alone(armed, foe);
                if (power > best + 1e-4f && pawn.CanReserveAndReach(weapon, PathEndMode.ClosestTouch, Danger.Deadly))
                {
                    (best, slot.Weapon, slot.Fighter) = (power, weapon, armed);
                }
            }
            if (slot.Weapon != null)
            {
                claimed.Add(slot.Weapon);
            }
        }
    }

    private static float Alone(Fighter fighter, Foe foe) => Readiness.Score(new[] { fighter }, foe.Dps, foe.Hp, foe.Range).capacity;

    private static void GearUp(Map map, List<Slot> side, List<bool> rest, Foe foe, float eta, ref float loss, ref float odds)
    {
        var claimed = new HashSet<Thing>(side.Where(x => x.Weapon != null).Select(x => x.Weapon));
        List<Thing> armour = map.listerThings.ThingsInGroup(ThingRequestGroup.Apparel).Where(t => t.Spawned && Readiness.Armour(t.def)).ToList();
        foreach (Slot slot in side)
        {
            Pawn pawn = slot.Pawn;
            float speed = slot.Fighter.Speed;
            IntVec3 from = slot.Weapon?.Position ?? pawn.Position;
            float spent = slot.Weapon == null ? 0f : pawn.Position.DistanceTo(from) / speed;
            if (pawn.apparel == null)
            {
                continue;
            }
            Fighter armed = slot.Fighter;
            foreach (Thing wear in armour.Where(t => !claimed.Contains(t) && !t.IsForbidden(pawn) && t.def.apparel.PawnCanWear(pawn) && ApparelUtility.HasPartsToWear(pawn, t.def)
                && pawn.outfits?.CurrentApparelPolicy?.filter.Allows(t) != false).OrderBy(t => t.Position.DistanceToSquared(from)).Take(6))
            {
                List<Apparel> off = ObjectiveModel.Conflicts(pawn, wear.def).ToList();
                if (off.Any(a => pawn.outfits?.forcedHandler.IsForced(a) == true))
                {
                    continue;
                }
                float time = spent + (from.DistanceTo(wear.Position) + wear.Position.DistanceTo(slot.Cell)) / speed + wear.GetStatValue(StatDefOf.EquipDelay) + off.Sum(a => a.GetStatValue(StatDefOf.EquipDelay));
                if (time > eta)
                {
                    continue;
                }
                float hp = Readiness.Hp(pawn, pawn.apparel.WornApparel.Where(a => !off.Contains(a)).Select(a => (a.def, a.Stuff, (Thing)a)).Append((wear.def, wear.Stuff, wear)));
                if (pawn.CanReserveAndReach(wear, PathEndMode.ClosestTouch, Danger.Deadly) && Better(slot, armed with { Hp = hp }, side, rest, foe, ref loss, ref odds))
                {
                    slot.Armour = wear;
                }
            }
            if (slot.Armour != null)
            {
                claimed.Add(slot.Armour);
            }
        }
    }

    private static bool Better(Slot slot, Fighter trial, List<Slot> side, List<bool> rest, Foe foe, ref float loss, ref float odds)
    {
        Fighter kept = slot.Fighter;
        slot.Fighter = trial;
        float e = Expected(side, rest, foe, out float o);
        if (e < loss - 1e-4f)
        {
            loss = e;
            odds = o;
            return true;
        }
        slot.Fighter = kept;
        return false;
    }

    private static List<(IntVec3 cell, float cover, IntVec3 kill)> Positions(ThreatResponseComponent s, List<IntVec3> approach, IntVec3 anchor, float reach)
    {
        Map map = s.map;
        ThreatWeights w = PlannerWeights.Threat;
        CellIndices indices = map.cellIndices;
        float radius = w.PositionRadiusCells;
        List<IntVec3> samples = approach.Where((c, i) => i % 2 == 0 && c.InHorDistOf(anchor, radius + reach)).ToList();
        if (samples.Count == 0)
        {
            samples.Add(approach.Count > 0 ? approach[^1] : anchor);
        }
        var path = approach.Select(c => indices.CellToIndex(c)).ToHashSet();
        var found = new List<(IntVec3 cell, float cover, IntVec3 kill)>();
        int count = GenRadial.NumCellsInRadius(Math.Min(radius, GenRadial.MaxRadialPatternRadius - 1f));
        foreach (bool covered in new[] { true, false })
        {
            for (int i = 0; i < count; i++)
            {
                IntVec3 c = anchor + GenRadial.RadialPattern[i];
                if (!c.InBounds(map) || !c.Standable(map) || c.Fogged(map) || path.Contains(indices.CellToIndex(c)) || !float.IsFinite(s.BaseDist[indices.CellToIndex(c)]))
                {
                    continue;
                }
                if (covered && !GenAdj.AdjacentCells.Any(o => (c + o).InBounds(map) && map.coverGrid[c + o] != null))
                {
                    continue;
                }
                IntVec3 kill = samples.FirstOrDefault(p => c.InHorDistOf(p, reach) && GenSight.LineOfSight(c, p, map, skipFirstCell: true), IntVec3.Invalid);
                if (kill.IsValid)
                {
                    found.Add((c, CoverUtility.CalculateOverallBlockChance(c, kill, map), kill));
                }
            }
            if (found.Count > 0)
            {
                break;
            }
        }
        if (found.Count == 0)
        {
            return found;
        }
        (IntVec3 cell, float cover, IntVec3 kill) best = found.OrderByDescending(f => f.cover).ThenBy(f => s.BaseDist[indices.CellToIndex(f.cell)]).First();
        return found.Where(f => f.cell.InHorDistOf(best.cell, w.PositionSpreadCells)).OrderByDescending(f => f.cover).ThenBy(f => f.cell.DistanceToSquared(best.cell)).ToList();
    }

    private static string Where(Map map, IntVec3 anchor, IntVec3 cell, IntVec3 kill, Room room)
    {
        if (room != null)
        {
            return "Minds_ThreatHoldInside".Translate(room.Role?.label ?? "Minds_ThreatRoom".Translate().Resolve()).Resolve();
        }
        string direction = Direction(anchor, cell);
        Thing cover = CoverUtility.CalculateCoverGiverSet(cell, kill, map).OrderByDescending(c => c.BlockChance).Select(c => c.Thing).FirstOrDefault();
        return cover != null ? "Minds_ThreatBehind".Translate(direction, cover.def.label).Resolve() : "Minds_ThreatAt".Translate(direction).Resolve();
    }

    private static string Direction(IntVec3 anchor, IntVec3 cell)
    {
        IntVec3 d = cell - anchor;
        if (d.LengthHorizontalSquared < 9)
        {
            return "Minds_DirCentre".Translate().Resolve();
        }
        string[] names = { "E", "NE", "N", "NW", "W", "SW", "S", "SE" };
        int sector = (int)Math.Round(Math.Atan2(d.z, d.x) / (Math.PI / 4)) & 7;
        return ("Minds_Dir" + names[sector]).Translate().Resolve();
    }

    private static ThreatPlan PlanPredator(ThreatResponseComponent s, KnownThreat t, ThreatPlan previous, int now)
    {
        ThreatWeights w = PlannerWeights.Threat;
        var plan = new ThreatPlan { Group = t.Group, Kind = Predator, Tick = now, Threats = 1, Eta = t.Eta, Label = t.Pawn.LabelShort, Attack = t.Attack, Lead = t.Cell, Target = t.Pawn };
        Pawn prey = t.Prey;
        if (prey == null || t.Attack <= 0f || !prey.Spawned || prey.Downed)
        {
            return plan;
        }
        Map map = s.map;
        List<Pawn> colonists = Colonists(map);
        Fighter beast = Readiness.Of(t.Pawn, ShootTuning.MeleeRange);
        plan.Odds = Readiness.Score(new[] { Readiness.Of(prey, PlannerWeights.Crisis.ReadinessRangeCells) }, beast.Melee, beast.Hp, ShootTuning.MeleeRange).readiness;
        plan.LossIgnore = plan.LossPlan = t.Attack * FoodSecurity.FightLoss(colonists, t.Pawn);
        if (plan.LossIgnore < w.IgnoreLoss || map.designationManager.DesignationOn(t.Pawn, DesignationDefOf.Hunt) != null)
        {
            return plan;
        }
        float huntLoss = FoodSecurity.HuntRisk(colonists, map)?.Invoke(t.Pawn) ?? float.PositiveInfinity;
        float hunt = huntLoss + w.LossPerPawnHour * w.HoldHours;
        IntVec3 cell = !Free(prey) || Indoors(prey) ? IntVec3.Invalid
            : previous?.Pawns.TryGetValue(prey.thingIDNumber, out ThreatAssignment kept) == true ? kept.Cell : ShelterCell(map, prey, t.Cell, new HashSet<IntVec3>(), Rooms(map));
        float shelter = cell.IsValid ? w.LossPerPawnHour * w.PredatorHorizonHours : float.PositiveInfinity;
        float floor = previous?.Acts == true ? -w.MinValue : w.MinValue;
        if (plan.LossIgnore - Math.Min(hunt, shelter) < floor)
        {
            return plan;
        }
        if (hunt < shelter)
        {
            plan.LossPlan = huntLoss;
            plan.Option = Hunt;
            plan.Where = "Minds_ThreatHuntPredator".Translate(t.Pawn.LabelShort, prey.LabelShort).Resolve();
            return plan;
        }
        plan.LossPlan = 0f;
        plan.Option = Shelter;
        plan.Pawns[prey.thingIDNumber] = new ThreatAssignment { Pawn = prey, Role = Shelter, Cell = cell };
        plan.Where = "Minds_ThreatShelterPrey".Translate(prey.LabelShort, t.Pawn.LabelShort).Resolve();
        return plan;
    }

    private static List<Room> Rooms(Map map) => map.regionGrid.AllRooms.Where(r => !r.PsychologicallyOutdoors && r.ProperRoom && !r.IsPrisonCell && !r.IsDoorway && !r.IsHuge).ToList();

    private static IntVec3 ShelterCell(Map map, Pawn pawn, IntVec3 threat, HashSet<IntVec3> claimed, List<Room> rooms)
    {
        IntVec3 best = IntVec3.Invalid;
        float score = float.NegativeInfinity;
        foreach (Room room in rooms)
        {
            IntVec3 cell = room.Cells.Take(256).Where(c => c.Standable(map) && !claimed.Contains(c)).OrderByDescending(c => c.DistanceToSquared(threat)).FirstOrDefault(IntVec3.Invalid);
            if (!cell.IsValid)
            {
                continue;
            }
            float value = cell.DistanceTo(threat) - pawn.Position.DistanceTo(cell);
            if (value > score && pawn.CanReach(cell, PathEndMode.OnCell, Danger.Deadly))
            {
                (best, score) = (cell, value);
            }
        }
        return best;
    }

    private static void Adopt(ThreatResponseComponent s, ThreatPlan plan, int now)
    {
        s.Plan = plan;
        if (plan == null || !s.Open.TryGetValue(plan.Group, out ThreatRecord record))
        {
            return;
        }
        record.Attack = Math.Max(record.Attack, plan.Attack);
        record.Why = plan.Why ?? record.Why;
        if (record.Planned >= 0)
        {
            return;
        }
        record.LossIgnore = plan.LossIgnore;
        record.LossPlan = plan.LossPlan;
        record.Odds = plan.Odds;
        if (!plan.Acts)
        {
            return;
        }
        record.Planned = now;
        record.Option = plan.Option;
        record.Reason = Reason(plan);
        if (!Acting)
        {
            return;
        }
        ColonyMindComponent state = ColonyMindComponent.For(s.map);
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(s.map);
        state?.Dirty(ViewDirty.World | ViewDirty.People);
        Deliberation.Wake(Authority.Leader(colonists, Authority.Speaker(colonists, state?.speakerId ?? -1))?.Pawn, now, urgent: true);
    }

    private static void Dispatch(ThreatResponseComponent s, int now)
    {
        ThreatPlan plan = s.Plan;
        var keep = new HashSet<int>();
        if (plan?.Option == Hunt && plan.Target is { Spawned: true } target && s.map.designationManager.DesignationOn(target, DesignationDefOf.Hunt) == null)
        {
            s.map.designationManager.AddDesignation(new Designation(target, DesignationDefOf.Hunt));
            if (s.Open.TryGetValue(plan.Group, out ThreatRecord record) && record.Acted < 0)
            {
                record.Acted = now;
                record.FirstAction = Hunt + ":designation";
            }
        }
        if (plan?.Acts == true)
        {
            foreach (ThreatAssignment a in plan.Pawns.Values)
            {
                Pawn pawn = a.Pawn;
                keep.Add(pawn.thingIDNumber);
                bool ours = Ours(s, pawn);
                if (PostureSeam.HandOver(pawn, ours) || !Free(pawn) || ours && Running(pawn, a))
                {
                    continue;
                }
                Job job = Next(a, pawn);
                pawn.jobs.StartJob(job, JobCondition.InterruptForced, tag: JobTag.Misc);
                Issue(s, plan, pawn, job, now);
            }
        }
        Release(s, keep);
        Doors(s, plan);
    }

    private static void Issue(ThreatResponseComponent s, ThreatPlan plan, Pawn pawn, Job job, int now)
    {
        s.Issued[pawn.thingIDNumber] = (pawn, job);
        if (s.Open.TryGetValue(plan.Group, out ThreatRecord record) && record.Acted < 0)
        {
            record.Acted = now;
            record.FirstAction = plan.Pawns[pawn.thingIDNumber].Role + ":" + job.def.defName;
        }
    }

    private static bool Ours(ThreatResponseComponent s, Pawn pawn) => s.Issued.TryGetValue(pawn.thingIDNumber, out (Pawn pawn, Job job) issued) && pawn.CurJob == issued.job;

    private static bool Running(Pawn pawn, ThreatAssignment a)
    {
        Job job = pawn.CurJob;
        if (a.Weapon != null && pawn.equipment?.Primary != a.Weapon)
        {
            return job.def == JobDefOf.Equip && job.targetA.Thing == a.Weapon;
        }
        if (a.Armour != null && pawn.apparel?.Contains(a.Armour) != true)
        {
            return job.def == JobDefOf.Wear && job.targetA.Thing == a.Armour;
        }
        return pawn.Position == a.Cell ? job.def == (a.Role == Fight ? JobDefOf.Wait_Combat : JobDefOf.Wait) : job.def == JobDefOf.Goto && job.targetA.Cell == a.Cell;
    }

    private static Job Next(ThreatAssignment a, Pawn pawn)
    {
        if (a.Weapon != null && (pawn.equipment?.Primary == a.Weapon || !a.Weapon.Spawned || a.Weapon.IsForbidden(pawn) || !pawn.CanReserveAndReach(a.Weapon, PathEndMode.ClosestTouch, Danger.Deadly)))
        {
            a.Weapon = null;
        }
        if (a.Weapon != null)
        {
            return JobMaker.MakeJob(JobDefOf.Equip, a.Weapon);
        }
        if (a.Armour != null && (pawn.apparel == null || pawn.apparel.Contains(a.Armour) || !a.Armour.Spawned || a.Armour.IsForbidden(pawn) || !pawn.CanReserveAndReach(a.Armour, PathEndMode.ClosestTouch, Danger.Deadly)))
        {
            a.Armour = null;
        }
        if (a.Armour != null)
        {
            return JobMaker.MakeJob(JobDefOf.Wear, a.Armour);
        }
        Job job;
        if (pawn.Position != a.Cell && pawn.CanReach(a.Cell, PathEndMode.OnCell, Danger.Deadly))
        {
            job = JobMaker.MakeJob(JobDefOf.Goto, a.Cell);
            job.locomotionUrgency = LocomotionUrgency.Sprint;
        }
        else
        {
            job = JobMaker.MakeJob(a.Role == Fight ? JobDefOf.Wait_Combat : JobDefOf.Wait);
        }
        job.expiryInterval = PlannerWeights.Threat.RecheckTicks;
        job.checkOverrideOnExpire = true;
        return job;
    }

    internal static Job Respond(Pawn pawn)
    {
        if (!Acting || pawn.Map == null || !PlannerWeights.Ready)
        {
            return null;
        }
        ThreatResponseComponent s = For(pawn.Map);
        if (s?.Plan is not { Acts: true } plan || !plan.Pawns.TryGetValue(pawn.thingIDNumber, out ThreatAssignment a) || !Free(pawn))
        {
            return null;
        }
        Job job = Next(a, pawn);
        Issue(s, plan, pawn, job, Find.TickManager.TicksGame);
        return job;
    }

    private static void Release(ThreatResponseComponent s, HashSet<int> keep)
    {
        foreach ((int id, (Pawn pawn, Job job)) in s.Issued.ToList())
        {
            if (keep?.Contains(id) == true)
            {
                continue;
            }
            s.Issued.Remove(id);
            if (pawn.Spawned && pawn.CurJob == job)
            {
                pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
            }
        }
    }

    private static void Doors(ThreatResponseComponent s, ThreatPlan plan)
    {
        var wanted = new HashSet<Building_Door>();
        if (Acting && plan?.Option == Hold && plan.Room != null)
        {
            foreach (Building_Door door in plan.Room.ContainedAndAdjacentThings.OfType<Building_Door>().Where(d => d.Faction == Faction.OfPlayer && (d.HoldOpen || s.Doors.Contains(d))))
            {
                wanted.Add(door);
            }
        }
        foreach (Building_Door door in s.Doors.Where(d => !wanted.Contains(d)).ToList())
        {
            if (!door.Destroyed)
            {
                holdOpen(door) = true;
            }
            s.Doors.Remove(door);
        }
        foreach (Building_Door door in wanted.Where(d => s.Doors.Add(d)))
        {
            holdOpen(door) = false;
        }
    }

    internal static bool Holds(Pawn pawn) => Acting && pawn?.Map != null && For(pawn.Map)?.Plan is { Acts: true } plan && plan.Pawns.ContainsKey(pawn.thingIDNumber);

    internal static float Risk(Map map)
    {
        if (!Acting || For(map)?.Plan is not { Acts: true } plan)
        {
            return 0f;
        }
        if (!float.IsFinite(plan.LossPlan) && Gym.GymBoot.Active)
        {
            Log.WarningOnce($"{MindsMod.Tag} threat plan {plan.Group} {plan.Option} has a non-finite loss: {plan.Why}", 0x7e5a03);
        }
        return float.IsFinite(plan.LossPlan) ? Math.Max(1e-4f, plan.LossPlan) : 1e-4f;
    }

    internal static string Decide(Map map, int now) => Acting && For(map)?.Plan is { Acts: true } plan ? plan.Where : null;

    internal static string Reason(Map map) => Acting && For(map)?.Plan is { Acts: true } plan ? Reason(plan) : null;

    private static string Reason(ThreatPlan plan)
    {
        string odds = plan.Odds.ToString("0.0", CultureInfo.InvariantCulture);
        if (plan.Kind == Predator)
        {
            return "Minds_ThreatReasonPredator".Translate(plan.Label, plan.Attack.ToStringPercent(), PlannerWeights.Threat.PredatorHorizonHours, odds).Resolve();
        }
        string seconds = Math.Round(plan.Eta).ToString(CultureInfo.InvariantCulture);
        return "Minds_ThreatReasonRaid".Translate(plan.Label, seconds, plan.Count(Fight), odds, plan.LossPlan.ToString("0.0", CultureInfo.InvariantCulture),
            plan.LossIgnore.ToString("0.0", CultureInfo.InvariantCulture)).Resolve();
    }

    private static string Label(List<KnownThreat> threats)
    {
        Pawn pawn = threats[0].Pawn;
        string noun = threats.Count == 1 ? pawn.KindLabel : pawn.Faction?.def.pawnsPlural ?? Find.ActiveLanguageWorker.Pluralize(pawn.KindLabel, pawn.gender, threats.Count);
        return threats.Count.ToString(CultureInfo.InvariantCulture) + " " + noun;
    }

    private static Fighter Mean(List<Fighter> fighters) => new(fighters.Average(f => f.Dps), fighters.Average(f => f.Range), fighters.Average(f => f.Melee),
        fighters.Average(f => f.Hp), fighters.Average(f => f.Speed));

    private static List<Pawn> Colonists(Map map) => ColonyNeeds.ColonistsOf(map).Where(p => p.Spawned && !p.Downed).ToList();

    private static bool Indoors(Pawn pawn) => pawn.GetRoom() is { PsychologicallyOutdoors: false };

    private static bool Exposed(Pawn pawn, List<IntVec3> samples, IntVec3 anchor) => !Indoors(pawn)
        && (pawn.Position.InHorDistOf(anchor, PlannerWeights.Threat.PositionRadiusCells) || samples.Any(c => c.InHorDistOf(pawn.Position, PostureObservation.ThreatRadius)));

    private static bool Capable(Pawn pawn) => Authority.Able(pawn) && pawn.equipment != null && !pawn.WorkTagIsDisabled(WorkTags.Violent)
        && pawn.health.capacities.CapableOf(PawnCapacityDefOf.Moving) && !HealthAIUtility.ShouldSeekMedicalRest(pawn);

    private static bool Free(Pawn pawn) => Authority.Able(pawn) && !pawn.Drafted && pawn.jobs != null && !PawnUtility.PlayerForcedJobNowOrSoon(pawn)
        && pawn.carryTracker?.CarriedThing == null && pawn.CurJobDef != JobDefOf.Rescue && pawn.CurJobDef != JobDefOf.TendPatient
        && pawn.CurJobDef != JobDefOf.FeedPatient && !PrisonPlan.Arresting(pawn);

    internal static Dictionary<string, object> Report(Map map, bool finish)
    {
        ThreatResponseComponent s = For(map) ?? throw new InvalidOperationException("no threat response on the map");
        int now = Find.TickManager.TicksGame;
        if (finish)
        {
            foreach (ThreatRecord record in s.Open.Values.ToList())
            {
                Close(s, record, now, "open");
            }
        }
        ThreatPlan plan = s.Plan;
        var result = new Dictionary<string, object>
        {
            ["acting"] = Acting,
            ["sight_range"] = SightRange,
            ["known"] = s.Known.Values.Select(t => new Dictionary<string, object>
            {
                ["id"] = t.Pawn.thingIDNumber, ["kind"] = t.Kind, ["group"] = t.Group, ["source"] = t.Source, ["known"] = t.Known, ["seen"] = t.Seen,
                ["cell"] = new[] { t.Cell.x, t.Cell.z }, ["cells"] = float.IsFinite(t.Cells) ? Math.Round(t.Cells, 1) : -1, ["eta"] = float.IsFinite(t.Eta) ? Math.Round(t.Eta, 1) : -1,
                ["attack"] = Math.Round(t.Attack, 3), ["prey"] = t.Prey?.thingIDNumber ?? -1,
            }).ToList(),
            ["plan"] = plan == null ? null : new Dictionary<string, object>
            {
                ["group"] = plan.Group, ["kind"] = plan.Kind, ["option"] = plan.Option, ["where"] = plan.Where, ["why"] = plan.Why, ["eta"] = float.IsFinite(plan.Eta) ? Math.Round(plan.Eta, 1) : -1,
                ["loss_ignore"] = Math.Round(plan.LossIgnore, 4), ["loss_plan"] = Math.Round(plan.LossPlan, 4), ["odds"] = Math.Round(plan.Odds, 3),
                ["pawns"] = plan.Pawns.Values.Select(a => new Dictionary<string, object>
                {
                    ["id"] = a.Pawn.thingIDNumber, ["role"] = a.Role, ["cell"] = new[] { a.Cell.x, a.Cell.z }, ["weapon"] = a.Weapon?.def.defName, ["armour"] = a.Armour?.def.defName,
                }).ToList(),
            },
            ["records"] = s.Closed.ToList(),
            ["sleepers"] = s.Sleepers.Values.Select(x => new Dictionary<string, object>
            {
                ["id"] = x.Thing.thingIDNumber, ["def"] = x.Thing.def.defName, ["cell"] = new[] { x.Thing.Position.x, x.Thing.Position.z }, ["radius"] = x.Radius, ["known"] = x.Known,
            }).ToList(),
            ["zone_cells"] = s.ZoneCells,
            ["outlook"] = Math.Round(s.Outlook, 4),
            ["open"] = s.Open.Count,
            ["dropped"] = s.Dropped,
        };
        if (finish)
        {
            s.Closed.Clear();
            s.Dropped = 0;
        }
        return result;
    }
}

[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.ReceiveLetter), typeof(Letter), typeof(string), typeof(int), typeof(bool))]
internal static class ThreatLetterPatch
{
    private static void Postfix(Letter let)
    {
        try
        {
            ThreatResponse.Letter(let);
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} threat letter failed: {e}", 0x7e5a02);
        }
    }
}
