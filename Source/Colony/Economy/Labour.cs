using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony.Economy;

internal sealed class LabourInputs
{
    public float ShelterDaysLeft = float.PositiveInfinity;
    public float FoodDemand;
    public float NutritionDays = float.PositiveInfinity;
    public float RotValuePerDay;
    public int HaulWaiting;
    public float HaulUrgency;
    public int BuildWaiting;
    public float BuildLateHours;
    public int RepairWaiting;
    public int Patients;
    public int CraftNeeded;
    public int ComfortMissing;
    public float Slack;
}

internal readonly record struct LabourItem(string Key, float Cost, float Amount);

internal sealed class LabourPlan
{
    internal int Tick;
    internal LabourInputs Inputs;
    internal List<LabourItem> Items = new();
    internal Dictionary<WorkTypeDef, float> Boost = new();
    internal List<(LabourItem item, WorkTypeDef work)> Hands = new();
    internal bool CapCraft;
    internal readonly HashSet<string> Capped = new();
}

internal static class Labour
{
    internal const string Shelter = "shelter";
    internal const string Food = "food";
    internal const string Rot = "rot";
    internal const string Haul = "haul";
    internal const string Build = "build";
    internal const string Repair = "repair";
    internal const string Patient = "patient";
    internal const string Craft = "craft";
    internal const string Comfort = "comfort";
    internal const string Growth = "growth";

    private static readonly Dictionary<int, LabourPlan> plans = new();
    private static HashSet<WorkTypeDef> making;

    static Labour()
    {
        GameReset.Register(() =>
        {
            plans.Clear();
            making = null;
        });
    }

    private static LabourWeights Weights => EconomyConfig.Labour;

    internal static LabourPlan Last(Map map) => plans.GetValueOrDefault(map.uniqueID);

    internal static List<LabourItem> Rank(LabourInputs i, LabourWeights w)
    {
        var items = new List<LabourItem>
        {
            new(Shelter, float.IsFinite(i.ShelterDaysLeft) ? w.Shelter / Math.Max(w.ShelterFloorDays, i.ShelterDaysLeft) : 0f, i.ShelterDaysLeft),
            new(Food, w.Food * i.FoodDemand * Math.Max(1f, w.HungryDays / Math.Max(w.FoodFloorDays, i.NutritionDays)), i.FoodDemand),
            new(Rot, w.RotPerSilver * i.RotValuePerDay, i.RotValuePerDay),
            new(Haul, w.HaulPerItem * Math.Min(i.HaulWaiting, w.HaulCap) * (1f + i.HaulUrgency), i.HaulWaiting),
            new(Build, i.BuildWaiting > 0 ? w.Build * (1f + (1f - i.FoodDemand) * i.BuildLateHours / Math.Max(1f, w.BuildLateHours)) : 0f, i.BuildWaiting),
            new(Repair, w.RepairPerBuilding * Math.Min(i.RepairWaiting, w.RepairCap), i.RepairWaiting),
            new(Patient, w.Patient * i.Patients, i.Patients),
            new(Craft, w.CraftPerItem * i.CraftNeeded, i.CraftNeeded),
            new(Comfort, w.Comfort * i.ComfortMissing, i.ComfortMissing),
            new(Growth, w.Growth * i.Slack, i.Slack),
        };
        return items.Where(item => item.Cost > 0f).OrderByDescending(item => item.Cost).ThenBy(item => item.Key, StringComparer.Ordinal).ToList();
    }

    internal static bool Making(WorkTypeDef work)
    {
        making ??= DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(w => (w.workGiversByPriority ?? new List<WorkGiverDef>())
            .Where(g => g.giverClass != null && typeof(WorkGiver_DoBill).IsAssignableFrom(g.giverClass) && !g.fixedBillGiverDefs.NullOrEmpty())
            .SelectMany(g => g.fixedBillGiverDefs).SelectMany(b => b.AllRecipes ?? new List<RecipeDef>())
            .Select(r => r.ProducedThingDef).Where(p => p != null).ToList() is { Count: > 0 } products
            && products.Count(p => !p.IsIngestible) * 2 > products.Count).ToHashSet();
        return making.Contains(work);
    }

    internal static IEnumerable<WorkTypeDef> WorksFor(string key)
    {
        switch (key)
        {
            case Shelter:
            case Build:
            case Repair:
            case Comfort:
                return new[] { WorkTypeDefOf.Construction };
            case Growth:
                return new[] { WorkTypeDefOf.Construction, WorkTypeDefOf.Research };
            case Haul:
            case Rot:
                return new[] { WorkTypeDefOf.Hauling };
            case Patient:
                return new[] { WorkTypeDefOf.Doctor };
            case Food:
                return new[] { Concerns.Food, Concerns.Meals }.SelectMany(kind => ColonyDecisionContract.Current.ConcernOutcomes.Bindings.TryGetValue(kind, out ConcernBinding binding)
                    ? binding.Work : new List<string>()).Distinct().Select(name => DefDatabase<WorkTypeDef>.GetNamedSilentFail(name)).Where(w => w != null);
            case Craft:
                return DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(Making);
            default:
                return Enumerable.Empty<WorkTypeDef>();
        }
    }

    internal static LabourPlan Plan(ColonyMindComponent state, int now, (int waiting, float urgency) haul, float slack)
    {
        if (!EconomyConfig.Ready) return null;
        LabourWeights w = Weights;
        if (plans.TryGetValue(state.map.uniqueID, out LabourPlan known) && now - known.Tick < w.RefreshHours * GenDate.TicksPerHour && now >= known.Tick) return known;
        LabourInputs inputs = Gather(state, now, haul, slack);
        var plan = new LabourPlan { Tick = now, Inputs = inputs, Items = Rank(inputs, w) };
        if ((inputs.BuildWaiting > 0 || inputs.HaulWaiting > 0 || inputs.RepairWaiting > 0) && inputs.CraftNeeded <= w.SmallCraftNeed)
            plan.Capped.UnionWith(new[] { Concerns.Workshop, Concerns.Climate });
        if (inputs.NutritionDays < w.HungryDays) plan.Capped.UnionWith(new[] { Concerns.Workshop, Concerns.Climate, Concerns.Stone });
        plan.CapCraft = plan.Capped.Count > 0;
        foreach (LabourItem item in plan.Items.Take(w.TopItems))
        {
            float boost = Math.Min(w.BoostMax, w.BoostPerCost * item.Cost);
            foreach (WorkTypeDef work in WorksFor(item.Key).Where(work => !(plan.CapCraft && Making(work))))
            {
                plan.Boost[work] = Math.Max(plan.Boost.GetValueOrDefault(work), boost);
                if (!Making(work)) plan.Hands.Add((item, work));
            }
        }
        plans[state.map.uniqueID] = plan;
        return plan;
    }

    private static LabourInputs Gather(ColonyMindComponent state, int now, (int waiting, float urgency) haul, float slack)
    {
        Map map = state.map;
        LabourWeights w = Weights;
        List<Pawn> colonists = Production.Colonists(map);
        ColonyView view = state.View(now);
        var inputs = new LabourInputs
        {
            HaulWaiting = haul.waiting,
            HaulUrgency = haul.urgency,
            RepairWaiting = map.listerBuildingsRepairable.RepairableBuildings(Faction.OfPlayer).Count,
            Patients = CrisisPlanner.Patients(colonists).Count,
            ComfortMissing = colonists.Count(p => p.ownership?.OwnedRoom is not Room room || room.Role != RoomRoleDefOf.Bedroom),
            Slack = slack,
        };
        if (ColdShelter.Of(map) is { AtRisk: true } shelter) inputs.ShelterDaysLeft = shelter.DaysLeft(now);
        inputs.FoodDemand = Math.Clamp(FoodSecurity.Current(state, view.Needs, view.Anchor, now).Demand, 0f, 1f);
        inputs.NutritionDays = view.Inputs.NutritionDays;
        inputs.BuildWaiting = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
            .Count(t => t.Faction == Faction.OfPlayer);
        inputs.BuildLateHours = state.rooms.Where(r => !RoomPlanner.Built(map, r)).Select(r => (now - r.tick) / (float)GenDate.TicksPerHour).DefaultIfEmpty(0f).Max();
        inputs.CraftNeeded = map.listerBuildings.allBuildingsColonist.OfType<IBillGiver>().Where(g => g.BillStack != null).SelectMany(g => g.BillStack.Bills.OfType<Bill_Production>())
            .Where(b => !b.suspended && Families.Kept(Families.Of(b.recipe.ProducedThingDef)) && state.Owned(b)?.need != null)
            .Sum(b => b.repeatMode == BillRepeatModeDefOf.RepeatCount ? b.repeatCount : 1);
        foreach (Thing thing in map.listerHaulables.ThingsPotentiallyNeedingHauling().Take(w.MaxThings))
        {
            if (!thing.Spawned || thing.IsForbidden(Faction.OfPlayer) || thing.IsInValidStorage()) continue;
            float value = thing.MarketValue * thing.stackCount;
            if (thing.TryGetComp<CompRottable>() is CompRottable rot && rot.Active)
                inputs.RotValuePerDay += value / Math.Max(0.25f, rot.TicksUntilRotAtCurrentTemp / (float)GenDate.TicksPerDay);
            else if (thing.def.useHitPoints && thing.MaxHitPoints > 0)
                inputs.RotValuePerDay += value * SteadyEnvironmentEffects.FinalDeteriorationRate(thing) / thing.MaxHitPoints;
        }
        return inputs;
    }

    internal static Pawn Hands(IEnumerable<Pawn> candidates, WorkTypeDef work, bool crisis) =>
        PawnPick.Ranked(candidates.Where(p => IdeoValues.WorkFit(p, work, crisis) >= 0f), work).FirstOrDefault();

    internal static void Say(ColonyMindComponent state, LabourPlan plan, Dictionary<WorkTypeDef, Pawn> hands, int now)
    {
        if (plan == null || plan.Items.Count == 0 || !state.cooldowns.Ready(Cooldowns.LabourDay, now, GenDate.TicksPerDay)) return;
        List<Pawn> colonists = Production.Colonists(state.map);
        Pawn speaker = Authority.Speaker(colonists, state.speakerId);
        if (speaker == null) return;
        state.cooldowns.Mark(Cooldowns.LabourDay, now);
        IEnumerable<LabourItem> top = plan.Items.Take(Weights.TopItems);
        string chosen = string.Join(", ", top.Select(item => ("Minds_LabourItem_" + item.Key).Translate(item.Amount.ToString("0.#")).Resolve()));
        string held = string.Join(", ", hands.Select(p => "Minds_LabourHand".Translate(p.Value.LabelShort, p.Key.gerundLabel).Resolve()));
        string why = "Minds_LabourWhy".Translate(string.Join(", ", top.Select(item => item.Key + " " + item.Cost.ToString("0.##")))).Resolve();
        if (plan.CapCraft) why += "; " + "Minds_LabourCraftHeld".Translate().Resolve();
        DecisionRecord.Write(speaker, Concerns.Work, "Minds_DoLabourDay".Translate(chosen, held.Length > 0 ? held : "Minds_LabourNoHands".Translate().Resolve()).Resolve(), why);
    }
}
