using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Minds;

namespace WaylithMinds.Colony;

internal sealed class WildlifeThreat
{
    internal Pawn Animal;
    internal Pawn Target;
    internal bool Caught;
    internal Fighter Fighter;
    internal float Power => (float)Math.Sqrt(Math.Max(0f, Fighter.Melee) * Math.Max(0f, Fighter.Hp));
}

internal sealed class WildlifeAssessment
{
    internal Map Map;
    internal int Tick;
    internal readonly List<WildlifeThreat> Threats = new();
    internal readonly List<Pawn> Responders = new();
    internal readonly List<Fighter> Side = new();
    internal readonly List<float> Distances = new();
    internal float Odds;
    internal float Capacity;
    internal float Threat;
    internal bool Caught;
    internal bool MarginEngage;
    internal bool Engage;

    internal WildlifeThreat Worst => Threats.Where(t => t.Animal.Faction == null)
        .OrderByDescending(t => t.Caught).ThenByDescending(t => t.Power).ThenBy(t => t.Animal.thingIDNumber).FirstOrDefault();

    internal bool Covers(Pawn animal) => Threats.Any(t => t.Animal == animal);
}

internal sealed class EngagementSegment
{
    internal Map Map;
    internal int Key;
    internal string Context;
    internal int Encounter;
    internal int Index;
    internal int Opened;
    internal int Tick;
    internal int Switches;
    internal bool Calmable;
    internal string Mode;
    internal string Basis;
    internal string Action;
    internal string MarginAction;
    internal string Composition;
    internal float Odds;
    internal EngagementChoice Model;
    internal float Propensity;
    internal double[] Features;
    internal List<Pawn> Colonists;
    internal Dictionary<int, float> Taken;
    internal readonly HashSet<Pawn> Animals = new();
    internal readonly HashSet<string> Kinds = new();
}

internal static class Wildlife
{
    internal const string Break = "break";
    internal static readonly string[] FeatureNames =
    {
        "odds", "loss_prior", "capacity", "threat", "responders", "colonists", "downed_colonists", "side_dps", "side_melee", "side_hp",
        "ranged_share", "colonist_armour", "colonist_health", "colonist_health_min", "colonist_food", "colonist_pain", "colonist_speed",
        "animals", "animal_power", "animal_melee", "animal_hp", "animal_armour", "animal_health", "animal_speed", "animal_size",
        "distance", "caught", "targets_colonist", "aggro_share", "predator_share", "refuge",
    };
    private static readonly Dictionary<int, (int tick, int cells)> refuges = new();
    private static WildlifeAssessment cached;
    private static readonly Dictionary<int, Job> issued = new();
    private static readonly HashSet<int> noted = new();
    private static readonly Dictionary<int, EngagementSegment> open = new();
    private static readonly List<Dictionary<string, object>> closed = new();
    private static int dropped;
    private static int encounters;
    private static Random explore = new(0);

    internal static bool Hostile(Pawn animal)
    {
        return animal?.RaceProps?.Animal == true && animal.Spawned && !animal.Dead && !animal.Downed && Faction.OfPlayer != null
            && animal.Faction != Faction.OfPlayer && animal.HostileTo(Faction.OfPlayer);
    }

    internal static WildlifeAssessment Assess(Map map)
    {
        int now = Find.TickManager.TicksGame;
        if (cached != null && cached.Map == map && cached.Tick == now) return cached;
        var assessment = new WildlifeAssessment { Map = map, Tick = now };
        cached = assessment;
        if (!PlannerWeights.Ready || Faction.OfPlayer == null) return assessment;
        TrackTame(map, now);
        foreach (IAttackTarget hostile in map.attackTargetsCache.TargetsHostileToColony)
        {
            if (hostile.Thing is not Pawn animal || !Hostile(animal) || ThreatResponse.Owns(animal)) continue;
            Pawn target = PostureActions.PreyOf(animal);
            bool caught = target != null && target.Faction == Faction.OfPlayer && (target.Downed
                || animal.Position.AdjacentTo8WayOrInside(target.Position) && target.GetStatValue(StatDefOf.MoveSpeed) <= animal.GetStatValue(StatDefOf.MoveSpeed));
            assessment.Threats.Add(new WildlifeThreat { Animal = animal, Target = target, Caught = caught, Fighter = Readiness.Of(animal, ShootTuning.MeleeRange) });
        }
        if (assessment.Threats.Count == 0)
        {
            if (open.TryGetValue(Key(map, Engagement.Wild), out EngagementSegment ended)) Close(ended, Status(ended, now, false), now);
            return assessment;
        }
        foreach (Pawn colonist in ColonyNeeds.ColonistsOf(map))
        {
            WildlifeThreat nearest = Fightable(colonist, assessment.Threats);
            if (nearest == null) continue;
            float distance = colonist.Position.DistanceTo(nearest.Animal.Position);
            assessment.Responders.Add(colonist);
            assessment.Distances.Add(distance);
            assessment.Side.Add(Readiness.Of(colonist, Math.Min(PlannerWeights.Crisis.ReadinessRangeCells, distance)));
        }
        CrisisWeights weights = PlannerWeights.Crisis;
        assessment.Caught = assessment.Threats.Any(t => t.Caught);
        (assessment.Odds, assessment.Capacity, assessment.Threat) = Readiness.Score(assessment.Side, assessment.Threats.Sum(t => t.Fighter.Melee),
            assessment.Threats.Sum(t => t.Fighter.Hp), ShootTuning.MeleeRange);
        assessment.MarginEngage = assessment.Side.Count > 0 && assessment.Odds >= (assessment.Caught ? weights.ProtectMargin : weights.SubdueMargin);
        assessment.Engage = Decide(map, assessment, now);
        return assessment;
    }

    private static bool Decide(Map map, WildlifeAssessment assessment, int now)
    {
        if (!Engagement.Ready) return assessment.MarginEngage;
        string margin = assessment.MarginEngage ? Engagement.Engage : Engagement.Retreat;
        string mode = Engagement.Mode;
        EngagementSegment segment = Current(Key(map, Engagement.Wild), now);
        if (segment == null && !ColonyNeeds.ColonistsOf(map).Any(p => p.Spawned && !p.Downed)) return false;
        if (segment == null) return Open(map, assessment, now, ++encounters, 0, margin, mode, Engagement.Wild).Action == Engagement.Engage;
        segment.Tick = now;
        Join(segment, assessment);
        if (segment.Mode == Engagement.Explore && mode == Engagement.Explore) return segment.Action == Engagement.Engage && assessment.Side.Count > 0;
        string want = assessment.Side.Count == 0 ? Engagement.Retreat
            : mode == Engagement.Decide ? Engagement.Choose(Features(map, assessment)).Action ?? margin : margin;
        if (want == segment.Action) return want == Engagement.Engage;
        if (assessment.Side.Count > 0 && segment.Composition == Composition(map, assessment)) return segment.Action == Engagement.Engage;
        if (segment.Index + 1 >= Engagement.Contract.SegmentsPerEncounter)
        {
            segment.Switches++;
            segment.Action = want;
            return want == Engagement.Engage;
        }
        Close(segment, "switched", now);
        return Open(map, assessment, now, segment.Encounter, segment.Index + 1, margin, mode, Engagement.Wild).Action == Engagement.Engage;
    }

    private static void Join(EngagementSegment segment, WildlifeAssessment assessment)
    {
        foreach (WildlifeThreat threat in assessment.Threats)
            if (segment.Animals.Add(threat.Animal)) segment.Kinds.Add(threat.Animal.RaceProps.Animal ? Telemetry.AnimalKind(threat.Animal) : Telemetry.KillerOf(threat.Animal));
    }

    private static int Key(Map map, string context) => map.uniqueID * 3 + (context == Engagement.Tame ? 1 : context == Break ? 2 : 0);

    private static EngagementSegment Current(int key, int now)
    {
        if (!open.TryGetValue(key, out EngagementSegment segment)) return null;
        string status = segment.Tick > now ? "interrupted" : Status(segment, now, false);
        if (status == "open") return segment;
        Close(segment, status, now);
        return null;
    }

    internal static string Committed(Pawn attacker)
    {
        if (!Engagement.Ready || Engagement.Mode != Engagement.Explore || attacker.Map == null) return null;
        Assess(attacker.Map);
        return open.TryGetValue(Key(attacker.Map, MentalCrisis.Context(attacker)), out EngagementSegment segment) && segment.Mode == Engagement.Explore ? segment.Action : null;
    }

    internal static int Encounter(Pawn attacker) => attacker.Map != null && open.TryGetValue(Key(attacker.Map, MentalCrisis.Context(attacker)), out EngagementSegment segment) ? segment.Encounter : 0;

    private static void TrackTame(Map map, int now)
    {
        Calming.Track(map, now);
        TrackCrisis(map, now, Engagement.Tame);
        TrackCrisis(map, now, Break);
    }

    private static void TrackCrisis(Map map, int now, string context)
    {
        if (!Engagement.Ready) return;
        int key = Key(map, context);
        EngagementSegment segment = Current(key, now);
        List<Pawn> attackers = MentalCrisis.Attackers(map).Where(p => MentalCrisis.Context(p) == context).ToList();
        if (attackers.Count == 0 || segment == null && !ColonyNeeds.ColonistsOf(map).Any(p => p.Spawned && !p.Downed && !p.InAggroMentalState)) return;
        var assessment = new WildlifeAssessment { Map = map, Tick = now };
        foreach (Pawn animal in attackers)
        {
            Pawn target = PostureActions.PreyOf(animal);
            bool caught = target != null && target.Faction == Faction.OfPlayer && (target.Downed
                || animal.Position.AdjacentTo8WayOrInside(target.Position) && target.GetStatValue(StatDefOf.MoveSpeed) <= animal.GetStatValue(StatDefOf.MoveSpeed));
            assessment.Threats.Add(new WildlifeThreat { Animal = animal, Target = target, Caught = caught, Fighter = Readiness.Of(animal, ShootTuning.MeleeRange) with { Dps = 0f } });
        }
        foreach (Pawn colonist in ColonyNeeds.ColonistsOf(map))
        {
            WildlifeThreat nearest = Fightable(colonist, assessment.Threats);
            if (nearest == null) continue;
            assessment.Responders.Add(colonist);
            assessment.Distances.Add(colonist.Position.DistanceTo(nearest.Animal.Position));
            assessment.Side.Add(Readiness.Of(colonist, ShootTuning.MeleeRange) with { Dps = 0f });
        }
        assessment.Caught = assessment.Threats.Any(t => t.Caught);
        (assessment.Odds, assessment.Capacity, assessment.Threat) = Readiness.Score(assessment.Side, assessment.Threats.Sum(t => t.Fighter.Melee),
            assessment.Threats.Sum(t => t.Fighter.Hp), ShootTuning.MeleeRange);
        List<string> plans = attackers.Select(MentalCrisis.MarginPlan).ToList();
        string margin = plans.Contains(Calming.Calm) ? Calming.Calm : plans.Contains(Engagement.Engage) ? Engagement.Engage : Engagement.Retreat;
        bool calmable = attackers.Any(a => Calming.Options(a).Count > 0);
        if (segment == null)
        {
            Open(map, assessment, now, ++encounters, 0, margin, Engagement.Mode, context, calmable);
            return;
        }
        segment.Tick = now;
        Join(segment, assessment);
        if (margin == segment.Action || segment.Mode == Engagement.Explore && Engagement.Mode == Engagement.Explore) return;
        if (segment.Index + 1 >= Engagement.Contract.SegmentsPerEncounter)
        {
            segment.Switches++;
            segment.Action = margin;
            return;
        }
        Close(segment, "switched", now);
        Open(map, assessment, now, segment.Encounter, segment.Index + 1, margin, Engagement.Mode, context, calmable);
    }

    private static string Composition(Map map, WildlifeAssessment assessment) =>
        $"{ColonyNeeds.ColonistsOf(map).Count(p => p.Spawned && !p.Downed && !p.Dead)}/{assessment.Threats.Count(t => t.Animal.Spawned && !t.Animal.Downed && !t.Animal.Dead)}";

    private static EngagementSegment Open(Map map, WildlifeAssessment assessment, int now, int encounter, int index, string margin, string mode, string context, bool calmable = false)
    {
        double[] features = Features(map, assessment);
        EngagementChoice model = Engagement.Choose(features, context);
        var segment = new EngagementSegment
        {
            Map = map, Key = Key(map, context), Context = context, Encounter = encounter, Index = index, Opened = now, Tick = now, Mode = mode, MarginAction = margin, Odds = assessment.Odds,
            Model = model, Features = features, Propensity = 1f, Calmable = calmable, Composition = Composition(map, assessment),
            Colonists = ColonyNeeds.ColonistsOf(map).Where(p => p.Spawned && !p.Downed && !p.InAggroMentalState).ToList(),
        };
        CombatState combat = CombatState.For(map);
        segment.Taken = segment.Colonists.ToDictionary(p => p.thingIDNumber, p => combat?.Track(p).Taken ?? 0f);
        Join(segment, assessment);
        if (assessment.Side.Count == 0)
        {
            segment.Basis = "forced";
            segment.Action = Engagement.Retreat;
        }
        else if (context != Engagement.Wild && mode != Engagement.Explore)
        {
            segment.Basis = "subdue_margins";
            segment.Action = margin;
        }
        else if (mode == Engagement.Explore)
        {
            if (index == 0) explore = new Random(Gen.HashCombineInt(Gen.HashCombineInt(map.uniqueID, now), encounter));
            List<string> others = new[] { Engagement.Engage, Engagement.Retreat }.Concat(calmable ? new[] { Calming.Calm } : Array.Empty<string>())
                .Where(a => a != margin).ToList();
            float flip = Engagement.Contract.Exploration / 2f;
            double roll = explore.NextDouble();
            int pick = roll < flip ? Math.Min(others.Count - 1, (int)(roll / flip * others.Count)) : -1;
            segment.Basis = "explore";
            segment.Action = pick >= 0 ? others[pick] : margin;
            segment.Propensity = pick >= 0 ? flip / others.Count : 1f - flip;
        }
        else if (mode == Engagement.Decide && model.Action != null)
        {
            segment.Basis = "model";
            segment.Action = model.Action;
        }
        else
        {
            segment.Basis = "margins";
            segment.Action = margin;
        }
        open[segment.Key] = segment;
        return segment;
    }

    private static string Status(EngagementSegment segment, int now, bool ended)
    {
        if (!segment.Animals.Any(a => Left(a, segment.Context))) return "resolved";
        if (segment.Colonists.All(p => p.Dead || p.Downed || !p.Spawned || p.Map != segment.Map)) return "colonists_down";
        if (now - segment.Opened >= Engagement.Contract.HorizonTicks) return "horizon";
        return ended ? "interrupted" : "open";
    }

    private static bool Left(Pawn animal, string context) => animal.Spawned && !animal.Dead && !animal.Downed
        && (context != Engagement.Wild ? animal.InAggroMentalState : Hostile(animal));

    internal static void Finish(Map map, int now)
    {
        if (map == null) return;
        Calming.Finish(map, now);
        foreach (string context in new[] { Engagement.Wild, Engagement.Tame, Break })
            if (open.TryGetValue(Key(map, context), out EngagementSegment segment)) Close(segment, Status(segment, now, true), now);
    }

    private static void Close(EngagementSegment segment, string status, int now)
    {
        open.Remove(segment.Key);
        if (status == "open") status = "interrupted";
        CombatState combat = CombatState.For(segment.Map);
        segment.Colonists.RemoveAll(segment.Animals.Contains);
        int killed = segment.Colonists.Count(p => p.Dead);
        int downed = segment.Colonists.Count(p => !p.Dead && p.Downed);
        float taken = segment.Colonists.Sum(p => Math.Max(0f, (combat?.Track(p).Taken ?? 0f) - segment.Taken.GetValueOrDefault(p.thingIDNumber)));
        int left = segment.Animals.Count(a => Left(a, segment.Context));
        bool censored = status is "switched" or "interrupted";
        EngagementContract contract = Engagement.Contract;
        var record = new Dictionary<string, object>
        {
            ["encounter"] = segment.Encounter,
            ["segment"] = segment.Index,
            ["context"] = segment.Context,
            ["threat_kinds"] = segment.Kinds.OrderBy(k => k, StringComparer.Ordinal).ToList(),
            ["hunt_marked"] = segment.Animals.Count(p => p.Spawned && segment.Map.designationManager.DesignationOn(p, DesignationDefOf.Hunt) != null),
            ["map"] = segment.Map.uniqueID,
            ["tick"] = segment.Opened,
            ["ticks"] = now - segment.Opened,
            ["mode"] = segment.Mode,
            ["basis"] = segment.Basis,
            ["action"] = segment.Action,
            ["propensity"] = segment.Propensity,
            ["margin_action"] = segment.MarginAction,
            ["odds"] = segment.Odds,
            ["model"] = Engagement.Model?.Id,
            ["model_action"] = segment.Model.Action,
            ["model_status"] = segment.Model.Status,
            ["predicted"] = segment.Model.Probabilities,
            ["utility"] = segment.Model.Utility,
            ["switches"] = segment.Switches,
            ["calmable"] = segment.Calmable,
            ["status"] = status,
            ["censored"] = censored,
            ["features"] = Enumerable.Range(0, segment.Features.Length).ToDictionary(i => contract.Features[i].Name, i => segment.Features[i]),
            ["animal_kinds"] = segment.Animals.Select(p => p.kindDef.defName).OrderBy(k => k, StringComparer.Ordinal).ToList(),
            ["outcome"] = new Dictionary<string, object>
            {
                ["colonists"] = segment.Colonists.Count, ["colonists_killed"] = killed, ["colonists_downed"] = downed,
                ["animals"] = segment.Animals.Count, ["animals_killed"] = segment.Animals.Count(p => p.Dead),
                ["animals_downed"] = segment.Animals.Count(p => !p.Dead && p.Downed), ["animals_left"] = left,
                ["damage_taken"] = Math.Round(taken, 4),
            },
            ["labels"] = censored ? null : new Dictionary<string, object> { ["killed"] = killed > 0, ["downed"] = killed + downed > 0, ["success"] = left == 0 && killed == 0 },
        };
        if (closed.Count >= contract.LogLimit)
        {
            closed.RemoveAt(0);
            dropped++;
        }
        closed.Add(record);
        Telemetry.RecordEngagement(segment.Map.uniqueID, record);
    }

    internal static Dictionary<string, object> Drain()
    {
        var result = new Dictionary<string, object> { ["records"] = closed.ToList(), ["calm"] = Calming.Drain(), ["dropped"] = dropped, ["open"] = open.Count, ["engagement"] = Engagement.Status() };
        closed.Clear();
        dropped = 0;
        return result;
    }

    private static double[] Features(Map map, WildlifeAssessment a)
    {
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map).Where(p => p.Spawned).ToList();
        List<Pawn> side = a.Responders.Count > 0 ? a.Responders : colonists.Where(p => !p.Downed).ToList();
        List<Pawn> animals = a.Threats.Select(t => t.Animal).ToList();
        float Mean(IEnumerable<float> values) => values.DefaultIfEmpty(0f).Average();
        float Share(Func<WildlifeThreat, bool> test) => a.Threats.Count(test) / (float)Math.Max(1, a.Threats.Count);
        float distance = a.Distances.Count > 0 ? a.Distances.Min()
            : colonists.Count == 0 ? 0f : colonists.Min(c => animals.Min(x => c.Position.DistanceTo(x.Position)));
        var values = new Dictionary<string, double>
        {
            ["odds"] = a.Odds,
            ["loss_prior"] = Readiness.Loss(a.Odds),
            ["capacity"] = a.Capacity,
            ["threat"] = a.Threat,
            ["responders"] = a.Responders.Count,
            ["colonists"] = colonists.Count,
            ["downed_colonists"] = colonists.Count(p => p.Downed),
            ["side_dps"] = a.Side.Sum(f => f.Dps),
            ["side_melee"] = a.Side.Sum(f => f.Melee),
            ["side_hp"] = a.Side.Sum(f => f.Hp),
            ["ranged_share"] = a.Side.Count == 0 ? 0f : a.Side.Count(f => f.Dps > f.Melee) / (float)a.Side.Count,
            ["colonist_armour"] = Mean(side.Select(Armour)),
            ["colonist_health"] = Mean(side.Select(p => p.health.summaryHealth.SummaryHealthPercent)),
            ["colonist_health_min"] = side.Count == 0 ? 0f : side.Min(p => p.health.summaryHealth.SummaryHealthPercent),
            ["colonist_food"] = Mean(side.Select(p => p.needs?.food?.CurLevelPercentage ?? 1f)),
            ["colonist_pain"] = Mean(side.Select(p => p.health.hediffSet.PainTotal)),
            ["colonist_speed"] = Mean(side.Select(p => p.GetStatValue(StatDefOf.MoveSpeed))),
            ["animals"] = animals.Count,
            ["animal_power"] = animals.Sum(p => p.kindDef.combatPower),
            ["animal_melee"] = a.Threats.Sum(t => t.Fighter.Melee),
            ["animal_hp"] = a.Threats.Sum(t => t.Fighter.Hp),
            ["animal_armour"] = Mean(animals.Select(p => p.GetStatValue(StatDefOf.ArmorRating_Sharp))),
            ["animal_health"] = Mean(animals.Select(p => p.health.summaryHealth.SummaryHealthPercent)),
            ["animal_speed"] = animals.Max(p => p.GetStatValue(StatDefOf.MoveSpeed)),
            ["animal_size"] = animals.Max(p => p.BodySize),
            ["distance"] = distance,
            ["caught"] = a.Caught ? 1 : 0,
            ["targets_colonist"] = Share(t => t.Target?.Faction == Faction.OfPlayer),
            ["aggro_share"] = Share(t => t.Animal.InAggroMentalState),
            ["predator_share"] = Share(t => t.Animal.CurJobDef == JobDefOf.PredatorHunt),
            ["refuge"] = Refuge(map),
        };
        return Engagement.Contract.Features.Select(f => values[f.Name]).ToArray();
    }

    private static int Refuge(Map map)
    {
        int now = Find.TickManager.TicksGame;
        if (refuges.TryGetValue(map.uniqueID, out (int tick, int cells) known) && now >= known.tick && now - known.tick < GenTicks.TickRareInterval) return known.cells;
        int cells = map.regionGrid.AllRooms.Where(room => room.ProperRoom && !room.PsychologicallyOutdoors && room.Role != null && room.Role != RoomRoleDefOf.None)
            .Sum(room => room.CellCount);
        refuges[map.uniqueID] = (now, cells);
        return cells;
    }

    private static float Armour(Pawn pawn) => pawn.GetStatValue(StatDefOf.ArmorRating_Sharp)
        + (pawn.apparel?.WornApparel.Sum(x => Math.Clamp(x.def.apparel.HumanBodyCoverage, 0f, 1f) * x.GetStatValue(StatDefOf.ArmorRating_Sharp)) ?? 0f);

    private static WildlifeThreat Fightable(Pawn colonist, List<WildlifeThreat> threats)
    {
        if (!colonist.Spawned || colonist.Dead || colonist.Downed || colonist.InMentalState || colonist.WorkTagIsDisabled(WorkTags.Violent)
            || !colonist.health.capacities.CapableOf(PawnCapacityDefOf.Moving))
        {
            return null;
        }
        return threats.Where(t => t.Animal.Spawned && t.Animal.Map == colonist.Map && colonist.CanReach(t.Animal, PathEndMode.Touch, Danger.Deadly))
            .OrderBy(t => t.Animal.Position.DistanceToSquared(colonist.Position)).FirstOrDefault();
    }

    internal static bool Engaging(Map map, Pawn animal) => map != null && Assess(map) is { Engage: true } assessment && assessment.Covers(animal);

    internal static int Mark(Map map, ColonyMindComponent state, WildlifeAssessment assessment)
    {
        int marked = 0;
        foreach (WildlifeThreat threat in assessment.Threats.Where(t => t.Animal.Faction == null && Pressing(t)))
        {
            if (map.designationManager.DesignationOn(threat.Animal, DesignationDefOf.Hunt) != null) continue;
            map.designationManager.AddDesignation(new Designation(threat.Animal, DesignationDefOf.Hunt));
            state.wildlifeMarks.Add(threat.Animal.thingIDNumber);
            marked++;
        }
        return marked;
    }

    internal static int Unmark(Map map, ColonyMindComponent state, Func<Pawn, bool> lift)
    {
        int lifted = 0;
        foreach (int id in state.wildlifeMarks.ToList())
        {
            Pawn animal = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == id);
            if (animal != null && !animal.Dead && !lift(animal)) continue;
            state.wildlifeMarks.Remove(id);
            Designation hunt = animal == null ? null : map.designationManager.DesignationOn(animal, DesignationDefOf.Hunt);
            if (hunt == null || animal.Dead) continue;
            map.designationManager.RemoveDesignation(hunt);
            lifted++;
        }
        return lifted;
    }

    private static Func<Pawn, bool, Pawn> preyOf;
    private static readonly Dictionary<int, (string composition, bool hunt)> forecasts = new();

    internal static int Forecast(Map map, int now)
    {
        if (now % GenDate.TicksPerHour != 0) return 0;
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map).Where(p => p.Spawned && !p.Dead).ToList();
        if (colonists.Count == 0) return 0;
        preyOf ??= AccessTools.MethodDelegate<Func<Pawn, bool, Pawn>>(AccessTools.Method(typeof(FoodUtility), "BestPawnToHuntForPredator"));
        Func<Pawn, float> huntLoss = FoodSecurity.HuntRisk(colonists, map);
        float horizon = ColonyDecisionContract.Current.AttemptTimeoutTicks;
        int marked = 0;
        foreach (Pawn predator in map.mapPawns.AllPawnsSpawned.Where(p => p.RaceProps.predator && p.Faction == null && !p.Dead && !p.Downed && !p.InMentalState
            && !p.Position.Fogged(map) && p.needs?.food != null && map.designationManager.DesignationOn(p, DesignationDefOf.Hunt) == null).ToList())
        {
            if (preyOf(predator, false) is not Pawn prey || !prey.IsColonist) continue;
            Need_Food food = predator.needs.food;
            float fall = food.FoodFallPerTickAssumingCategory(HungerCategory.Fed);
            float ticks = Math.Max(0f, food.CurLevelPercentage - predator.RaceProps.FoodLevelPercentageWantEat) * food.MaxLevel / Math.Max(1e-6f, fall);
            if (ticks > horizon) continue;
            var threat = new WildlifeAssessment { Map = map };
            threat.Threats.Add(new WildlifeThreat { Animal = predator });
            string composition = Composition(map, threat);
            if (forecasts.TryGetValue(predator.thingIDNumber, out var known) && known.composition == composition && !known.hunt) continue;
            float attack = FoodSecurity.FightLoss(colonists, predator);
            bool hunt = huntLoss != null && huntLoss(predator) < attack && Huntable(predator, colonists);
            if (forecasts.Count > 512) forecasts.Clear();
            forecasts[predator.thingIDNumber] = (composition, hunt);
            if (Gym.GymBoot.Active) Log.Message($"{MindsMod.Tag} predator {predator.def.defName} would hunt {prey.LabelShort} in {ticks / GenDate.TicksPerHour:0} h, attack loss {attack:0.00}, hunt loss {(huntLoss == null ? -1f : huntLoss(predator)):0.00}, {(hunt ? "hunt" : "leave")}");
            if (!hunt) continue;
            map.designationManager.AddDesignation(new Designation(predator, DesignationDefOf.Hunt));
            marked++;
        }
        return marked;
    }

    internal static bool Quarry(Pawn animal, List<Pawn> colonists, Map map)
    {
        Func<Pawn, float> risk = FoodSecurity.HuntRisk(colonists, map);
        return risk != null && risk(animal) <= FoodSecurity.SafeHuntLoss && Huntable(animal, colonists);
    }

    internal static bool Huntable(Pawn animal, List<Pawn> colonists)
    {
        if (!colonists.Any(p => p.Ideo?.IsVeneratedAnimal(animal) == true)) return true;
        Pawn hunter = PawnPick.Best(colonists, WorkTypeDefOf.Hunting, animal.Position);
        if (hunter == null) return false;
        IdeoForecast cost = IdeoValues.Forecast(hunter, HistoryEventDefOf.HuntedVeneratedAnimal, colonists);
        return !cost.Unwilling && cost.Self + cost.Witness >= 0f;
    }

    internal static int Settle(Map map, ColonyMindComponent state)
    {
        if (!ThreatResponse.Acting) Forecast(map, Find.TickManager.TicksGame);
        if (state.wildlifeMarks.Count == 0) return 0;
        WildlifeAssessment assessment = Assess(map);
        return Unmark(map, state, animal => !animal.Downed && (!assessment.Engage || !Hostile(animal)));
    }

    internal static bool Responding(Pawn pawn) => issued.TryGetValue(pawn.thingIDNumber, out Job job) && pawn.CurJob == job;

    internal static Job Respond(Pawn pawn)
    {
        if (pawn.Map == null || pawn.Faction != Faction.OfPlayer || !ColonyMindComponent.Enabled || !Free(pawn)) return null;
        WildlifeAssessment assessment = Assess(pawn.Map);
        if (!assessment.Engage || !assessment.Responders.Contains(pawn)) return null;
        WildlifeThreat threat = Fightable(pawn, assessment.Threats.Where(t => t.Animal.Faction == null && Pressing(t)).ToList());
        Job job = threat == null ? null : EngageJob(pawn, threat.Animal);
        if (job != null && noted.Add(pawn.thingIDNumber))
        {
            string odds = assessment.Odds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            Narrative.Chronicle.Add(Narrative.Chronicle.Decision, pawn, "Minds_DoFight".Translate(threat.Animal.LabelShort).Resolve().CapitalizeFirst() + ".",
                "Minds_ConcernOdds".Translate(assessment.Responders.Count, threat.Animal.LabelShort, odds).Resolve());
        }
        return job;
    }

    private static bool Pressing(WildlifeThreat threat)
    {
        return threat.Target?.Faction == Faction.OfPlayer || threat.Animal.Map.areaManager.Home[threat.Animal.Position] || Guards(threat.Animal);
    }

    private static bool Guards(Pawn animal)
    {
        float clear = PostureContract.TriageClearCells;
        return animal.Map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer).Any(p => p.Downed && p.RaceProps.Humanlike && p.Position.InHorDistOf(animal.Position, clear));
    }

    internal static int Dispatch(Map map, int now)
    {
        WildlifeAssessment assessment = Assess(map);
        if (!assessment.Engage)
        {
            issued.Clear();
            noted.Clear();
            return 0;
        }
        int sent = 0;
        foreach (Pawn pawn in assessment.Responders)
        {
            if (!Free(pawn) || !pawn.Awake() || issued.TryGetValue(pawn.thingIDNumber, out Job last) && pawn.CurJob == last || PostureSeam.Engaged(pawn)) continue;
            Job job = Respond(pawn);
            if (job == null) continue;
            pawn.jobs.StartJob(job, JobCondition.InterruptForced, tag: JobTag.Misc);
            issued[pawn.thingIDNumber] = job;
            sent++;
        }
        return sent;
    }

    private static bool Free(Pawn pawn)
    {
        return Authority.Able(pawn) && !pawn.Drafted && pawn.jobs != null && !PawnUtility.PlayerForcedJobNowOrSoon(pawn) && pawn.carryTracker?.CarriedThing == null
            && !PostureActions.IsRescueJob(pawn.CurJob) && pawn.CurJobDef != JobDefOf.TendPatient && pawn.CurJobDef != JobDefOf.FeedPatient
            && CombatState.For(pawn.Map)?.Ward(pawn).ward == null;
    }

    private static Job EngageJob(Pawn pawn, Pawn animal)
    {
        Verb verb = pawn.TryGetAttackVerb(animal);
        if (verb == null) return null;
        int recheck = PlannerWeights.Crisis.SubdueRecheckTicks;
        Job job;
        if (verb.IsMeleeAttack)
        {
            job = JobMaker.MakeJob(JobDefOf.AttackMelee, animal);
        }
        else if (verb.CanHitTarget(animal))
        {
            job = JobMaker.MakeJob(JobDefOf.AttackStatic, animal);
            job.endIfCantShootTargetFromCurPos = true;
        }
        else
        {
            var request = new CastPositionRequest { caster = pawn, target = animal, verb = verb, maxRangeFromTarget = verb.verbProps.range, wantCoverFromTarget = false };
            if (!CastPositionFinder.TryFindCastPosition(request, out IntVec3 cell) || cell == pawn.Position) return null;
            job = JobMaker.MakeJob(JobDefOf.Goto, cell);
            job.locomotionUrgency = LocomotionUrgency.Sprint;
        }
        job.expiryInterval = recheck;
        job.checkOverrideOnExpire = true;
        return job;
    }
}
