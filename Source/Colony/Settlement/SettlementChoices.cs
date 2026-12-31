using System;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace WaylithMinds.Colony;

internal static class SettlementChoices
{
    internal static IEnumerable<(string label, IntVec3 core)> CoreCandidates(Map map, GroundGrid grid, int[] open, LandSurvey survey, IntVec3 keep, PlanConfig c)
    {
        var found = new List<(string label, IntVec3 core)>();
        bool Add(string label, IntVec3 cell)
        {
            if (!cell.IsValid || !cell.InBounds(map) || found.Count >= c.Candidates || found.Any(f => f.core.InHorDistOf(cell, c.CandidateSpacing)))
            {
                return false;
            }
            found.Add((label, cell));
            return true;
        }
        if (keep.IsValid)
        {
            Add("kept", keep);
            return found;
        }
        Add("start", survey.start);
        foreach (RuinSlot ruin in survey.ruins.Where(r => r.rect.CenterCell.InHorDistOf(survey.start, c.CandidateReach)).Take(3))
        {
            Add("ruin", ruin.rect.CenterCell);
        }
        var near = GenRadial.RadialCellsAround(survey.start, Math.Min(c.CandidateReach, GenRadial.MaxRadialPatternRadius - 1f), true).Where(cell => cell.InBounds(map)).ToList();
        int w = grid.Width;
        int Open(CellRect r) => open[(r.maxZ + 1) * (w + 1) + r.maxX + 1] - open[r.minZ * (w + 1) + r.maxX + 1] - open[(r.maxZ + 1) * (w + 1) + r.minX] + open[r.minZ * (w + 1) + r.minX];
        int Rock(IntVec3 cell) => CellRect.CenteredOn(cell, 3).ClipInsideMap(map).Cells.Count(n => grid.Kind[grid.Index(n.x, n.z)] == Ground.Rock);
        int rock = 0;
        foreach (IntVec3 cell in near.Where(cell => grid.Kind[grid.Index(cell.x, cell.z)] == Ground.Open && GenAdj.CardinalDirections.Any(d => (cell + d).InBounds(map)
                     && grid.Kind[grid.Index((cell + d).x, (cell + d).z)] == Ground.Rock)).OrderByDescending(Rock).ThenBy(cell => cell.DistanceToSquared(survey.start)))
        {
            if (rock >= 2)
            {
                break;
            }
            rock += Add("rock", cell) ? 1 : 0;
        }
        IntVec3 flat = near.Where(cell => CellRect.CenteredOn(cell, 7).InBounds(map)).OrderByDescending(cell => Open(CellRect.CenteredOn(cell, 7)))
            .ThenBy(cell => cell.DistanceToSquared(survey.start)).FirstOrDefault();
        Add("open", flat.IsValid && flat.InBounds(map) ? flat : IntVec3.Invalid);
        foreach (IntVec3 dir in GenAdj.CardinalDirections)
        {
            Add("open", survey.start + dir * (c.CandidateReach / 2));
        }
        return found;
    }

    internal static int PickLayout(List<LayoutOption> options)
    {
        int best = -1;
        for (int i = 0; i < options.Count; i++)
        {
            if (options[i].failed == null && (best < 0 || options[i].score < options[best].score))
            {
                best = i;
            }
        }
        return best;
    }

    internal static string RuinRole(RuinSlot slot, List<(string role, int count, int side)> rooms)
    {
        int w = slot.rect.Width - 2;
        int h = slot.rect.Height - 2;
        return rooms.Where(r => r.side * r.side <= w * h && Math.Min(w, h) >= 2).OrderByDescending(r => r.side).ThenByDescending(r => r.count).Select(r => r.role).FirstOrDefault();
    }

    internal static Pawn Sleeper(List<Pawn> takers, int slots, bool shared, Func<Pawn, Pawn> partner)
    {
        return shared ? takers.FirstOrDefault() : takers.FirstOrDefault(p => slots >= 2 ? partner(p) != null : partner(p) == null);
    }

    internal static ThingDef Stuff(IEnumerable<(ThingDef stuff, int stock, int needed)> options)
    {
        return options.FirstOrDefault(o => o.stock >= o.needed).stuff;
    }

    internal static (ThingDef def, ThingDef stuff)? Cover(IEnumerable<(ThingDef def, ThingDef stuff, float work, bool affordable)> options)
    {
        foreach ((ThingDef def, ThingDef stuff, float _, bool _) in options.Where(o => o.affordable).OrderBy(o => o.work).ThenBy(o => o.def.defName).ThenBy(o => o.stuff?.defName))
        {
            return (def, stuff);
        }
        return null;
    }
}
