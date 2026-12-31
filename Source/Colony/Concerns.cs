using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using RimWorld;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

public enum ConcernScope
{
    Self,
    Work,
    Leader,
    Moralist,
}

public sealed class ConcernInputs
{
    public int Colonists;
    public float NutritionDays;
    public int Meals;
    public float MealDays;
    public int MealsWanted;
    public float MealsEmptyHours;
    public int HungryLong;
    public bool RawOpen;
    public bool MealStockpile;
    public bool Stove;
    public bool CanCook = true;
    public bool StoveAffordable = true;
    public bool CookBill;
    public bool StopgapFire;
    public float StoveFuel = 1f;
    public bool FuelClaimed;
    public bool HasStockpile;
    public int CorpsesNear;
    public float UnburiedMood;
    public float BarracksMood;
    public bool CorpseDump = true;
    public bool Recreation = true;
    public int ForbiddenNear;
    public int ForbiddenFood;
    public int BedsNeeded;
    public bool FreeBedSlot;
    public bool Sheltered;
    public bool ColdUnsheltered;
    public bool CanStartRoom;
    public bool KitchenRoom;
    public bool DiningRoom;
    public bool HospitalRoom;
    public bool WorkshopRoom;
    public int BenchShort;
    public int MedicalBedsShort;
    public int MedicalBedsWanted;
    public int SeatsShort;
    public int BenchUnbuilt;
    public int MedicalBedsUnbuilt;
    public int SeatsUnbuilt;
    public int UnservedCare;
    public bool DiningUnbuilt;
    public bool HospitalUnbuilt;
    public int Wood;
    public int WoodPending;
    public int WoodWanted;
    public bool WoodSource;
    public float FoodDemand;
    public float FoodShortDays;
    public float FoodStockDays = ColonyNeeds.MaxNutritionDays;
    public float FoodHorizonDays;
    public int FoodOptions;
    public float FoodLabour;
    public ResearchProjectDef FoodResearch;
    public int HuntsPending;
    public bool HuntWeapon;
    public int Patients;
    public int Untreated;
    public int Unreachable;
    public bool MedicalBed = true;
    public int PatientsUnrested;
    public int IncapacitatedWards;
    public int CareBelow;
    public int Diseased;
    public int Medicine;
    public int MedicineShortfall;
    public bool HerbalBilled;
    public int UnmarkedHospitalBeds;
    public int WarmShortfall;
    public int ApparelShortfall;
    public bool ApparelBill;
    public float ClimateDemand;
    public float ClimateExposure;
    public float ClimateLead;
    public int ClimatePawns;
    public int ClimateOptions;
    public ResearchProjectDef ClimateResearch;
    public bool Threat;
    public float ThreatLoss;
    public bool Engageable;
    public bool Retreating;
    public bool RetreatOver;
    public float AverageMood = 1f;
    public bool OwnBed = true;
    public float SleepGain;
    public float ArmsGain;
    public float PainGain;
    public bool Withdrawing;
    public bool WithdrawDose;
    public float BreakGap = 1f;
    public float Joy = 1f;
    public float Rest = 1f;
    public bool ReliefSet;
    public bool Crisis;
    public bool OwnFirst = true;
    public bool Assessed = true;
    public bool NightOwlUnset;
    public bool Unarmed;
    public float Wish;
    public int HotHours;
    public bool SiestaSet;
    public bool Siesta;
    public bool RoleOpen;
    public int ResearchOpen;
    public bool ResearchIdle;
    public bool ResearchRedirect;
    public bool ResearchBenchWanted;
    public float IdleHours;
    public int Clutter;
    public int Filth;
    public bool CanTidy;
    public bool CraftWanted;
    public float UpkeepBenefit;
    public string UpkeepReason;
    public float ShelterLoss;
    public string ShelterReason;
    public float Ambition;
    public int Stone;
    public int StoneWanted;
    public int Violations;
    public bool CanMeditate;
    public string AmendsReason;
    public bool RawFood;
    public int ColonistsWanted;
    public int Capturable;
    public int RecruitOpen;
    public bool PrisonerSpot;
    public int Wards;
    public bool RecruitRoom;
    public float RitualGain;
    public string RitualReason;
    public int Fires;
    public int FireShort;

    public ConcernInputs Clone()
    {
        return (ConcernInputs)MemberwiseClone();
    }
}

public static class Concerns
{
    public const string Bed = "bed";
    public const string Shelter = "shelter";
    public const string Stockpile = "stockpile";
    public const string Food = "food";
    public const string Hunt = "hunt";
    public const string Wood = "wood";
    public const string Meals = "meals";
    public const string Kitchen = "kitchen";
    public const string Fuel = "fuel";
    public const string Workshop = "workshop";
    public const string Hospital = "hospital";
    public const string Climate = "climate";
    public const string Defense = "defense";
    public const string Threat = "threat";
    public const string Projects = "projects";
    public const string Mood = "mood";
    public const string Work = "work";
    public const string Wish = "wish";
    public const string Heat = "heat";
    public const string Rest = "rest";
    public const string Role = "role";
    public const string Research = "research";
    public const string Idle = "idle";
    public const string Tidy = "tidy";
    public const string Craft = "craft";
    public const string Upkeep = "upkeep";
    public const string Ambition = "ambition";
    public const string Stone = "stone";
    public const string Amends = "amends";
    public const string Recruit = "recruit";
    public const string Burial = "burial";
    public const string Ritual = "ritual";
    public const string Protect = "protect";
    public const string Fire = "fire";
    public const string Sleep = "sleep";
    public const string Relief = "relief";
    public const string Arms = "arms";
    public const string Pain = "pain";
    public const string Withdrawal = "withdrawal";

    public static readonly string[] Kinds = { Bed, Shelter, Stockpile, Food, Hunt, Wood, Meals, Kitchen, Fuel, Workshop, Hospital, Climate, Defense, Threat, Projects, Mood, Work, Wish, Heat, Role, Research, Idle, Tidy, Craft, Upkeep, Ambition, Amends, Stone, Recruit, Ritual, Protect, Fire, Sleep, Relief, Arms, Pain, Withdrawal };
    public static readonly string[] SurvivalKinds = { Food, Hunt, Wood, Meals, Kitchen, Fuel, Hospital, Rest };

    public static ConcernScope Scope(string kind)
    {
        return kind switch
        {
            Bed or Work or Rest or Heat or Idle or Tidy or Craft or Amends or Fire or Sleep or Relief or Arms or Pain or Withdrawal => ConcernScope.Self,
            Shelter or Stockpile or Defense or Threat or Projects or Wish or Role or Upkeep or Ambition or Recruit or Stone or Protect => ConcernScope.Leader,
            Mood or Ritual => ConcernScope.Moralist,
            _ => ConcernScope.Work,
        };
    }

    public static float Threshold(string kind, ConcernWeights weights)
    {
        return weights.Thresholds.TryGetValue(kind, out float threshold) ? threshold : float.MaxValue;
    }

    public static float Threshold(string kind, ConcernWeights weights, Map map)
    {
        return Stage.Threshold(map, kind, Threshold(kind, weights));
    }

    public static float Base(string kind, ConcernInputs c, ConcernWeights w, SupplyWeights supply, CrisisWeights crisis)
    {
        switch (kind)
        {
            case Bed:
                return !c.OwnBed && c.FreeBedSlot ? w.Missing : 0f;
            case Shelter:
                if (c.ColdUnsheltered) return w.Urgent;
                return c.BedsNeeded > 0 && c.Colonists > 0 ? w.Room + (w.Missing - w.Room) * Clamp01((float)c.BedsNeeded / c.Colonists) : 0f;
            case Stockpile:
                return c.ForbiddenFood > 0 && c.NutritionDays < supply.UrgentFoodDays ? w.Missing
                    : c.CorpsesNear > 0 && !c.CorpseDump ? w.Pressing
                    : c.ForbiddenNear > 0 ? w.Room : 0f;
            case Food:
                return c.FoodOptions > 0 ? Clamp01(c.FoodDemand) * w.Urgent : 0f;
            case Burial:
                return c.UnburiedMood > 0f ? w.Room + (w.Pressing - w.Room) * Clamp01(c.UnburiedMood) : 0f;
            case Hunt:
                return c.HuntsPending > 0 && (c.Unarmed && c.HuntWeapon || !c.OwnFirst) ? w.Pressing : 0f;
            case Wood:
                return c.WoodSource && c.WoodWanted > 0 && c.Wood + c.WoodPending < c.WoodWanted ? Clamp01((float)(c.WoodWanted - c.Wood - c.WoodPending) / c.WoodWanted) : 0f;
            case Meals:
            {
                float u = c.Stove && !c.CookBill ? w.Missing : 0f;
                if (c.MealsEmptyHours >= crisis.RawFoodHours && c.NutritionDays >= crisis.RawFoodDays && !c.RawOpen)
                {
                    u = Math.Max(u, w.Missing);
                }
                if (c.HungryLong > 0 && c.NutritionDays > crisis.MealNutritionDays && !c.MealStockpile)
                {
                    u = Math.Max(u, w.Pressing);
                }
                return c.StopgapFire ? Math.Max(u, w.Room) : u;
            }
            case Kitchen:
            {
                float u = c.CanStartRoom && !c.KitchenRoom && c.StoveAffordable && c.Colonists > 0 ?w.Room + (w.Missing - w.Room) * (c.MealsWanted > 0 ? Clamp01(1f - (float)c.Meals / c.MealsWanted) : 0f) : 0f;
                return CookFireWanted(c, supply) ? Math.Max(u, w.Missing) : u;
            }
            case Fuel:
                return c.StoveFuel < crisis.StoveFuelFloor && c.Wood > 0 && !c.OwnFirst && !c.FuelClaimed
                    ? w.Pressing + (w.Missing - w.Pressing) * Clamp01(1f - c.StoveFuel / crisis.StoveFuelFloor)
                    : 0f;
            case Workshop:
                return c.BenchShort > 0 && (c.WorkshopRoom || c.CanStartRoom)
                    ? RoomDemand(c, w, Clamp01((float)c.BenchShort / Math.Max(1, c.Colonists)))
                    : 0f;
            case Hospital:
            {
                float u = (c.Patients > 0 && !c.OwnFirst) || c.UnservedCare > 0 || c.Unreachable > 0 ? w.Urgent : c.IncapacitatedWards > 0 ? w.Pressing : 0f;
                if (!c.MedicalBed && (c.Patients > 0 || c.Sheltered))
                {
                    u = Math.Max(u, c.Patients > 0 ? w.Urgent : w.Pressing);
                }
                if (c.Diseased > 0 && c.Medicine <= 0 && !c.HerbalBilled)
                {
                    u = Math.Max(u, w.Missing);
                }
                if (c.PatientsUnrested > 0 || c.Patients > 0 && c.CareBelow > 0)
                {
                    u = Math.Max(u, w.Pressing);
                }
                if (c.UnmarkedHospitalBeds > 0)
                {
                    u = Math.Max(u, w.Pressing);
                }
                return Math.Max(u, MedicalRoomPull(c, w));
            }
            case Climate:
                return c.ClimateOptions > 0 ? Clamp01(c.ClimateDemand) * w.Urgent : 0f;
            case Defense:
                return c.Threat && (!c.Retreating || c.Engageable) ? w.Urgent : c.Retreating && c.RetreatOver ? w.Pressing : 0f;
            case Threat:
                return c.ThreatLoss > 0f ? w.Urgent : 0f;
            case Projects:
                return c.SeatsShort > 0 && !c.DiningUnbuilt && (c.DiningRoom || c.CanStartRoom) ?RoomDemand(c, w, Clamp01((float)c.SeatsShort / Math.Max(1, c.Colonists))) : 0f;
            case Mood:
                return !c.Recreation && c.Sheltered && c.KitchenRoom ? w.Room : 0f;
            case Work:
                return !c.Assessed ? w.Missing : c.NightOwlUnset ? w.Pressing : 0f;
            case Wish:
                return c.Wish > 0f && c.Sheltered && c.NutritionDays >= supply.UrgentFoodDays ? Clamp01(c.Wish) : 0f;
            case Heat:
                return c.HotHours > 0 && !c.SiestaSet ? w.Pressing : c.HotHours == 0 && c.Siesta ? w.Room : 0f;
            case Role:
                return c.RoleOpen ? w.Missing : 0f;
            case Research:
                return c.ResearchIdle || c.ResearchRedirect ? w.Pressing : c.ResearchBenchWanted ? w.Room : 0f;
            case Idle:
                return c.IdleHours > 0f ? Clamp01(c.IdleHours / w.IdleRampHours) : 0f;
            case Tidy:
            {
                if (c.Threat || !c.HasStockpile || !c.CanTidy)
                {
                    return 0f;
                }
                float size = Math.Max(1f, c.Colonists);
                float clutter = c.Clutter > 0 ? c.Clutter / (w.ClutterItems * size) : 0f;
                float filth = c.Filth > 0 ? c.Filth / (w.FilthItems * size) : 0f;
                return Math.Min(w.TidyCeiling, Math.Max(clutter, filth));
            }
            case Craft:
                return c.CraftWanted && !c.Threat ? w.Pressing : 0f;
            case Upkeep:
                return c.UpkeepBenefit > 0f && !c.Threat ? w.Missing * Math.Min(1f, c.UpkeepBenefit / w.UpkeepBenefit) : 0f;
            case Ambition:
                return c.Ambition > 0f && c.Sheltered && !c.Threat ? c.Ambition : 0f;
            case Stone:
                return c.StoneWanted > 0 && !c.Threat ? Clamp01(1f - (float)c.Stone / c.StoneWanted) : 0f;
            case Amends:
                return c.Violations > 0 && c.CanMeditate && !c.Threat ? w.Pressing : 0f;
            case Ritual:
                return c.RitualGain > 0f && !c.Threat ? Clamp01(c.RitualGain) : 0f;
            case Fire:
                return c.FireShort > 0 ? w.Urgent : 0f;
            case Sleep:
                return c.SleepGain > 0f ? w.Room + (w.Missing - w.Room) * Clamp01(c.SleepGain / 100f / MoodMargin()) : 0f;
            case Relief:
                return Relieving(c, w);
            case Arms:
                return c.ArmsGain > 0f && !c.Threat ? w.Room + (w.Missing - w.Room) * Clamp01(c.ArmsGain / 100f / MoodMargin()) : 0f;
            case Pain:
                return c.PainGain > 0f && !c.Threat ? w.Room + (w.Missing - w.Room) * Clamp01(c.PainGain / 100f / MoodMargin()) : 0f;
            case Withdrawal:
                return !c.Withdrawing || c.Threat ? 0f : c.WithdrawDose && c.BreakGap < PlannerWeights.Schedule.ReliefBreakMargin ? w.Missing : c.ReliefSet ? 0f : w.Pressing;
            case Protect:
                return c.ShelterLoss > 0f && !c.Threat ? w.Urgent * Clamp01(c.ShelterLoss / PlannerWeights.Storage.ShelterLossScale) : 0f;
            case Recruit:
            {
                if ((!c.RecruitRoom && c.RecruitOpen == 0) || c.Colonists >= c.ColonistsWanted)
                {
                    return 0f;
                }
                return c.Capturable > 0 || c.RecruitOpen > 0 ? w.Urgent : 0f;
            }
            default:
                return 0f;
        }
    }

    public static float Demand(string kind, ConcernInputs c, ConcernWeights w, SupplyWeights supply, CrisisWeights crisis)
    {
        float u = Base(kind, c, w, supply, crisis);
        if (kind == Meals && c.MealsWanted > 0 && c.Meals * 2 < c.MealsWanted)
        {
            u = Math.Max(u, c.Meals <= 0 ? w.Missing : w.Room + (w.Pressing - w.Room) * Clamp01(1f - (float)c.Meals / c.MealsWanted));
        }
        if (kind == Food)
        {
            u = Math.Max(u, Clamp01(c.FoodLabour) * w.Urgent);
        }
        return u;
    }

    public static float RoomDemand(ConcernInputs c, ConcernWeights w, float share)
    {
        float unsheltered = c.Colonists > 0 ? Clamp01((float)c.BedsNeeded / c.Colonists) : 0f;
        float uncooked = c.KitchenRoom ? 0f : 1f;
        return share <= 0f ? 0f : (w.Room + (w.Pressing - w.Room) * share) * (1f - Math.Max(unsheltered, uncooked));
    }

    public static float MedicalRoomPull(ConcernInputs c, ConcernWeights w)
    {
        if (c.MedicalBedsShort <= 0 || !(c.HospitalRoom || c.CanStartRoom) || (c.HospitalUnbuilt && c.Patients == 0))
        {
            return 0f;
        }
        return c.Patients > 0 ? w.Pressing : RoomDemand(c, w, Clamp01((float)c.MedicalBedsShort / Math.Max(1, c.MedicalBedsWanted)));
    }

    public static bool CookFireWanted(ConcernInputs c, SupplyWeights supply)
    {
        return !c.CanCook && c.Colonists > 0 && (c.RawFood || c.Meals < c.Colonists * supply.MealsPerColonist);
    }

    public static bool RolePays(float colonyGain, float holderGain, float holderCost, float holderSlack, float margin)
    {
        return colonyGain > holderCost && holderSlack + (holderGain - holderCost) / 100f >= margin;
    }

    public static float Acceptance(float opinion, float mood, float traits, DeliberationWeights w)
    {
        return w.AcceptBase + w.AcceptOpinion * opinion + w.AcceptMood * (mood - 0.5f) + traits;
    }

    private static float Clamp01(float value)
    {
        return value < 0f ? 0f : value > 1f ? 1f : value;
    }

    internal static float Relieving(ConcernInputs c, ConcernWeights w)
    {
        ScheduleWeights schedule = PlannerWeights.Schedule;
        if (c.ReliefSet || c.Crisis || c.Threat || c.FireShort > 0)
        {
            return 0f;
        }
        if (c.BreakGap < schedule.ReliefBreakMargin)
        {
            return w.Pressing + (w.Missing - w.Pressing) * Clamp01(1f - c.BreakGap / schedule.ReliefBreakMargin);
        }
        return c.Joy < schedule.ReliefJoyLevel ? w.Room + (w.Pressing - w.Room) * Clamp01(1f - c.Joy / schedule.ReliefJoyLevel) : 0f;
    }

    internal static float MoodMargin()
    {
        float margin = ObjectiveModel.PawnObjectives.FirstOrDefault(o => o.Value == "mood")?.Margin ?? 0f;
        return margin > 0f ? margin : 1f;
    }
}

internal static class ConcernBindings
{
    private static readonly Dictionary<string, FieldInfo> fields = new();

    internal static FieldInfo Field(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }
        if (fields.TryGetValue(input, out FieldInfo known))
        {
            return known;
        }
        string name = string.Concat(input.Split('_').Select(part => part.Length == 0 ? "" : char.ToUpperInvariant(part[0]) + part.Substring(1)));
        FieldInfo field = typeof(ConcernInputs).GetField(name, BindingFlags.Public | BindingFlags.Instance);
        if (field != null && field.FieldType != typeof(int) && field.FieldType != typeof(float) && field.FieldType != typeof(bool) && field.FieldType.IsValueType)
        {
            field = null;
        }
        fields[input] = field;
        return field;
    }

    internal static Dictionary<string, float> Read(ConcernInputs inputs, ConcernBinding binding)
    {
        return binding.Names.ToDictionary(name => name, name => Field(name).GetValue(inputs) switch
        {
            int count => count,
            float amount => amount,
            bool flag => flag ? 1f : 0f,
            null => 0f,
            _ => 1f,
        });
    }
}

internal sealed class Concern
{
    internal string Kind;
    internal float Utility;
    internal float Threshold;
    internal string Reason;
    internal Authority.Holder Authority;
    internal Customs.CustomsGate.HeldCustom BreachCustom;
    internal float BreachSeverity;

    internal float Margin => Utility - Threshold;
}

internal static class ConcernEvaluator
{
    internal static List<Concern> Evaluate(Pawn pawn, PawnMind mind, ColonyView view, int now)
    {
        ConcernWeights weights = PlannerWeights.Concern;
        var result = new List<Concern>();
        ConcernInputs inputs = Own(pawn, mind, view, now);
        bool unarmed = inputs.Unarmed;
        foreach (string kind in Concerns.Kinds)
        {
            if (kind is Concerns.Bed or Concerns.Idle) continue;
            Authority.Holder holder = view.AuthorityFor(kind, pawn);
            bool mine = holder?.Pawn == pawn;
            WorkTypeDef work = WorkDef(kind);
            inputs.OwnFirst = !mine || work == null || pawn.workSettings?.EverWork != true || pawn.workSettings.GetPriority(work) == 1 || !Priorities.Mine(pawn, mind, work, now);
            inputs.Unarmed = mine && unarmed;
            float utility = Concerns.Base(kind, inputs, weights, PlannerWeights.Supply, PlannerWeights.Crisis);
            MindTask task = mind.tasks.FirstOrDefault(t => t.kind == kind && !t.done && t.Open(now));
            if (utility <= 0f)
            {
                if (task == null)
                {
                    continue;
                }
                result.Add(new Concern
                {
                    Kind = kind,
                    Utility = 0f,
                    Threshold = Concerns.Threshold(kind, weights, view.Map),
                    Reason = Reason(kind, inputs, view, task),
                    Authority = holder,
                });
                continue;
            }
            if (!mine && Concerns.Scope(kind) != ConcernScope.Self)
            {
                utility *= weights.BystanderFactor;
            }
            utility += Personal(pawn, mind, kind, now, out float valued, out string axis);
            if (task != null && utility > 0f)
            {
                utility += weights.TaskBonus;
            }
            result.Add(new Concern
            {
                Kind = kind,
                Utility = Math.Max(0f, utility),
                Threshold = Concerns.Threshold(kind, weights, view.Map),
                Reason = Values.Reason(pawn, Reason(kind, inputs, view, task), valued, axis),
                Authority = holder,
            });
        }
        result.Sort((a, b) => b.Margin.CompareTo(a.Margin));
        return result;
    }

    internal static ConcernInputs Inputs(Pawn pawn, PawnMind mind, ColonyView view, int now) => Own(pawn, mind, view, now);

    private static ConcernInputs Own(Pawn pawn, PawnMind mind, ColonyView view, int now)
    {
        ConcernInputs own = view.Inputs.Clone();
        own.OwnBed = pawn.ownership?.OwnedBed != null;
        own.SleepGain = Sleep.Best(pawn, view.Map)?.Gain ?? 0f;
        own.ArmsGain = Readiness.Respected(pawn)?.Gain ?? 0f;
        ColonyMindComponent state = view.Map.GetComponent<ColonyMindComponent>();
        own.PainGain = Pain.Relief(pawn, state, now)?.Gain ?? 0f;
        Hediff_Addiction addiction = Pain.Withdrawal(pawn);
        own.Withdrawing = addiction != null;
        own.WithdrawDose = Pain.Dose(pawn, addiction, state, now) != null;
        own.BreakGap = pawn.needs?.mood == null || pawn.mindState?.mentalBreaker == null ? 1f : pawn.needs.mood.CurLevel - pawn.mindState.mentalBreaker.BreakThresholdMinor;
        own.Joy = pawn.needs?.joy?.CurLevel ?? 1f;
        own.Rest = pawn.needs?.rest?.CurLevel ?? 1f;
        own.ReliefSet = mind.tasks.Any(t => t.kind == Concerns.Relief && t.Open(now));
        own.Crisis = CrisisPlanner.Crisis(view.Map) != null;
        own.Assessed = mind.workAssessed || pawn.workSettings?.EverWork != true;
        own.NightOwlUnset = mind.workAssessed && SchedulePlanner.NightOwlUnset(pawn, mind);
        own.Unarmed = pawn.equipment != null && !WorkGiver_HunterHunt.HasHuntingWeapon(pawn) && !pawn.WorkTypeIsDisabled(WorkTypeDefOf.Hunting);
        own.Wish = WishOf(mind, view.Map, now)?.weight ?? 0f;
        own.FuelClaimed = view.State.Claimed(Concerns.Fuel, pawn, now);
        own.StopgapFire = RoomPlanner.Stopgap(view.Map, view.Stoves).fire != null;
        own.HotHours = SchedulePlanner.HotHours(pawn, view.Forecast);
        own.ThreatLoss = ThreatResponse.Risk(view.Map);
        (own.Fires, own.FireShort) = FireResponse.Inputs(view.Map, now);
        int middle = (SchedulePlanner.HottestStart(view.Forecast) + PlannerWeights.Schedule.SleepHours / 2) % GenDate.HoursPerDay;
        own.SiestaSet = SchedulePlanner.SleepsAt(pawn, middle) || !SchedulePlanner.Mine(pawn, mind, middle);
        own.Siesta = mind.siestaStart >= 0;
        own.RoleOpen = view.RoleVacancy != null && (view.RoleCandidates[0] == pawn || view.Leader?.Pawn == pawn);
        own.IdleHours = view.Inputs.Threat || mind.idleSince < 0
            ? 0f
            : (now - mind.idleSince) / (float)GenDate.TicksPerHour;
        own.CanTidy = TidyWork(pawn, own) != null && !mind.tasks.Any(task => task.kind == Concerns.Tidy && task.Open(now));
        own.CraftWanted = !own.Threat && own.MedicineShortfall > 0;
        ConcernWeights weights = PlannerWeights.Concern;
        own.Ambition = view.Expansion != null && view.Inputs.Sheltered
            ? Math.Max(Stage.Ambition(view.Map) + Stage.IdleBonus(own.IdleHours), Ambition.Measured(view.Expansion.Want) && view.Expansion.Benefit > 0f
                ? weights.Room + (weights.Pressing - weights.Room) * Math.Min(1f, view.Expansion.Benefit) : 0f)
            : 0f;
        MindMemory breach = mind.memories.LastOrDefault(memory => memory.kind == EventHooks.PreceptKind && now - memory.tick < GenDate.TicksPerDay * 2);
        own.Violations = breach == null ? 0 : 1;
        own.CanMeditate = own.Violations > 0 && MeditationWork(pawn) != null && !mind.tasks.Any(task => task.kind == Concerns.Amends && task.Open(now));
        own.AmendsReason = breach?.text;
        RitualChance ritual = IdeoRituals.Assess(view.Map, own, now);
        own.RitualGain = ritual?.Utility ?? 0f;
        own.RitualReason = ritual == null ? null : "Minds_ConcernRitualOpen".Translate(ritual.Ritual.LabelCap, ("Minds_RitualWhy_" + ritual.Reason).Translate(Number(own.AverageMood * 100f))).Resolve();
        bool researcher = view.AuthorityFor(Concerns.Research, pawn)?.Pawn == pawn;
        own.ResearchIdle &= researcher;
        own.ResearchRedirect &= researcher;
        own.ResearchBenchWanted &= researcher;
        return own;
    }

    internal static WorkTypeDef TidyWork(Pawn pawn, ConcernInputs c)
    {
        if (pawn.workSettings?.EverWork != true)
        {
            return null;
        }
        bool canHaul = c.Clutter > 0 && !pawn.WorkTypeIsDisabled(WorkTypeDefOf.Hauling) && pawn.workSettings.GetPriority(WorkTypeDefOf.Hauling) != 1;
        bool canClean = c.Filth > 0 && !pawn.WorkTypeIsDisabled(WorkTypeDefOf.Cleaning) && pawn.workSettings.GetPriority(WorkTypeDefOf.Cleaning) != 1;
        if (canHaul && canClean)
        {
            return c.Clutter >= c.Filth ? WorkTypeDefOf.Hauling : WorkTypeDefOf.Cleaning;
        }
        return canHaul ? WorkTypeDefOf.Hauling : canClean ? WorkTypeDefOf.Cleaning : null;
    }

    internal static WorkTypeDef MeditationWork(Pawn pawn)
    {
        WorkTypeDef work = DefDatabase<WorkTypeDef>.GetNamedSilentFail("Meditate");
        return work != null && pawn.workSettings?.EverWork == true && !pawn.WorkTypeIsDisabled(work) ? work : null;
    }

    internal static WorkTypeDef WorkDef(string kind)
    {
        if (Concerns.Scope(kind) != ConcernScope.Work || !ColonyDecisionContract.Ready
            || !ColonyDecisionContract.Current.ConcernOutcomes.Bindings.TryGetValue(kind, out ConcernBinding binding) || binding.Work.Count == 0)
        {
            return null;
        }
        return DefDatabase<WorkTypeDef>.GetNamedSilentFail(binding.Work[0]);
    }

    internal static ConcernInputs ColonyInputs(ConcernInputs colony)
    {
        ConcernInputs c = colony.Clone();
        c.OwnFirst = false;
        c.CanTidy = true;
        c.CraftWanted = !c.Threat && (c.WarmShortfall > 0 || c.MedicineShortfall > 0);
        return c;
    }

    internal static MindGoal WishOf(PawnMind mind, Map map, int now)
    {
        return mind.goals.Where(g => g.kind == "build" && !g.fulfilled && g.Active(now) && BuildPlanner.WishTargets.Contains(g.target) && !WorkPlanner.Deferred(g, map)).OrderByDescending(g => g.weight).FirstOrDefault();
    }

    private static float Personal(Pawn pawn, PawnMind mind, string kind, int now, out float valued, out string axis)
    {
        ConcernWeights weights = PlannerWeights.Concern;
        float bonus = 0f;
        valued = 0f;
        axis = null;
        WorkTypeDef work = WorkDef(kind);
        if (work != null && pawn.skills != null && !work.relevantSkills.NullOrEmpty())
        {
            Passion passion = work.relevantSkills.Select(skill => pawn.skills.GetSkill(skill).passion).Max();
            bonus += passion == Passion.Major ? weights.PassionBonus * 2f : passion == Passion.Minor ? weights.PassionBonus : 0f;
        }
        if (work != null && mind.goals.Any(g => g.kind == "work" && g.target == work.defName && g.Active(now) && g.weight > 0f && !WorkPlanner.Deferred(g, pawn.MapHeld)))
        {
            bonus += weights.GoalBonus;
        }
        if (work != null && mind.whims.Quits(work.defName, now))
        {
            return -1f;
        }
        if (ColonyDecisionContract.Ready && ColonyDecisionContract.Current.ConcernOutcomes.Bindings.TryGetValue(kind, out ConcernBinding binding))
        {
            float values = IdeoValues.ConcernBonus(pawn, binding.Work);
            bonus += values < 0f && Concerns.SurvivalKinds.Contains(kind) && CrisisPlanner.Crisis(pawn.Map) != null ? 0f : values;
        }
        bonus += kind switch
        {
            Concerns.Food or Concerns.Meals or Concerns.Hunt when pawn.needs?.food != null && pawn.needs.food.CurCategory >= HungerCategory.Hungry => weights.NeedBonus,
            _ => 0f,
        };
        valued = Values.ConcernBonus(pawn, mind, kind, out axis);
        return bonus + valued;
    }

    private static string Reason(string kind, ConcernInputs c, ColonyView view, MindTask task)
    {
        string reason = kind switch
        {
            Concerns.Bed => "Minds_ConcernBed".Translate().Resolve(),
            Concerns.Shelter => c.ColdUnsheltered ? "Minds_ConcernShelterCold".Translate(c.Colonists).Resolve() : "Minds_ConcernShelter".Translate(c.BedsNeeded, c.Colonists).Resolve(),
            Concerns.Stockpile => c.CorpsesNear > 0 && !c.CorpseDump ? "Minds_ConcernCorpses".Translate(c.CorpsesNear).Resolve()
                : "Minds_ConcernClaim".Translate(c.ForbiddenNear).Resolve(),
            Concerns.Food => "Minds_ConcernFood".Translate(Number(c.FoodStockDays), Number(c.FoodShortDays), Number(c.FoodHorizonDays)).Resolve(),
            Concerns.Hunt => "Minds_ConcernHunt".Translate(Number(c.FoodStockDays), c.HuntsPending).Resolve(),
            Concerns.Wood => "Minds_ConcernWood".Translate(c.Wood, c.WoodPending, c.WoodWanted).Resolve(),
            Concerns.Meals => c.MealsEmptyHours >= PlannerWeights.Crisis.RawFoodHours
                ? "Minds_ConcernRawFood".Translate(Number(c.MealsEmptyHours), Number(c.NutritionDays)).Resolve()
                : "Minds_ConcernMeals".Translate(c.Meals, c.MealsWanted, c.HungryLong).Resolve(),
            Concerns.Kitchen => Concerns.CookFireWanted(c, PlannerWeights.Supply) ? "Minds_ConcernNoCooking".Translate(c.Meals, c.MealsWanted).Resolve() : "Minds_ConcernKitchen".Translate(c.Meals, c.MealsWanted).Resolve(),
            Concerns.Fuel => "Minds_ConcernFuel".Translate((c.StoveFuel * 100f).ToString("0", CultureInfo.InvariantCulture)).Resolve(),
            Concerns.Workshop => "Minds_ConcernWorkshop".Translate(c.WarmShortfall, c.ApparelShortfall).Resolve(),
            Concerns.Hospital => "Minds_ConcernHospital".Translate(c.Patients, c.Diseased, c.Medicine).Resolve(),
            Concerns.Climate => "Minds_ConcernClimate".Translate(c.ClimatePawns, Number(view.Climate.Cold), Number(view.Climate.Heat), Number(view.Climate.HorizonDays), Number(c.ClimateLead)).Resolve(),
            Concerns.Defense => c.Threat ? "Minds_ConcernThreat".Translate(view.Threat?.LabelShort ?? "-").Resolve() : "Minds_ConcernThreatOver".Translate().Resolve(),
            Concerns.Threat => ThreatResponse.Reason(view.Map) ?? kind,
            Concerns.Projects => "Minds_ConcernDining".Translate(c.Colonists).Resolve(),
            Concerns.Mood => "Minds_ConcernRecreation".Translate().Resolve(),
            Concerns.Work => !c.Assessed ? "Minds_ConcernWork".Translate().Resolve() : "Minds_ConcernNightOwl".Translate().Resolve(),
            Concerns.Wish => "Minds_ConcernWish".Translate().Resolve(),
            Concerns.Heat => c.HotHours > 0
                ? "Minds_ConcernHeat".Translate(c.HotHours, Number(view.Forecast.Max())).Resolve()
                : "Minds_ConcernHeatOver".Translate().Resolve(),
            Concerns.Research => c.ResearchIdle
                ? "Minds_ConcernResearch".Translate(c.ResearchOpen).Resolve()
                : c.ResearchRedirect
                    ? "Minds_ConcernResearchRedirect".Translate(Find.ResearchManager.GetProject()?.LabelCap ?? "", view.ResearchRedirect?.Project.LabelCap ?? "").Resolve()
                    : "Minds_ConcernResearchBench".Translate().Resolve(),
            Concerns.Idle => "Minds_ConcernIdle".Translate(Number(c.IdleHours)).Resolve(),
            Concerns.Tidy => "Minds_ConcernTidy".Translate(c.Clutter, c.Filth).Resolve(),
            Concerns.Craft => "Minds_ConcernCraft".Translate(c.WarmShortfall, c.MedicineShortfall).Resolve(),
            Concerns.Upkeep => c.UpkeepReason ?? "Minds_ConcernUpkeep".Translate().Resolve(),
            Concerns.Amends => "Minds_ConcernAmends".Translate().Resolve(),
            Concerns.Ritual => IdeoRituals.Reason(c),
            Concerns.Protect => c.ShelterReason ?? kind,
            Concerns.Fire => "Minds_ConcernFire".Translate(c.Fires, c.FireShort).Resolve(),
            Concerns.Sleep => "Minds_ConcernSleep".Translate(c.SleepGain.ToString("0")).Resolve(),
            Concerns.Arms => "Minds_ConcernArms".Translate(c.ArmsGain.ToString("0")).Resolve(),
            Concerns.Pain => "Minds_ConcernPain".Translate(c.PainGain.ToString("0")).Resolve(),
            Concerns.Withdrawal => "Minds_ConcernWithdrawal".Translate(c.BreakGap.ToStringPercent()).Resolve(),
            Concerns.Relief => c.BreakGap < 0f ? "Minds_ConcernReliefBroken".Translate((-c.BreakGap).ToStringPercent()).Resolve()
                : c.BreakGap < PlannerWeights.Schedule.ReliefBreakMargin ? "Minds_ConcernReliefBreak".Translate(c.BreakGap.ToStringPercent()).Resolve()
                : "Minds_ConcernReliefJoy".Translate(c.Joy.ToStringPercent()).Resolve(),
            Concerns.Ambition => c.UpkeepReason ?? "Minds_ConcernAmbition".Translate().Resolve(),
            Concerns.Stone => "Minds_ConcernStone".Translate(c.Stone, c.StoneWanted, c.Wood).Resolve(),
            Concerns.Role => view.RoleVacancy == null ? kind
                : "Minds_ConcernRole".Translate(view.RoleVacancy.LabelCap, view.RoleCandidates[0].LabelShort, Authority.Standing(view.RoleCandidates[0], view.Needs.Colonists)).Resolve(),
            _ => kind,
        };
        return (task == null ? reason : "Minds_ConcernTask".Translate(task.fromName ?? "-", reason).Resolve()).StripTags();
    }

    internal static string Number(float value)
    {
        return value.ToString("0.0", CultureInfo.InvariantCulture);
    }

    internal static string Label(string kind)
    {
        return ("Minds_ConcernKind_" + kind).TryTranslate(out TaggedString label) ? label.Resolve() : kind;
    }
}

internal static class TraitKeys
{
    private static readonly HashSet<string> warned = new();

    internal static bool TryResolve(string key, string table, out TraitDef def, out int degree)
    {
        string[] parts = key.Split(':');
        def = DefDatabase<TraitDef>.GetNamedSilentFail(parts[0]);
        int wanted = 0;
        bool parsed = parts.Length == 1 || (parts.Length == 2 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out wanted));
        degree = wanted;
        if (def != null && parsed && (def.degreeDatas == null || def.degreeDatas.Any(data => data.degree == wanted)))
        {
            return true;
        }
        Warn($"{table} names trait {key}, which no loaded trait degree matches");
        return false;
    }

    internal static WorkTypeDef Work(string name, string table)
    {
        WorkTypeDef def = DefDatabase<WorkTypeDef>.GetNamedSilentFail(name);
        if (def == null)
        {
            Warn($"{table} names work type {name}, which is not loaded");
        }
        return def;
    }

    private static void Warn(string message)
    {
        if (warned.Add(message))
        {
            Log.Warning($"{MindsMod.Tag} {PlannerWeights.FileName}: {message}");
        }
    }
}
