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

    private static readonly Dictionary<int, (int tick, int count)> fighting = new();
    private static readonly Dictionary<int, (int night, int samples, bool told)> nightWork = new();
    private static HashSet<JobDef> fleeJobs;
    private static HashSet<JobDef> fightJobs;

    internal static void Reset()
    {
        fighting.Clear();
        nightWork.Clear();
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
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        foreach (Pawn pawn in colonists)
        {
            if (!pawn.Spawned || pawn.Downed)
            {
                continue;
            }
            int id = pawn.thingIDNumber;
            JobDef job = pawn.CurJobDef;
            bool flee = job != null && fleeJobs.Contains(job);
            if ((flee || (job != null && fightJobs.Contains(job))) && Threatened(pawn, config))
            {
                if (flee)
                {
                    fighting.Remove(id);
                    Witness(component, pawn, EventFled, Onlookers(pawn, colonists, config), now);
                    continue;
                }
                int count = fighting.TryGetValue(id, out (int tick, int count) seen) && now - seen.tick <= 2 * config.ScheduleTicks ? seen.count + 1 : 1;
                fighting[id] = (now, count);
                if (count == config.FightSamples)
                {
                    Witness(component, pawn, EventFought, Onlookers(pawn, colonists, config), now);
                }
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
                Witness(component, pawn, EventNightWork, colonists.Where(o => o != pawn && o.Spawned && !o.Downed && o.Awake()), now);
            }
            nightWork[id] = state;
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

    private static IEnumerable<Pawn> Onlookers(Pawn subject, List<Pawn> colonists, NarrativeConfig config)
    {
        return colonists.Where(o => o != subject && o.Spawned && !o.Downed && o.Awake() && o.Position.InHorDistOf(subject.Position, config.WitnessRadius)
            && GenSight.LineOfSight(o.Position, subject.Position, subject.Map, skipFirstCell: true));
    }

    private static bool Cooling(PawnMind mind, Pawn subject, string word, int now, NarrativeConfig config)
    {
        MindBelief held = mind.Belief(subject.thingIDNumber, word);
        return held != null && held.eventTick >= 0 && now - held.eventTick < config.BeliefEventTicks;
    }

    private static void Witness(NarrativeComponent component, Pawn subject, string kind, IEnumerable<Pawn> witnesses, int now)
    {
        NarrativeConfig config = NarrativeConfig.Current;
        BeliefRule rule = config.Events[kind];
        string text = rule.Memory.Replace("{subject}", subject.LabelShort);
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
