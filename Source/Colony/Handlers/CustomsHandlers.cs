using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Colony;
using WaylithMinds.Narrative;

namespace WaylithMinds.Customs;

internal static class CustomsHandlers
{
    internal const string DecisionKind = "custom";
    private const float EscortRadius = 5f;
    private const int EscortExpiry = 900;

    internal static Pawn Authority(Map map)
    {
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map).Where(Teaching.CanLearn).ToList();
        return Colony.Authority.Leader(colonists, Colony.Authority.Speaker(colonists, ColonyMindComponent.For(map)?.speakerId ?? -1))?.Pawn;
    }

    internal static void Decide(Pawn actor, string phrase, string why)
    {
        if (actor != null)
        {
            DecisionRecord.Write(actor, DecisionKind, phrase, why);
        }
    }

    internal static List<Pawn> EscortCandidates(Pawn hunter, Pawn prey, float reach)
    {
        Map map = hunter?.Map;
        if (map == null)
        {
            return new List<Pawn>();
        }
        return ColonyNeeds.ColonistsOf(map).Where(p => p != hunter && (Escorting(p, hunter, prey) || Free(p, hunter, reach))).ToList();
    }

    private static bool Free(Pawn pawn, Pawn hunter, float reach)
    {
        Job job = pawn.CurJob;
        return AvailableForEscort(pawn) && Colony.Authority.Able(pawn) && pawn.Awake() && pawn.equipment != null && !pawn.WorkTagIsDisabled(WorkTags.Violent)
            && WorkGiver_HunterHunt.HasHuntingWeapon(pawn) && CustomsGate.Reach(pawn) >= reach
            && (job == null || job.def.casualInterruptible && job.def != JobDefOf.Hunt
                && job.def != JobDefOf.FollowClose && job.def != JobDefOf.AttackStatic)
            && pawn.needs?.food?.Starving != true && pawn.needs?.rest?.CurCategory != RestCategory.Exhausted
            && !pawn.health.HasHediffsNeedingTend() && pawn.CanReach(hunter, PathEndMode.Touch, Danger.Deadly);
    }

    private static bool AvailableForEscort(Pawn pawn) =>
        !pawn.Drafted && pawn.CurJob?.playerForced != true && pawn.jobs?.jobQueue.Count == 0;

    private static bool Escorting(Pawn pawn, Pawn hunter, Pawn prey)
    {
        Job job = pawn.CurJob;
        Job hunt = hunter.CurJob;
        if (job == null || hunt?.def != JobDefOf.Hunt || hunt.targetA.Thing != prey || !AvailableForEscort(pawn)
            || !(job.def == JobDefOf.FollowClose && job.targetA.Thing == hunter || job.def == JobDefOf.AttackStatic && job.targetA.Thing == prey))
        {
            return false;
        }
        PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn, false);
        return mind != null && mind.escortJob == job.loadID && mind.escortedHunt == hunt.loadID;
    }

    private static void StartEscort(Pawn pawn, Job job, int hunt)
    {
        pawn.jobs.StartJob(job, JobCondition.InterruptForced);
        if (pawn.CurJob == job && NarrativeComponent.Instance?.MindOf(pawn, true) is PawnMind mind)
        {
            mind.escortJob = job.loadID;
            mind.escortedHunt = hunt;
        }
    }

    internal static List<Pawn> EscortsOf(Map map, Pawn hunter, Pawn prey)
    {
        return ColonyNeeds.ColonistsOf(map).Where(p => p != hunter && Escorting(p, hunter, prey)).ToList();
    }

    internal static void Escort(CustomsComponent component, int now)
    {
        foreach (Map map in Find.Maps.Where(m => m.IsPlayerHome))
        {
            foreach (Pawn hunter in ColonyNeeds.ColonistsOf(map))
            {
                Job hunt = hunter.CurJob;
                if (hunt?.def != JobDefOf.Hunt || hunt.playerForced || hunt.targetA.Thing is not Pawn prey || prey.Dead)
                {
                    continue;
                }
                CustomsGate.HeldCustom held = CustomsGate.Held(hunter, CustomsContract.PointHunt)
                    .Where(h => CustomRules.Judge(h.Template, h.Params, new OptionFacts { PreyPower = prey.kindDef?.combatPower ?? 0f, WeaponRange = float.MaxValue, Party = int.MaxValue }).Applies)
                    .OrderByDescending(h => CustomRules.P(h.Params, "party")).FirstOrDefault();
                int party = held == null ? 1 : (int)CustomRules.P(held.Params, "party");
                if (party <= 1)
                {
                    continue;
                }
                float reach = CustomRules.P(held.Params, "reach");
                bool shooting = hunter.stances?.curStance is Stance_Busy busy && busy.focusTarg.Thing == prey || prey.InAggroMentalState;
                List<Pawn> escorts = EscortsOf(map, hunter, prey);
                foreach (Pawn candidate in EscortCandidates(hunter, prey, reach).Where(p => !escorts.Contains(p)).OrderBy(p => p.Position.DistanceToSquared(hunter.Position)))
                {
                    if (escorts.Count >= party - 1)
                    {
                        break;
                    }
                    escorts.Add(candidate);
                    component.Bound(held, candidate, CustomsGate.Apply, $"escorts {hunter.LabelShort} after {prey.LabelShort}", now);
                }
                foreach (Pawn escort in escorts)
                {
                    if (!AvailableForEscort(escort))
                    {
                        continue;
                    }
                    Verb verb = escort.TryGetAttackVerb(prey);
                    bool inRange = verb != null && verb.CanHitTarget(prey);
                    if (shooting && inRange)
                    {
                        if (escort.CurJobDef != JobDefOf.AttackStatic)
                        {
                            Job attack = JobMaker.MakeJob(JobDefOf.AttackStatic, prey);
                            attack.endIfCantShootTargetFromCurPos = true;
                            attack.expiryInterval = EscortExpiry;
                            StartEscort(escort, attack, hunt.loadID);
                        }
                        continue;
                    }
                    if (escort.CurJobDef != JobDefOf.FollowClose || escort.CurJob.targetA.Thing != hunter)
                    {
                        Job follow = JobMaker.MakeJob(JobDefOf.FollowClose, hunter);
                        follow.followRadius = EscortRadius;
                        follow.expiryInterval = EscortExpiry;
                        StartEscort(escort, follow, hunt.loadID);
                    }
                }
            }
        }
    }

    internal static (bool manhunter, bool predator, bool raid, float distance) Dangers(Map map, IntVec3 anchor)
    {
        float manhunter = float.MaxValue;
        float predator = float.MaxValue;
        float raid = float.MaxValue;
        foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
        {
            if (pawn.Dead || pawn.Downed || pawn.Position.Fogged(map))
            {
                continue;
            }
            float distance = pawn.Position.DistanceTo(anchor);
            if (pawn.RaceProps.Animal && pawn.Faction == null)
            {
                if (pawn.InAggroMentalState)
                {
                    manhunter = Math.Min(manhunter, distance);
                }
                else if (pawn.CurJobDef == JobDefOf.PredatorHunt && pawn.CurJob.targetA.Thing is Pawn { Faction: { IsPlayer: true } })
                {
                    predator = Math.Min(predator, distance);
                }
            }
            else if (!pawn.RaceProps.Animal && pawn.HostileTo(Faction.OfPlayer) && !pawn.IsPrisoner)
            {
                raid = Math.Min(raid, distance);
            }
        }
        return (manhunter < float.MaxValue, predator < float.MaxValue, raid < float.MaxValue, Math.Min(manhunter, Math.Min(predator, raid)));
    }

    internal static void Curfew(Map map, Society society, int now)
    {
        CustomsContract contract = CustomsContract.Current;
        ColonyMindComponent local = ColonyMindComponent.For(map);
        Custom custom = society?.Holding("curfew");
        Area home = map.areaManager?.Home;
        if (society == null || contract == null || local == null)
        {
            return;
        }
        if (custom == null || home == null)
        {
            Lift(local, society);
            return;
        }
        CurfewEpisode episode = local.curfew;
        if (episode != null && episode.lastThreat < 0)
        {
            Lift(local, society);
            episode = null;
        }
        CustomTemplate template = contract.Templates[custom.template];
        if (episode != null && episode.breaches.Count > 0)
        {
            foreach (int breaker in episode.breaches.Where(b => now - b.Value >= template.BreachHours * GenDate.TicksPerHour || now < b.Value).Select(b => b.Key).ToList())
            {
                episode.breaches.Remove(breaker);
            }
        }
        (bool manhunter, bool predator, bool raid, float distance) = Dangers(map, BuildPlanner.Anchor(map));
        var facts = new OptionFacts { Manhunter = manhunter, Predator = predator, Raid = raid, DangerDistance = distance };
        Ruling ruling = CustomRules.Judge(template, custom.parameters, facts);
        if (!ruling.Applies)
        {
            if (episode != null && (now < episode.lastThreat || now - episode.lastThreat >= template.ClearHours * GenDate.TicksPerHour))
            {
                Lift(local, society);
            }
            return;
        }
        string danger = manhunter && custom.parameters.GetValueOrDefault("manhunter") >= 0.5f ? "manhunter" : predator && custom.parameters.GetValueOrDefault("predator") >= 0.5f ? "predator" : "raid";
        if (episode == null)
        {
            episode = local.curfew = new CurfewEpisode { custom = custom.id, danger = danger };
            Decide(Authority(map), "Minds_DoCurfew".Translate(CustomsText.Danger(danger), (int)distance).Resolve(), CustomsText.Why(custom));
        }
        episode.lastThreat = now;
        foreach (Pawn pawn in ColonyNeeds.ColonistsOf(map))
        {
            if (episode.restricted.Contains(pawn.thingIDNumber) || episode.breaches.ContainsKey(pawn.thingIDNumber) || pawn.Drafted || pawn.playerSettings == null
                || pawn.playerSettings.AreaRestrictionInPawnCurrentMap != null || pawn.CurJob?.playerForced == true
                || pawn.jobs?.jobQueue.Any(queued => queued.job?.playerForced == true) == true)
            {
                continue;
            }
            CustomsGate.Verdict verdict = CustomsGate.Ask(pawn, CustomsContract.PointArea, facts, true, now);
            if (verdict.Allowed || verdict.Held == null)
            {
                continue;
            }
            if (Living.Breaks(pawn, verdict.Held, now, out float severity))
            {
                episode.breaches[pawn.thingIDNumber] = now;
                Living.Record(map, pawn, verdict.Held, CustomsText.Danger(danger), severity, now);
                continue;
            }
            pawn.playerSettings.AreaRestrictionInPawnCurrentMap = home;
            if (pawn.playerSettings.AreaRestrictionInPawnCurrentMap == home)
            {
                episode.restricted.Add(pawn.thingIDNumber);
                CustomsComponent.Instance?.Bound(verdict.Held, pawn, CustomsGate.Forbid, $"{danger}: {verdict.Why}", now);
            }
        }
    }

    internal static void Release(Map map, Society society, int now)
    {
        if (society == null)
        {
            return;
        }
        Lift(ColonyMindComponent.For(map), society);
        NarrativeComponent narrative = NarrativeComponent.Instance;
        CustomTemplate watch = CustomsContract.Current?.Templates.GetValueOrDefault("watch");
        Custom practice = society.Holding("watch");
        society.SetWatchPractice(practice?.id ?? -1);
        foreach (Pawn watcher in ColonyNeeds.ColonistsOf(map).Where(p => society.watchers.Contains(p.thingIDNumber)))
        {
            if (watch != null && SchedulePlanner.FollowsSleepBlock(watcher, watch.DaySleepStart))
            {
                PawnMind mind = narrative?.MindOf(watcher, false);
                if (mind != null) SchedulePlanner.RestoreOwnedSleepBlock(watcher, mind, SchedulePlanner.NightStart(watcher));
            }
            else if (practice != null)
            {
                society.displacedWatchers.Add(watcher.thingIDNumber);
            }
            society.watchers.Remove(watcher.thingIDNumber);
        }
    }

    private static void Lift(ColonyMindComponent local, Society society)
    {
        CurfewEpisode episode = local?.curfew;
        if (episode == null)
        {
            return;
        }
        local.curfew = null;
        Map map = local.map;
        if (map.areaManager?.Home is Area home && episode.restricted.Count > 0)
        {
            foreach (Pawn pawn in PawnsFinder.AllMapsWorldAndTemporary_Alive)
            {
                if (pawn.Faction == Faction.OfPlayer && episode.restricted.Contains(pawn.thingIDNumber))
                {
                    pawn.playerSettings?.Notify_AreaRemoved(home);
                }
            }
        }
        if (episode.lastThreat >= 0)
        {
            Custom custom = society.customs.FirstOrDefault(c => c.id == episode.custom);
            Decide(Authority(map), "Minds_DoCurfewLift".Translate(CustomsText.Danger(episode.danger ?? "raid")).Resolve(), custom == null ? null : CustomsText.Why(custom));
        }
    }

    internal static void Watch(Map map, Society society, int now)
    {
        CustomsContract contract = CustomsContract.Current;
        if (society == null || contract == null || !contract.Templates.TryGetValue("watch", out CustomTemplate template))
        {
            return;
        }
        Custom custom = society.Holding("watch");
        society.SetWatchPractice(custom?.id ?? -1);
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        NarrativeComponent narrative = NarrativeComponent.Instance;
        int staffed = 0;
        foreach (Pawn watcher in colonists)
        {
            if (!society.watchers.Contains(watcher.thingIDNumber))
            {
                continue;
            }
            bool follows = SchedulePlanner.FollowsSleepBlock(watcher, template.DaySleepStart);
            if (follows && watcher.DevelopmentalStage.Adult() && custom != null)
            {
                staffed++;
                continue;
            }
            society.watchers.Remove(watcher.thingIDNumber);
            if (!follows)
            {
                if (custom != null) society.displacedWatchers.Add(watcher.thingIDNumber);
                continue;
            }
            PawnMind gone = narrative?.MindOf(watcher, false);
            if (gone != null)
            {
                SchedulePlanner.RestoreOwnedSleepBlock(watcher, gone, SchedulePlanner.NightStart(watcher));
            }
        }
        if (custom == null || narrative == null)
        {
            return;
        }
        int want = Math.Min((int)CustomRules.P(custom.parameters, "watchers"), Math.Max(0, colonists.Count - 1));
        if (staffed >= want)
        {
            return;
        }
        var facts = new OptionFacts();
        foreach (Pawn pawn in colonists.Where(p => p.DevelopmentalStage.Adult() && Colony.Authority.Able(p)
                && !society.watchers.Contains(p.thingIDNumber))
            .OrderByDescending(p => contract.Alignment(template, Values.Of(p))).ThenBy(p => p.thingIDNumber))
        {
            if (staffed >= want)
            {
                break;
            }
            if (society.displacedWatchers.Contains(pawn.thingIDNumber) && !SchedulePlanner.FollowsSleepBlock(pawn, template.DaySleepStart))
            {
                continue;
            }
            PawnMind mind = narrative.MindOf(pawn, true);
            CustomsGate.Verdict verdict = CustomsGate.Ask(pawn, CustomsContract.PointSchedule, facts, true, now);
            if (mind == null || verdict.Held == null)
            {
                continue;
            }
            if (!SchedulePlanner.TryArrangeSleepBlock(pawn, mind, template.DaySleepStart))
            {
                continue;
            }
            society.displacedWatchers.Remove(pawn.thingIDNumber);
            society.watchers.Add(pawn.thingIDNumber);
            staffed++;
            CustomsComponent.Instance?.Bound(verdict.Held, pawn, CustomsGate.Apply, $"sleeps from {template.DaySleepStart}h to keep the night watch", now);
            Decide(Authority(map), "Minds_DoWatch".Translate(pawn.LabelShort, template.DaySleepStart).Resolve(), CustomsText.Why(custom));
        }
    }
}
