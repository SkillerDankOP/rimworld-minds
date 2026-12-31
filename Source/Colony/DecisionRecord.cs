using System.Collections.Generic;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal static class DecisionRecord
{
    internal static void Write(Pawn actor, string kind, string phrase, string why)
    {
        if (actor == null)
        {
            Log.ErrorOnce($"{MindsMod.Tag} a {kind} decision named no acting pawn and was not recorded: {phrase}", Gen.HashCombineInt((kind ?? "").GetHashCode(), 0x2d7e));
            return;
        }
        phrase = phrase.StripTags();
        why = why?.StripTags();
        int now = Find.TickManager.TicksGame;
        Chronicle.Add(Chronicle.Decision, actor, phrase.CapitalizeFirst() + ".", why);
        NarrativeComponent.Instance?.MindOf(actor, true)?.AddDecision(new MindDecision { tick = now, kind = kind, text = phrase, reason = why }, PlannerWeights.Deliberation.DecisionsKept);
        ColonyMindComponent state = ColonyMindComponent.For(actor.MapHeld);
        if (state != null)
        {
            state.decisionsBy[actor.thingIDNumber] = state.decisionsBy.GetValueOrDefault(actor.thingIDNumber) + 1;
        }
    }
}
