using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class FireFront
{
    internal readonly List<Fire> Fires = new();
    internal readonly HashSet<int> Ids = new();
    internal readonly HashSet<IntVec3> Reach = new();
    internal readonly List<Pawn> Exposed = new();
    internal readonly List<Pawn> Fighters = new();
    internal List<Pawn> Candidates = new();
    internal int Key;
    internal float Mass;
    internal float Growth;
    internal IntVec3 Center;
    internal int Property;
    internal bool Home;
    internal bool HomeNear;
    internal bool Spreading;
    internal int Needed;
    internal bool Beatable;

    internal bool Threat => Property > 0 || Home || Exposed.Count > 0 || HomeNear && Spreading;

    internal int Short => Threat && Beatable ? Math.Max(0, Needed - Fighters.Count) : 0;

    internal Fire Nearest(IntVec3 cell) => Fires.MinBy(fire => fire.Position.DistanceToSquared(cell));
}

internal static class FireResponse
{
    internal static bool GymOff;
    private static readonly Dictionary<int, (int tick, List<FireFront> fronts)> fronts = new();
    private static bool bound;
    private static string unbound;
    private static float growthPerTick, beatPerTick, rainPerTick, spreadSize, sparkBase, sparkStep, sparkMin;
    private static int homeBorder;

    static FireResponse()
    {
        GameReset.Register(fronts.Clear);
    }

    internal static (int fires, int missing) Inputs(Map map, int now)
    {
        if (GymOff || map == null) return (0, 0);
        List<FireFront> threats = Fronts(map, now, false).Where(front => front.Threat).ToList();
        return (threats.Sum(front => front.Fires.Count), threats.Sum(front => front.Short));
    }

    internal static List<Dictionary<string, object>> Report(Map map, int now)
    {
        return Fronts(map, now, false).Select(front => new Dictionary<string, object>
        {
            ["key"] = front.Key, ["fires"] = front.Fires.Count, ["mass"] = front.Mass, ["growth"] = front.Growth, ["center"] = new[] { front.Center.x, front.Center.z },
            ["threat"] = front.Threat, ["property"] = front.Property, ["home"] = front.Home, ["home_near"] = front.HomeNear, ["spreading"] = front.Spreading,
            ["needed"] = front.Needed, ["beatable"] = front.Beatable, ["fighters"] = front.Fighters.Count, ["candidates"] = front.Candidates.Count,
        }).ToList();
    }

    internal static void Watch(Map map, ColonyMindComponent state, List<Pawn> colonists, int now)
    {
        if (GymOff || !Bind())
        {
            return;
        }
        List<FireFront> current = Fronts(map, now, true);
        if (current.Count == 0)
        {
            Rebuild(map, state, colonists, now);
            return;
        }
        state.fireSeen = now;
        foreach (FireFront front in current.Where(front => front.Threat))
        {
            Respond(map, state, colonists, front, now, null);
        }
    }

    internal static string Raise(Pawn pawn, ColonyView view, int now)
    {
        if (GymOff || !Bind())
        {
            return null;
        }
        FireFront front = Fronts(view.Map, now, true).Where(f => f.Short > 0).OrderBy(f => f.Center.DistanceToSquared(pawn.Position)).FirstOrDefault();
        if (front == null)
        {
            return null;
        }
        var parts = new List<string>();
        if (front.Candidates.Contains(pawn) && Dispatch(pawn, front, now))
        {
            parts.Add("Minds_DoFireSelf".Translate().Resolve());
        }
        string rest = Respond(view.Map, view.State, view.Needs.Colonists, front, now, pawn);
        if (rest != null)
        {
            parts.Add(rest);
        }
        return ConcernHandlers.Join(parts);
    }

    private static List<FireFront> Fronts(Map map, int now, bool fresh)
    {
        if (fronts.TryGetValue(map.uniqueID, out var known) && (known.tick == now || !fresh && now - known.tick < GenTicks.TickRareInterval && now >= known.tick))
        {
            return known.fronts;
        }
        List<FireFront> assessed = Bind() ? Assess(map) : new List<FireFront>();
        fronts[map.uniqueID] = (now, assessed);
        return assessed;
    }

    private static List<FireFront> Assess(Map map)
    {
        var result = new List<FireFront>();
        List<Thing> fires = map.listerThings.ThingsInGroup(ThingRequestGroup.Fire);
        if (fires.Count == 0)
        {
            return result;
        }
        CrisisWeights w = PlannerWeights.Crisis;
        int n = fires.Count;
        var root = new int[n];
        var at = new Dictionary<IntVec3, int>(n);
        for (int i = 0; i < n; i++)
        {
            root[i] = i;
            if (!at.TryAdd(fires[i].Position, i))
            {
                Union(root, i, at[fires[i].Position]);
            }
        }
        int cluster = GenRadial.NumCellsInRadius(w.FireClusterCells);
        for (int i = 0; i < n; i++)
        {
            for (int k = 1; k < cluster; k++)
            {
                if (at.TryGetValue(fires[i].Position + GenRadial.RadialPattern[k], out int j))
                {
                    Union(root, i, j);
                }
            }
        }
        bool raining = map.weatherManager.RainRate > w.FireRainRate;
        Area home = map.areaManager.Home;
        int near = GenRadial.NumCellsInRadius(w.FireNearCells);
        var things = new HashSet<int>();
        foreach (IGrouping<int, int> group in Enumerable.Range(0, n).GroupBy(i => Root(root, i)))
        {
            var front = new FireFront();
            things.Clear();
            long x = 0, z = 0;
            foreach (int i in group)
            {
                if (fires[i] is not Fire fire)
                {
                    continue;
                }
                front.Fires.Add(fire);
                front.Ids.Add(fire.thingIDNumber);
                float flammability = Flammability(fire, map);
                front.Mass += fire.fireSize;
                front.Growth += growthPerTick * flammability;
                if (fire.fireSize > spreadSize)
                {
                    front.Spreading = true;
                    front.Growth += Fire.MinFireSize * flammability / Math.Max(sparkMin, sparkBase - (fire.fireSize - spreadSize) * sparkStep);
                }
                if (raining && Rained(fire, map))
                {
                    front.Growth -= rainPerTick;
                }
                front.Home |= home[fire.Position];
                if (fire.parent is Pawn burning && burning.IsColonist && !front.Exposed.Contains(burning))
                {
                    front.Exposed.Add(burning);
                }
                x += fire.Position.x;
                z += fire.Position.z;
                for (int k = 0; k < near; k++)
                {
                    IntVec3 cell = fire.Position + GenRadial.RadialPattern[k];
                    if (!cell.InBounds(map) || !front.Reach.Add(cell))
                    {
                        continue;
                    }
                    front.HomeNear |= home[cell];
                    if (map.zoneManager.ZoneAt(cell) is Zone_Growing or Zone_Stockpile)
                    {
                        front.Property++;
                    }
                    foreach (Thing thing in cell.GetThingList(map))
                    {
                        if (thing is Pawn pawn)
                        {
                            if (pawn.IsColonist && !pawn.Dead && (pawn.Downed || !pawn.Awake()) && !front.Exposed.Contains(pawn))
                            {
                                front.Exposed.Add(pawn);
                            }
                        }
                        else if (thing.Faction == Faction.OfPlayer && (thing is Blueprint or Frame || thing is Building && thing.FlammableNow) && things.Add(thing.thingIDNumber))
                        {
                            front.Property++;
                        }
                    }
                }
            }
            if (front.Fires.Count == 0)
            {
                continue;
            }
            front.Center = new IntVec3((int)(x / front.Fires.Count), 0, (int)(z / front.Fires.Count));
            front.Key = front.Fires.Min(fire => fire.thingIDNumber);
            Staff(map, front, w);
            result.Add(front);
        }
        return result;
    }

    private static void Staff(Map map, FireFront front, CrisisWeights w)
    {
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        foreach (Pawn pawn in colonists)
        {
            if (Beating(pawn, front))
            {
                front.Fighters.Add(pawn);
            }
        }
        front.Candidates = PawnPick.Ranked(colonists.Where(p => !front.Fighters.Contains(p) && !front.Exposed.Contains(p) && (!Busy(p) || KeptOut(p))), WorkTypeDefOf.Firefighter, front.Center)
            .Where(p => p.CanReach(front.Nearest(p.Position), PathEndMode.Touch, Danger.Deadly)).ToList();
        float net = front.Growth;
        front.Needed = net < 0f && front.Mass / -net <= w.FireBeatTicks ? 0
            : (int)Math.Ceiling((front.Mass / Math.Max(1, w.FireBeatTicks) + Math.Max(0f, net)) / beatPerTick * w.FireStaffFactor);
        float rate = (front.Fighters.Count + front.Candidates.Count) * beatPerTick - net;
        front.Beatable = rate > 0f && front.Mass / rate <= w.FireHorizonTicks;
    }

    private static string Respond(Map map, ColonyMindComponent state, List<Pawn> colonists, FireFront front, int now, Pawn raiser)
    {
        CrisisWeights w = PlannerWeights.Crisis;
        var parts = new List<string>();
        var sent = new List<Pawn>();
        if (front.Beatable)
        {
            foreach (Pawn pawn in front.Candidates.Where(p => p != raiser).ToList())
            {
                if (front.Short <= 0)
                {
                    break;
                }
                if (Dispatch(pawn, front, now))
                {
                    sent.Add(pawn);
                }
            }
            if (sent.Count > 0)
            {
                parts.Add("Minds_DoFireSend".Translate(sent.Count, string.Join(", ", sent.Select(p => p.LabelShort))).Resolve());
            }
        }
        else
        {
            int kept = KeepOut(colonists, front, w);
            if (kept > 0)
            {
                parts.Add("Minds_DoFireKeepOut".Translate(kept).Resolve());
            }
        }
        int added = ExtendHome(map, state, front);
        if (added > 0)
        {
            parts.Add("Minds_DoFireHome".Translate(added).Resolve());
        }
        Remember(map, state, front);
        if (parts.Count == 0)
        {
            return null;
        }
        string phrase = ConcernHandlers.Join(parts);
        if (raiser != null)
        {
            return phrase;
        }
        Pawn alarm = colonists.Where(p => Authority.Able(p) && p.Awake()).OrderBy(p => p.Position.DistanceToSquared(front.Center)).FirstOrDefault() ?? sent.FirstOrDefault();
        if (alarm != null && state.cooldowns.Ready(Cooldowns.FireAlarm, now, w.FireAlarmTicks, front.Key))
        {
            state.cooldowns.Mark(Cooldowns.FireAlarm, now, front.Key);
            DecisionRecord.Write(alarm, Concerns.Fire, phrase, "Minds_ConcernFire".Translate(front.Fires.Count, Math.Max(front.Short, sent.Count)).Resolve());
        }
        return phrase;
    }

    private static bool Dispatch(Pawn pawn, FireFront front, int now)
    {
        Fire first = front.Nearest(pawn.Position);
        if (first == null || pawn.jobs == null)
        {
            return false;
        }
        if (!pawn.Awake())
        {
            RestUtility.WakeUp(pawn, startNewJob: false);
        }
        Job job = JobMaker.MakeJob(JobDefOf.BeatFire, first);
        if (!pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc))
        {
            return false;
        }
        job.playerForced = false;
        foreach (Fire next in front.Fires.Where(fire => fire != first).OrderBy(fire => fire.Position.DistanceToSquared(first.Position)).Take(PlannerWeights.Crisis.FireQueue))
        {
            pawn.jobs.jobQueue.EnqueueLast(JobMaker.MakeJob(JobDefOf.BeatFire, next), JobTag.Misc);
        }
        front.Candidates.Remove(pawn);
        front.Fighters.Add(pawn);
        PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn, true);
        if (mind != null && pawn.workSettings?.EverWork == true && pawn.workSettings.GetPriority(WorkTypeDefOf.Firefighter) == 0)
        {
            Priorities.Set(pawn, mind, WorkTypeDefOf.Firefighter, 1, now, adopt: false);
        }
        return true;
    }

    private static int KeepOut(List<Pawn> colonists, FireFront front, CrisisWeights w)
    {
        int kept = 0;
        foreach (Pawn pawn in colonists.Where(p => Authority.Able(p) && !p.Drafted && p.CurJob?.playerForced != true && p.jobs != null))
        {
            Fire nearest = front.Nearest(pawn.Position);
            if (pawn.CurJobDef == JobDefOf.Flee || !Beating(pawn, front) && !pawn.Position.InHorDistOf(nearest.Position, w.FireFleeCells))
            {
                continue;
            }
            List<Thing> threats = front.Fires.OrderBy(fire => fire.Position.DistanceToSquared(pawn.Position)).Take(8).Cast<Thing>().ToList();
            IntVec3 dest = CellFinderLoose.GetFleeDest(pawn, threats, w.FireFleeCells);
            if (!dest.IsValid || dest == pawn.Position)
            {
                continue;
            }
            if (!pawn.Awake())
            {
                RestUtility.WakeUp(pawn, startNewJob: false);
            }
            pawn.jobs.ClearQueuedJobs();
            Job flee = JobMaker.MakeJob(JobDefOf.Flee, dest, nearest);
            if (pawn.jobs.TryTakeOrderedJob(flee, JobTag.Misc))
            {
                flee.playerForced = false;
                kept++;
            }
        }
        return kept;
    }

    private static int ExtendHome(Map map, ColonyMindComponent state, FireFront front)
    {
        Area home = map.areaManager.Home;
        var cells = new HashSet<IntVec3>();
        foreach (PlannedPlacement placement in state.placements)
        {
            if (placement.zoneId >= 0)
            {
                Zone zone = map.zoneManager.AllZones.FirstOrDefault(candidate => candidate.ID == placement.zoneId);
                foreach (IntVec3 cell in zone?.Cells.Where(front.Reach.Contains) ?? Enumerable.Empty<IntVec3>())
                {
                    cells.AddRange(CellRect.CenteredOn(cell, homeBorder).ClipInsideMap(map).Cells);
                }
            }
            else if (placement.def != null && placement.cell.InBounds(map))
            {
                CellRect rect = GenAdj.OccupiedRect(placement.cell, placement.rot, placement.def.size);
                if (rect.Cells.Any(front.Reach.Contains))
                {
                    cells.AddRange(rect.ExpandedBy(homeBorder).ClipInsideMap(map).Cells);
                }
            }
        }
        foreach (PlannedRoom room in state.rooms.Where(room => room.rect.Cells.Any(front.Reach.Contains)))
        {
            cells.AddRange(room.rect.ExpandedBy(homeBorder).ClipInsideMap(map).Cells);
        }
        int added = 0;
        foreach (IntVec3 cell in cells.Where(cell => !home[cell]))
        {
            home[cell] = true;
            added++;
        }
        return added;
    }

    private static void Remember(Map map, ColonyMindComponent state, FireFront front)
    {
        foreach (PlannedPlacement placement in state.placements.Where(p => p.zoneId < 0 && Rebuildable(p) && p.cell.InBounds(map) && front.Reach.Contains(p.cell) && Standing(map, p)))
        {
            if (!state.fireWatched.Any(known => known.def == placement.def && known.cell == placement.cell))
            {
                state.fireWatched.Add(new PlannedPlacement { kind = placement.kind, def = placement.def, stuff = placement.stuff, cell = placement.cell, rot = placement.rot, tick = placement.tick, pawnId = placement.pawnId });
            }
        }
    }

    private static void Rebuild(Map map, ColonyMindComponent state, List<Pawn> colonists, int now)
    {
        if (state.fireWatched.Count == 0 || now - state.fireSeen < PlannerWeights.Crisis.FireSettleTicks)
        {
            return;
        }
        Pawn actor = PawnPick.Best(colonists, WorkTypeDefOf.Construction);
        if (actor == null)
        {
            return;
        }
        int burned = 0;
        int placed = 0;
        List<PlannedPlacement> watched = state.fireWatched.Where(p => Rebuildable(p) && !Standing(map, p)).ToList();
        state.fireWatched.Clear();
        foreach (PlannedPlacement placement in watched)
        {
            burned++;
            placed += BuildService.Place(state, placement.def, placement.stuff, placement.cell, placement.rot, placement.kind, actor.thingIDNumber, now) != null ? 1 : 0;
        }
        if (placed > 0)
        {
            DecisionRecord.Write(actor, Concerns.Fire, "Minds_DoFireRebuild".Translate(placed).Resolve(), "Minds_ConcernFireBurned".Translate(burned).Resolve());
        }
    }

    private static bool Rebuildable(PlannedPlacement placement)
    {
        return placement.def is ThingDef def && def.blueprintDef != null && def.BuildableByPlayer && def.useHitPoints
            && def.GetStatValueAbstract(StatDefOf.Flammability, def.MadeFromStuff ? placement.stuff ?? GenStuff.DefaultStuffFor(def) : null) > 0f;
    }

    private static bool Standing(Map map, PlannedPlacement placement)
    {
        return placement.cell.GetThingList(map).Any(thing => thing.def == placement.def || (thing is Blueprint or Frame && thing.def.entityDefToBuild == placement.def));
    }

    private static bool Beating(Pawn pawn, FireFront front)
    {
        return pawn.CurJobDef == JobDefOf.BeatFire && front.Ids.Contains(pawn.CurJob.targetA.Thing?.thingIDNumber ?? -1);
    }

    private static bool KeptOut(Pawn pawn)
    {
        return pawn.CurJobDef == JobDefOf.Flee && pawn.CurJob.targetB.Thing is Fire && pawn.GetAttachment(ThingDefOf.Fire) == null && !Minds.PostureSeam.Engaged(pawn);
    }

    private static bool Busy(Pawn pawn)
    {
        JobDef job = pawn.CurJobDef;
        return job == JobDefOf.BeatFire || job == JobDefOf.Rescue || job == JobDefOf.TendPatient || job == JobDefOf.Flee
            || Minds.PostureSeam.Engaged(pawn) || pawn.GetAttachment(ThingDefOf.Fire) != null;
    }

    private static float Flammability(Fire fire, Map map)
    {
        if (fire.parent != null)
        {
            return fire.parent.GetStatValue(StatDefOf.Flammability);
        }
        float most = fire.Position.TerrainFlammability(map);
        foreach (Thing thing in fire.Position.GetThingList(map))
        {
            if (thing is not Fire && thing.FlammableNow)
            {
                most = Math.Max(most, thing.GetStatValue(StatDefOf.Flammability));
            }
        }
        return most;
    }

    private static bool Rained(Fire fire, Map map)
    {
        RoofDef roof = map.roofGrid.RoofAt(fire.Position);
        return roof == null || !roof.isThickRoof && fire.Position.GetEdifice(map)?.def.holdsRoof == true;
    }

    private static int Root(int[] root, int i)
    {
        while (root[i] != i)
        {
            root[i] = root[root[i]];
            i = root[i];
        }
        return i;
    }

    private static void Union(int[] root, int a, int b)
    {
        int ra = Root(root, a);
        int rb = Root(root, b);
        if (ra != rb)
        {
            root[Math.Max(ra, rb)] = Math.Min(ra, rb);
        }
    }

    private static bool Bind()
    {
        if (bound)
        {
            return unbound == null;
        }
        bound = true;
        try
        {
            float ratio = Const<float>(typeof(DamageWorker_Extinguish), "DamageAmountToFireSizeRatio");
            growthPerTick = Const<float>(typeof(Fire), "FireBaseGrowthPerTick");
            spreadSize = Const<float>(typeof(Fire), "MinSizeForSpark");
            sparkBase = Const<float>(typeof(Fire), "TicksBetweenSparksBase");
            sparkStep = Const<float>(typeof(Fire), "TicksBetweenSparksReductionPerFireSize");
            sparkMin = Const<float>(typeof(Fire), "MinTicksBetweenSparks");
            rainPerTick = Const<int>(typeof(Fire), "BaseSkyExtinguishDamage") * ratio / Const<int>(typeof(Fire), "ComplexCalcsInterval");
            int cooldown = Math.Max(1, NativeVerbPropertiesDatabase.VerbWithCategory(VerbCategory.BeatFire).defaultCooldownTime.SecondsToTicks());
            beatPerTick = Const<int>(typeof(Verb_BeatFire), "DamageAmount") * ratio / cooldown;
            homeBorder = Const<int>(typeof(AutoHomeAreaMaker), "BorderWidth");
        }
        catch (Exception error) when (error is MissingFieldException or InvalidCastException or NullReferenceException)
        {
            unbound = error.Message;
            Log.Error($"{MindsMod.Tag} the fire response is off: {unbound}");
        }
        return unbound == null;
    }

    private static T Const<T>(Type type, string name)
    {
        FieldInfo field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        if (field == null || !field.IsLiteral)
        {
            throw new MissingFieldException(type.Name, name);
        }
        return (T)field.GetRawConstantValue();
    }
}

internal sealed class FireConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Fire };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now) => FireResponse.Raise(pawn, view, now);
}
