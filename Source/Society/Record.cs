using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Narrative;

namespace WaylithMinds.Society;

internal static class Record
{
    internal static void Write(Pawn actor, string kind, string text, string reason, bool chronicle)
    {
        if (actor == null || text.NullOrEmpty())
        {
            return;
        }
        PawnMind mind = NarrativeComponent.Instance?.MindOf(actor, true);
        mind?.AddDecision(new MindDecision { tick = Find.TickManager.TicksGame, kind = kind, text = text.StripTags(), reason = reason?.StripTags() }, PlannerWeights.Deliberation.DecisionsKept);
        if (chronicle)
        {
            Chronicle.Add(Chronicle.Decision, actor, text.StripTags().CapitalizeFirst() + ".", reason?.StripTags());
        }
        NarrativeComponent.Count("society_decision:" + kind);
    }
}
