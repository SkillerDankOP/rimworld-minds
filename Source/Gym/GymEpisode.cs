using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json.Nodes;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using WaylithMinds.Minds;

namespace WaylithMinds.Gym;

internal static class GymEpisode
{
    private const double FrameBudgetMs = 50;

    private sealed class Run
    {
        internal JsonObject Args;
        internal Map Map;
        internal int Seed;
        internal int MaxTicks;
        internal int Ticks;
        internal List<Pawn> Colonists = new();
        internal List<Pawn> Enemies = new();
        internal PostureMode PriorMode;
        internal float PriorTemperature;
    }

    private const float CoverRingRadius = 5f;

    private static readonly List<Thing> cover = new();
    private static readonly List<Pawn> nonHumanlike = new();
    private static Run active;
    private static List<Dictionary<string, object>> decisions;

    internal static void Record(Pawn pawn, PostureContext ctx, int action, float dealt, float taken, float ally)
    {
        if (decisions == null)
        {
            return;
        }
        long started = HookTimer.Start(Hook.Record);
        try
        {
            decisions.Add(new Dictionary<string, object>
            {
                ["tick"] = Find.TickManager.TicksGame,
                ["id"] = pawn.thingIDNumber,
                ["role"] = (int)ctx.Obs[ObsIndex.Role],
                ["obs"] = ctx.Obs,
                ["action"] = action,
                ["dmg_dealt"] = dealt,
                ["dmg_taken"] = taken,
                ["ally_dmg"] = ally,
            });
        }
        finally
        {
            HookTimer.Stop(Hook.Record, started);
        }
    }

    internal static Dictionary<string, object> Step(JsonObject args)
    {
        try
        {
            if (active?.Args != args)
            {
                End();
                Start(args);
            }
            if (!Advance(active))
            {
                return null;
            }
            Dictionary<string, object> result = Result(active);
            End();
            return result;
        }
        catch
        {
            End();
            throw;
        }
    }

    private static void Start(JsonObject args)
    {
        Map map = GymOps.RequireMap();
        List<GymOps.PawnSpec> colonistSpecs = GymOps.Specs(args, "colonists");
        List<GymOps.PawnSpec> enemySpecs = GymOps.Specs(args, "enemies");
        JsonObject raid = args["raid"] as JsonObject;
        if (colonistSpecs.Count == 0)
        {
            throw new ArgumentException("episode needs at least one colonist");
        }
        if (enemySpecs.Count == 0 && raid == null)
        {
            throw new ArgumentException("episode needs enemies or a raid");
        }
        PostureMode mode = PosturePolicies.Parse(GymOps.Str(args, "policy"));
        float? temperature = args["temperature"]?.GetValue<float>();
        var run = new Run
        {
            Args = args,
            Map = map,
            Seed = args["seed"]?.GetValue<int>() ?? 0,
            MaxTicks = GymOps.Int(args, "max_ticks"),
            PriorMode = PosturePolicies.Mode,
            PriorTemperature = PosturePolicies.Temperature,
        };
        if (run.MaxTicks <= 0)
        {
            throw new ArgumentException("max_ticks must be positive");
        }
        PosturePolicies.Set(mode, temperature);
        active = run;
        Rand.PushState(run.Seed);
        try
        {
            if (args["clear"]?.GetValue<bool>() ?? true)
            {
                Clear(map);
            }
            RemoveCover();
            IntVec3 safe = CombatState.For(map).PlayerSafePoint();
            if (args["cover"]?.GetValue<bool>() ?? false)
            {
                SpawnCover(map, safe);
            }
            foreach (GymOps.PawnSpec spec in colonistSpecs)
            {
                Pawn pawn = GymOps.MakePawn(spec, Faction.OfPlayer, true);
                GenSpawn.Spawn(pawn, SpawnCellNear(map, safe), map);
                pawn.playerSettings.hostilityResponse = HostilityResponseMode.Attack;
                run.Colonists.Add(pawn);
            }
            GymEngagement.Prepare(args, run.Colonists);
            Find.GameEnder.CheckOrUpdateGameOver();
            if (raid != null)
            {
                run.Enemies.AddRange(GymOps.FireRaid(map, raid));
            }
            else
            {
                SpawnEnemies(run, enemySpecs);
            }
            if (run.Enemies.Count == 0)
            {
                throw new InvalidOperationException("the episode spawned no enemies");
            }
        }
        finally
        {
            Rand.PopState();
        }
        CombatState.For(map).Begin(run.Colonists, run.Enemies);
        decisions = (args["log"]?.GetValue<bool>() ?? false) ? new List<Dictionary<string, object>>() : null;
    }

    private static void Clear(Map map)
    {
        foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned.Where(p => p.RaceProps.Humanlike).ToList())
        {
            pawn.Destroy();
        }
        foreach (Thing corpse in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).Where(c => c is Corpse body && body.InnerPawn.RaceProps.Humanlike).ToList())
        {
            corpse.Destroy();
        }
        foreach (Thing weapon in map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon).ToList())
        {
            weapon.Destroy();
        }
        foreach (Pawn pawn in nonHumanlike)
        {
            Thing thing = pawn.Dead ? pawn.Corpse : pawn;
            if (thing != null && thing.Spawned)
            {
                thing.Destroy();
            }
        }
        nonHumanlike.Clear();
    }

    private static void RemoveCover()
    {
        foreach (Thing thing in cover)
        {
            if (thing.Spawned)
            {
                thing.Destroy();
            }
        }
        cover.Clear();
    }

    private static void SpawnCover(Map map, IntVec3 center)
    {
        ThingDef sandbags = ThingDefOf.Sandbags;
        ThingDef stuff = GenStuff.DefaultStuffFor(sandbags);
        foreach (IntVec3 cell in GenRadial.RadialCellsAround(center, CoverRingRadius + 0.5f, true))
        {
            if (cell.DistanceTo(center) <= CoverRingRadius - 0.5f || !cell.InBounds(map) || !cell.Standable(map) || cell.GetEdifice(map) != null || cell.GetFirstPawn(map) != null)
            {
                continue;
            }
            Thing bag = ThingMaker.MakeThing(sandbags, stuff);
            bag.SetFaction(Faction.OfPlayer);
            cover.Add(GenSpawn.Spawn(bag, cell, map, WipeMode.Vanish));
        }
        if (cover.Count == 0)
        {
            throw new InvalidOperationException($"no free cells for sandbags around {center}");
        }
    }

    private static IntVec3 SpawnCellNear(Map map, IntVec3 root)
    {
        if (!CellFinder.TryFindRandomSpawnCellForPawnNear(root, map, out IntVec3 cell))
        {
            throw new InvalidOperationException($"no spawn cell near {root}");
        }
        return cell;
    }

    private static void SpawnEnemies(Run run, List<GymOps.PawnSpec> specs)
    {
        Map map = run.Map;
        bool manhunter = run.Args["manhunter"]?.GetValue<bool>() ?? false;
        if (manhunter && specs.Any(spec => !spec.Kind.RaceProps.Animal))
        {
            throw new ArgumentException("manhunter needs animal kinds");
        }
        Faction faction = manhunter ? null : EnemyFaction(specs[0].Kind);
        IntVec3 target = run.Colonists[0].Position;
        if (!GymEngagement.SpawnCell(run.Args, map, target, out IntVec3 edge) && !CellFinder.TryFindRandomEdgeCellWith(c => c.Standable(map) && !c.Fogged(map) && map.reachability.CanReach(c, target, PathEndMode.OnCell, TraverseMode.PassDoors, Danger.Deadly), map, CellFinder.EdgeRoadChance_Hostile, out edge))
        {
            throw new InvalidOperationException("no reachable map edge cell for the enemies");
        }
        foreach (GymOps.PawnSpec spec in specs)
        {
            Pawn pawn = GymOps.MakePawn(spec, faction, false);
            GenSpawn.Spawn(pawn, SpawnCellNear(map, edge), map);
            run.Enemies.Add(pawn);
            if (!pawn.RaceProps.Humanlike)
            {
                nonHumanlike.Add(pawn);
            }
            if (manhunter && !pawn.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.ManhunterPermanent, forced: true))
            {
                throw new InvalidOperationException($"{spec.Kind.defName} refused the manhunter state");
            }
        }
        if (!manhunter)
        {
            LordMaker.MakeNewLord(faction, new LordJob_AssaultColony(faction, canKidnap: false, canTimeoutOrFlee: false, canSteal: false), map, run.Enemies);
        }
    }

    private static Faction EnemyFaction(PawnKindDef kind)
    {
        Faction own = kind.defaultFactionDef == null ? null : Find.FactionManager.FirstFactionOfDef(kind.defaultFactionDef);
        if (own != null && own.HostileTo(Faction.OfPlayer))
        {
            return own;
        }
        return Find.FactionManager.RandomEnemyFaction(allowHidden: false, allowDefeated: false, allowNonHumanlike: false)
            ?? throw new InvalidOperationException("no humanlike faction is hostile to the player");
    }

    private static bool Advance(Run run)
    {
        TickManager tickManager = Find.TickManager;
        var frame = Stopwatch.StartNew();
        bool done;
        while (!(done = Outcome(run) != null) && frame.Elapsed.TotalMilliseconds < FrameBudgetMs)
        {
            Rand.PushState(Gen.HashCombineInt(run.Seed, run.Ticks));
            try
            {
                tickManager.DoSingleTick();
            }
            finally
            {
                Rand.PopState();
            }
            run.Ticks++;
            GymServer.TicksStepped++;
        }
        GymServer.StepWallMs += frame.Elapsed.TotalMilliseconds;
        return done;
    }

    private static bool Gone(Pawn pawn, Map map)
    {
        return pawn.Dead || pawn.Downed || !pawn.Spawned || pawn.Map != map;
    }

    private static string Outcome(Run run)
    {
        if (run.Enemies.All(p => Gone(p, run.Map)))
        {
            return "enemies_gone";
        }
        if (run.Colonists.All(p => Gone(p, run.Map)))
        {
            return "colonists_down";
        }
        return run.Ticks >= run.MaxTicks ? "timeout" : null;
    }

    private static Dictionary<string, object> Census(List<Pawn> pawns, Map map)
    {
        int dead = pawns.Count(p => p.Dead);
        int downed = pawns.Count(p => !p.Dead && p.Downed);
        int fled = pawns.Count(p => !p.Dead && !p.Downed && (!p.Spawned || p.Map != map));
        return new Dictionary<string, object>
        {
            ["dead"] = dead,
            ["downed"] = downed,
            ["fled"] = fled,
            ["alive"] = pawns.Count - dead - downed - fled,
        };
    }

    private static Dictionary<string, object> Result(Run run)
    {
        CombatState state = CombatState.For(run.Map);
        string outcome = Outcome(run);
        var result = new Dictionary<string, object>
        {
            ["ticks"] = run.Ticks,
            ["outcome"] = outcome,
            ["colonists"] = Census(run.Colonists, run.Map),
            ["enemies"] = Census(run.Enemies, run.Map),
            ["damage"] = new Dictionary<string, object>
            {
                ["dealt"] = Math.Round(run.Colonists.Sum(p => state.Track(p).Dealt), 4),
                ["taken"] = Math.Round(run.Colonists.Sum(p => state.Track(p).Taken), 4),
            },
        };
        if (decisions != null)
        {
            result["decisions"] = decisions;
        }
        Colony.Wildlife.Finish(run.Map, Find.TickManager.TicksGame);
        result["engagements"] = Colony.Wildlife.Drain()["records"];
        if (outcome == "timeout")
        {
            result["stall"] = Stall(run, state, Find.TickManager.TicksGame);
        }
        return result;
    }

    private static Dictionary<string, object> Stall(Run run, CombatState state, int now)
    {
        var pawns = new List<Dictionary<string, object>>();
        foreach (Pawn pawn in run.Colonists.Concat(run.Enemies))
        {
            bool spawned = pawn.Spawned && !pawn.Destroyed;
            int action = state.Track(pawn).LastAction;
            pawns.Add(new Dictionary<string, object>
            {
                ["id"] = pawn.thingIDNumber,
                ["side"] = pawn.Faction == Faction.OfPlayer ? "player" : "hostile",
                ["pos"] = spawned ? new[] { pawn.Position.x, pawn.Position.z } : null,
                ["job"] = spawned ? pawn.CurJobDef?.defName : null,
                ["toil"] = spawned ? pawn.GetLord()?.CurLordToil?.GetType().Name : null,
                ["engaged"] = spawned && PostureSeam.Engaged(pawn),
                ["action"] = action >= 0 && action < PostureContract.ActionCount ? PostureContract.ActionNames[action] : null,
            });
        }
        return new Dictionary<string, object>
        {
            ["since_damage"] = state.LastDamageTick < 0 ? -1 : now - state.LastDamageTick,
            ["pawns"] = pawns,
        };
    }

    private static void End()
    {
        if (active != null)
        {
            PosturePolicies.Restore(active.PriorMode, active.PriorTemperature);
            Colony.Wildlife.Finish(active.Map, Find.TickManager.TicksGame);
        }
        active = null;
        decisions = null;
    }
}
