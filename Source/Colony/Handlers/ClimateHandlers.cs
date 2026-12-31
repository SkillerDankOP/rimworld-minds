using System.Collections.Generic;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class ClimateConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Climate };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now) => ClimatePreparedness.Act(pawn, mind, view, now);
}

internal sealed class HeatConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Heat };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        if (SchedulePlanner.HotHours(pawn, view.Forecast) > 0)
        {
            int start = SchedulePlanner.HottestStart(view.Forecast);
            int changed = SchedulePlanner.SleepFrom(pawn, mind, start);
            mind.siestaStart = start;
            return changed > 0 ? "Minds_DoSiesta".Translate(start, changed).Resolve() : null;
        }
        int back = SchedulePlanner.SleepFrom(pawn, mind, SchedulePlanner.NightStart(pawn));
        mind.siestaStart = -1;
        return back > 0 ? "Minds_DoNightSleep".Translate(back).Resolve() : null;
    }
}
