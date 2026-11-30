using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Narrative;

internal static class GameTerms
{
    internal const float SureConfidence = 0.5f;

    internal static string Standing(Pawn me, Pawn other)
    {
        int opinion = me?.relations?.OpinionOf(other) ?? 0;
        string key = opinion < Pawn_RelationsTracker.RivalOpinionThreshold ? "Rival"
            : opinion > Pawn_RelationsTracker.FriendOpinionThreshold ? "Friend"
            : "Acquaintance";
        return key.Translate().Resolve().ToLowerInvariant();
    }

    internal static string Mood(Pawn pawn)
    {
        Need_Mood mood = pawn?.needs?.mood;
        return mood == null ? null : mood.MoodString.ToLowerInvariant();
    }

    internal static string Traits(Pawn pawn)
    {
        List<string> labels = pawn?.story?.traits?.allTraits.Where(t => !t.Suppressed).Select(t => t.Label).ToList();
        return labels == null || labels.Count == 0 ? null : string.Join(", ", labels);
    }

    internal static string Belief(MindBelief belief)
    {
        return belief.confidence >= SureConfidence ? belief.word : NarrativeConfig.Current.Terms["unsure"].Replace("{word}", belief.word);
    }

    internal static string RefusalWhy(Pawn asked, Pawn asker, string traitNames)
    {
        Dictionary<string, string> terms = NarrativeConfig.Current.Terms;
        var parts = new List<string> { terms["standing"].Replace("{name}", asker.LabelShort).Replace("{standing}", Standing(asked, asker)) };
        string mood = Mood(asked);
        if (!mood.NullOrEmpty())
        {
            parts.Add(terms["mood"].Replace("{mood}", mood));
        }
        if (!traitNames.NullOrEmpty() && traitNames.Trim() != "-")
        {
            parts.Add(terms["traits"].Replace("{traits}", traitNames));
        }
        return string.Join(", ", parts);
    }
}
