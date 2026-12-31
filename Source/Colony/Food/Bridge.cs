using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal static partial class FoodSecurity
{
    internal const string FishKind = "food_fish";
    private const int FishCells = 16;

    private static WaterBody FishBody(Map map, IntVec3 anchor, Pawn reacher, out List<IntVec3> cells)
    {
        cells = new List<IntVec3>();
        if (!ModsConfig.OdysseyActive || map.waterBodyTracker == null) return null;
        float radius = PlannerWeights.Supply.FoodRadius;
        WaterBody best = null;
        foreach (WaterBody body in map.waterBodyTracker.Bodies.Where(b => b.HasFish && !b.TotallyFrozen && b.waterBodyType != WaterBodyType.None))
        {
            List<IntVec3> open = body.cells.Where(c => c.InHorDistOf(anchor, radius) && c.GetTerrain(map).passability != Traversability.Impassable
                    && map.zoneManager.ZoneAt(c) == null && Designator_ZoneAdd.IsZoneableCell(c, map).Accepted)
                .OrderBy(c => c.DistanceToSquared(anchor)).Take(4 * FishCells).ToList();
            open = open.Where(c => reacher.CanReach(c, PathEndMode.OnCell, Danger.Some)).Take(FishCells).ToList();
            if (open.Count == 0 || best != null && body.Population <= best.Population) continue;
            best = body;
            cells = open;
        }
        return best;
    }

    private static IEnumerable<FoodLot> FishLots(FoodState food, WaterBody body, IEnumerable<Pawn> fishers, float start)
    {
        float population = body.Population;
        List<ThingDef> fish = body.CommonFishIncludingExtras.Where(ColonyNeeds.IsFood).ToList();
        if (fish.Count == 0 || population < FishingUtility.MinFishPopulationForFishing) yield break;
        float perFish = fish.Average(f => f.GetStatValueAbstract(StatDefOf.Nutrition));
        float share = GenDate.TicksPerDay * PlannerWeights.Supply.WorkShare / FishingUtility.BaseFishingDurationTicks;
        float rate = share * fishers.Sum(f => f.GetStatValue(StatDefOf.FishingSpeed) * f.GetStatValue(StatDefOf.FishingYield));
        float left = population - FishingUtility.MinFishPopulationForFishing;
        for (float day = start + 1f; day <= food.Near && left > 0f && rate > 0f; day += 1f)
        {
            float caught = Math.Min(left, rate * FishingUtility.PopulationToFishYieldCurve.Evaluate(population - (body.Population - FishingUtility.MinFishPopulationForFishing - left)));
            left -= caught;
            yield return new FoodLot(day, caught * perFish, Shelf(food, fish[0], day));
        }
    }

    private static Pawn Fisher(List<Pawn> colonists) => WorkTypeDefOf.Fishing == null ? null : PawnPick.Best(colonists, WorkTypeDefOf.Fishing);

    private static List<Pawn> Fishers(List<Pawn> colonists) => WorkTypeDefOf.Fishing == null ? new List<Pawn>()
        : colonists.Where(p => Authority.Able(p) && p.workSettings?.EverWork == true && p.workSettings.GetPriority(WorkTypeDefOf.Fishing) == 1).ToList();

    private static WaterBody Fishing(Map map) => map.zoneManager.AllZones.OfType<Zone_Fishing>().Where(z => z.Allowed && z.CellCount > 0)
        .Select(z => map.waterBodyTracker.TryGetWaterBodyAt(z.Cells[0], out WaterBody body) ? body : null).FirstOrDefault(b => b != null);

    private static void Fished(Map map, List<Pawn> colonists, IntVec3 anchor, FoodState food)
    {
        if (!ModsConfig.OdysseyActive || Fishing(map) is not WaterBody body) return;
        List<Pawn> fishers = Fishers(colonists);
        float span = Delegation.Hours(PlannerWeights.Deliberation.TaskHours) / (float)GenDate.TicksPerDay;
        if (fishers.Count > 0) food.Arrivals.AddRange(FishLots(food, body, fishers, 0f).Where(l => l.Day <= Math.Max(1f, span)));
    }

    internal static Dictionary<string, object> FishingForecast(Map map)
    {
        if (!cache.TryGetValue(map.uniqueID, out FoodState food) || Fishing(map) is not WaterBody body) return null;
        List<Pawn> fishers = Fishers(ColonyNeeds.ColonistsOf(map));
        float span = Delegation.Hours(PlannerWeights.Deliberation.TaskHours) / (float)GenDate.TicksPerDay;
        return new Dictionary<string, object>
        {
            ["food_tick"] = food.Tick,
            ["workers"] = fishers.Select(pawn => pawn.thingIDNumber).ToList(),
            ["nutrition_next_day"] = FishLots(food, body, fishers, 0f).Where(lot => lot.Day <= Math.Max(1f, span)).Sum(lot => lot.Nutrition),
            ["body_root"] = new[] { body.rootCell.x, body.rootCell.z },
        };
    }

    private static List<Pawn> LendFishers(ColonyView view, FoodState food, float gap, int now)
    {
        var lent = new List<Pawn>();
        WorkTypeDef fishing = WorkTypeDefOf.Fishing;
        bool open = ModsConfig.OdysseyActive && Fishing(view.Map) is WaterBody { TotallyFrozen: false };
        float outdoor = view.Map.mapTemperature.OutdoorTemp;
        List<Pawn> colonists = view.Needs.Colonists;
        List<Pawn> kept = Keep(colonists, fishing, p => open && gap > 0f && p.SafeTemperatureRange().Includes(outdoor), now);
        if (!open || gap <= 0f || Fishing(view.Map) is not WaterBody body) return lent;
        List<Pawn> fishers = Fishers(colonists).Union(kept).ToList();
        float left = gap * food.Consumption - FishLots(food, body, fishers, 0f).Sum(l => l.Nutrition);
        int cap = Math.Max(1, colonists.Count(Authority.Able) / 2);
        foreach (Pawn fisher in PawnPick.Ranked(colonists, fishing).Where(p => !fishers.Contains(p) && p.SafeTemperatureRange().Includes(outdoor)).ToList())
        {
            if (left <= 0f || fishers.Count >= cap) break;
            if (!Lend(fisher, fishing, now)) continue;
            float before = FishLots(food, body, fishers, 0f).Sum(l => l.Nutrition);
            fishers.Add(fisher);
            left -= FishLots(food, body, fishers, 0f).Sum(l => l.Nutrition) - before;
            lent.Add(fisher);
        }
        return lent;
    }

    private static List<Pawn> LendHunters(ColonyView view, float gap, int now)
    {
        var lent = new List<Pawn>();
        WorkTypeDef hunting = WorkTypeDefOf.Hunting;
        int designated = view.Map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.Hunt).Count();
        bool open = gap > 0f && designated > 0;
        List<Pawn> colonists = view.Needs.Colonists;
        List<Pawn> hunters = Keep(colonists, hunting, _ => open, now)
            .Union(colonists.Where(p => Authority.Able(p) && p.workSettings?.EverWork == true && p.workSettings.GetPriority(hunting) == 1)).ToList();
        if (!open) return lent;
        int want = Math.Min(designated, Math.Max(1, colonists.Count(Authority.Able) / 2));
        foreach (Hunter hunter in Armed(colonists).OrderByDescending(h => h.Dps).Where(h => !hunters.Contains(h.Pawn)).ToList())
        {
            if (hunters.Count >= want) break;
            if (!Lend(hunter.Pawn, hunting, now)) continue;
            hunters.Add(hunter.Pawn);
            lent.Add(hunter.Pawn);
        }
        return lent;
    }

    private static List<Pawn> Keep(List<Pawn> colonists, WorkTypeDef work, Func<Pawn, bool> holds, int now)
    {
        var kept = new List<Pawn>();
        int until = now + Delegation.Hours(PlannerWeights.Deliberation.TaskHours);
        foreach (Pawn pawn in colonists)
        {
            Narrative.PawnMind mind = Narrative.NarrativeComponent.Instance?.MindOf(pawn, false);
            List<Narrative.MindTask> tasks = mind?.tasks.Where(t => t.kind == Concerns.Food && t.work == work.defName && t.Open(now)).ToList();
            if (tasks == null || tasks.Count == 0) continue;
            bool hold = holds(pawn);
            foreach (Narrative.MindTask task in tasks) task.until = hold ? Math.Max(task.until, until) : now;
            if (hold) kept.Add(pawn);
        }
        return kept;
    }

    private static bool Lend(Pawn pawn, WorkTypeDef work, int now)
    {
        Narrative.PawnMind mind = Narrative.NarrativeComponent.Instance?.MindOf(pawn, true);
        if (mind == null || pawn.workSettings?.EverWork != true || pawn.WorkTypeIsDisabled(work)) return false;
        int was = pawn.workSettings.GetPriority(work);
        if (!Priorities.Set(pawn, mind, work, 1, now, adopt: false)) return false;
        mind.tasks.Add(new Narrative.MindTask
        {
            kind = Concerns.Food, work = work.defName, from = pawn.thingIDNumber, fromName = pawn.LabelShort, reason = "-", created = now,
            until = now + Delegation.Hours(PlannerWeights.Deliberation.TaskHours), done = true, set = 1, restore = was,
        });
        Deliberation.Wake(pawn, now, urgent: true);
        return true;
    }

    private static FoodOption FishOption(Map map, IntVec3 anchor, List<Pawn> colonists, FoodState food)
    {
        if (!ModsConfig.OdysseyActive || map.zoneManager.AllZones.Any(z => z is Zone_Fishing) || Fisher(colonists) is not Pawn fisher) return null;
        if (FishBody(map, anchor, fisher, out List<IntVec3> cells) is not WaterBody body) return null;
        float travel = Travel(cells[0].DistanceTo(anchor), fisher.GetStatValue(StatDefOf.MoveSpeed));
        var option = new FoodOption { Kind = "fish", Def = body.CommonFishIncludingExtras.FirstOrDefault(), EffortTicks = travel + FishingUtility.BaseFishingDurationTicks };
        option.Cells.AddRange(cells);
        option.Targets.Add(fisher);
        option.Adds.AddRange(FishLots(food, body, new[] { fisher }, Delay(travel)));
        return option.Adds.Count > 0 ? option : null;
    }

    private static string Fish(ColonyMindComponent state, FoodOption option, int now, int pawnId)
    {
        Map map = state.map;
        List<IntVec3> cells = option.Cells.Where(c => map.zoneManager.ZoneAt(c) == null).ToList();
        if (cells.Count == 0 || option.Targets[0] is not Pawn fisher) return null;
        var zone = new Zone_Fishing(map.zoneManager);
        map.zoneManager.RegisterZone(zone);
        foreach (IntVec3 cell in cells.Where(c => c.GetWaterBodyType(map) == cells[0].GetWaterBodyType(map))) zone.AddCell(cell);
        if (zone.CellCount == 0)
        {
            zone.Delete();
            return null;
        }
        state.Record(FishKind, null, null, cells[0], Rot4.North, now, zone.ID, pawnId);
        return "Minds_DoFish".Translate(zone.CellCount, fisher.LabelShort, ConcernEvaluator.Number(option.Nutrition)).Resolve();
    }

    private static IEnumerable<FoodOption> SlaughterOptions(Map map, FoodState food)
    {
        foreach (Pawn animal in map.mapPawns.SpawnedColonyAnimals.ToList())
        {
            if (animal.Dead || animal.RaceProps.meatDef == null || map.designationManager.DesignationOn(animal, DesignationDefOf.Slaughter) != null) continue;
            float meat = Effect("prey", animal.RaceProps.meatDef, animal);
            if (meat <= 0f) continue;
            var option = new FoodOption { Kind = "slaughter", Def = animal.def, EffortTicks = GenDate.TicksPerHour, Cost = animal.MarketValue / Math.Max(1f, PlannerWeights.Supply.SlaughterValueScale) };
            option.Targets.Add(animal);
            option.Adds.Add(new FoodLot(Delay(option.EffortTicks), meat, Shelf(food, animal.RaceProps.meatDef, Delay(option.EffortTicks))));
            if (animal.relations?.GetFirstDirectRelationPawn(PawnRelationDefOf.Bond) != null) option.Blocker = "bonded";
            yield return option;
        }
    }

    private static string Slaughter(Map map, FoodOption option)
    {
        if (option.Targets[0] is not Pawn animal || !animal.Spawned || animal.Dead || map.designationManager.DesignationOn(animal, DesignationDefOf.Slaughter) != null) return null;
        map.designationManager.AddDesignation(new Designation(animal, DesignationDefOf.Slaughter));
        return "Minds_DoSlaughter".Translate(animal.LabelShort, ConcernEvaluator.Number(option.Nutrition)).Resolve();
    }

    private static string WaterCensus(Map map)
    {
        if (!ModsConfig.OdysseyActive || map.waterBodyTracker == null) return "water none";
        return "water " + string.Join(" ", map.waterBodyTracker.Bodies.Select(b => $"{b.waterBodyType}:{b.Size}:{b.Population:0}{(b.HasFish ? "" : "x")}"));
    }
}
