using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

public sealed class SettlementState : IExposable
{
    internal LandSurvey survey;
    internal SettlementPlan plan;
    internal int surveys;
    internal int plans;
    internal Dictionary<string, int> outside = new();
    internal string lastOutside;
    internal int adopted;
    internal BuildOrder order = new();

    public void ExposeData()
    {
        Scribe_Deep.Look(ref order, "order");
        order ??= new BuildOrder();
        Scribe_Deep.Look(ref survey, "survey");
        Scribe_Deep.Look(ref plan, "plan");
        Scribe_Values.Look(ref surveys, "surveys");
        Scribe_Values.Look(ref plans, "plans");
        Scribe_Collections.Look(ref outside, "outside", LookMode.Value, LookMode.Value);
        Scribe_Values.Look(ref lastOutside, "lastOutside");
        Scribe_Values.Look(ref adopted, "adopted");
        outside ??= new Dictionary<string, int>();
    }
}

internal static class SettlementPlanner
{
    internal const string Kind = "settlement";

    private static SettlementConfig C => SettlementConfig.Current;

    internal static LandSurvey Survey(Map map) => ColonyMindComponent.For(map)?.settlement.survey;

    private static bool planning;

    internal static SettlementPlan Plan(Map map)
    {
        ColonyMindComponent state = map == null ? null : ColonyMindComponent.For(map);
        SettlementPlan plan = state?.settlement.plan;
        if (plan == null && state != null && !planning && SettlementConfig.Ready && ColonyMindComponent.Enabled && Current.ProgramState == ProgramState.Playing
            && ColonyNeeds.ColonistsOf(map).Count > 0)
        {
            planning = true;
            try
            {
                plan = Replan(state, Find.TickManager.TicksGame);
            }
            catch (Exception error)
            {
                Log.ErrorOnce($"{MindsMod.Tag} settlement planning failed: {error}", 0x61a07);
                state.settlement.plan = new SettlementPlan { tick = Find.TickManager.TicksGame, why = "error" };
            }
            finally
            {
                planning = false;
            }
        }
        return plan != null && plan.core.IsValid && SettlementConfig.Ready ? plan : null;
    }

    internal static IntVec3? Core(Map map) => Plan(map)?.core;

    internal static CellRect? District(Map map, string role)
    {
        PlanDistrict district = Plan(map)?.Get(SettlementLayout.DistrictOfRole(role) ?? role);
        return district?.rect;
    }

    internal static bool Inside(Map map, string role, IntVec3 cell) => District(map, role) is CellRect rect && rect.Contains(cell);

    internal static bool Reserved(Map map, string role, IntVec3 cell)
    {
        SettlementPlan plan = Plan(map);
        if (plan == null)
        {
            return false;
        }
        string own = SettlementLayout.DistrictOfRole(role) ?? role;
        return plan.districts.Any(d => d.name != own && d.rect.Contains(cell));
    }

    internal static IntVec3 Anchor(Map map, string role, IntVec3 fallback)
    {
        SettlementPlan plan = Plan(map);
        return District(map, role)?.CenterCell ?? plan?.core ?? fallback;
    }

    internal static string UseRole(string use) => use switch
    {
        "bed" => RoomPlanner.Bedroom,
        "storage" => Storeroom,
        "bench" => RoomPlanner.Workshop,
        "recreation" => RoomPlanner.Recreation,
        "medical" => RoomPlanner.Hospital,
        "growing" => SettlementPlan.Fields,
        _ => RoomPlanner.Kitchen,
    };

    internal const string Storeroom = "storeroom";

    internal static float Misfit(Map map, string role, CellRect rect)
    {
        if (District(map, role) is not CellRect home)
        {
            return 0f;
        }
        CellRect room = home.ExpandedBy(C.Plan.PathCells);
        int outside = rect.Area - (room.Overlaps(rect) ? CellRect.FromLimits(Math.Max(room.minX, rect.minX), Math.Max(room.minZ, rect.minZ), Math.Min(room.maxX, rect.maxX),
            Math.Min(room.maxZ, rect.maxZ)).Area : 0);
        int foreign = Plan(map).districts.Where(d => d.name != SettlementLayout.DistrictOfRole(role) && d.rect.Overlaps(rect)).Sum(d => 1);
        return (outside + foreign * rect.Area) * C.Plan.OutsideCellTicks;
    }

    internal static void Placed(ColonyMindComponent state, string role, CellRect rect, int now)
    {
        Map map = state.map;
        if (District(map, role) is not CellRect home || home.ExpandedBy(C.Plan.PathCells).Contains(rect.CenterCell))
        {
            return;
        }
        string key = RoomPlanner.RoleKey(role);
        state.settlement.outside[key] = state.settlement.outside.GetValueOrDefault(key) + 1;
        state.settlement.lastOutside = $"{key} at {rect.CenterCell.x},{rect.CenterCell.z}: district_full";
        state.Skip("settlement:outside:" + key, "district_full", now);
        SettlementPlan plan = Plan(map);
        if (plan.Get(SettlementLayout.DistrictOfRole(role) ?? role) is PlanDistrict district && !SettlementLayout.Cover(map, plan, district, rect))
        {
            SettlementLayout.Widen(map, plan, district, district.rect.Area + rect.Area);
        }
        plan.revision++;
    }

    internal static bool Beyond(Map map, CellRect rect)
    {
        DefencePlan line = Plan(map)?.line;
        if (line != null && !line.entrySpace.IsEmpty && line.entrySpace.Overlaps(rect)) return true;
        if (!DefenceLine.Started(map, line))
        {
            return false;
        }
        CellRect inner = line.ring.ContractedBy(1);
        return !inner.Contains(new IntVec3(rect.minX, 0, rect.minZ)) || !inner.Contains(new IntVec3(rect.maxX, 0, rect.maxZ));
    }

    internal static IEnumerable<CellRect> RuinRooms(Map map, string role, int width, int height)
    {
        SettlementPlan plan = Plan(map);
        if (plan == null)
        {
            yield break;
        }
        string key = RoomPlanner.RoleKey(role);
        foreach (RuinSlot slot in plan.ruins.Where(r => r.roomTick < 0 && r.role == key))
        {
            if (slot.rect.Width >= width && slot.rect.Height >= height || slot.rect.Width >= height && slot.rect.Height >= width)
            {
                yield return slot.rect;
            }
        }
    }

    internal static int Adopt(ColonyMindComponent state, CellRect rect, int now, int pawnId)
    {
        Map map = state.map;
        int claimed = 0;
        foreach (IntVec3 cell in rect.EdgeCells)
        {
            if (cell.GetEdifice(map) is Building b && SiteSurvey.RuinPiece(b))
            {
                b.SetFaction(Faction.OfPlayer);
                state.Record("adopt", b.def, b.Stuff, cell, b.Rotation, now, -1, pawnId);
                claimed++;
            }
        }
        RuinSlot slot = Plan(map)?.ruins.FirstOrDefault(r => r.rect == rect);
        if (slot != null)
        {
            slot.roomTick = now;
        }
        state.settlement.adopted += claimed;
        return claimed;
    }

    internal static Pawn Actor(Map map, ColonyMindComponent state)
    {
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        Pawn leader = Authority.Leader(colonists, Authority.Speaker(colonists, state.speakerId))?.Pawn;
        return leader ?? PawnPick.Best(colonists, WorkTypeDefOf.Construction);
    }

    internal static void Tick(ColonyMindComponent state, int now)
    {
        if (!SettlementConfig.Ready || !ColonyMindComponent.Enabled || !state.cooldowns.Ready(Cooldowns.Settlement, now, (int)(C.Tick.ReviewHours * GenDate.TicksPerHour)))
        {
            return;
        }
        state.cooldowns.Mark(Cooldowns.Settlement, now);
        Map map = state.map;
        int colonists = ColonyNeeds.ColonistsOf(map).Count;
        if (colonists == 0 || Actor(map, state) == null)
        {
            return;
        }
        SettlementState s = state.settlement;
        bool surveyed = false;
        if (s.survey == null || now - s.survey.tick >= C.Tick.SurveyDays * GenDate.TicksPerDay || now < s.survey.tick)
        {
            Resurvey(state, now);
            surveyed = true;
        }
        SettlementPlan plan = s.plan;
        if (plan == null || !plan.core.IsValid)
        {
            Replan(state, now);
            return;
        }
        if (plan.colonists < colonists || now - plan.tick >= C.Plan.ReviseDays * GenDate.TicksPerDay || now < plan.tick)
        {
            Revise(state, plan, Math.Max(plan.colonists, colonists), now);
        }
        if (surveyed || plan.line == null || plan.line.revision != plan.revision)
        {
            Fortify(state, plan, now);
        }
        if (plan.line != null)
        {
            DefenceLine.Observe(map, plan.line, s.survey.gaps.FirstOrDefault()?.cell ?? IntVec3.Invalid, now);
        }
        s.order.Tick(state, now, Actor(map, state));
    }

    internal static IBuildOrder Order(Map map) => map == null ? null : ColonyMindComponent.For(map)?.settlement.order;

    private static void Revise(ColonyMindComponent state, SettlementPlan plan, int colonists, int now)
    {
        string change = plan.colonists != colonists ? "Minds_SettlementColonists".Translate(plan.colonists, colonists).Resolve() : "Minds_SettlementReview".Translate().Resolve();
        int grown = SettlementLayout.Grow(state.map, plan, colonists);
        plan.tick = now;
        if (grown == 0 && plan.colonists == colonists)
        {
            return;
        }
        plan.colonists = colonists;
        plan.revision++;
        state.settlement.plans++;
        DecisionRecord.Write(Actor(state.map, state), Kind, "Minds_DoSettlementRevise".Translate(plan.districts.Count, plan.ruins.Count, change).Resolve(),
            "Minds_SettlementGrew".Translate(grown).Resolve());
        Fortify(state, plan, now);
    }

    internal static LandSurvey Resurvey(ColonyMindComponent state, int now)
    {
        SettlementState s = state.settlement;
        IntVec3 start = s.plan?.core.IsValid == true ? s.plan.core : SitePlan.Core(state.map);
        s.survey = SiteSurvey.Survey(state.map, start);
        s.surveys++;
        return s.survey;
    }

    internal static SettlementPlan Replan(ColonyMindComponent state, int now)
    {
        Map map = state.map;
        SettlementState s = state.settlement;
        s.survey ??= Resurvey(state, now);
        SettlementPlan old = s.plan;
        IntVec3 keep = old?.core.IsValid == true ? old.core : IntVec3.Invalid;
        SettlementPlan plan = SettlementLayout.Make(map, state, s.survey, ColonyNeeds.ColonistsOf(map).Count, keep, now);
        plan.revision = (old?.revision ?? -1) + 1;
        plan.created = old?.created >= 0 ? old.created : now;
        s.plan = plan;
        s.plans++;
        Pawn actor = Actor(map, state);
        if (!plan.core.IsValid)
        {
            state.Skip("settlement:plan", plan.why, now);
            return plan;
        }
        LayoutOption chosen = plan.options.First(o => o.core == plan.core && o.failed == null);
        string phrase = "Minds_DoSettlementPlan".Translate(plan.label, plan.core.x, plan.core.z, plan.districts.Count, plan.ruins.Count).Resolve();
        string why = "Minds_SettlementPlanWhy".Translate(plan.options.Count(o => o.failed == null), plan.options.Count, chosen.walk.ToString("0"), chosen.build.ToString("0"),
            chosen.defence.ToString("0"), chosen.growth.ToString("0"), plan.why).Resolve();
        DecisionRecord.Write(actor, Kind, phrase, why);
        Fortify(state, plan, now);
        return plan;
    }

    private static void Fortify(ColonyMindComponent state, SettlementPlan plan, int now)
    {
        DefencePlan old = plan.line;
        if (DefenceLine.Started(state.map, old))
        {
            old.revision = plan.revision;
            return;
        }
        DefencePlan line = DefenceLine.Compute(state.map, state.settlement.survey, plan, state.rooms, now);
        plan.line = line;
        if (line == null || old != null && old.walls.Count == line.walls.Count && old.gates.SequenceEqual(line.gates))
        {
            return;
        }
        DecisionRecord.Write(Actor(state.map, state), Kind, "Minds_DoSettlementLine".Translate(line.walls.Count, line.gates.Count, line.gaps.Count, line.posts.Count).Resolve(),
            "Minds_SettlementLineWhy".Translate(line.options, line.free, line.leaks).Resolve());
    }

    internal static bool OnLine(Map map, IntVec3 cell)
    {
        DefencePlan line = Plan(map)?.line;
        return line != null && (line.walls.Contains(cell) || line.gates.Contains(cell) || line.posts.Any(p => p.cover == cell));
    }

    internal static DefenceView? Line(Map map)
    {
        DefencePlan line = Plan(map)?.line;
        return line == null ? null : DefenceLine.View(map, line);
    }

    internal static bool AdvanceLine(ColonyMindComponent state, int now, out string blocker)
    {
        SettlementPlan plan = Plan(state.map);
        Pawn actor = Actor(state.map, state);
        if (plan?.line == null || actor == null)
        {
            blocker = plan?.line == null ? "no_line" : "builders";
            return false;
        }
        blocker = DefenceLine.Advance(state, plan.line, plan.core, now, actor);
        if (blocker != null && blocker != "building" && blocker != "done")
        {
            state.Skip("settlement:line", blocker, now);
        }
        return blocker == null;
    }
}
