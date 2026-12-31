using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal static class ConstructionCommitments
{
    private static readonly IReadOnlySet<int> None = new HashSet<int>();

    internal static IReadOnlySet<int> Paused(ColonyMindComponent state, int now)
    {
        if (state == null || !ModsConfig.IdeologyActive) return None;
        Map map = state.map;
        int stale = (int)(PlannerWeights.Build.StaleRoomDays * GenDate.TicksPerDay);
        var candidates = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).OfType<Blueprint_Build>()
            .Where(b => b.GetType() == typeof(Blueprint_Build) && b.Faction == Faction.OfPlayer && b.TickSpawned >= 0
                && now - b.TickSpawned >= stale && b.def.entityDefToBuild is ThingDef { canGenerateDefaultDesignator: false }
                && b.StyleSourcePrecept == null && b.StyleDef == null && b.overrideGraphicIndex == null && b.questTags.NullOrEmpty() && !b.IsForbidden(Faction.OfPlayer))
            .ToList();
        if (candidates.Count == 0) return None;

        static bool Potential(Pawn p) => !p.Dead && (p.IsFreeColonist || p.IsSlaveOfColony
            || p.Faction == Faction.OfPlayer && !p.WorkTypeIsDisabled(WorkTypeDefOf.Construction));
        if (!map.mapPawns.AllPawns.Any(Potential)) return None;
        List<Ideo> ideologies = Find.Maps.SelectMany(m => m.mapPawns.AllPawns)
            .Concat(Find.WorldObjects.Caravans.Where(c => c.Faction == Faction.OfPlayer).SelectMany(c => c.PawnsListForReading))
            .Where(Potential).Select(p => p.Ideo).Distinct().ToList();
        if (ideologies.Contains(null)) return None;
        var eligible = new Dictionary<ThingDef, bool>();
        bool IdeologyAllows(Blueprint_Build blueprint)
        {
            if (!eligible.TryGetValue(blueprint.def, out bool willing))
                eligible[blueprint.def] = willing = ideologies.Any(ideo => ideo.MembersCanBuild(blueprint));
            return willing;
        }

        var impossible = candidates.Where(b => !IdeologyAllows(b)).ToList();
        if (impossible.Count == 0) return None;
        List<Job> ordered = map.mapPawns.AllPawnsSpawned.Where(Potential).SelectMany(p =>
                (p.jobs?.jobQueue?.Select(q => q.job) ?? Enumerable.Empty<Job>()).Append(p.CurJob))
            .Where(job => job?.playerForced == true).ToList();
        var matches = impossible.Where(b => !map.reservationManager.IsReservedByAnyoneOf(b, Faction.OfPlayer)
                && !ordered.Any(job => job.AnyTargetIs(b) || job.AnyTargetIs(b.Position)))
            .GroupBy(b => (b.Position, b.def.entityDefToBuild, b.stuffToUse, b.Rotation, b.TickSpawned))
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single());
        if (matches.Count == 0) return None;
        var counts = new Dictionary<int, int>();
        foreach (PlannedPlacement p in state.placements)
        {
            if (p.pawnId >= 0 && matches.TryGetValue((p.cell, p.def, p.stuff, p.rot, p.tick), out Blueprint_Build blueprint))
                counts[blueprint.thingIDNumber] = counts.GetValueOrDefault(blueprint.thingIDNumber) + 1;
        }
        return counts.Where(p => p.Value == 1).Select(p => p.Key).ToHashSet();
    }
}
