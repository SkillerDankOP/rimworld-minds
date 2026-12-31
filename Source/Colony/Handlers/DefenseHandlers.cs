using System.Collections.Generic;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class DefenseConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Defense };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        ColonyMindComponent state = view.State;
        if (view.Inputs.Retreating && view.Inputs.RetreatOver)
        {
            int freed = CrisisPlanner.Release(view.Map, state);
            return "Minds_DoRelease".Translate(freed).Resolve();
        }
        WildlifeAssessment threat = Wildlife.Assess(view.Map);
        Pawn animal = threat.Worst?.Animal;
        if (animal == null)
        {
            return null;
        }
        string odds = threat.Odds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        if (threat.Engage)
        {
            int freed = view.Inputs.Retreating ? CrisisPlanner.Release(view.Map, state) : 0;
            int marked = Wildlife.Mark(view.Map, state, threat);
            if (marked == 0 && freed == 0)
            {
                return null;
            }
            WorkPlanner.Reallocate(state, now, Concerns.Defense);
            Wildlife.Dispatch(view.Map, now);
            return "Minds_DoEngage".Translate(animal.LabelShort, threat.Responders.Count, odds).Resolve();
        }
        if (view.Inputs.Retreating)
        {
            return null;
        }
        bool unmarked = Wildlife.Unmark(view.Map, state, _ => true) > 0;
        (int restricted, int animals) = CrisisPlanner.Retreat(view.Map, state, animal, pawn, now);
        if (restricted == 0 && state.retreatAreaId < 0)
        {
            return unmarked ? "Minds_DoUnmarkThreat".Translate().Resolve() : null;
        }
        string penned = animals > 0 ? "; " + "Minds_DoRetreatAnimals".Translate(animals).Resolve() : "";
        return "Minds_DoRetreatHold".Translate(animal.LabelShort, restricted, odds).Resolve() + penned + (unmarked ? "; " + "Minds_DoUnmarkThreat".Translate().Resolve() : "");
    }
}

internal sealed class ThreatConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Threat };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now) => ThreatResponse.Decide(view.Map, now);
}
