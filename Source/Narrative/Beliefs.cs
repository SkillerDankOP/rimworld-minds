using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using WaylithMinds.Colony;

namespace WaylithMinds.Narrative;

internal static class Beliefs
{
    internal const string MemoryKind = "witness";
    internal const string EventFled = "fled";
    internal const string EventFought = "fought";
    internal const string EventNightWork = "night_work";
    internal const string EventIdled = "idled";
    internal const string Request = "request";
    internal const string Authority = "authority";
    internal const string Social = "social";
    internal const string RescuedKind = "rescued";
    internal const string RescueWorkKind = "rescue_work";
    internal const string BetrayedKind = "betrayed";

    private static readonly Dictionary<int, (int tick, int count)> fighting = new();
    private static readonly Dictionary<int, (int night, int samples, bool told)> nightWork = new();
    private static readonly Dictionary<int, (int tick, int count)> idling = new();
    private static readonly Dictionary<int, int> jobSeen = new();
    private static HashSet<JobDef> fleeJobs;
    private static HashSet<JobDef> fightJobs;
    private static HashSet<JobDef> idleJobs;
    private static Dictionary<JobDef, string> jobEvents;

    internal static void Reset()
    {
        fighting.Clear();
        nightWork.Clear();
        idling.Clear();
        jobSeen.Clear();
    }

    internal static float Regard(PawnMind mind, int other, string context, out MindBelief strongest)
    {
        strongest = null;
        if (mind == null || !NarrativeConfig.Current.Regard.TryGetValue(context, out Dictionary<string, float> weights))
        {
            return 0f;
        }
        float sum = 0f;
        float best = 0f;
        foreach (MindBelief belief in About(mind, other))
        {
            if (!weights.TryGetValue(belief.word, out float weight))
            {
                continue;
            }
            float part = belief.confidence * weight;
            sum += part;
            if (Mathf.Abs(part) > Mathf.Abs(best))
            {
                best = part;
                strongest = belief;
            }
        }
        return sum;
    }

    internal static float Regard(Pawn holder, Pawn other, string context, out MindBelief strongest)
    {
        strongest = null;
        PawnMind mind = holder == null || other == null ? null : NarrativeComponent.Instance?.MindOf(holder.thingIDNumber);
        return mind == null ? 0f : Regard(mind, other.thingIDNumber, context, out strongest);
    }

    internal static string Why(Pawn holder, MindBelief belief)
    {
        return belief == null ? null : "Minds_BeliefMoved".Translate(holder.LabelShort, belief.name, belief.word, belief.confidence.ToString("0.00", CultureInfo.InvariantCulture)).Resolve();
    }

    internal static float KindFactor(Pawn pawn, Pawn recipient, InteractionDef def)
    {
        PawnMind mind = def == null || recipient == null ? null : NarrativeComponent.Instance?.MindOf(pawn.thingIDNumber);
        if (mind == null)
        {
            return 1f;
        }
        float factor = 1f;
        foreach (MindBelief belief in About(mind, recipient.thingIDNumber))
        {
            if (NarrativeConfig.Current.KindBeliefs.TryGetValue(belief.word, out Dictionary<string, float> kinds) && kinds.TryGetValue(def.defName, out float weight))
            {
                factor *= 1f + belief.confidence * weight;
            }
        }
        return Mathf.Clamp(factor, 0.2f, 3f);
    }

    internal static string Normalize(string word)
    {
        return word?.Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-');
    }

    internal static bool Known(string word)
    {
        return word != null && NarrativeConfig.Current.Opposites.ContainsKey(word);
    }

    internal static MindBelief Shift(PawnMind mind, Pawn other, string word, float delta, string source, int now, bool witnessed)
    {
        NarrativeConfig config = NarrativeConfig.Current;
        int id = other.thingIDNumber;
        MindBelief belief = mind.Belief(id, word);
        if (delta > 0f)
        {
            MindBelief opposite = mind.Belief(id, config.Opposites[word]);
            if (opposite != null)
            {
                opposite.confidence -= delta;
                if (opposite.confidence <= 0f)
                {
                    mind.beliefs.Remove(opposite);
                }
            }
            if (belief == null)
            {
                belief = new MindBelief { other = id, word = word };
                mind.beliefs.Add(belief);
            }
        }
        else if (belief == null)
        {
            return null;
        }
        belief.name = other.LabelShort;
        belief.confidence = Mathf.Clamp01(belief.confidence + delta);
        belief.tick = now;
        if (witnessed)
        {
            belief.eventTick = now;
        }
        if (!source.NullOrEmpty())
        {
            belief.source = source;
        }
        if (belief.confidence <= 0f)
        {
            mind.beliefs.Remove(belief);
        }
        mind.TrimBeliefs(config.BeliefsPerPawn);
        return belief;
    }

    internal static List<MindBelief> About(PawnMind mind, int other)
    {
        float shown = NarrativeConfig.Current.ShownConfidence;
        return mind?.beliefs.Where(b => b.other == other && b.confidence >= shown).OrderByDescending(b => b.confidence).ToList() ?? new List<MindBelief>();
    }

    internal static string Text(IEnumerable<MindBelief> beliefs)
    {
        return string.Join(", ", beliefs.Select(b => $"{b.word} ({b.confidence.ToString("0.00", CultureInfo.InvariantCulture)})"));
    }

    internal static void Interaction(Pawn initiator, Pawn recipient, InteractionDef def, string memory)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        NarrativeConfig config = NarrativeConfig.Current;
        if (component == null || !config.Interactions.TryGetValue(def.defName, out BeliefRule rule) || !initiator.RaceProps.Humanlike || recipient.Dead)
        {
            return;
        }
        PawnMind mind = component.MindOf(recipient, true);
        int now = Find.TickManager.TicksGame;
        if (mind == null || Cooling(mind, initiator, rule.Word, now, config))
        {
            return;
        }
        if (config.BetrayalWords.Contains(rule.Word) && recipient.relations != null && recipient.relations.OpinionOf(initiator) >= config.BetrayalOpinion)
        {
            NarrativeComponent.Remember(recipient, BetrayedKind, config.BetrayalMemory.Replace("{subject}", initiator.LabelShort), config.BetrayalImportance, initiator);
            NarrativeComponent.Count("betrayed");
        }
        Shift(mind, initiator, rule.Word, rule.Delta, memory, now, true);
        NarrativeComponent.Count("belief_event:" + def.defName);
    }

    internal const string EncounterWord = "flirtatious";
    internal const float EncounterDelta = 0.2f;

    internal static void Encounter(Pawn actor, Pawn partner)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        if (component == null || !Known(EncounterWord) || !actor.RaceProps.Humanlike || partner.Dead)
        {
            return;
        }
        int now = Find.TickManager.TicksGame;
        NarrativeConfig config = NarrativeConfig.Current;
        PawnMind mine = component.MindOf(actor, true);
        PawnMind theirs = component.MindOf(partner, true);
        if (mine != null && !Cooling(mine, partner, EncounterWord, now, config))
        {
            Shift(mine, partner, EncounterWord, EncounterDelta, null, now, true);
            NarrativeComponent.Count("belief_event:encounter");
        }
        if (theirs != null && !Cooling(theirs, actor, EncounterWord, now, config))
        {
            Shift(theirs, actor, EncounterWord, EncounterDelta, null, now, true);
        }
    }

    internal static void Sample(Map map, int now)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        if (component == null)
        {
            return;
        }
        NarrativeConfig config = NarrativeConfig.Current;
        fleeJobs ??= Jobs(config.FleeJobs);
        fightJobs ??= Jobs(config.FightJobs);
        idleJobs ??= Jobs(config.IdleJobs);
        jobEvents ??= config.JobEvents.Where(p => p.Value is not (RescuedKind or EventHooks.TendedKind))
            .Select(p => (def: DefDatabase<JobDef>.GetNamedSilentFail(p.Key), p.Value)).Where(p => p.def != null).ToDictionary(p => p.def, p => p.Value);
        List<Pawn> people = map.mapPawns.AllPawnsSpawned.Where(p => p.RaceProps.Humanlike && !p.Dead).ToList();
        foreach (Pawn pawn in people)
        {
            if (pawn.Downed)
            {
                continue;
            }
            int id = pawn.thingIDNumber;
            JobDef job = pawn.CurJobDef;
            bool colonist = pawn.IsFreeColonist;
            Watch(component, pawn, job, people, config, now, colonist);
            bool flee = job != null && fleeJobs.Contains(job);
            if ((flee || (job != null && fightJobs.Contains(job))) && Threatened(pawn, config))
            {
                if (flee)
                {
                    fighting.Remove(id);
                    Witness(component, pawn, EventFled, Onlookers(pawn, people, config), now);
                    continue;
                }
                int count = fighting.TryGetValue(id, out (int tick, int count) seen) && now - seen.tick <= 2 * config.ScheduleTicks ? seen.count + 1 : 1;
                fighting[id] = (now, count);
                if (count == config.FightSamples)
                {
                    Witness(component, pawn, EventFought, Onlookers(pawn, people, config), now);
                }
                continue;
            }
            if (!colonist)
            {
                continue;
            }
            int hour = GenLocalDate.HourOfDay(pawn);
            if (hour < config.NightFrom || hour >= config.NightTo || !pawn.Awake() || pawn.CurJob?.workGiverDef == null)
            {
                continue;
            }
            int night = GenLocalDate.Year(pawn) * GenDate.DaysPerYear + GenLocalDate.DayOfYear(pawn);
            (int night, int samples, bool told) state = nightWork.TryGetValue(id, out (int night, int samples, bool told) known) && known.night == night ? known : (night, 0, false);
            state.samples++;
            if (!state.told && state.samples * config.ScheduleTicks >= config.NightWorkTicks)
            {
                state.told = true;
                Witness(component, pawn, EventNightWork, people.Where(o => o != pawn && o.IsFreeColonist && !o.Downed && o.Awake()), now);
            }
            nightWork[id] = state;
        }
    }

    private static void Watch(NarrativeComponent component, Pawn pawn, JobDef job, List<Pawn> people, NarrativeConfig config, int now, bool colonist)
    {
        int id = pawn.thingIDNumber;
        if (job != null && jobEvents.TryGetValue(job, out string kind) && pawn.CurJob.targetA.Thing is Pawn target && target != pawn)
        {
            int jobId = pawn.CurJob.loadID;
            if (!jobSeen.TryGetValue(id, out int seen) || seen != jobId)
            {
                jobSeen[id] = jobId;
                Witness(component, pawn, kind, Onlookers(pawn, people, config).Where(o => o != target), now, target);
            }
        }
        if (!colonist)
        {
            return;
        }
        TimeAssignmentDef hour = pawn.timetable?.CurrentAssignment;
        bool idle = job != null && idleJobs.Contains(job) && pawn.Awake() && pawn.MentalStateDef == null && hour != TimeAssignmentDefOf.Sleep && hour != TimeAssignmentDefOf.Joy
            && !pawn.Drafted;
        if (!idle)
        {
            idling.Remove(id);
            return;
        }
        int count = idling.TryGetValue(id, out (int tick, int count) was) && now - was.tick <= 2 * config.ScheduleTicks ? was.count + 1 : 1;
        idling[id] = (now, count);
        if (count == config.IdleSamples)
        {
            Witness(component, pawn, EventIdled, Onlookers(pawn, people, config).Where(o => o.IsFreeColonist), now);
        }
    }

    internal static void Rescued(Pawn rescuer, Pawn patient, int now)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        NarrativeConfig config = NarrativeConfig.Current;
        if (component == null || component.MindOf(patient.thingIDNumber)?.memories.Any(m =>
            m.kind == RescuedKind && m.other == rescuer.thingIDNumber && m.tick >= now - EventHooks.RepeatTicks && m.tick <= now) == true)
        {
            return;
        }
        NarrativeComponent.Remember(patient, RescuedKind, config.RescuedMemory.Replace("{subject}", rescuer.LabelShort), config.RescuedImportance, rescuer);
        NarrativeComponent.Remember(rescuer, RescueWorkKind, "Minds_RescueWorkMemory".Translate(patient.LabelShort).Resolve(), config.RescuedImportance, patient);
        WitnessCare(component, rescuer, patient, RescuedKind, now);
    }

    internal static void Tended(Pawn doctor, Pawn patient, int now)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        if (component != null && doctor != null && doctor != patient && doctor.Spawned && !doctor.Dead && doctor.RaceProps.Humanlike)
        {
            WitnessCare(component, doctor, patient, EventHooks.TendedKind, now);
        }
    }

    private static void WitnessCare(NarrativeComponent component, Pawn actor, Pawn patient, string kind, int now)
    {
        NarrativeConfig config = NarrativeConfig.Current;
        if (config.Events.ContainsKey(kind))
        {
            List<Pawn> people = actor.Map.mapPawns.AllPawnsSpawned.Where(p => p != patient && p.RaceProps.Humanlike && !p.Dead).ToList();
            Witness(component, actor, kind, Onlookers(actor, people, config), now, patient);
        }
    }

    private static HashSet<JobDef> Jobs(List<string> names)
    {
        return new HashSet<JobDef>(names.Select(n => DefDatabase<JobDef>.GetNamedSilentFail(n)).Where(d => d != null));
    }

    private static bool Threatened(Pawn pawn, NarrativeConfig config)
    {
        return pawn.mindState.anyCloseHostilesRecently || PawnUtility.EnemiesAreNearby(pawn, config.ThreatRegions, passDoors: true);
    }

    private static IEnumerable<Pawn> Onlookers(Pawn subject, List<Pawn> people, NarrativeConfig config)
    {
        return people.Where(o => o != subject && o.Spawned && !o.Downed && o.Awake() && o.Position.InHorDistOf(subject.Position, config.WitnessRadius)
            && GenSight.LineOfSight(o.Position, subject.Position, subject.Map, skipFirstCell: true));
    }

    private static bool Cooling(PawnMind mind, Pawn subject, string word, int now, NarrativeConfig config)
    {
        MindBelief held = mind.Belief(subject.thingIDNumber, word);
        return held != null && held.eventTick >= 0 && now - held.eventTick < config.BeliefEventTicks;
    }

    private static void Witness(NarrativeComponent component, Pawn subject, string kind, IEnumerable<Pawn> witnesses, int now, Pawn target = null)
    {
        NarrativeConfig config = NarrativeConfig.Current;
        BeliefRule rule = config.Events[kind];
        string text = rule.Memory.Replace("{subject}", subject.LabelShort).Replace("{target}", target?.LabelShort ?? "");
        foreach (Pawn witness in witnesses.ToList())
        {
            PawnMind mind = component.MindOf(witness, true);
            if (mind == null || Cooling(mind, subject, rule.Word, now, config))
            {
                continue;
            }
            NarrativeComponent.Remember(witness, MemoryKind, text, config.Witness, subject);
            Shift(mind, subject, rule.Word, rule.Delta, text, now, true);
            NarrativeComponent.Count("belief_event:" + kind);
        }
    }
}
