using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using WaylithMinds.Minds;

namespace WaylithMinds.Colony.Tactics;

internal sealed class Watcher
{
    internal Thing Thing;
    internal int Side;
    internal IntVec3 Cell;
    internal int Radius;
    internal float Range;
    internal float[] Dps;
}

public class TacticalField : MapComponent
{
    internal const int Colony = 0;
    internal const int Hostile = 1;

    private readonly FieldLayer[] layers = new FieldLayer[2];
    private readonly List<Watcher> watchers = new();
    private readonly SliceBudget castBudget = new();
    private readonly SliceBudget staticBudget = new();
    private readonly List<int> doors = new();
    private readonly Dictionary<Pawn, (Thing weapon, int radius, int tick, Watcher watcher)> offence = new();
    private Shadowcast caster;
    private byte[] opaque;
    private float[] cover;
    private byte[] neighbours;
    private byte[] nextOpaque;
    private float[] nextCover;
    private byte[] nextNeighbours;
    private float[] nextStep;
    private readonly List<int> nextDoors = new();
    private ApproachField building;
    private int phase;
    private int row;
    private int staticStart = -1;
    private int lastStatic = int.MinValue / 2;
    private bool dirty = true;
    private int next;
    private int cycleStart = int.MinValue / 2;
    private int width;
    private int height;

    internal ApproachField Approach { get; private set; }
    internal IntVec3 Anchor { get; private set; } = IntVec3.Invalid;
    internal int StaticBuilds { get; private set; }
    internal int Casts { get; private set; }
    internal bool Ready => opaque != null;
    internal int HostileWatchers { get; private set; }
    internal PreparedPositions Posts { get; } = new();

    public TacticalField(Map map) : base(map)
    {
    }

    internal static TacticalField For(Map map) => map?.GetComponent<TacticalField>();

    internal FieldLayer Layer(int side) => layers[side];

    internal static void MarkDirty(Map map)
    {
        TacticalField field = For(map);
        if (field != null)
        {
            field.dirty = true;
        }
    }

    public override void MapComponentTick()
    {
        if (!PostureContract.Loaded || MindsMod.RootDir == null)
        {
            return;
        }
        try
        {
            int now = Find.TickManager.TicksGame;
            Allocate();
            StaticTick(now);
            CastTick(now);
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} tactical field failed: {e}", 0x7a3f01);
        }
    }

    private void Allocate()
    {
        if (caster != null && width == map.Size.x && height == map.Size.z)
        {
            return;
        }
        width = map.Size.x;
        height = map.Size.z;
        int n = width * height;
        caster = new Shadowcast(width, height);
        layers[Colony] = new FieldLayer(n);
        layers[Hostile] = new FieldLayer(n);
        nextOpaque = new byte[n];
        nextCover = new float[n];
        nextNeighbours = new byte[n];
        nextStep = new float[n];
        opaque = null;
        dirty = true;
        phase = 0;
    }

    private void StaticTick(int now)
    {
        DefenceContract c = DefenceContract.Get;
        if (phase == 0)
        {
            if (!dirty || opaque != null && now - lastStatic < c.StaticMinIntervalTicks)
            {
                return;
            }
            dirty = false;
            phase = 1;
            row = 0;
            nextDoors.Clear();
            staticStart = now;
        }
        int deadline = staticStart + SliceBudget.Window;
        if (phase == 1)
        {
            staticBudget.Run(height - row, deadline, now, () => { Row(row); row++; return true; });
            if (row < height)
            {
                return;
            }
            for (int z = 0; z < height; z++)
            {
                for (int x = 0; x < width; x++)
                {
                    nextNeighbours[z * width + x] = CoverModel.Neighbours(nextCover, width, height, x, z);
                }
            }
            (opaque, nextOpaque) = (nextOpaque, opaque ?? new byte[width * height]);
            (cover, nextCover) = (nextCover, cover ?? new float[width * height]);
            (neighbours, nextNeighbours) = (nextNeighbours, neighbours ?? new byte[width * height]);
            doors.Clear();
            doors.AddRange(nextDoors);
            Anchor = AnchorCell();
            building = Anchor.IsValid ? new ApproachField(width, height, (float[])nextStep.Clone(), map.cellIndices.CellToIndex(Anchor)) : null;
            phase = building == null ? 0 : 2;
            lastStatic = now;
            StaticBuilds += building == null ? 1 : 0;
            return;
        }
        if (phase == 2)
        {
            staticBudget.Run(width * height, deadline, now, building.FloodStep);
            if (!building.Flooded)
            {
                return;
            }
            phase = 3;
            return;
        }
        building.TraceRoutes(c.RouteStrideCells, c.RouteSlack);
        Approach = building;
        building = null;
        phase = 0;
        StaticBuilds++;
    }

    private void Row(int z)
    {
        PathGrid grid = map.pathing.Normal.pathGrid;
        for (int x = 0; x < width; x++)
        {
            int i = z * width + x;
            Building edifice = map.edificeGrid[i];
            if (edifice is Building_Door && edifice.def.Fillage == FillCategory.Full)
            {
                nextDoors.Add(i);
            }
            nextOpaque[i] = edifice != null && !edifice.CanBeSeenOver() ? (byte)1 : (byte)0;
            Thing thing = map.coverGrid[i];
            nextCover[i] = thing == null ? 0f : thing.def.BaseBlockChance();
            nextStep[i] = grid.WalkableFast(i) ? 1f : float.PositiveInfinity;
        }
    }

    private IntVec3 AnchorCell()
    {
        IntVec3 anchor = BuildPlanner.Anchor(map);
        if (!anchor.IsValid)
        {
            return IntVec3.Invalid;
        }
        int count = GenRadial.NumCellsInRadius(GenRadial.MaxRadialPatternRadius - 1f);
        for (int i = 0; i < count; i++)
        {
            IntVec3 c = anchor + GenRadial.RadialPattern[i];
            if (c.InBounds(map) && float.IsFinite(nextStep[map.cellIndices.CellToIndex(c)]))
            {
                return c;
            }
        }
        return IntVec3.Invalid;
    }

    private void CastTick(int now)
    {
        if (opaque == null)
        {
            return;
        }
        int period = DefenceContract.Get.CycleTicks;
        if (now - cycleStart >= period)
        {
            BeginCycle(now);
        }
        if (next < watchers.Count)
        {
            castBudget.Run(watchers.Count - next, cycleStart + period, now, () => { Cast(watchers[next++]); return true; });
        }
    }

    private void BeginCycle(int now)
    {
        cycleStart = now;
        layers[Colony].NextCycle();
        layers[Hostile].NextCycle();
        watchers.Clear();
        next = 0;
        foreach (int i in doors)
        {
            opaque[i] = map.edificeGrid[i] is Building_Door door && !door.Open ? (byte)1 : (byte)0;
        }
        Gather(now);
    }

    private void Gather(int now)
    {
        Faction player = Faction.OfPlayer;
        if (player == null)
        {
            return;
        }
        DefenceContract c = DefenceContract.Get;
        int cap = Mathf.CeilToInt(PostureContract.DangerRadius + c.RadiusMarginCells);
        IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
        int hostile = 0;
        for (int k = 0; k < pawns.Count; k++)
        {
            hostile += SideOf(pawns[k], player) == Hostile ? 1 : 0;
        }
        HostileWatchers = hostile;
        if (hostile == 0)
        {
            offence.Clear();
            return;
        }
        for (int k = 0; k < pawns.Count; k++)
        {
            Pawn pawn = pawns[k];
            int side = SideOf(pawn, player);
            float sight = side < 0 ? 0f : pawn.health.capacities.GetLevel(PawnCapacityDefOf.Sight);
            if (sight > 0f)
            {
                watchers.Add(PawnWatcher(pawn, side, Mathf.Max(1, Mathf.RoundToInt(cap * Mathf.Min(1f, sight))), c, now));
            }
        }
        watchers.RemoveAll(w => w.Side == Colony && !watchers.Exists(h => h.Side == Hostile && h.Cell.InHorDistOf(w.Thing.Position, w.Radius + h.Radius)));
        foreach (Building_Turret turret in CombatState.For(map).ActiveTurrets(now))
        {
            int side = turret.Faction == player ? Colony : turret.HostileTo(player) ? Hostile : -1;
            if (side >= 0 && turret.AttackVerb != null)
            {
                watchers.Add(TurretWatcher(turret, side, cap, c.DpsBucketCells));
            }
        }
    }

    internal static int SideOf(Pawn pawn, Faction player)
    {
        if (pawn.Dead || pawn.Downed || pawn.IsPrisoner || !pawn.Awake())
        {
            return -1;
        }
        RaceProperties race = pawn.RaceProps;
        if (pawn.HostileTo(player))
        {
            bool fights = race.Humanlike || race.IsMechanoid || race.IsAnomalyEntity || race.Insect;
            return fights && !pawn.ThreatDisabled(null) ? Hostile : -1;
        }
        return race.Humanlike && (pawn.Faction == player || pawn.Faction?.PlayerRelationKind == FactionRelationKind.Ally) ? Colony : -1;
    }

    private Watcher PawnWatcher(Pawn pawn, int side, int radius, DefenceContract c, int now)
    {
        ThingWithComps primary = pawn.equipment?.Primary;
        if (offence.TryGetValue(pawn, out (Thing weapon, int radius, int tick, Watcher watcher) kept) && kept.weapon == primary && kept.radius == radius
            && now - kept.tick < c.DpsRefreshTicks)
        {
            kept.watcher.Side = side;
            kept.watcher.Cell = pawn.Position;
            return kept.watcher;
        }
        Watcher made = Offence(pawn, primary, side, radius, c.DpsBucketCells);
        offence[pawn] = (primary, radius, now, made);
        return made;
    }

    private static Watcher Offence(Pawn pawn, ThingWithComps primary, int side, int radius, float bucket)
    {
        int buckets = Mathf.CeilToInt(radius / bucket) + 1;
        var dps = new float[buckets];
        float range = ShootTuning.MeleeRange;
        for (int b = 0; b < buckets; b++)
        {
            (float ranged, float reach, float melee) = Readiness.Offence(pawn, primary?.def, primary?.Stuff, primary, Mathf.Max(1f, b * bucket));
            if (ranged > 0f)
            {
                range = reach;
            }
            dps[b] = Mathf.Max(ranged, b == 0 ? melee : 0f);
        }
        return new Watcher { Thing = pawn, Side = side, Cell = pawn.Position, Radius = radius, Range = range, Dps = dps };
    }

    private static Watcher TurretWatcher(Building_Turret turret, int side, int cap, float bucket)
    {
        Verb verb = turret.AttackVerb;
        VerbProperties props = verb.verbProps;
        Thing gun = (turret as Building_TurretGun)?.gun;
        float range = props.range;
        int radius = Mathf.Min(cap, Mathf.CeilToInt(range));
        int buckets = Mathf.CeilToInt(radius / bucket) + 1;
        float damage = props.defaultProjectile?.projectile != null ? props.defaultProjectile.projectile.GetDamageAmount(gun) * Mathf.Max(1, props.burstShotCount) : 0f;
        float cycle = Mathf.Max(0.1f, props.warmupTime + props.defaultCooldownTime);
        var dps = new float[buckets];
        for (int b = 0; b < buckets; b++)
        {
            dps[b] = damage / cycle * props.GetHitChanceFactor(gun, Mathf.Max(1f, b * bucket));
        }
        return new Watcher { Thing = turret, Side = side, Cell = turret.Position, Radius = radius, Range = range, Dps = dps };
    }

    private struct Writer : ICellVisitor
    {
        internal FieldLayer Layer;
        internal byte[] Opaque;
        internal float[] Cover;
        internal byte[] Neighbours;
        internal int Width;
        internal int Wx;
        internal int Wz;
        internal float[] Dps;
        internal float Bucket;
        internal float Range;
        internal int Cells;

        public void Visit(int x, int z, int index)
        {
            if (Opaque[index] != 0)
            {
                return;
            }
            float block = CoverModel.Block(Cover, Width, Neighbours[index], x, z, Wx, Wz);
            float dx = x - Wx;
            float dz = z - Wz;
            float d = (float)Math.Sqrt(dx * dx + dz * dz);
            float dps = d <= Range ? Dps[Math.Min(Dps.Length - 1, (int)(d / Bucket + 0.5f))] : 0f;
            float inv = d > 0f ? 1f / d : 0f;
            Layer.Write(index, 1f - block, dps * (1f - block), dx * inv, dz * inv);
            Cells++;
        }
    }

    private void Cast(Watcher w)
    {
        if (!w.Thing.Spawned || w.Thing.Map != map)
        {
            return;
        }
        w.Cell = w.Thing.Position;
        var writer = new Writer
        {
            Layer = layers[w.Side], Opaque = opaque, Cover = cover, Neighbours = neighbours, Width = width, Wx = w.Cell.x, Wz = w.Cell.z,
            Dps = w.Dps, Bucket = DefenceContract.Get.DpsBucketCells, Range = w.Range,
        };
        caster.Cast(opaque, w.Cell.x, w.Cell.z, w.Radius, ref writer);
        Casts++;
    }

    internal int CastAllNow(int now)
    {
        if (opaque == null)
        {
            return 0;
        }
        BeginCycle(now);
        while (next < watchers.Count)
        {
            Cast(watchers[next++]);
        }
        return watchers.Count;
    }

    internal void RebuildNow(int now)
    {
        Allocate();
        dirty = true;
        lastStatic = int.MinValue / 2;
        phase = 0;
        building = null;
        StaticTick(now);
        while (phase == 1)
        {
            if (row < height)
            {
                Row(row);
                row++;
            }
            StaticTick(now);
        }
        while (phase == 2)
        {
            while (building.FloodStep())
            {
            }
            StaticTick(now);
        }
        if (phase == 3)
        {
            StaticTick(now);
        }
    }

    internal void Hurt(Pawn victim, float drop)
    {
        Faction player = Faction.OfPlayer;
        FieldLayer layer = player == null ? null : layers[victim.HostileTo(player) ? Hostile : Colony];
        if (layer == null || !victim.SpawnedOrAnyParentSpawned)
        {
            return;
        }
        DefenceContract c = DefenceContract.Get;
        int now = Find.TickManager.TicksGame;
        IntVec3 at = victim.PositionHeld;
        int count = GenRadial.NumCellsInRadius(c.DangerSpreadCells);
        for (int k = 0; k < count; k++)
        {
            IntVec3 cell = at + GenRadial.RadialPattern[k];
            if (cell.InBounds(map))
            {
                float falloff = 1f / (1f + GenRadial.RadialPattern[k].LengthHorizontal);
                layer.AddDanger(map.cellIndices.CellToIndex(cell), now, Mathf.RoundToInt(drop * 100f * falloff * c.DangerTicksPerPercent), c.DangerCapTicks);
            }
        }
    }

    internal float Funnel(int entry, int index)
    {
        return Approach == null ? 0f : Approach.Share[entry][index] * layers[Colony].Exposure(index);
    }
}

[HarmonyPatch(typeof(CoverGrid), nameof(CoverGrid.Register))]
internal static class TacticalCoverRegisterPatch
{
    private static void Postfix(Map ___map) => TacticalField.MarkDirty(___map);
}

[HarmonyPatch(typeof(CoverGrid), nameof(CoverGrid.DeRegister))]
internal static class TacticalCoverDeRegisterPatch
{
    private static void Postfix(Map ___map) => TacticalField.MarkDirty(___map);
}
