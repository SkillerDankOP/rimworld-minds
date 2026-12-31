using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class WorkConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Work };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        bool first = !mind.workAssessed;
        int changed = first ? WorkPlanner.Assess(pawn, view.State, now) : 0;
        int hours = SchedulePlanner.OwnSleep(pawn, mind);
        if (changed == 0 && hours == 0)
        {
            return first ? "Minds_DoWorkKept".Translate().Resolve() : null;
        }
        var parts = new List<string>();
        if (changed > 0)
        {
            parts.Add("Minds_DoWork".Translate(changed).Resolve());
        }
        if (hours > 0)
        {
            parts.Add("Minds_DoNightOwl".Translate(hours).Resolve());
        }
        return ConcernHandlers.Join(parts);
    }
}

internal sealed class ResearchConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Research };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        if (view.ResearchBenches.Count == 0)
        {
            string room = view.Inputs.ResearchBenchWanted ? Research.PlaceBench(view.Map, view.Needs, view.State, now, pawn.thingIDNumber) : null;
            return room == null ? null : "Minds_DoResearchBench".Translate(room).Resolve();
        }
        ResearchProjectDef was = Find.ResearchManager.GetProject();
        ResearchChoice choice = was == null ? Research.Choose(view.ResearchOpen, view.Inputs, view.ResearchBenches) : view.ResearchRedirect;
        if (choice == null || choice.Project == was)
        {
            return null;
        }
        Find.ResearchManager.SetCurrentProject(choice.Project);
        if (Find.ResearchManager.GetProject() != choice.Project)
        {
            return null;
        }
        view.State.researchSet = choice.Project.defName;
        string why = ("Minds_ResearchNeed_" + (choice.Need ?? "none")).Translate().Resolve();
        string phrase = choice.Target == choice.Project
            ? "Minds_DoResearch".Translate(choice.Project.LabelCap, why).Resolve()
            : "Minds_DoResearchToward".Translate(choice.Project.LabelCap, choice.Target.LabelCap, why).Resolve();
        return was == null ? phrase : "Minds_DoResearchRedirect".Translate(was.LabelCap, phrase).Resolve();
    }
}

internal sealed class TidyConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Tidy };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        WorkTypeDef work = ConcernEvaluator.TidyWork(pawn, view.Inputs);
        if (work == null || mind.tasks.Any(t => t.kind == Concerns.Tidy && t.Open(now)))
        {
            return null;
        }
        int was = pawn.workSettings.GetPriority(work);
        if (!Priorities.Set(pawn, mind, work, 1, now, adopt: false))
        {
            return null;
        }
        string reason = "Minds_ConcernTidy".Translate(view.Inputs.Clutter, view.Inputs.Filth).Resolve();
        int span = Delegation.Hours(PlannerWeights.Deliberation.TaskHours);
        mind.tasks.Add(new MindTask
        {
            kind = Concerns.Tidy,
            work = work.defName,
            from = pawn.thingIDNumber,
            fromName = pawn.LabelShort,
            reason = reason,
            created = now,
            until = now + span,
            done = true,
            set = 1,
            restore = was,
        });
        string label = work.gerundLabel.NullOrEmpty() ? work.labelShort : work.gerundLabel;
        return "Minds_DoTidy".Translate(label, view.Inputs.Clutter, view.Inputs.Filth).Resolve();
    }
}
