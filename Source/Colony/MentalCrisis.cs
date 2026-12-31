using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal static class MentalCrisis
{
    private static Map attackersMap;
    private static int attackersTick = -1;
    private static readonly List<Pawn> attackers = new();
    private static readonly Dictionary<int, (int attacker, string key)> noted = new();
    private static readonly Dictionary<int, (int target, float mood, int tick, AbilityDef def)> comforting = new();
    private static readonly Dictionary<AbilityDef, (int count, float sum)> comforted = new();
    private const string GraveKind = "grave";
    private static readonly HashSet<(int map, IntVec3 cell)> graves = new();
    private static readonly Dictionary<int, List<Pawn>> groups = new();
    private static Map groupsMap;
    private static int groupsTick = -1;
    private static readonly Dictionary<int, string> plans = new();
    private static int plansTick = -1;

    static MentalCrisis()
    {
        GameReset.Register(() =>
        {
            attackersMap = null;
            attackersTick = -1;
            attackers.Clear();
            noted.Clear();
            comforting.Clear();
            comforted.Clear();
            graves.Clear();
            groups.Clear();
            groupsMap = null;
            groupsTick = -1;
            plans.Clear();
            plansTick = -1;
        });
    }

    internal static bool AggressiveAlly(Pawn other, Pawn viewer)
    {
        return other != viewer && other.Spawned && !other.Dead && !other.Downed && other.InAggroMentalState
            && other.Faction != null && other.Faction == viewer.Faction;
    }

    private static bool Dangerous(Pawn pawn)
    {
        return pawn.MentalState != null && (pawn.MentalState.ForceHostileTo(Faction.OfPlayer) || Victim(pawn) != null);
    }

    internal static List<Pawn> Attackers(Map map)
    {
        int now = Find.TickManager.TicksGame;
        if (map != attackersMap || now != attackersTick)
        {
            attackersMap = map;
            attackersTick = now;
            attackers.Clear();
            if (Faction.OfPlayer != null)
                attackers.AddRange(map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer).Where(p => (p.RaceProps.Humanlike || p.RaceProps.Animal) && !p.Dead && !p.Downed
                    && p.InAggroMentalState && Dangerous(p)));
        }
        return attackers;
    }

    private static Pawn Victim(Pawn attacker)
    {
        if (attacker.MentalState is MentalState_MurderousRage rage)
        {
            return rage.target;
        }
        return attacker.jobs?.curDriver is JobDriver_AttackMelee or JobDriver_AttackStatic && attacker.CurJob.targetA.Thing is Pawn target
            && target.Faction == Faction.OfPlayer && !target.InMentalState ? target : null;
    }

    internal static Job Respond(Pawn pawn)
    {
        if (!PlannerWeights.Ready || pawn.Map == null || pawn.Faction != Faction.OfPlayer || pawn.Drafted || pawn.Downed || pawn.InMentalState
            || PawnUtility.PlayerForcedJobNowOrSoon(pawn))
        {
            return null;
        }
        List<Pawn> breaking = Attackers(pawn.Map);
        if (breaking.Contains(pawn))
        {
            return null;
        }
        if (breaking.Count == 0)
        {
            foreach (Pawn target in Calming.Quiet(pawn.Map).Where(t => t != pawn))
            {
                (CalmOption option, string basis) = Calming.Choice(target);
                if (option?.Calmer == pawn && Talk(pawn, option, basis) is { } job)
                {
                    return job;
                }
            }
            return null;
        }
        CrisisWeights weights = PlannerWeights.Crisis;
        foreach (Pawn attacker in breaking.OrderBy(a => a.Position.DistanceToSquared(pawn.Position)))
        {
            if (Calmer(attacker) is { } calm)
            {
                if (calm.Calmer == pawn && Talk(pawn, calm, Wildlife.Committed(attacker) != null ? Engagement.Explore : Engagement.Margins) is { } job)
                {
                    return job;
                }
            }
            else if (Subduers(attacker, weights).Contains(pawn))
            {
                if (pawn.CurJobDef == JobDefOf.AttackMelee && pawn.CurJob.targetA.Thing == attacker)
                {
                    return pawn.CurJob;
                }
                Job subdue = JobMaker.MakeJob(JobDefOf.AttackMelee, attacker);
                subdue.killIncappedTarget = false;
                subdue.expiryInterval = weights.SubdueRecheckTicks;
                subdue.checkOverrideOnExpire = true;
                Note(pawn, attacker, "Minds_DoSubdue");
                return subdue;
            }
            if (Threatened(pawn, attacker, weights))
            {
                if (pawn.CurJobDef == JobDefOf.Flee && pawn.CurJob.targetB.Thing == attacker)
                {
                    return pawn.CurJob;
                }
                IntVec3 dest = CellFinderLoose.GetFleeDest(pawn, new List<Thing> { attacker }, weights.AvoidCells);
                if (dest.IsValid && dest != pawn.Position)
                {
                    Note(pawn, attacker, "Minds_DoAvoid");
                    return JobMaker.MakeJob(JobDefOf.Flee, dest, attacker);
                }
            }
        }
        return null;
    }

    internal static bool Spared(Pawn pawn)
    {
        if (!PlannerWeights.Ready || pawn.Map == null || pawn.Faction != Faction.OfPlayer || pawn.Drafted)
        {
            return false;
        }
        List<Pawn> breaking = Attackers(pawn.Map);
        if (breaking.Count == 0 || breaking.Contains(pawn))
        {
            return false;
        }
        float radius = Minds.PostureObservation.ThreatRadius;
        bool enemy = pawn.Map.mapPawns.AllPawnsSpawned.Any(other => !other.Dead && !other.Downed && other.Position.InHorDistOf(pawn.Position, radius)
            && other.HostileTo(pawn) && !AggressiveAlly(other, pawn));
        return !enemy && breaking.Any(attacker => Calmer(attacker) != null || Subduers(attacker, PlannerWeights.Crisis).Count > 0);
    }

    private static Job Talk(Pawn pawn, CalmOption calm, string basis)
    {
        if (pawn.CurJobDef == calm.Job.def && pawn.CurJob.targetA.Thing == calm.Target)
        {
            return pawn.CurJob;
        }
        Job talk = Calming.Fresh(calm);
        if (talk == null)
        {
            return null;
        }
        Calming.Issued(calm, basis);
        if (!noted.TryGetValue(pawn.thingIDNumber, out (int attacker, string key) last) || last != (calm.Target.thingIDNumber, Calming.Calm))
        {
            noted[pawn.thingIDNumber] = (calm.Target.thingIDNumber, Calming.Calm);
            DecisionRecord.Write(pawn, Concerns.Mood, "Minds_DoCalm".Translate(calm.Target.LabelShort, calm.Giver.label).Resolve(),
                "Minds_ConcernBreak".Translate(calm.Target.LabelShort, calm.Target.MentalStateDef?.label ?? "-").Resolve());
        }
        return talk;
    }

    private static void Note(Pawn pawn, Pawn attacker, string key)
    {
        if (noted.TryGetValue(pawn.thingIDNumber, out (int attacker, string key) last) && last.attacker == attacker.thingIDNumber && last.key == key)
        {
            return;
        }
        noted[pawn.thingIDNumber] = (attacker.thingIDNumber, key);
        DecisionRecord.Write(pawn, Concerns.Defense, key.Translate(attacker.LabelShort).Resolve(),
            "Minds_ConcernBreak".Translate(attacker.LabelShort, attacker.MentalStateDef?.label ?? "-").Resolve());
    }

    private static bool Threatened(Pawn pawn, Pawn attacker, CrisisWeights weights)
    {
        Pawn victim = Victim(attacker);
        if (victim != null && victim != pawn)
        {
            return false;
        }
        float reach = attacker.GetStatValue(StatDefOf.MoveSpeed) * weights.AvoidSeconds;
        return pawn.Position.InHorDistOf(attacker.Position, reach);
    }

    private static Fighter Hands(Pawn pawn) => Readiness.Of(pawn, ShootTuning.MeleeRange) with { Dps = 0f };

    internal static List<Pawn> Subduers(Pawn attacker, CrisisWeights weights)
    {
        int now = Find.TickManager.TicksGame;
        if (groupsTick != now || groupsMap != attacker.Map)
        {
            groups.Clear();
            groupsTick = now;
            groupsMap = attacker.Map;
        }
        if (groups.TryGetValue(attacker.thingIDNumber, out List<Pawn> cached))
        {
            return cached;
        }
        List<(Pawn pawn, Fighter hands)> willing = Volunteers(attacker);
        string action = Plan(attacker);
        List<Pawn> chosen = action != Engagement.Engage ? new List<Pawn>()
            : Wildlife.Committed(attacker) != null ? willing.Select(w => w.pawn).ToList() : Group(attacker, willing, weights);
        groups[attacker.thingIDNumber] = chosen;
        return chosen;
    }

    internal static List<Pawn> MarginSubduers(Pawn attacker, CrisisWeights weights) => Group(attacker, Volunteers(attacker), weights);

    internal static string Context(Pawn attacker) => attacker.RaceProps.Animal ? Engagement.Tame : Wildlife.Break;

    internal static string Plan(Pawn attacker) => Wildlife.Committed(attacker) ?? MarginPlan(attacker);

    internal static string MarginPlan(Pawn attacker)
    {
        int now = Find.TickManager.TicksGame;
        if (plansTick != now)
        {
            plans.Clear();
            plansTick = now;
        }
        if (!plans.TryGetValue(attacker.thingIDNumber, out string plan)) plans[attacker.thingIDNumber] = plan = Decide(attacker);
        return plan;
    }

    private static string Decide(Pawn attacker)
    {
        List<(Pawn pawn, Fighter hands)> willing = Volunteers(attacker);
        string fallback = Group(attacker, willing, PlannerWeights.Crisis).Count > 0 ? Engagement.Engage : Engagement.Retreat;
        (CalmOption best, double utility) = BestCalm(attacker);
        if (best == null) return fallback;
        double alternative = Expected(Context(attacker), fallback, WholeOdds(attacker, willing), Helpless(attacker)) ?? 0;
        return utility >= alternative ? Calming.Calm : fallback;
    }

    private static (CalmOption option, double utility) BestCalm(Pawn attacker)
    {
        CalmOption best = null;
        double utility = double.NegativeInfinity;
        foreach (CalmOption option in Calming.Options(attacker))
        {
            Dictionary<string, double> p = Calming.Estimate(option);
            if (p == null) continue;
            double u = Calming.Utility(p);
            if (u > utility || u == utility && best != null && option.Calmer.thingIDNumber < best.Calmer.thingIDNumber) (best, utility) = (option, u);
        }
        return (best, utility);
    }

    internal static CalmOption Calmer(Pawn attacker)
    {
        if (Plan(attacker) != Calming.Calm) return null;
        List<CalmOption> options = Calming.Options(attacker);
        if (options.Count == 0) return null;
        if (Wildlife.Committed(attacker) == null) return BestCalm(attacker).option;
        int pick = Math.Abs(Gen.HashCombineInt(attacker.thingIDNumber, Wildlife.Encounter(attacker))) % options.Count;
        return options.OrderBy(o => o.Calmer.thingIDNumber).ThenBy(o => o.Giver.defName, StringComparer.Ordinal).ElementAt(pick);
    }

    internal static float WholeOdds(Pawn attacker, List<(Pawn pawn, Fighter hands)> willing = null)
    {
        Fighter enemy = Hands(attacker);
        return Readiness.Score((willing ?? Volunteers(attacker)).Select(w => w.hands), enemy.Melee, enemy.Hp, ShootTuning.MeleeRange).readiness;
    }

    internal static double? Expected(string context, string action, float odds, bool helpless)
    {
        CrisisOutcomes file = Calming.Outcomes;
        Dictionary<string, float> utility = Engagement.Contract?.Utility;
        if (utility == null || file?.Contexts == null || !file.Contexts.TryGetValue(context, out CrisisCurve curve)
            || curve.Actions == null || !curve.Actions.TryGetValue(action, out Dictionary<string, double[]> heads)) return null;
        double x = Math.Log(Math.Max(0.05, odds));
        return heads.Where(h => utility.ContainsKey(h.Key)).Sum(h => utility[h.Key] / (1 + Math.Exp(-(h.Value[0] + h.Value[1] * x + h.Value[2] * (helpless ? 1 : 0)))));
    }

    private static readonly Dictionary<(string, bool), float> margins = new();

    private static float Margin(string context, bool helpless, CrisisWeights weights)
    {
        if (margins.TryGetValue((context, helpless), out float known)) return known;
        float margin = Calming.Outcomes?.Contexts?.GetValueOrDefault(context)?.Margins?.TryGetValue(helpless ? "caught" : "free", out float logged) == true
            ? logged : helpless ? weights.ProtectMargin : weights.SubdueMargin;
        margins[(context, helpless)] = margin;
        return margin;
    }

    private static List<(Pawn pawn, Fighter hands)> Volunteers(Pawn attacker) => attacker.Map.mapPawns.FreeColonistsSpawned
        .Where(p => p != attacker && Willing(p, attacker)).Select(p => (p, Hands(p)))
        .OrderByDescending(entry => entry.p.CurJobDef == JobDefOf.AttackMelee && entry.p.CurJob.targetA.Thing == attacker)
        .ThenByDescending(entry => entry.Item2.Melee * entry.Item2.Hp).ThenBy(entry => entry.p.thingIDNumber).ToList();

    private static List<Pawn> Group(Pawn attacker, List<(Pawn pawn, Fighter hands)> willing, CrisisWeights weights)
    {
        float need = Margin(Context(attacker), Helpless(attacker), weights);
        Fighter enemy = Hands(attacker);
        var chosen = new List<Pawn>();
        var side = new List<Fighter>();
        foreach ((Pawn candidate, Fighter hands) in willing)
        {
            chosen.Add(candidate);
            side.Add(hands);
            if (Readiness.Score(side, enemy.Melee, enemy.Hp, ShootTuning.MeleeRange).readiness >= need)
            {
                return chosen;
            }
        }
        return new List<Pawn>();
    }

    internal static bool Helpless(Pawn attacker)
    {
        Pawn victim = Victim(attacker);
        return victim != null && (victim.Downed || !victim.health.capacities.CapableOf(PawnCapacityDefOf.Moving)
            || victim.GetStatValue(StatDefOf.MoveSpeed) <= attacker.GetStatValue(StatDefOf.MoveSpeed));
    }

    private static bool Willing(Pawn pawn, Pawn attacker)
    {
        return !pawn.Downed && !pawn.Drafted && !pawn.InMentalState && !pawn.WorkTagIsDisabled(WorkTags.Violent)
            && pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation) && pawn.health.capacities.CapableOf(PawnCapacityDefOf.Moving)
            && !PawnUtility.PlayerForcedJobNowOrSoon(pawn) && pawn.CanReach(attacker, PathEndMode.Touch, Danger.Deadly);
    }

    internal static int RescueBeforeHarm(Map map)
    {
        List<Pawn> hostiles = map.mapPawns.AllPawnsSpawned.Where(p => (p.RaceProps.Humanlike && !p.Dead && !p.Downed && p.HostileTo(Faction.OfPlayer)) || Wildlife.Hostile(p)).ToList();
        if (hostiles.Count == 0)
        {
            return 0;
        }
        ColonyMindComponent state = ColonyMindComponent.For(map);
        if (state == null)
        {
            return 0;
        }
        float lead = PlannerWeights.Crisis.RescueLead;
        int now = Find.TickManager.TicksGame;
        int sent = 0;
        foreach (Pawn ally in ColonyNeeds.ColonistsOf(map).Where(p => p.Spawned && p.Downed && !p.InBed() && !Carried(map, p)))
        {
            if (!state.cooldowns.Ready(Cooldowns.Rescue, now, GenDate.TicksPerHour, ally.thingIDNumber))
            {
                continue;
            }
            Pawn nearest = hostiles.MinBy(h => Ticks(h, ally));
            float threat = Ticks(nearest, ally);
            Pawn rescuer = ColonyNeeds.ColonistsOf(map).Where(p => Rescuer(p, ally)).OrderBy(p => Ticks(p, ally)).FirstOrDefault();
            if (rescuer == null || Ticks(rescuer, ally) * lead >= threat)
            {
                continue;
            }
            Building_Bed bed = RestUtility.FindBedFor(ally, rescuer, checkSocialProperness: false);
            if (bed == null)
            {
                continue;
            }
            Job job = JobMaker.MakeJob(JobDefOf.Rescue, ally, bed);
            job.count = 1;
            if (rescuer.jobs.TryTakeOrderedJob(job, JobTag.Misc, requestQueueing: false))
            {
                job.playerForced = false;
                state.cooldowns.Mark(Cooldowns.Rescue, now, ally.thingIDNumber);
                DecisionRecord.Write(rescuer, Concerns.Hospital, "Minds_DoRescue".Translate(ally.LabelShort).Resolve(),
                    "Minds_ConcernKidnap".Translate(ally.LabelShort, nearest.LabelDefinite()).Resolve());
                sent++;
            }
        }
        return sent;
    }

    internal static int Prevent(Map map, int now)
    {
        if (!PlannerWeights.Ready || !ColonyDecisionContract.Ready) return 0;
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        Settle(colonists, now);
        ObjectiveSpec spec = ObjectiveModel.PawnObjectives.FirstOrDefault(o => o.Value == "mood");
        if (spec == null) return 0;
        int sent = Bury(map, colonists);
        var risk = colonists.Where(p => Authority.Able(p) && p.needs?.mood != null && !comforting.Values.Any(c => c.target == p.thingIDNumber))
            .Select(p => (pawn: p, state: ObjectiveModel.State(spec, ObjectiveModel.Observe(p)))).Where(e => e.state.Demand > 0f).OrderByDescending(e => e.state.Demand).ToList();
        foreach ((Pawn target, ObjectiveState state) in risk)
        {
            (Pawn giver, Ability ability, float relief) best = (null, null, 0f);
            foreach (Pawn giver in colonists.Where(p => p != target && !comforting.ContainsKey(p.thingIDNumber) && CapabilityPlanner.CanInterrupt(p)))
            {
                foreach (Ability ability in giver.abilities?.AllAbilitiesForReading ?? new List<Ability>())
                {
                    float relief = Relief(ability, target);
                    if (relief > best.relief && ability.CanCast.Accepted && ability.CanApplyOn((LocalTargetInfo)target)
                        && giver.CanReach(target, PathEndMode.Touch, Danger.Some)) best = (giver, ability, relief);
                }
            }
            if (best.giver == null) continue;
            Job job = best.ability.GetJob(target, target);
            if (!best.giver.jobs.TryTakeOrderedJob(job, JobTag.Misc, requestQueueing: false)) continue;
            job.playerForced = false;
            comforting[best.giver.thingIDNumber] = (target.thingIDNumber, state.Current, now, best.ability.def);
            DecisionRecord.Write(best.giver, Concerns.Mood, "Minds_DoComfort".Translate(best.ability.def.label, target.LabelShort).Resolve(),
                "Minds_ConcernComfort".Translate(target.LabelShort, state.Current.ToStringPercent(), state.Lower.ToStringPercent()).Resolve());
            sent++;
        }
        return sent;
    }

    private static float Relief(Ability ability, Pawn target)
    {
        if (ability.EffectComps == null) return 0f;
        float relief = 0f;
        foreach (CompAbilityEffect comp in ability.EffectComps)
        {
            if (comp is not CompAbilityEffect_Counsel counsel || !counsel.Valid((LocalTargetInfo)target)) continue;
            var thoughts = new List<Thought>();
            target.needs.mood.thoughts.GetAllMoodThoughts(thoughts);
            float worst = thoughts.OfType<Thought_Memory>().Select(t => t.MoodOffset()).Where(o => o <= counsel.Props.minMoodOffset).DefaultIfEmpty(0f).Min();
            float chance = System.Math.Clamp(counsel.ChanceForPawn(target), 0f, 1f);
            relief += chance * (worst < 0f ? -worst : Effect(ThoughtDefOf.Counselled_MoodBoost)) + (1f - chance) * Effect(counsel.Props.failedThoughtRecipient);
        }
        (int count, float sum) seen = comforted.GetValueOrDefault(ability.def);
        return seen.count >= ColonyDecisionContract.Current.Learning.MinimumActionSamples ? System.Math.Min(relief, seen.sum / seen.count) : relief;
    }

    private static float Effect(ThoughtDef def) => def?.stages?.FirstOrDefault()?.baseMoodEffect ?? 0f;

    private static int Bury(Map map, List<Pawn> colonists)
    {
        List<Corpse> unburied = map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>().Where(Alert_ColonistLeftUnburied.IsCorpseOfColonist).ToList();
        List<Building_CorpseCasket> caskets = map.listerBuildings.allBuildingsColonist.OfType<Building_CorpseCasket>().Where(c => c.Spawned && !c.HasAnyContents).ToList();
        Reserve(map, caskets, unburied.FirstOrDefault());
        if (unburied.Count == 0) return 0;
        int pending = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
            .Count(t => t.Faction == Faction.OfPlayer && t.def.entityDefToBuild is ThingDef built && Casket(built));
        int wanted = unburied.Count - caskets.Count(c => unburied.Any(c.Accepts)) - pending;
        if (wanted <= 0 || !(BurialRelief(map, colonists, unburied) > 0f)) return 0;
        ThingDef def = DefDatabase<ThingDef>.AllDefsListForReading.Where(d => Casket(d) && d.BuildableByPlayer && d.IsResearchFinished && !d.MadeFromStuff)
            .OrderBy(d => d.CostList?.Sum(c => c.count) ?? 0).ThenBy(d => d.GetStatValueAbstract(StatDefOf.WorkToBuild)).FirstOrDefault();
        ColonyMindComponent state = ColonyMindComponent.For(map);
        if (def == null || state == null) return 0;
        Pawn speaker = Authority.Speaker(colonists, state.speakerId);
        Pawn actor = Authority.Moralist(colonists, Authority.Leader(colonists, speaker))?.Pawn ?? PawnPick.Best(colonists, WorkTypeDefOf.Construction)
            ?? speaker ?? colonists.FirstOrDefault(Authority.Able);
        if (actor == null) return 0;
        IntVec3 anchor = BuildPlanner.Anchor(map);
        int now = Find.TickManager.TicksGame;
        int placed = 0;
        foreach (var site in SiteSearch.Footprints(map, SiteSearch.Radial(map, anchor, GenRadial.MaxRadialPatternRadius - 1f), def, new[] { def.defaultPlacingRot },
            rect => rect.Cells.All(c => !c.Fogged(map) && c.GetRoom(map)?.PsychologicallyOutdoors != false && map.zoneManager.ZoneAt(c) == null),
            reach: c => colonists.Any(p => p.CanReach(c, PathEndMode.Touch, Danger.Some))))
        {
            if (placed >= wanted) break;
            if (BuildService.Place(state, def, null, site.cell, site.rot, GraveKind, actor.thingIDNumber, now) == null) continue;
            graves.Add((map.uniqueID, site.cell));
            placed++;
        }
        if (placed > 0)
        {
            DecisionRecord.Write(actor, Concerns.Mood, "Minds_DoBury".Translate(placed, Find.ActiveLanguageWorker.Pluralize(def.label, placed)).Resolve(),
                "Minds_ConcernBury".Translate(unburied.Count).Resolve());
        }
        return placed;
    }

    internal static float UnburiedCost(Map map, List<Pawn> colonists)
    {
        List<Corpse> unburied = map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>().Where(Alert_ColonistLeftUnburied.IsCorpseOfColonist).ToList();
        float margin = ObjectiveModel.PawnObjectives.FirstOrDefault(o => o.Value == "mood")?.Margin ?? 0f;
        if (unburied.Count == 0 || colonists.Count == 0 || !(margin > 0f)) return 0f;
        return BurialRelief(map, colonists, unburied) / colonists.Count / 100f / margin;
    }

    private static bool Casket(ThingDef def) => def?.thingClass != null && typeof(Building_CorpseCasket).IsAssignableFrom(def.thingClass);

    private static float BurialRelief(Map map, List<Pawn> colonists, List<Corpse> corpses)
    {
        var held = new List<(Pawn pawn, Thought thought, float offset)>();
        foreach (Pawn pawn in colonists.Where(p => p.needs?.mood != null))
        {
            var groups = new List<Thought>();
            pawn.needs.mood.thoughts.GetDistinctMoodThoughtGroups(groups);
            held.AddRange(groups.Where(t => t is Thought_Situational && t is not ISocialThought && t.def.Worker != null)
                .Select(t => (pawn, t, pawn.needs.mood.thoughts.MoodOffsetOfGroup(t))).Where(e => e.Item3 < 0f));
        }
        if (held.Count == 0) return 0f;
        foreach (Corpse corpse in corpses) map.listerThings.Remove(corpse);
        try
        {
            return held.Where(e => !e.thought.def.Worker.CurrentState(e.pawn).Active).Sum(e => -e.offset);
        }
        catch (System.Exception)
        {
            return 0f;
        }
        finally
        {
            foreach (Corpse corpse in corpses) map.listerThings.Add(corpse);
        }
    }

    private static void Reserve(Map map, List<Building_CorpseCasket> caskets, Corpse sample)
    {
        if (sample == null) return;
        foreach (Building_CorpseCasket casket in caskets.Where(c => graves.Remove((map.uniqueID, c.Position))))
        {
            ThingFilter filter = casket.GetStoreSettings()?.filter;
            if (filter == null) continue;
            foreach (SpecialThingFilterDef special in DefDatabase<SpecialThingFilterDef>.AllDefsListForReading.Where(s => s.parentCategory != null && sample.def.thingCategories?.Contains(s.parentCategory) == true))
                filter.SetAllow(special, special.Worker.Matches(sample));
        }
    }

    private static void Settle(List<Pawn> colonists, int now)
    {
        foreach (int giver in comforting.Keys.ToList())
        {
            (int target, float mood, int tick, AbilityDef def) = comforting[giver];
            if (now - tick < GenDate.TicksPerHour) continue;
            comforting.Remove(giver);
            Pawn pawn = colonists.FirstOrDefault(p => p.thingIDNumber == target);
            if (pawn?.needs?.mood == null || pawn.InMentalState) continue;
            (int count, float sum) seen = comforted.GetValueOrDefault(def);
            comforted[def] = (seen.count + 1, seen.sum + (pawn.needs.mood.CurLevel - mood) * 100f);
        }
    }

    private static float Ticks(Pawn mover, Pawn target)
    {
        return mover.Position.DistanceTo(target.Position) * 60f / System.Math.Max(0.1f, mover.GetStatValue(StatDefOf.MoveSpeed));
    }

    private static bool Carried(Map map, Pawn ally)
    {
        return map.mapPawns.AllPawnsSpawned.Any(p => p.CurJob != null && p.CurJob.targetA.Thing == ally && p.CurJobDef is { } def
            && (def == JobDefOf.Rescue || def == JobDefOf.Capture || def == JobDefOf.Kidnap || def == JobDefOf.CarryDownedPawnToExit || def == JobDefOf.CarryDownedPawnDrafted));
    }

    private static bool Rescuer(Pawn pawn, Pawn ally)
    {
        return pawn != ally && Authority.Able(pawn) && !pawn.Drafted && pawn.jobs != null && !PawnUtility.PlayerForcedJobNowOrSoon(pawn)
            && pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation) && pawn.carryTracker?.CarriedThing == null
            && !Minds.PostureSeam.Engaged(pawn) && pawn.CanReserveAndReach(ally, PathEndMode.OnCell, Danger.Deadly);
    }
}
