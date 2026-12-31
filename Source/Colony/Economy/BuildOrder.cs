using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony.Economy;

internal sealed class BuildStage
{
    public string Key;
    public string Label;
    public int Due = -1;
    public bool Done;
    public bool Started;
    public WorkTypeDef Work;
}

internal interface IBuildOrder
{
    IReadOnlyList<BuildStage> Stages(ColonyMindComponent state, int now);
    bool StartNext(ColonyMindComponent state, BuildStage stage, Pawn actor, int now);
}

internal static class BuildOrders
{
    private static IBuildOrder registered;

    internal static void Register(IBuildOrder order) => registered = order;

    internal static IBuildOrder Current => registered ?? PlannedProjects.Instance;
}

internal sealed class PlannedProjects : IBuildOrder
{
    internal const string PrivateRooms = "private_rooms";
    internal const string Projects = "projects";
    internal const string Study = "research";
    internal static readonly PlannedProjects Instance = new();

    public IReadOnlyList<BuildStage> Stages(ColonyMindComponent state, int now)
    {
        Map map = state.map;
        List<Pawn> colonists = Production.Colonists(map);
        int waiting = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
            .Count(t => t.Faction == Faction.OfPlayer);
        List<Building_ResearchBench> benches = Research.Benches(map);
        return new List<BuildStage>
        {
            new()
            {
                Key = PrivateRooms, Label = "Minds_GrowthStage_private_rooms".Translate().Resolve(), Work = WorkTypeDefOf.Construction,
                Done = colonists.All(p => p.ownership?.OwnedRoom is Room room && room.Role == RoomRoleDefOf.Bedroom),
                Started = state.rooms.Any(r => r.role == RoomPlanner.Bedroom && !RoomPlanner.Built(map, r)),
            },
            new() { Key = Projects, Label = "Minds_GrowthStage_projects".Translate(waiting).Resolve(), Work = WorkTypeDefOf.Construction, Done = waiting == 0, Started = true },
            new()
            {
                Key = Study, Label = "Minds_GrowthStage_research".Translate().Resolve(), Work = WorkTypeDefOf.Research,
                Done = !Research.Idle || benches.Count == 0 || Research.Available(benches).Count == 0,
            },
        };
    }

    public bool StartNext(ColonyMindComponent state, BuildStage stage, Pawn actor, int now)
    {
        Map map = state.map;
        switch (stage.Key)
        {
            case PrivateRooms:
                return RoomPlanner.PlanRoom(map, BuildPlanner.Anchor(map), state.View(now).Needs, RoomPlanner.Bedroom, state, now, actor.thingIDNumber, 1) != null;
            case Study:
                List<Building_ResearchBench> benches = Research.Benches(map);
                ResearchProjectDef project = Project(Research.Available(benches), state.View(now).Inputs, benches);
                if (project == null) return false;
                Find.ResearchManager.SetCurrentProject(project);
                stage.Label = project.LabelCap;
                return Find.ResearchManager.GetProject() == project;
            default:
                return false;
        }
    }

    internal static ResearchProjectDef Project(List<ResearchProjectDef> available, ConcernInputs inputs, List<Building_ResearchBench> benches) =>
        Research.Choose(available, inputs, benches)?.Project
        ?? available.OrderBy(p => p.CostApparent).ThenBy(p => p.defName, StringComparer.Ordinal).FirstOrDefault();
}
