using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace WaylithMinds.Minds;

internal sealed class PostureContext
{
    internal Pawn Pawn;
    internal bool Hostile;
    internal Pawn NearestEnemy;
    internal float NearestEnemyDist = float.MaxValue;
    internal Pawn DownedAlly;
    internal bool Triaged;
    internal Building_Bed WardBed;
    internal Pawn ChargeTarget;
    internal Pawn ShootTarget;
    internal IntVec3 MoveCell = IntVec3.Invalid;
    internal Pawn WeakestEnemy;
    internal IntVec3 SafePoint;
    internal float[] Obs;
}

internal static class ObsIndex
{
    internal static int Hp;
    internal static int Pain;
    internal static int Bleed;
    internal static int Consciousness;
    internal static int Moving;
    internal static int IsRanged;
    internal static int WeaponRange;
    internal static int WeaponDps;
    internal static int NearestEnemyDist;
    internal static int EnemiesNear10;
    internal static int EnemiesNear25;
    internal static int AlliesNear10;
    internal static int AlliesNear25;
    internal static int AlliesLostFrac;
    internal static int EnemiesLostFrac;
    internal static int OwnCover;
    internal static int BestCoverNear;
    internal static int DistSafe;
    internal static int TimeInCombat;
    internal static int UnderFire;
    internal static int Mood;
    internal static int BreakMargin;
    internal static int LovedOneDown;
    internal static int Role;
    internal static int GroupAliveFrac;
    internal static int Bravery;
    internal static int Aggression;
    internal static int SelfPreservation;
    internal static int Loyalty;
    internal static int PainTolerance;
    internal static int Recklessness;
    internal static int Discipline;
    internal static int NearestDownedAllyDist;
    internal static int WeakestEnemyHp;
    internal static int Targeted;
    internal static int AnimalsNear25;
    internal static int MechanoidsNear25;
    internal static int TurretsNear25;
    internal static int EntitiesNear25;
    internal static int NearestThreatClass;
    internal static int NearestThreatArmor;
    internal static int NearestThreatRange;
    internal static int[] Axes;

    internal static void Bind()
    {
        Hp = PostureContract.Obs("hp");
        Pain = PostureContract.Obs("pain");
        Bleed = PostureContract.Obs("bleed");
        Consciousness = PostureContract.Obs("consciousness");
        Moving = PostureContract.Obs("moving");
        IsRanged = PostureContract.Obs("is_ranged");
        WeaponRange = PostureContract.Obs("weapon_range");
        WeaponDps = PostureContract.Obs("weapon_dps");
        NearestEnemyDist = PostureContract.Obs("nearest_enemy_dist");
        EnemiesNear10 = PostureContract.Obs("enemies_near10");
        EnemiesNear25 = PostureContract.Obs("enemies_near25");
        AlliesNear10 = PostureContract.Obs("allies_near10");
        AlliesNear25 = PostureContract.Obs("allies_near25");
        AlliesLostFrac = PostureContract.Obs("allies_lost_frac");
        EnemiesLostFrac = PostureContract.Obs("enemies_lost_frac");
        OwnCover = PostureContract.Obs("own_cover");
        BestCoverNear = PostureContract.Obs("best_cover_near");
        DistSafe = PostureContract.Obs("dist_safe");
        TimeInCombat = PostureContract.Obs("time_in_combat");
        UnderFire = PostureContract.Obs("under_fire");
        Mood = PostureContract.Obs("mood");
        BreakMargin = PostureContract.Obs("break_margin");
        LovedOneDown = PostureContract.Obs("loved_one_down");
        Role = PostureContract.Obs("role");
        GroupAliveFrac = PostureContract.Obs("group_alive_frac");
        Bravery = PostureContract.Obs("t_bravery");
        Aggression = PostureContract.Obs("t_aggression");
        SelfPreservation = PostureContract.Obs("t_self_preservation");
        Loyalty = PostureContract.Obs("t_loyalty");
        PainTolerance = PostureContract.Obs("t_pain_tolerance");
        Recklessness = PostureContract.Obs("t_recklessness");
        Discipline = PostureContract.Obs("t_discipline");
        NearestDownedAllyDist = PostureContract.Obs("nearest_downed_ally_dist");
        WeakestEnemyHp = PostureContract.Obs("weakest_enemy_hp");
        Targeted = PostureContract.Obs("targeted");
        AnimalsNear25 = PostureContract.Obs("animals_near25");
        MechanoidsNear25 = PostureContract.Obs("mechanoids_near25");
        TurretsNear25 = PostureContract.Obs("turrets_near25");
        EntitiesNear25 = PostureContract.Obs("entities_near25");
        NearestThreatClass = PostureContract.Obs("nearest_threat_class");
        NearestThreatArmor = PostureContract.Obs("nearest_threat_armor");
        NearestThreatRange = PostureContract.Obs("nearest_threat_range");
        Axes =PostureContract.Axes.Select(axis => PostureContract.Obs("t_" + axis)).ToArray();
        var covered = new HashSet<int>
        {
            Hp, Pain, Bleed, Consciousness, Moving, IsRanged, WeaponRange, WeaponDps, NearestEnemyDist, EnemiesNear10, EnemiesNear25,
            AlliesNear10, AlliesNear25, AlliesLostFrac, EnemiesLostFrac, OwnCover, BestCoverNear, DistSafe, TimeInCombat, UnderFire,
            Mood, BreakMargin, LovedOneDown, Role, GroupAliveFrac, NearestDownedAllyDist, WeakestEnemyHp, Targeted, AnimalsNear25,
            MechanoidsNear25, TurretsNear25, EntitiesNear25, NearestThreatClass, NearestThreatArmor, NearestThreatRange,
        };
        covered.UnionWith(Axes);
        if (covered.Count != PostureContract.ObsDim)
        {
            throw new InvalidOperationException($"observation builder fills {covered.Count} of {PostureContract.ObsDim} contract observations");
        }
    }
}

internal static class PostureObservation
{
    private static float noEnemyValue;
    private static float enemyRadiusNear;
    private static float enemyRadiusFar;
    private static float allyRadiusNear;
    private static float allyRadiusFar;
    private static float coverRadius;
    private static float underFireWindow;
    private static float moodDefault;
    private static float lovedOpinion;
    private static float lovedRadius;
    private static float noDownedValue;
    private static float safeRadius;
    private static float noWeakestValue;
    private static float weakestRadius;
    private static float animalRadius;
    private static float mechanoidRadius;
    private static float turretRadius;
    private static float entityRadius;
    private static float[] classValue;
    private static float[] apparelPass = new float[8];

    private enum ThreatClass
    {
        Humanlike,
        Animal,
        Mechanoid,
        Turret,
        Entity,
    }

    internal static float ThreatRadius => PostureContract.DangerRadius;

    internal static float CoverRadius => coverRadius;

    internal static float SafeRadius => safeRadius;

    internal static float WeakestRadius => weakestRadius;

    internal static void Bind()
    {
        ObsIndex.Bind();
        noEnemyValue = PostureContract.Field("nearest_enemy_dist", "none_value");
        enemyRadiusNear = PostureContract.Field("enemies_near10", "radius");
        enemyRadiusFar = PostureContract.Field("enemies_near25", "radius");
        allyRadiusNear = PostureContract.Field("allies_near10", "radius");
        allyRadiusFar = PostureContract.Field("allies_near25", "radius");
        coverRadius = PostureContract.Field("best_cover_near", "radius");
        underFireWindow = PostureContract.Field("under_fire", "window");
        moodDefault = PostureContract.Field("mood", "none_value");
        lovedOpinion = PostureContract.Field("loved_one_down", "opinion");
        lovedRadius = PostureContract.Field("loved_one_down", "radius");
        noDownedValue = PostureContract.Field("nearest_downed_ally_dist", "none_value");
        safeRadius = PostureContract.Field("nearest_downed_ally_dist", "safe_radius");
        noWeakestValue = PostureContract.Field("weakest_enemy_hp", "none_value");
        weakestRadius = PostureContract.Field("weakest_enemy_hp", "radius");
        animalRadius = PostureContract.Field("animals_near25", "radius");
        mechanoidRadius = PostureContract.Field("mechanoids_near25", "radius");
        turretRadius = PostureContract.Field("turrets_near25", "radius");
        entityRadius = PostureContract.Field("entities_near25", "radius");
        classValue = Enum.GetNames(typeof(ThreatClass)).Select(name => PostureContract.Field("nearest_threat_class", name.ToLowerInvariant())).ToArray();
    }

    internal static bool IsHostileSide(Pawn pawn)
    {
        return Faction.OfPlayer != null && pawn.HostileTo(Faction.OfPlayer);
    }

    internal static PostureContext Build(Pawn pawn)
    {
        long started = HookTimer.Start(Hook.ObsBuild);
        try
        {
            PostureContext ctx = BuildCore(pawn);
            return ctx;
        }
        finally
        {
            HookTimer.Stop(Hook.ObsBuild, started);
        }
    }

    private static PostureContext BuildCore(Pawn pawn)
    {
        Map map = pawn.Map;
        int now = Find.TickManager.TicksGame;
        CombatState state = CombatState.For(map);
        var o = new float[PostureContract.ObsDim];
        var ctx = new PostureContext { Pawn = pawn, Hostile = IsHostileSide(pawn), Obs = o };

        o[ObsIndex.Hp] = pawn.health.summaryHealth.SummaryHealthPercent;
        o[ObsIndex.Pain] = pawn.health.hediffSet.PainTotal;
        o[ObsIndex.Bleed] = pawn.health.hediffSet.BleedRateTotal;
        o[ObsIndex.Consciousness] = pawn.health.capacities.GetLevel(PawnCapacityDefOf.Consciousness);
        o[ObsIndex.Moving] = pawn.health.capacities.GetLevel(PawnCapacityDefOf.Moving);
        WriteWeapon(pawn, o);

        int enemiesNear = 0;
        int enemiesFar = 0;
        int alliesNear = 0;
        int alliesFar = 0;
        bool lovedDown = false;
        ctx.SafePoint = SafePoint(pawn, ctx.Hostile, state, now);
        float downedDist = float.MaxValue;
        float weakestHp = float.MaxValue;
        var classCount = new int[classValue.Length];
        IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
        for (int k = 0; k < pawns.Count; k++)
        {
            Pawn other = pawns[k];
            if (other == pawn || other.Dead)
            {
                continue;
            }
            float dist = pawn.Position.DistanceTo(other.Position);
            if (other.Downed)
            {
                lovedDown = lovedDown || (dist <= lovedRadius && Loves(pawn, other));
                if (pawn.Faction != null && other.Faction == pawn.Faction && other.RaceProps.Humanlike && dist < downedDist && !other.InBed()
                    && !other.Position.InHorDistOf(ctx.SafePoint, safeRadius))
                {
                    ctx.DownedAlly = other;
                    downedDist = dist;
                }
                continue;
            }
            if (other.HostileTo(pawn))
            {
                enemiesNear += dist <= enemyRadiusNear ? 1 : 0;
                enemiesFar += dist <= enemyRadiusFar ? 1 : 0;
                if (dist < ctx.NearestEnemyDist)
                {
                    ctx.NearestEnemy = other;
                    ctx.NearestEnemyDist = dist;
                }
                ThreatClass kind = ClassOf(other);
                classCount[(int)kind] += dist <= ClassRadius(kind) ? 1 : 0;
                float hp = other.health.summaryHealth.SummaryHealthPercent;
                if (dist <= weakestRadius && hp < weakestHp && GenSight.LineOfSight(pawn.Position, other.Position, map))
                {
                    ctx.WeakestEnemy = other;
                    weakestHp = hp;
                }
            }
            else if (pawn.Faction != null && other.Faction == pawn.Faction)
            {
                alliesNear += dist <= allyRadiusNear ? 1 : 0;
                alliesFar += dist <= allyRadiusFar ? 1 : 0;
            }
        }
        o[ObsIndex.NearestEnemyDist] = ctx.NearestEnemy == null ? 0f : ctx.NearestEnemyDist;
        o[ObsIndex.EnemiesNear10] = enemiesNear;
        o[ObsIndex.EnemiesNear25] = enemiesFar;
        o[ObsIndex.AlliesNear10] = alliesNear;
        o[ObsIndex.AlliesNear25] = alliesFar;
        if (ctx.NearestEnemy != null && ctx.NearestEnemyDist <= ThreatRadius)
        {
            state.NoteEnemyNear(pawn, now);
        }

        WriteGroups(pawn, ctx, state, o);

        if (ctx.NearestEnemy != null)
        {
            IntVec3 threat = ctx.NearestEnemy.Position;
            o[ObsIndex.OwnCover] = CoverUtility.CalculateOverallBlockChance(pawn, threat, map);
            CoverSearch.Best(pawn, threat, coverRadius, null, false, out float best);
            o[ObsIndex.BestCoverNear] = best;
        }

        o[ObsIndex.DistSafe] = pawn.Position.DistanceTo(ctx.SafePoint);
        o[ObsIndex.TimeInCombat] = state.TicksInCombat(pawn, now);
        o[ObsIndex.UnderFire] = state.DamagedWithin(pawn, now, underFireWindow) || CeBridge.Suppressed(pawn) ? 1f : 0f;
        float mood = pawn.needs?.mood?.CurLevel ?? moodDefault;
        MentalBreaker breaker = pawn.mindState?.mentalBreaker;
        o[ObsIndex.Mood] = mood;
        o[ObsIndex.BreakMargin] = breaker == null ? 0f : mood - breaker.BreakThresholdMinor;
        o[ObsIndex.LovedOneDown] = lovedDown ? 1f : 0f;
        o[ObsIndex.Role] = ctx.Hostile ? 1f : 0f;
        o[ObsIndex.NearestDownedAllyDist] = ctx.DownedAlly == null ? 0f : downedDist;
        o[ObsIndex.WeakestEnemyHp] = ctx.WeakestEnemy == null ? 0f : weakestHp;
        o[ObsIndex.Targeted] = state.Targeted(pawn, now) ? 1f : 0f;
        WriteThreats(pawn, ctx, state, now, classCount, o);

        float[] axes = Temperament.Compute(pawn);
        for (int a = 0; a < axes.Length; a++)
        {
            o[ObsIndex.Axes[a]] = axes[a];
        }
        for (int i = 0; i < o.Length; i++)
        {
            o[i] /= PostureContract.ObsScale[i];
        }
        if (ctx.NearestEnemy == null)
        {
            o[ObsIndex.NearestEnemyDist] = noEnemyValue;
        }
        if (ctx.DownedAlly == null)
        {
            o[ObsIndex.NearestDownedAllyDist] = noDownedValue;
        }
        if (ctx.WeakestEnemy == null)
        {
            o[ObsIndex.WeakestEnemyHp] = noWeakestValue;
        }
        for (int i = 0; i < o.Length; i++)
        {
            o[i] = float.IsNaN(o[i]) ? PostureContract.ObsLow[i] : Mathf.Clamp(o[i], PostureContract.ObsLow[i], PostureContract.ObsHigh[i]);
        }
        return ctx;
    }

    private static void WriteWeapon(Pawn pawn, float[] o)
    {
        Verb verb = pawn.equipment?.PrimaryEq?.PrimaryVerb;
        if (verb == null || verb.verbProps.IsMeleeAttack || CeBridge.CannotFire(verb.EquipmentSource))
        {
            o[ObsIndex.WeaponRange] = ShootTuning.MeleeRange;
            o[ObsIndex.WeaponDps] = MeleeCache.Value(pawn);
            return;
        }
        o[ObsIndex.IsRanged] = 1f;
        o[ObsIndex.WeaponRange] = verb.EffectiveRange;
        float seconds = verb.WarmupTime + verb.verbProps.AdjustedCooldown(verb, pawn);
        ThingDef projectile = (verb as Verb_LaunchProjectile)?.Projectile;
        float damage = projectile?.projectile != null ? projectile.projectile.GetDamageAmount(verb.EquipmentSource) : 0f;
        o[ObsIndex.WeaponDps] = seconds > 0f ? damage * verb.BurstShotCount / seconds : 0f;
        if ((o[ObsIndex.WeaponRange] <= 0f || o[ObsIndex.WeaponDps] <= 0f) && CeBridge.Weapon(verb, pawn, out float range, out float dps))
        {
            o[ObsIndex.WeaponRange] = range;
            o[ObsIndex.WeaponDps] = dps;
        }
    }

    private static ThreatClass ClassOf(Pawn other)
    {
        RaceProperties race = other.RaceProps;
        return race.IsAnomalyEntity ? ThreatClass.Entity : race.IsMechanoid ? ThreatClass.Mechanoid : race.Animal ? ThreatClass.Animal : ThreatClass.Humanlike;
    }

    private static float ClassRadius(ThreatClass kind)
    {
        return kind switch
        {
            ThreatClass.Animal => animalRadius,
            ThreatClass.Mechanoid => mechanoidRadius,
            ThreatClass.Entity => entityRadius,
            _ => -1f,
        };
    }

    private static void WriteThreats(Pawn pawn, PostureContext ctx, CombatState state, int now, int[] classCount, float[] o)
    {
        Thing threat = ctx.NearestEnemy;
        float threatDist = ctx.NearestEnemyDist;
        foreach (Building_Turret turret in state.ActiveTurrets(now))
        {
            float dist = pawn.Position.DistanceTo(turret.Position);
            if (dist > turretRadius || !turret.HostileTo(pawn))
            {
                continue;
            }
            classCount[(int)ThreatClass.Turret]++;
            if (dist < threatDist)
            {
                threat = turret;
                threatDist = dist;
            }
        }
        o[ObsIndex.AnimalsNear25] = classCount[(int)ThreatClass.Animal];
        o[ObsIndex.MechanoidsNear25] = classCount[(int)ThreatClass.Mechanoid];
        o[ObsIndex.TurretsNear25] = classCount[(int)ThreatClass.Turret];
        o[ObsIndex.EntitiesNear25] = classCount[(int)ThreatClass.Entity];
        if (threat == null)
        {
            return;
        }
        Pawn shooter = threat as Pawn;
        o[ObsIndex.NearestThreatClass] = classValue[(int)(shooter == null ? ThreatClass.Turret : ClassOf(shooter))];
        o[ObsIndex.NearestThreatArmor] = shooter == null ? 0f : OverallSharpArmor(shooter);
        Verb verb = shooter == null ? ((Building_Turret)threat).AttackVerb : shooter.CurrentEffectiveVerb;
        o[ObsIndex.NearestThreatRange] = verb == null ? 0f : verb.verbProps.IsMeleeAttack ? ShootTuning.MeleeRange : verb.EffectiveRange;
    }

    private static float OverallSharpArmor(Pawn pawn)
    {
        float natural = Mathf.Clamp01(pawn.GetStatValue(StatDefOf.ArmorRating_Sharp) / 2f);
        List<Apparel> worn = pawn.apparel?.WornApparel;
        int count = worn?.Count ?? 0;
        if (apparelPass.Length < count)
        {
            apparelPass = new float[Mathf.NextPowerOfTwo(count)];
        }
        for (int i = 0; i < count; i++)
        {
            apparelPass[i] = 1f - Mathf.Clamp01(worn[i].GetStatValue(StatDefOf.ArmorRating_Sharp) / 2f);
        }
        float blocked = 0f;
        foreach (BodyPartRecord part in pawn.RaceProps.body.AllParts)
        {
            float pass = 1f - natural;
            for (int i = 0; i < count; i++)
            {
                if (worn[i].def.apparel.CoversBodyPart(part))
                {
                    pass *= apparelPass[i];
                }
            }
            blocked += part.coverageAbs * (1f - pass);
        }
        return Mathf.Clamp(blocked * 2f, 0f, 2f);
    }

    private static void WriteGroups(Pawn pawn, PostureContext ctx, CombatState state, float[] o)
    {
        Lord lord = pawn.GetLord();
        float ownLost;
        float ownAlive;
        if (ctx.Hostile && lord != null && lord.numPawnsEverGained > 0)
        {
            (ownLost, ownAlive) = state.LordStatus(lord);
        }
        else
        {
            List<Pawn> own = ctx.Hostile ? (state.HostileGroup.Contains(pawn) ? state.HostileGroup : null) : state.PlayerGroup;
            (ownLost, ownAlive) = CombatState.GroupStatus(own, own?.Count ?? 0);
        }
        Lord enemyLord = ctx.NearestEnemy?.GetLord();
        float enemyLost;
        if (ctx.Hostile)
        {
            enemyLost = CombatState.GroupStatus(state.PlayerGroup, state.PlayerGroup.Count).lost;
        }
        else if (enemyLord != null && enemyLord.numPawnsEverGained > 0)
        {
            enemyLost = state.LordStatus(enemyLord).lost;
        }
        else
        {
            enemyLost = CombatState.GroupStatus(state.HostileGroup, state.HostileGroup.Count).lost;
        }
        o[ObsIndex.AlliesLostFrac] = ownLost;
        o[ObsIndex.EnemiesLostFrac] = enemyLost;
        o[ObsIndex.GroupAliveFrac] = ownAlive;
    }

    private static IntVec3 SafePoint(Pawn pawn, bool hostile, CombatState state, int now)
    {
        if (!hostile)
        {
            return state.PlayerSafePoint();
        }
        Rand.PushState(Gen.HashCombineInt(pawn.thingIDNumber, now));
        try
        {
            RCellFinder.TryFindBestExitSpot(pawn, out IntVec3 spot);
            return spot;
        }
        finally
        {
            Rand.PopState();
        }
    }

    private static bool Loves(Pawn pawn, Pawn other)
    {
        if (pawn.relations == null)
        {
            return false;
        }
        return pawn.GetRelations(other).Any() || pawn.relations.OpinionOf(other) > lovedOpinion;
    }
}

internal static class CoverSearch
{
    private static readonly List<(IntVec3 cell, float chance, int away)> candidates = new();
    private static readonly HashSet<int> coverCells = new();
    private static readonly IntVec3[] single = new IntVec3[1];

    internal static IntVec3 Best(Pawn pawn, IntVec3 threat, float radius, Predicate<IntVec3> extra, bool reserve, out float chance)
    {
        single[0] = threat;
        return Best(pawn, single, radius, extra, reserve, out chance);
    }

    internal static IntVec3 Best(Pawn pawn, IReadOnlyList<IntVec3> threats, float radius, Predicate<IntVec3> extra, bool reserve, out float chance)
    {
        Map map = pawn.Map;
        IntVec3 origin = pawn.Position;
        coverCells.Clear();
        int span = GenRadial.NumCellsInRadius(radius + 1f);
        for (int i = 0; i < span; i++)
        {
            IntVec3 cover = origin + GenRadial.RadialPattern[i];
            if (!cover.InBounds(map) || map.coverGrid[cover] == null)
            {
                continue;
            }
            for (int k = 0; k < 8; k++)
            {
                IntVec3 cell = cover + GenAdj.AdjacentCells[k];
                if (cell.InBounds(map))
                {
                    coverCells.Add(map.cellIndices.CellToIndex(cell));
                }
            }
        }
        candidates.Clear();
        int count = GenRadial.NumCellsInRadius(radius);
        for (int i = 0; i < count; i++)
        {
            IntVec3 cell = origin + GenRadial.RadialPattern[i];
            if (!coverCells.Contains(map.cellIndices.CellToIndex(cell)) || !Usable(pawn, cell, threats, extra, reserve))
            {
                continue;
            }
            (float block, int away) = Score(cell, threats, map);
            if (block > 0f)
            {
                candidates.Add((cell, block, away));
            }
        }
        if (First(pawn, out IntVec3 found, out chance))
        {
            return found;
        }
        candidates.Clear();
        for (int i = 0; i < count; i++)
        {
            IntVec3 cell = origin + GenRadial.RadialPattern[i];
            if (Usable(pawn, cell, threats, extra, reserve))
            {
                (float block, int away) = Score(cell, threats, map);
                candidates.Add((cell, block, away));
            }
        }
        if (First(pawn, out found, out chance))
        {
            return found;
        }
        chance = 0f;
        return IntVec3.Invalid;
    }

    private static (float block, int away) Score(IntVec3 cell, IReadOnlyList<IntVec3> threats, Map map)
    {
        float block = 0f;
        int away = int.MaxValue;
        for (int t = 0; t < threats.Count; t++)
        {
            block += CoverUtility.CalculateOverallBlockChance(cell, threats[t], map);
            away = Math.Min(away, cell.DistanceToSquared(threats[t]));
        }
        return (block / threats.Count, away);
    }

    private static bool First(Pawn pawn, out IntVec3 found, out float chance)
    {
        candidates.Sort((a, b) => a.chance != b.chance ? b.chance.CompareTo(a.chance) : b.away.CompareTo(a.away));
        foreach ((IntVec3 cell, float cellChance, int _) in candidates)
        {
            if (cell == pawn.Position || pawn.CanReach(cell, PathEndMode.OnCell, Danger.Deadly))
            {
                found = cell;
                chance = cellChance;
                return true;
            }
        }
        found = IntVec3.Invalid;
        chance = 0f;
        return false;
    }

    private static bool Usable(Pawn pawn, IntVec3 cell, IReadOnlyList<IntVec3> threats, Predicate<IntVec3> extra, bool reserve)
    {
        Map map = pawn.Map;
        if (!cell.InBounds(map) || !cell.Standable(map) || (extra != null && !extra(cell)))
        {
            return false;
        }
        for (int t = 0; t < threats.Count; t++)
        {
            if (cell == threats[t])
            {
                return false;
            }
        }
        return !reserve || cell == pawn.Position || map.pawnDestinationReservationManager.CanReserve(cell, pawn);
    }
}
