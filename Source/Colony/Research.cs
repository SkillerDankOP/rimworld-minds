using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal sealed record ResearchChoice(ResearchProjectDef Project, ResearchProjectDef Target, string Need, float Rate);

internal static class Research
{
    internal const string Food = "food";
    internal const string Heat = "heat";
    internal const string Defense = "defense";
    internal const string Power = "power";
    internal const string Medicine = "medicine";
    internal const string BenchKind = "researchbench";
    internal static readonly string[] Needs = { Food, Heat, Defense, Power, Medicine };

    private static readonly Dictionary<ResearchProjectDef, Dictionary<string, float>> needsOf = new();
    private static Dictionary<ResearchProjectDef, List<ResearchProjectDef>> children;
    private static List<ThingDef> benches;

    internal static bool Idle => Find.ResearchManager != null && Find.ResearchManager.GetProject() == null;

    internal static List<Building_ResearchBench> Benches(Map map)
    {
        return map.listerBuildings.AllBuildingsColonistOfClass<Building_ResearchBench>().ToList();
    }

    internal static List<ResearchProjectDef> Available(List<Building_ResearchBench> benches)
    {
        return DefDatabase<ResearchProjectDef>.AllDefsListForReading
            .Where(project => project.baseCost > 0f && project.knowledgeCategory == null && project.CanStartNow && benches.Any(b => project.CanBeResearchedAt(b, true)))
            .ToList();
    }

    internal static ResearchChoice Choose(List<ResearchProjectDef> available, ConcernInputs c, List<Building_ResearchBench> benches)
    {
        ResearchChoice best = null;
        foreach (ResearchProjectDef project in available.OrderBy(p => p.CostApparent).ThenBy(p => p.defName, StringComparer.Ordinal))
        {
            ResearchChoice choice = Rate(project, c, benches);
            if (best == null || choice.Rate > best.Rate)
            {
                best = choice;
            }
        }
        return best;
    }

    internal static ResearchChoice Redirect(List<ResearchProjectDef> available, ConcernInputs c, List<Building_ResearchBench> benches)
    {
        ResearchProjectDef current = Find.ResearchManager?.GetProject();
        if (current == null || available.Count == 0)
        {
            return null;
        }
        ResearchChoice best = Choose(available, c, benches);
        if (best?.Need == null || best.Project == current)
        {
            return null;
        }
        return best.Rate > Rate(current, c, benches).Rate * (1f + PlannerWeights.Work.ResearchSwitchCost) ? best : null;
    }

    private static ResearchChoice Rate(ResearchProjectDef project, ConcernInputs c, List<Building_ResearchBench> benches)
    {
        var best = new ResearchChoice(project, project, null, 0f);
        foreach (ResearchProjectDef target in Toward(project))
        {
            if (target != project && !benches.Any(bench => target.CanBeResearchedAt(bench, true)))
            {
                continue;
            }
            (string need, float value) = Value(target, target == project, c);
            float cost = value > 0f ? Left(target) : float.PositiveInfinity;
            if (value / Math.Max(1f, cost) > best.Rate)
            {
                best = new ResearchChoice(project, target, need, value / Math.Max(1f, cost));
            }
        }
        return best;
    }

    private static (string need, float value) Value(ResearchProjectDef target, bool open, ConcernInputs c)
    {
        Dictionary<string, float> weights = PlannerWeights.Work.ResearchNeeds;
        string need = null;
        float value = 0f;
        Dictionary<string, float> credit = NeedsOf(target);
        foreach (string candidate in credit.Keys.Concat(target == c.ClimateResearch ? new[] { Heat } : Array.Empty<string>()).Distinct())
        {
            float intensity = candidate switch
            {
                Food => target == c.FoodResearch ? 1f : open ? 0f : Math.Clamp(c.FoodDemand, 0f, 1f),
                Heat => target == c.ClimateResearch ? 1f : c.ClimateExposure > 0f ? Math.Clamp(c.ClimateDemand, 0f, 1f) * credit.GetValueOrDefault(Heat) : 0f,
                _ => credit.GetValueOrDefault(candidate),
            };
            float worth = weights.GetValueOrDefault(candidate) * intensity;
            if (worth > value)
            {
                (need, value) = (candidate, worth);
            }
        }
        return (need, value);
    }

    private static IEnumerable<ResearchProjectDef> Toward(ResearchProjectDef project)
    {
        children ??= DefDatabase<ResearchProjectDef>.AllDefsListForReading
            .SelectMany(child => (child.prerequisites ?? new List<ResearchProjectDef>()).Concat(child.hiddenPrerequisites ?? new List<ResearchProjectDef>()).Select(parent => (parent, child)))
            .GroupBy(pair => pair.parent).ToDictionary(group => group.Key, group => group.Select(pair => pair.child).Distinct().ToList());
        var seen = new HashSet<ResearchProjectDef> { project };
        var queue = new Queue<ResearchProjectDef>();
        queue.Enqueue(project);
        while (queue.Count > 0)
        {
            ResearchProjectDef next = queue.Dequeue();
            yield return next;
            foreach (ResearchProjectDef child in children.GetValueOrDefault(next) ?? new List<ResearchProjectDef>())
            {
                if (!child.IsFinished && seen.Add(child))
                {
                    queue.Enqueue(child);
                }
            }
        }
    }

    private static float Left(ResearchProjectDef target)
    {
        var seen = new HashSet<ResearchProjectDef>();
        var stack = new Stack<ResearchProjectDef>();
        stack.Push(target);
        float left = 0f;
        while (stack.Count > 0)
        {
            ResearchProjectDef next = stack.Pop();
            if (next.IsFinished || !seen.Add(next))
            {
                continue;
            }
            if (next.IsHidden || next.knowledgeCategory != null || next.baseCost <= 0f || !next.TechprintRequirementMet)
            {
                return float.PositiveInfinity;
            }
            left += next.CostApparent - next.ProgressApparent;
            foreach (ResearchProjectDef parent in (next.prerequisites ?? new List<ResearchProjectDef>()).Concat(next.hiddenPrerequisites ?? new List<ResearchProjectDef>()))
            {
                stack.Push(parent);
            }
        }
        return left;
    }

    private static Dictionary<string, float> NeedsOf(ResearchProjectDef project)
    {
        if (needsOf.TryGetValue(project, out Dictionary<string, float> cached))
        {
            return cached;
        }
        var found = new Dictionary<string, float>();
        void Credit(string need, float share) => found[need] = Math.Max(found.GetValueOrDefault(need), share);
        foreach (ThingDef def in project.UnlockedDefs.OfType<ThingDef>())
        {
            if (def.building?.isMealSource == true || (def.thingClass != null && typeof(Building_PlantGrower).IsAssignableFrom(def.thingClass))
                || (def.plant?.harvestedThingDef != null && ColonyNeeds.IsFood(def.plant.harvestedThingDef)) || (def.IsNutritionGivingIngestible && ColonyNeeds.IsFood(def)))
            {
                Credit(Food, 1f);
            }
            if (Warmth(def) > 0f)
            {
                Credit(Heat, Math.Min(1f, Warmth(def) / StrongestWarmth()));
            }
            if (def.building?.IsTurret == true || def.IsWeapon)
            {
                Credit(Defense, 1f);
            }
            if (Generates(def))
            {
                Credit(Power, 1f);
            }
            if (def.IsMedicine)
            {
                Credit(Medicine, 1f);
            }
        }
        needsOf[project] = found;
        return found;
    }

    private static float strongestWarmth;

    private static bool Generates(ThingDef def) => def.comps != null && def.comps.Any(comp => comp is CompProperties_Battery || (comp is CompProperties_Power power && power.PowerConsumption < 0f));

    private static float Warmth(ThingDef def)
    {
        if (def.category != ThingCategory.Building || def.comps == null || def.AllRecipes.Count > 0 || Generates(def))
        {
            return 0f;
        }
        return def.comps.Select(comp => comp is CompProperties_TempControl control ? Math.Abs(control.energyPerSecond)
            : comp is CompProperties_HeatPusher push ? Math.Abs(push.heatPerSecond) : 0f).DefaultIfEmpty(0f).Max();
    }

    private static float StrongestWarmth()
    {
        if (strongestWarmth <= 0f)
        {
            strongestWarmth = Math.Max(1f, DefDatabase<ThingDef>.AllDefsListForReading.Where(def => def.BuildableByPlayer && def.comps != null)
                .SelectMany(def => def.comps.OfType<CompProperties_TempControl>()).Select(control => Math.Abs(control.energyPerSecond)).DefaultIfEmpty(0f).Max());
        }
        return strongestWarmth;
    }

    internal static bool BenchPending(Map map)
    {
        return map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
            .Any(thing => thing.Faction == Faction.OfPlayer && thing.def.entityDefToBuild is ThingDef def && def.thingClass != null && typeof(Building_ResearchBench).IsAssignableFrom(def.thingClass));
    }

    internal static List<ThingDef> BenchDefs() => benches ??= DefDatabase<ThingDef>.AllDefsListForReading
        .Where(def => def.category == ThingCategory.Building && def.thingClass != null && typeof(Building_ResearchBench).IsAssignableFrom(def.thingClass)
            && def.BuildableByPlayer && def.blueprintDef != null && def.hasInteractionCell
            && def.comps?.Any(comp => comp is CompProperties_Power power && power.PowerConsumption > 0f) != true)
        .OrderBy(def => def.CostStuffCount + (def.CostList?.Sum(cost => cost.count) ?? 0)).ThenBy(def => def.defName).ToList();

    private static bool Affordable(ThingDef def, ColonyNeeds needs, out ThingDef stuff)
    {
        bool Covers(ThingDef material) => (def.CostList ?? new List<ThingDefCountClass>())
            .All(cost => needs.Available(cost.thingDef) >= cost.count + (cost.thingDef == material ? def.CostStuffCount : 0));
        stuff = null;
        if (!def.MadeFromStuff)
        {
            return Covers(null);
        }
        stuff = needs.Items.Keys.Where(material => material.stuffProps?.CanMake(def) == true && needs.Available(material) >= def.CostStuffCount && Covers(material))
            .OrderBy(material => material.BaseMarketValue).ThenBy(material => material.defName).FirstOrDefault();
        return stuff != null;
    }

    internal static BenchPlan Plan(Map map, ColonyNeeds needs, ColonyMindComponent state)
    {
        var rooms = RoomPlanner.BenchRooms(map, state).Concat(state.rooms.Where(room => RoomPlanner.Built(map, room))).Distinct().ToList();
        foreach (ThingDef def in BenchDefs().Where(def => def.IsResearchFinished))
        {
            if (!Affordable(def, needs, out ThingDef stuff))
            {
                continue;
            }
            foreach (PlannedRoom room in SitePlan.RankRooms(map, state, def, rooms))
            {
                CellRect interior = room.rect.ContractedBy(1);
                foreach (IntVec3 cell in interior.Cells.OrderBy(cell => cell.DistanceToSquared(interior.CenterCell)))
                {
                    foreach (Rot4 rot in new[] { Rot4.North, Rot4.East, Rot4.South, Rot4.West })
                    {
                        CellRect rect = GenAdj.OccupiedRect(cell, rot, def.size);
                        IntVec3 spot = ThingUtility.InteractionCellWhenAt(def, cell, rot, map);
                        if (rect.Cells.All(interior.Contains) && interior.Contains(spot) && spot.GetEdifice(map) == null && !BuildPlanner.HasConstruction(map, spot)
                            && rect.Cells.All(c => c.GetEdifice(map) == null && !BuildPlanner.HasConstruction(map, c))
                            && BuildService.Placeable(map, def, cell, rot, stuff))
                        {
                            return new BenchPlan(def, stuff, cell, rot, room);
                        }
                    }
                }
            }
        }
        return null;
    }

    internal static string PlaceBench(Map map, ColonyNeeds needs, ColonyMindComponent state, int now, int pawnId)
    {
        BenchPlan plan = Plan(map, needs, state);
        return plan != null && BuildService.Place(state, plan.Def, plan.Stuff, plan.Cell, plan.Rot, BenchKind, pawnId, now) != null
            ? ColonyMindComponent.PlanKindLabel(plan.Room.role)
            : null;
    }

    internal sealed record BenchPlan(ThingDef Def, ThingDef Stuff, IntVec3 Cell, Rot4 Rot, PlannedRoom Room);
}
