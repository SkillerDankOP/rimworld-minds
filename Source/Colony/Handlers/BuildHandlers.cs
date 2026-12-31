using System.Collections.Generic;
using System.Linq;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class ShelterConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Shelter };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        string cold = ColdShelter.Secure(view, pawn, now);
        if (cold != null) return cold;
        if (CapabilityPlanner.Active(view.State).Any(e => e.attempt.Execution.Goal == CapabilityPlanner.Rest)) return null;
        (int beds, PlannedRoom barracks) = BuildPlanner.Shelter(view.Map, view.Anchor, view.Needs, view.State, now, pawn.thingIDNumber);
        return barracks != null ? "Minds_DoBarracks".Translate(barracks.bedSlots.Count).Resolve() : beds > 0 ? "Minds_DoBeds".Translate(beds).Resolve() : null;
    }
}

internal sealed class WorkshopConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Workshop };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        string label = RoomPlanner.ServeBench(view.Map, view.Needs, view.State, view.Inputs.CanStartRoom, now, pawn.thingIDNumber);
        return label == null ? null : "Minds_DoWorkshop".Translate(label).Resolve();
    }
}

internal sealed class ProjectsConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Projects };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        int seats = RoomPlanner.ServeSeats(view.Map, view.Needs, view.State, view.Inputs.CanStartRoom, now, pawn.thingIDNumber);
        return seats > 0 ? "Minds_DoSeats".Translate(seats).Resolve() : null;
    }
}

internal sealed class MoodConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Mood };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        string placed = view.Inputs.Recreation ? null : RoomPlanner.PlaceRecreation(view.Map, view.Anchor, view.Needs, view.State, now, pawn.thingIDNumber);
        return placed == null ? null : "Minds_DoRecreation".Translate(placed).Resolve();
    }
}

internal sealed class WishConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Wish };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        PawnMind wisherMind = mind;
        if (task != null && task.from >= 0 && task.from != pawn.thingIDNumber)
        {
            wisherMind = NarrativeComponent.Instance?.MindOf(task.from) ?? mind;
        }
        MindGoal goal = task?.target != null
            ? wisherMind.goals.FirstOrDefault(g => g.kind == "build" && g.target == task.target && !g.fulfilled)
            : ConcernEvaluator.WishOf(wisherMind, view.Map, now);
        if (goal == null)
        {
            return null;
        }
        string placed = BuildPlanner.Wish(view.Map, view.Anchor, view.Needs, goal.target, view.State, now, pawn.thingIDNumber);
        if (placed == null)
        {
            return null;
        }
        goal.fulfilled = true;
        return wisherMind == mind ? "Minds_DoWish".Translate(placed).Resolve() : "Minds_DoWishFor".Translate(placed, task.fromName ?? "-").Resolve();
    }
}

internal sealed class UpkeepConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Upkeep };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        bool applied = view.Upkeep != null && Renovation.Apply(view.Map, view.Upkeep, view.State, now, pawn.thingIDNumber);
        if (Gym.GymBoot.Active)
        {
            Log.Message($"{MindsMod.Tag} upkeep {view.Upkeep?.Kind ?? "none"} cells {view.Upkeep?.Cells.Count} applied {applied}");
        }
        if (!applied)
        {
            return null;
        }
        view.State.upkeepKind = view.Upkeep.Kind;
        view.State.upkeepTarget = view.Upkeep.TargetId;
        view.State.upkeepTick = now;
        return "Minds_DoUpkeep".Translate(view.Upkeep.TargetLabel ?? "-", view.Upkeep.Kind.Replace('_', ' ')).Resolve();
    }
}

internal sealed class AmbitionConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Ambition };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        RenovationProposal build = view.Expansion;
        if (build == null || !Renovation.Apply(view.Map, build, view.State, now, pawn.thingIDNumber))
        {
            return null;
        }
        view.State.upkeepKind = build.Kind;
        view.State.upkeepTarget = build.TargetId;
        view.State.upkeepTick = now;
        return "Minds_DoAmbition".Translate(build.TargetLabel ?? "-", build.Reason).Resolve();
    }
}

internal sealed class ProtectConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Protect };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now) => StorageCapacity.Urge(view.State, now);
}
