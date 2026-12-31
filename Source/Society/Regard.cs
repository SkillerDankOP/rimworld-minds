using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Society;

internal static class Regard
{
    internal static Faction Host(Pawn pawn)
    {
        if (pawn.IsPrisoner)
        {
            return pawn.HostFaction;
        }
        if (pawn.IsSlave)
        {
            return pawn.Faction;
        }
        Faction owner = pawn.MapHeld?.ParentFaction;
        return owner == null || owner == pawn.Faction || pawn.HostileTo(owner) ? null : owner;
    }

    internal static void Notice(Pawn pawn, PawnMind mind, MindMemory memory, Pawn other, Pawn by)
    {
        SocietyConfig config = SocietyConfig.Current;
        if (config == null || memory == null || !config.RegardMemories.TryGetValue(memory.kind, out RegardRule rule) || (rule.Held && !pawn.IsPrisoner && !pawn.IsSlave))
        {
            return;
        }
        Faction faction = rule.Doer switch
        {
            RegardRule.DoerOther => other?.Faction,
            RegardRule.DoerBy => by?.Faction,
            _ => Host(pawn),
        };
        if (faction != null && faction != Outsiders.Culture(pawn) && (pawn.Faction != faction || pawn.IsSlave))
        {
            Shift(mind, faction, rule.Word, rule.Delta, memory.text, config);
            Captives.Acculturate(pawn, mind, faction, rule.Word, memory);
        }
    }

    internal static void Interaction(Pawn initiator, Pawn recipient, InteractionDef def, string memory)
    {
        SocietyConfig config = SocietyConfig.Current;
        Faction faction = initiator?.Faction;
        PawnMind mind = recipient == null ? null : NarrativeComponent.Instance?.MindOf(recipient.thingIDNumber);
        if (config == null || mind == null || faction == null || def == null || !config.RegardInteractions.TryGetValue(def.defName, out RegardRule rule)
            || faction == Outsiders.Culture(recipient) || (recipient.Faction == faction && !recipient.IsSlave))
        {
            return;
        }
        Shift(mind, faction, rule.Word, rule.Delta, memory, config);
    }

    internal static MindBelief Shift(PawnMind mind, Faction faction, string word, float delta, string source, SocietyConfig config)
    {
        int id = faction.loadID;
        MindBelief opposite = mind.regard.FirstOrDefault(b => b.other == id && b.word == config.Opposites[word]);
        if (opposite != null)
        {
            opposite.confidence -= delta;
            if (opposite.confidence <= 0f)
            {
                mind.regard.Remove(opposite);
            }
        }
        MindBelief belief = mind.regard.FirstOrDefault(b => b.other == id && b.word == word);
        if (belief == null)
        {
            belief = new MindBelief { other = id, word = word };
            mind.regard.Add(belief);
        }
        int now = Find.TickManager.TicksGame;
        belief.name = faction.Name;
        belief.confidence = Mathf.Clamp01(belief.confidence + delta);
        belief.tick = now;
        belief.eventTick = now;
        belief.source = source;
        while (mind.regard.Count > config.RegardKept)
        {
            mind.regard.Remove(mind.regard.OrderBy(b => b.confidence).ThenBy(b => b.tick).First());
        }
        NarrativeComponent.Count("regard:" + word);
        return belief;
    }

    internal static float Of(PawnMind mind, Faction faction, IReadOnlyDictionary<string, float> weights, out MindBelief strongest)
    {
        strongest = null;
        if (mind == null || faction == null)
        {
            return 0f;
        }
        float sum = 0f;
        float best = 0f;
        foreach (MindBelief belief in mind.regard)
        {
            if (belief.other != faction.loadID || !weights.TryGetValue(belief.word, out float weight))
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

    internal static string Text(PawnMind mind)
    {
        return string.Join(", ", mind.regard.OrderBy(b => b.name).ThenByDescending(b => b.confidence)
            .Select(b => $"{b.name}: {b.word} {b.confidence.ToString("0.00", CultureInfo.InvariantCulture)}"));
    }
}
