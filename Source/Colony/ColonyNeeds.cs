using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

[Flags]
internal enum ViewDirty
{
    None = 0,
    People = 1,
    World = 2,
    Weather = 4,
    All = People | World | Weather,
}

internal sealed class ColonyNeeds
{
    internal const float MaxNutritionDays = 999f;

    internal List<Pawn> Colonists = new();
    internal float Nutrition;
    internal float DailyFoodFall;
    internal int WithoutBed;
    internal int WithoutRoofedSleep;
    internal bool HasStockpile;
    internal bool HasGrowingZone;
    internal int GrowingCells;
    internal int Wood;
    internal bool TreesSpared;
    internal int Stone;
    internal ThingDef StoneStuff;
    internal int StoneStuffCount;
    internal int Steel;
    internal int Clutter;
    internal int Filth;
    internal int PendingBlueprints;
    internal int PendingBedSlots;
    internal int SpareBedSlots;
    internal int Children;
    internal int Wards;
    internal int Meals;
    internal int Medicine;
    internal int ApparelShortfall;
    internal int WarmShortfall;
    internal float ColdGap;
    internal float ColdRiskDays;
    internal float GrowDaysLeft;
    internal float MoodSum;
    internal Dictionary<ThingDef, int> Items = new();
    internal Dictionary<ThingDef, int> Committed = new();
    internal IReadOnlySet<int> PausedConstruction;

    internal float NutritionDays => DailyFoodFall > 0f ? Mathf.Min(Nutrition / DailyFoodFall, MaxNutritionDays) : MaxNutritionDays;

    internal float AverageMood => Colonists.Count == 0 ? 1f : MoodSum / Colonists.Count;

    internal int BedsNeeded => Mathf.Max(0, WithoutBed - PendingBedSlots - SpareBedSlots);

    internal int MealsWanted => Colonists.Count * PlannerWeights.Supply.MealsPerColonist;

    internal int MealShortfall => Mathf.Max(0, MealsWanted - Meals);

    internal int MedicineWanted => Colonists.Count * PlannerWeights.Supply.MedicinePerColonist;

    internal int MedicineShortfall => Mathf.Max(0, MedicineWanted - Medicine);

    internal int StoneWanted => Mathf.Max(0, PlannerWeights.Build.StoneBatch - Stone);

    internal int Available(ThingDef def)
    {
        return def == null ? 0 : Items.GetValueOrDefault(def) - Committed.GetValueOrDefault(def);
    }

    internal static List<Pawn> ColonistsOf(Map map)
    {
        return map.mapPawns.FreeColonists.Where(p => !p.Dead && p.IsFreeColonist).ToList();
    }

    internal static ColonyNeeds Compute(Map map)
    {
        return Compute(map, ViewDirty.All);
    }

    internal static ColonyNeeds Compute(Map map, ViewDirty parts)
    {
        var needs = new ColonyNeeds();
        needs.Apply(map, parts);
        return needs;
    }

    internal void Apply(Map map, ViewDirty parts)
    {
        if ((parts & ViewDirty.People) != 0)
        {
            ResetPeople();
            Colonists = ColonistsOf(map);
            CountColonists(map);
        }
        if ((parts & ViewDirty.Weather) != 0)
        {
            CountCold(map);
        }
        if ((parts & ViewDirty.World) != 0)
        {
            ResetWorld();
            CountItems(map);
            CountZones(map);
            CountConstruction(map);
        }
    }

    private void ResetPeople()
    {
        Colonists = new List<Pawn>();
        Wards = 0;
        Children = 0;
        ApparelShortfall = 0;
        MoodSum = 0f;
        DailyFoodFall = 0f;
        WithoutBed = 0;
        WithoutRoofedSleep = 0;
    }

    private void ResetWorld()
    {
        Items = new Dictionary<ThingDef, int>();
        Committed = new Dictionary<ThingDef, int>();
        Medicine = 0;
        Wood = 0;
        Steel = 0;
        Stone = 0;
        StoneStuff = null;
        StoneStuffCount = 0;
        Nutrition = 0f;
        Meals = 0;
        Clutter = 0;
        Filth = 0;
        HasStockpile = false;
        HasGrowingZone = false;
        GrowingCells = 0;
        PendingBlueprints = 0;
        PendingBedSlots = 0;
        SpareBedSlots = 0;
    }

    internal static float NutritionDaysOf(Map map)
    {
        var needs = new ColonyNeeds { Colonists = ColonistsOf(map) };
        needs.CountColonists(map);
        needs.CountItems(map);
        return needs.NutritionDays;
    }

    internal static bool IsColonistBed(Building_Bed bed)
    {
        return bed.def.building.bed_humanlike && !bed.ForPrisoners && !bed.Medical && bed.ForColonists;
    }

    internal static bool BuildsBed(BuildableDef def)
    {
        return def is ThingDef thing && thing.IsBed && thing.building.bed_humanlike;
    }

    private void CountColonists(Map map)
    {
        Wards = map.mapPawns.SlavesAndPrisonersOfColonySpawnedCount;
        float worn = PlannerWeights.Supply.ApparelWornFraction;
        foreach (Pawn pawn in Colonists)
        {
            if (pawn.DevelopmentalStage.Juvenile())
            {
                Children++;
            }
            if (pawn.apparel != null && !pawn.apparel.WornApparel.Any(a => a.def.apparel.CoversBodyPartGroup(BodyPartGroupDefOf.Torso) && a.HitPoints >= worn * a.MaxHitPoints))
            {
                ApparelShortfall++;
            }
            MoodSum += pawn.needs?.mood?.CurLevel ?? 1f;
            Need_Food food = pawn.needs?.food;
            if (food != null)
            {
                DailyFoodFall += food.FoodFallPerTickAssumingCategory(HungerCategory.Fed) * GenDate.TicksPerDay;
            }
            Building_Bed bed = pawn.ownership?.OwnedBed;
            if (bed == null)
            {
                WithoutBed++;
            }
            if (bed == null || !bed.Position.Roofed(map))
            {
                WithoutRoofedSleep++;
            }
        }
    }

    internal static float ComfortFloor(List<Pawn> colonists)
    {
        float floor = float.MinValue;
        foreach (Pawn pawn in colonists)
        {
            floor = Mathf.Max(floor, pawn.ComfortableTemperatureRange().min);
        }
        return floor == float.MinValue ? 0f : floor;
    }

    private void CountCold(Map map)
    {
        int lookahead = PlannerWeights.Build.ColdRiskLookaheadDays;
        int samples = Mathf.Max(1, PlannerWeights.Build.ColdRiskSamplesPerDay);
        float floor = ComfortFloor(Colonists);
        float growFloor = BuildPlanner.GrowthFloor(map);
        int now = Find.TickManager.TicksAbs;
        ColdRiskDays = lookahead;
        GrowDaysLeft = lookahead;
        bool coldFound = false;
        bool growFound = false;
        float coldest = float.MaxValue;
        float hottest = float.MinValue;
        TemperatureForecast forecast = WeatherForecast.Of(map);
        for (int day = 0; day <= lookahead; day++)
        {
            float sum = 0f;
            for (int sample = 0; sample < samples; sample++)
            {
                int absTick = now + day * GenDate.TicksPerDay + sample * GenDate.TicksPerDay / samples;
                sum += forecast.At(absTick);
            }
            coldest = Mathf.Min(coldest, sum / samples);
            hottest = Mathf.Max(hottest, sum / samples);
            if (!coldFound && sum / samples < floor)
            {
                ColdRiskDays = day;
                coldFound = true;
            }
            if (!growFound && sum / samples <= growFloor)
            {
                GrowDaysLeft = day;
                growFound = true;
            }
        }
        WarmShortfall = Colonists.Count(pawn => pawn.ComfortableTemperatureRange() is FloatRange comfort && (comfort.min > coldest || comfort.max < hottest));
        ColdGap = Colonists.Select(pawn => pawn.ComfortableTemperatureRange().min - coldest).DefaultIfEmpty(0f).Max();
    }

    private void CountItems(Map map)
    {
        var stone = new Dictionary<ThingDef, int>();
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver))
        {
            if (!thing.Spawned || thing.Position.Fogged(map) || thing.IsForbidden(Faction.OfPlayer))
            {
                continue;
            }
            ThingDef def = thing.def;
            Items[def] = Items.GetValueOrDefault(def) + thing.stackCount;
            if (def.IsMedicine)
            {
                Medicine += thing.stackCount;
            }
            if (def == ThingDefOf.WoodLog)
            {
                Wood += thing.stackCount;
            }
            else if (def == ThingDefOf.Steel)
            {
                Steel += thing.stackCount;
            }
            else if (IsStoneBlock(def))
            {
                stone[def] = stone.GetValueOrDefault(def) + thing.stackCount;
                Stone += thing.stackCount;
            }
            else if (IsFood(def) && !thing.IsNotFresh() && thing.IsSociallyProper(null, forPrisoner: false))
            {
                Nutrition += def.GetStatValueAbstract(StatDefOf.Nutrition) * thing.stackCount;
                Meals += def.ingestible.IsMeal ? thing.stackCount : 0;
            }
        }
        foreach (KeyValuePair<ThingDef, int> pair in stone)
        {
            if (pair.Value > StoneStuffCount)
            {
                StoneStuff = pair.Key;
                StoneStuffCount = pair.Value;
            }
        }
        float radius = PlannerWeights.Build.SearchRadius;
        IntVec3 anchor = BuildPlanner.Anchor(map);
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver))
        {
            if (thing.Spawned && !thing.Position.Fogged(map) && !thing.IsForbidden(Faction.OfPlayer) && thing.Position.InHorDistOf(anchor, radius)
                && map.haulDestinationManager.SlotGroupAt(thing.Position) == null
                && StoreUtility.TryFindBestBetterStoreCellFor(thing, null, map, StoragePriority.Unstored, Faction.OfPlayer, out _, false))
            {
                Clutter++;
            }
        }
        Filth = map.listerFilthInHomeArea.FilthInHomeArea.Count(thing => thing.Spawned && !thing.Position.Fogged(map) && thing.Position.InHorDistOf(anchor, radius));
    }

    private void CountZones(Map map)
    {
        foreach (Zone zone in map.zoneManager.AllZones)
        {
            if (zone is Zone_Stockpile)
            {
                HasStockpile = true;
            }
            else if (zone is Zone_Growing)
            {
                HasGrowingZone = true;
                GrowingCells += zone.CellCount;
            }
        }
        ColonyMindComponent state = ColonyMindComponent.For(map);
        if (state != null)
        {
            GrowingCells += state.placements.Where(placement => placement.kind == RoomPlanner.Greenhouse && placement.def?.thingClass != null
                && typeof(Building_PlantGrower).IsAssignableFrom(placement.def.thingClass)).Sum(placement => placement.def.size.x * placement.def.size.z);
        }
    }

    private void CountConstruction(Map map)
    {
        ColonyMindComponent state = ColonyMindComponent.For(map);
        PausedConstruction = ConstructionCommitments.Paused(state, Find.TickManager.TicksGame);
        List<CellRect> hospitals = state?.rooms.Where(room => room.role == RoomPlanner.Hospital).Select(room => room.rect).ToList() ?? new List<CellRect>();
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame)))
        {
            if (thing.Faction != Faction.OfPlayer || thing is not (Blueprint_Build or Frame))
            {
                continue;
            }
            PendingBlueprints++;
            if (PausedConstruction.Contains(thing.thingIDNumber)) continue;
            if (thing is IConstructible constructible)
            {
                foreach (ThingDefCountClass cost in constructible.TotalMaterialCost())
                {
                    Committed[cost.thingDef] = Committed.GetValueOrDefault(cost.thingDef) + constructible.ThingCountNeeded(cost.thingDef);
                }
            }
            if (BuildsBed(thing.def.entityDefToBuild) && !hospitals.Any(rect => rect.Contains(thing.Position)))
            {
                PendingBedSlots += BedUtility.GetSleepingSlotsCount(thing.def.entityDefToBuild.Size);
            }
        }
        foreach (Building building in map.listerBuildings.allBuildingsColonist)
        {
            if (building is Building_Bed bed && IsColonistBed(bed))
            {
                SpareBedSlots += Mathf.Max(0, bed.SleepingSlotsCount - bed.OwnersForReading.Count);
            }
        }
    }

    private static bool IsStoneBlock(ThingDef def)
    {
        return def.IsStuff && def.thingCategories != null && def.thingCategories.Contains(ThingCategoryDefOf.StoneBlocks);
    }

    internal static bool IsFood(ThingDef def)
    {
        return def.IsNutritionGivingIngestible && def.ingestible.HumanEdible && def.ingestible.preferability > FoodPreferability.DesperateOnlyForHumanlikes;
    }

    internal static bool IsRawFood(ThingDef def)
    {
        return def.ingestible != null && def.ingestible.HumanEdible && !def.ingestible.IsMeal && def.GetStatValueAbstract(StatDefOf.Nutrition) > 0f;
    }
}

internal sealed class ColonyView
{
    internal Map Map;
    internal ColonyMindComponent State;
    internal ColonyNeeds Needs;
    internal IntVec3 Anchor;
    internal int Tick;
    internal readonly ConcernInputs Inputs = new();
    internal readonly List<Pawn> Patients = new();
    internal readonly List<Pawn> Untreated = new();
    internal readonly List<Pawn> Unreachable = new();
    internal readonly List<Pawn> Capturable = new();
    internal ClimateState Climate = new();
    internal List<Building_WorkTable> Stoves = new();
    internal FoodState Food = new();
    internal Building ColdStove;
    internal Pawn Threat;
    internal Pawn Speaker;
    internal readonly float[] Forecast = new float[GenDate.HoursPerDay];
    internal Authority.Holder Leader;
    internal Authority.Holder Moralist;
    internal Precept_Role RoleVacancy;
    internal List<Pawn> RoleCandidates;
    internal List<Building_ResearchBench> ResearchBenches;
    internal RenovationProposal Upkeep;
    internal RenovationProposal Expansion;
    private int upkeepAuditTick = -1;
    internal List<ResearchProjectDef> ResearchOpen;
    internal ResearchChoice ResearchRedirect;
    private readonly Dictionary<WorkTypeDef, Authority.Holder> workHolders = new();

    internal static ColonyView Compute(Map map, ColonyMindComponent state, int now)
    {
        return Compute(map, state, now, ViewDirty.All);
    }

    internal static ColonyView Compute(Map map, ColonyMindComponent state, int now, ViewDirty parts)
    {
        var view = new ColonyView { Map = map, State = state, Anchor = BuildPlanner.Anchor(map), Tick = now };
        view.Refresh(now, parts);
        return view;
    }

    private void Fill(int now)
    {
        FillWorld(now);
        FillPeople(now);
        FillForecast();
        FillCommand(now);
    }

    internal void Refresh(int now, ViewDirty parts)
    {
        Tick = now;
        Needs ??= new ColonyNeeds();
        Needs.Apply(Map, parts);
        if ((parts & ViewDirty.World) != 0)
        {
            FillWorld(now);
        }
        if ((parts & ViewDirty.People) != 0)
        {
            workHolders.Clear();
            FillPeople(now);
        }
        if ((parts & ViewDirty.Weather) != 0)
        {
            FillForecast();
        }
        FillCommand(now);
    }

    private void FillWorld(int now)
    {
        ConcernInputs c = Inputs;
        SupplyWeights supply = PlannerWeights.Supply;
        c.MealStockpile = CrisisPlanner.HasMealStockpile(Map, State);
        Stoves = RoomPlanner.Stoves(Map);
        c.Stove = Stoves.Count > 0;
        c.CanCook = Stoves.Any(RoomPlanner.Cooks) || RoomPlanner.CookFirePending(Map);
        c.StoveAffordable = RoomPlanner.StoveAffordable(Map, Needs);
        c.CookBill = Stoves.All(RoomPlanner.HasMealBill);
        ColdStove = RoomPlanner.ColdestStove(Map, out float fuel);
        c.StoveFuel = fuel;
        c.CorpseDump = BuildPlanner.HasDump(Map, State);
        c.CorpsesNear = c.CorpseDump ? 0 : SupplyPlanner.CorpsesNear(Map, Anchor).Count;
        c.UnburiedMood = MentalCrisis.UnburiedCost(Map, Needs.Colonists);
        c.BarracksMood = RoomPlanner.BarracksCost(Map, Needs.Colonists);
        c.Recreation = RoomPlanner.HasRecreation(Map);
        List<Thing> claimable = SupplyPlanner.Claimable(Map, Anchor, Needs.NutritionDays < supply.UrgentFoodDays);
        c.ForbiddenNear = claimable.Count;
        c.ForbiddenFood = claimable.Count(thing => ColonyNeeds.IsFood(thing.def));
        c.FreeBedSlot = BuildPlanner.FreeBedSlot(Map, State);
        c.CanStartRoom = RoomPlanner.RoomsBuilding(Map, State, now) < PlannerWeights.Build.RoomsBuildingAtOnce;
        c.KitchenRoom = RoomPlanner.HasRoom(Map, State, RoomPlanner.Kitchen);
        c.DiningRoom = RoomPlanner.HasRoom(Map, State, RoomPlanner.Dining);
        c.HospitalRoom = RoomPlanner.HasRoom(Map, State, RoomPlanner.Hospital);
        c.WorkshopRoom = RoomPlanner.HasRoom(Map, State, RoomPlanner.Workshop);
        c.WoodPending = SupplyPlanner.PendingWood(Map, Needs.Colonists);
        c.WoodWanted = supply.LoggingBatchWood;
        SupplyPlanner.ChopPlan chop = SupplyPlanner.PlanChop(Map, Anchor, Needs.Colonists, Needs.Wood, c.WoodWanted);
        Needs.TreesSpared = chop.Trees.Count == 0 && chop.Spared > 0;
        c.WoodSource = chop.Trees.Count > 0 || Needs.TreesSpared && State.cooldowns.Ready(Cooldowns.TreeSpare, now, GenDate.TicksPerDay);
        c.Stone = Needs.Stone;
        c.StoneWanted = SupplyPlanner.StoneActionable(Map, Needs, Anchor) ? Needs.StoneWanted : 0;
        Food = FoodSecurity.Current(State, Needs, Anchor, now);
        c.FoodDemand = Food.Demand;
        c.FoodShortDays = Food.ShortfallDays;
        c.FoodStockDays = Food.StockDays;
        c.FoodHorizonDays = Food.HorizonDays;
        c.FoodLabour = Food.Labour;
        c.FoodOptions = Food.Options.Count(option => option.Blocker == null && option.Gain >= FoodSecurity.MinimumGain(Food));
        c.HuntsPending = Map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.Hunt).Count();
        c.HuntWeapon = c.HuntsPending > 0 && Map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon).Any(t => t.Spawned && SupplyPlanner.Hunts(t) && !t.IsForbidden(Faction.OfPlayer));
        Unreachable.Clear();
        Unreachable.AddRange(CrisisPlanner.Unreachable(Map, State, Needs.Colonists));
        c.Unreachable = Unreachable.Count;
        c.MedicalBed = CrisisPlanner.HasMedicalBed(Map);
        c.CareBelow = CrisisPlanner.CareDue(Needs, State).Count;
        c.HerbalBilled = CrisisPlanner.HerbalBilled(Map);
        c.UnmarkedHospitalBeds = RoomPlanner.UnmarkedHospitalBeds(Map, State).Count;
        c.ApparelBill = RoomPlanner.HasApparelBill(Map);
        WildlifeAssessment wildlife = Wildlife.Assess(Map);
        Threat = wildlife.Worst?.Animal;
        c.Engageable = Threat != null && wildlife.Engage;
        Climate = ClimatePreparedness.Current(State, Needs, now);
        c.ClimateDemand = Climate.Demand;
        c.ClimateExposure = Climate.Exposure;
        c.ClimateLead = Climate.Lead;
        c.ClimatePawns = Climate.Pawns.Count(p => p.Cold + p.Heat > 0f);
        c.ClimateOptions = ClimatePreparedness.OpenOptions(Climate);
        c.ClimateResearch = Climate.Wanted;
        c.ColdUnsheltered = Climate.UnsafeCold && !ClimatePreparedness.HeatedRoom(Map);
        c.RetreatOver = CrisisPlanner.RetreatOver(Map, State, now);
        ResearchBenches = Research.Benches(Map);
        ResearchOpen = ResearchBenches.Count > 0 ? Research.Available(ResearchBenches) : new List<ResearchProjectDef>();
        c.ResearchOpen = ResearchOpen.Count;
        c.ResearchIdle = Research.Idle && ResearchOpen.Count > 0;
        bool crisis = !c.ResearchIdle && ResearchOpen.Count > 0 && Find.ResearchManager.GetProject()?.defName == State.researchSet
            && CrisisPlanner.Assess(Needs.Colonists, () => (Needs.NutritionDays, Climate)) != null;
        c.FoodResearch = c.ResearchIdle || crisis ? FoodSecurity.ResearchFor(Food, ResearchOpen) : null;
        ResearchRedirect = crisis ? Research.Redirect(ResearchOpen, c, ResearchBenches) : null;
        c.ResearchRedirect = ResearchRedirect != null;
        c.ResearchBenchWanted = ResearchBenches.Count == 0 && !Research.BenchPending(Map) && Research.Plan(Map, Needs, State) != null;
        c.Threat = Threat != null;
        Shelter.Fill(c, Map, now);
        FillUpkeep();
    }

    private void FillUpkeep()
    {
        int now = Find.TickManager.TicksGame;
        if (now - upkeepAuditTick < PlannerWeights.Concern.UpkeepTicks)
        {
            return;
        }
        upkeepAuditTick = now;
        State.stageReached = Stage.Reached(State, Map, now);
        RenovationProposal best = null;
        float bestShare = 0f;
        foreach (RenovationProposal proposal in Renovation.Audit(Map, Needs))
        {
            float share = 1f;
            foreach (RenovationMaterial material in proposal.Materials)
            {
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(material.Def);
                if (def == null || material.Count <= 0)
                {
                    continue;
                }
                share = Math.Min(share, Needs.Available(def) / (float)material.Count);
            }
            if (proposal.Unsupported == 0)
            {
                share = Math.Max(share, 1f);
            }
            if (share < 0.5f || Done(proposal))
            {
                continue;
            }
            if (proposal.Benefit * share > (best?.Benefit ?? 0f) * bestShare)
            {
                best = proposal;
                bestShare = share;
            }
        }
        Upkeep = best;
        Inputs.UpkeepBenefit = (best?.Benefit ?? 0f) * bestShare;
        if (best == null)
        {
            IdeoBuilding(out best, out bestShare);
            Upkeep = best;
            Inputs.UpkeepBenefit = best == null ? 0f : 1f;
        }
        if (best == null)
        {
            RoomGrowth(out best);
            Upkeep = best;
            Inputs.UpkeepBenefit = best == null ? 0f : 1f;
        }
        Inputs.UpkeepReason = best == null ? null : "Minds_ConcernUpkeepWhy".Translate(best.TargetLabel ?? "-", best.Reason).Resolve().StripTags();
        Expansion = Wanted();
        if (Expansion == null)
        {
            RoomGrowth(out RenovationProposal more);
            Expansion = more ?? Expand();
            if (more != null)
            {
                Upkeep ??= more;
                Inputs.UpkeepReason ??= more.Reason;
            }
        }
    }

    private RenovationProposal Wanted()
    {
        int stage = State.stageReached;
        foreach (Want want in Ambition.Unmet(Map, Needs, stage, Find.TickManager.TicksGame))
        {
            RenovationProposal proposal = Ambition.Proposal(want, Map, Needs);
            if (want.Kind == "room_absent" || Affordable(proposal))
            {
                return proposal;
            }
        }
        return null;
    }

    private RenovationProposal Expand()
    {
        List<RenovationProposal> proposals = Renovation.Audit(Map).Where(proposal => ExpansionKind(proposal.Kind) && !Done(proposal)).ToList();
        bool cool = Find.TickManager.TicksGame - State.upkeepTick < GenDate.TicksPerDay;
        foreach (string kind in ExpansionOrder)
        {
            if (cool && kind == State.upkeepKind && proposals.Any(proposal => proposal.Kind != kind))
            {
                continue;
            }
            foreach (RenovationProposal proposal in proposals.Where(proposal => proposal.Kind == kind))
            {
                if (Affordable(proposal))
                {
                    return proposal;
                }
            }
        }
        return null;
    }

    private static readonly string[] ExpansionOrder =
    {
        Renovation.MoreRoom, Renovation.IdeoBuilding, Renovation.SplitBarracks, Renovation.EnlargeRoom, Renovation.DecorateRoom,
    };

    private bool Affordable(RenovationProposal proposal)
    {
        return proposal.Materials.All(material =>
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(material.Def);
            return def == null || material.Count <= 0 || Needs.Available(def) >= material.Count;
        });
    }

    private string NextRole()
    {
        int stage = Stage.Of(Map);
        if (stage < 1)
        {
            return null;
        }
        if (!RoomPlanner.HasRoom(Map, State, RoomPlanner.Recreation) && Needs.Colonists.Count >= 4)
        {
            return RoomPlanner.Recreation;
        }
        if (stage >= 1 && HasRitual() && !RoomPlanner.HasRoom(Map, State, RoomPlanner.Worship))
        {
            return RoomPlanner.Worship;
        }
        if (stage >= 2 && RoomPlanner.Planned(State, RoomPlanner.Workshop) != null
            && Map.listerBuildings.AllBuildingsColonistOfClass<Building_WorkTable>().Count() < Math.Max(2, Needs.Colonists.Count / 4))
        {
            return RoomPlanner.Workshop;
        }
        if (stage >= 2 && RoomPlanner.Planned(State, BuildPlanner.Barracks) != null
            && State.rooms.Count(room => room.role == BuildPlanner.Barracks) < Math.Max(2, Needs.Colonists.Count / 3))
        {
            return BuildPlanner.Barracks;
        }
        return null;
    }

    private bool HasRitual()
    {
        Ideo ideo = Faction.OfPlayer?.ideos?.PrimaryIdeo;
        return ideo != null && ideo.PreceptsListForReading.Any(precept => precept is Precept_Ritual);
    }

    private static bool ExpansionKind(string kind)
    {
        return kind is Renovation.MoreRoom or Renovation.IdeoBuilding or Renovation.EnlargeRoom or Renovation.SplitBarracks
            or Renovation.DecorateRoom;
    }

    private bool Done(RenovationProposal proposal)
    {
        if (State.upkeepKind == null || State.upkeepKind != proposal.Kind || State.upkeepTarget != proposal.TargetId)
        {
            return false;
        }
        return Find.TickManager.TicksGame - State.upkeepTick < PlannerWeights.Concern.UpkeepTicks * 6;
    }

    private void RoomGrowth(out RenovationProposal best)
    {
        best = null;
        int colonists = Needs.Colonists.Count;
        int benches = Map.listerBuildings.AllBuildingsColonistOfClass<Building_WorkTable>().Count();
        int seats = Map.listerBuildings.allBuildingsColonist.OfType<Building>().Sum(building => building.def.building?.buildingTags?.Contains("Dining") == true ? 1 : 0);
        string role = colonists >= 10 && benches < colonists / 4 ? RoomPlanner.Workshop
            : colonists >= 8 && seats < colonists / 2 ? RoomPlanner.Dining
            : null;
        if (role == null)
        {
            role = NextRole();
        }
        if (role == null)
        {
            return;
        }
        best = new RenovationProposal
        {
            Kind = Renovation.MoreRoom,
            TargetKind = "room",
            TargetLabel = role,
            Reason = "Minds_ConcernMoreRoom".Translate(colonists, role == RoomPlanner.Workshop ? benches : seats).Resolve().StripTags(),
            EffortTicks = 1f,
            Benefit = 1f,
        };
    }

    private void IdeoBuilding(out RenovationProposal best, out float share)
    {
        best = null;
        share = 0f;
        Ideo ideo = Faction.OfPlayer?.ideos?.PrimaryIdeo;
        if (ideo == null)
        {
            return;
        }
        foreach (Precept precept in ideo.PreceptsListForReading)
        {
            if (precept is not Precept_Building building || building.ThingDef == null || building.ThingDef.IsResearchFinished == false)
            {
                continue;
            }
            if (Map.listerBuildings.AllBuildingsColonistOfDef(building.ThingDef).Any())
            {
                continue;
            }
            float needed = 1f;
            foreach (ThingDefCountClass cost in building.ThingDef.CostListAdjusted(null, false))
            {
                needed = Math.Min(needed, Needs.Available(cost.thingDef) / (float)Math.Max(1, cost.count));
            }
            if (needed < 0.5f)
            {
                continue;
            }
            best = new RenovationProposal
            {
                Kind = Renovation.IdeoBuilding,
                TargetKind = "building",
                TargetLabel = building.ThingDef.defName,
                Reason = "Minds_ConcernIdeoBuilding".Translate(building.ThingDef.label, building.LabelCap).Resolve().StripTags(),
                EffortTicks = 1f,
                Benefit = 1f,
            };
            share = 1f;
            return;
        }
    }

    private void FillPeople(int now)
    {
        ConcernInputs c = Inputs;
        SupplyWeights supply = PlannerWeights.Supply;
        CrisisWeights crisis = PlannerWeights.Crisis;
        c.Colonists = Needs.Colonists.Count;
        c.NutritionDays = Needs.NutritionDays;
        c.Meals = Needs.Meals;
        c.MealDays = Needs.DailyFoodFall > 0f ? Needs.Meals * ThingDefOf.MealSimple.GetStatValueAbstract(StatDefOf.Nutrition) / Needs.DailyFoodFall : 0f;
        c.MealsWanted = Needs.MealsWanted;
        c.MealsEmptyHours = State.mealsEmptySince < 0 ? 0f : (float)(now - State.mealsEmptySince) / GenDate.TicksPerHour;
        c.HungryLong = State.hungrySince.Values.Count(since => now - since >= crisis.MealHungryHours * GenDate.TicksPerHour);
        c.RawOpen = CrisisPlanner.RawOpen(Needs) || !State.cooldowns.Ready(Cooldowns.RawFood, now, GenDate.TicksPerDay);
        c.RawFood = CrisisPlanner.RawStock(Needs).Count > 0;
        c.HasStockpile = Needs.HasStockpile;
        c.BedsNeeded = Needs.BedsNeeded;
        c.Sheltered = Needs.HasStockpile && Needs.BedsNeeded == 0;
        c.Wood = Needs.Wood;
        c.Clutter = Needs.Clutter;
        c.Filth = Needs.Filth;
        Patients.Clear();
        Patients.AddRange(CrisisPlanner.Patients(Needs.Colonists));
        c.Patients = Patients.Count;
        Untreated.Clear();
        Untreated.AddRange(CrisisPlanner.Untreated(Needs.Colonists));
        c.Untreated = Untreated.Count;
        c.UnservedCare = Math.Max(0, Untreated.Count - Needs.Colonists.Count(p => Authority.Able(p) && !CrisisPlanner.Incapacitated(p) && p.workSettings?.GetPriority(WorkTypeDefOf.Doctor) == 1));
        c.MedicalBedsWanted = RoomPlanner.MedicalBedsWanted(Needs, Patients.Count);
        c.MedicalBedsShort = RoomPlanner.MedicalBedsShort(Map, State, Needs, Patients.Count);
        c.MedicalBedsUnbuilt = RoomPlanner.MedicalBedsShort(Map, State, Needs, Patients.Count, pending: false);
        c.BenchShort = RoomPlanner.BenchDemand(Map, Needs).units;
        c.BenchUnbuilt = RoomPlanner.BenchDemand(Map, Needs, pending: false).units;
        c.SeatsShort = RoomPlanner.SeatsShort(Map, Needs);
        c.SeatsUnbuilt = RoomPlanner.SeatsShort(Map, Needs, pending: false);
        c.DiningUnbuilt = State.rooms.Any(room => room.role == RoomPlanner.Dining && !RoomPlanner.Built(Map, room));
        c.HospitalUnbuilt = State.rooms.Any(room => room.role == RoomPlanner.Hospital && !RoomPlanner.Built(Map, room));
        c.PatientsUnrested = CrisisPlanner.Unrested(Patients, Needs.Colonists).Count;
        c.IncapacitatedWards = CrisisPlanner.Wards(Map).Count;
        c.Diseased = Patients.Count(CrisisPlanner.Diseased);
        c.Medicine = Needs.Medicine;
        c.MedicineShortfall = Needs.MedicineShortfall;
        c.WarmShortfall = Needs.WarmShortfall;
        c.ApparelShortfall = Needs.ApparelShortfall;
        c.Retreating = State.retreatAreaId >= 0;
        c.AverageMood = Needs.AverageMood;
        Capturable.Clear();
        Capturable.AddRange(PrisonPlan.Capturable(Map));
        c.Capturable = Capturable.Count;
        c.PrisonerSpot = PrisonPlan.HasSpot(Map);
        c.RecruitOpen = PrisonPlan.Unasked(Map).Count;
        c.Wards = Needs.Wards + Capturable.Count;
        c.ColonistsWanted = PrisonPlan.Wanted(State, Needs.Colonists.Count);
        c.RecruitRoom = Needs.BedsNeeded == 0 || c.Capturable > 0;
    }

    private void FillCommand(int now)
    {
        Speaker = Authority.Speaker(Needs.Colonists, State.speakerId);
        Leader = Authority.Leader(Needs.Colonists, Speaker);
        Moralist = Authority.Moralist(Needs.Colonists, Leader);
        (RoleVacancy, RoleCandidates) = Authority.Vacancy(Needs.Colonists);
        AnnounceSpeaker(now);
    }

    private void FillForecast()
    {
        int abs = Find.TickManager.TicksAbs;
        float longitude = Find.WorldGrid.LongLatOf(Map.Tile).x;
        TemperatureForecast forecast = WeatherForecast.Of(Map);
        for (int i = 0; i < GenDate.HoursPerDay; i++)
        {
            int tick = abs + i * GenDate.TicksPerHour;
            Forecast[GenDate.HourOfDay(tick, longitude)] = forecast.At(tick);
        }
    }

    private void AnnounceSpeaker(int now)
    {
        int id = Leader?.Speaker == true ? Leader.Pawn?.thingIDNumber ?? -1 : -1;
        if (id == State.speakerId || (id >= 0 && Needs.Colonists.Any(pawn => pawn.thingIDNumber == State.speakerId)))
        {
            return;
        }
        State.speakerId = id;
        if (id < 0)
        {
            return;
        }
        Chronicle.Add(Chronicle.Decision, Leader.Pawn, "Minds_ChronicleSpeaker".Translate(Leader.Pawn.LabelShort).Resolve(), Leader.Why);
        NarrativeComponent.Remember(Leader.Pawn, "decision", "Minds_MemorySpeaker".Translate(Leader.Why ?? "").Resolve(), 3, null);
    }

    internal Authority.Holder AuthorityFor(string kind, Pawn pawn)
    {
        switch (Concerns.Scope(kind))
        {
            case ConcernScope.Self:
                return new Authority.Holder { Pawn = pawn };
            case ConcernScope.Leader:
                return Leader;
            case ConcernScope.Moralist:
                return Moralist;
            case ConcernScope.Work when kind == Concerns.Climate:
                return ClimatePreparedness.Holder(this, pawn);
            case ConcernScope.Work when kind == Concerns.Fuel:
                Pawn hauler = CrisisPlanner.NearestHauler(Needs.Colonists, ColdStove);
                return hauler == null ? null : new Authority.Holder { Pawn = hauler };
            default:
                WorkTypeDef work = ConcernEvaluator.WorkDef(kind);
                if (work == null)
                {
                    return null;
                }
                if (!workHolders.TryGetValue(work, out Authority.Holder holder))
                {
                    holder = Authority.ForWork(work, Needs.Colonists);
                    workHolders[work] = holder;
                }
                return holder;
        }
    }
}
