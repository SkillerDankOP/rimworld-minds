using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace WaylithMinds.Colony;

public sealed class BuildWeights
{
    public float SearchRadius;
    public int StockpileSize;
    public int DumpSize;
    public float DumpDistance;
    public int GrowingSize;
    public float FieldSearchRadius;
    public int MinFieldSize;
    public int GreenhouseBasins;
    public int GreenhouseColumns;
    public float GreenhouseLampRadius;
    public int GreenhouseMinRoom;
    public float GreenhouseRetryHours;
    public int BarracksInteriorDepth;
    public int BarracksSpareColumns;
    public float FertilityScore;
    public float DistancePenalty;
    public float TreePenalty;
    public int StoneBatch;
    public float StoneWoodFloor;
    public int WishRoomInterior;
    public float RoomSearchRadius;
    public int BenchGap;
    public int CorridorRows;
    public int RawFoodCellsPerColonist;
    public int ColonistsPerMedicalBed;
    public int MinMedicalBeds;
    public int HospitalInteriorDepth;
    public int HospitalSpareColumns;
    public int ColdRiskLookaheadDays;
    public int ColdRiskSamplesPerDay;
    public float ClimateValueScale;
    public int ClimateOptions;
    public int ClimateActions;
    public float ClimateRetryHours;
    public float ClimateWearHours;
    public int ClimateMaxDevices;
    public float MinWorkToBuild;
    public int RoomsBuildingAtOnce;
    public float StaleRoomDays;
    public float ConduitSearchRadius;
}

public sealed class WorkWeights
{
    public float MinorPassionBonus;
    public float MajorPassionBonus;
    public float UnskilledLevel;
    public float SkillScale;
    public float FitFloor;
    public float NarrativeGoalWeight;
    public float BaseDemand;
    public float TieTolerance;
    public Dictionary<string, Dictionary<string, float>> TraitWork;
    public Dictionary<string, float> ResearchNeeds;
    public float ResearchSwitchCost;
}

public sealed class ScheduleWeights
{
    public int SleepHours;
    public int SleepStart;
    public int NightOwlSleepStart;
    public float SiestaMarginCelsius;
    public float BedMoveMood;
    public float ReliefBreakMargin;
    public float ReliefJoyLevel;
    public int ReliefBreakHours;
    public int ReliefJoyHours;
    public float ReliefDays;
}

public sealed class SupplyWeights
{
    public float ClaimRadius;
    public float UrgentFoodDays;
    public int MealsPerColonist;
    public int MealsUnpausePerColonist;
    public int MedicinePerColonist;
    public float ApparelWornFraction;
    public float ApparelMinInsulation;
    public int LoggingBatchWood;
    public float MealSearchRadius;
    public float HealrootRadius;
    public float FoodWindowDays;
    public float FoodRadius;
    public int FoodOptions;
    public int FoodActions;
    public float WorkShare;
    public float FrostHarvestLeadDays;
    public float RiskCost;
    public float PreceptCost;
    public float LogMoodDays;
    public float SowBacklogDays;
    public float SlaughterValueScale;
}

public sealed class CrisisWeights
{
    public float BleedRate;
    public float PredatorRetreatHours;
    public float RetreatHoldHours;
    public float RescueClearRadius;
    public float MealNutritionDays;
    public float MealHungryHours;
    public int MealStockpileCells;
    public float RawFoodHours;
    public float RawFoodDays;
    public float StoveFuelFloor;
    public float SubdueMargin;
    public float ProtectMargin;
    public int SubdueRecheckTicks;
    public float AvoidSeconds;
    public float AvoidCells;
    public float RescueLead;
    public float PostureReleaseHours;
    public float ReadinessRangeCells;
    public float ReadinessDpsPerPoint;
    public float ReadinessHpPerPoint;
    public float ReadinessPriorPoints;
    public float ReadinessCeiling;
    public float FireNearCells;
    public float FireClusterCells;
    public int FireBeatTicks;
    public int FireHorizonTicks;
    public int FireAlarmTicks;
    public float FireFleeCells;
    public int FireSettleTicks;
    public float FireRainRate;
    public int FireQueue;
    public float FireStaffFactor;
    public float CareCriticalHours;
    public float CareSwitchFactor;
    public int CareReserve;
    public float WeaponAdequacy;
    public float PainAddictionMax;
    public float DoseHours;
}

public sealed class ThreatWeights
{
    public int IntervalTicks;
    public int AssessTicks;
    public float PositionRadiusCells;
    public float PositionSpreadCells;
    public float ReplanCells;
    public float IgnoreLoss;
    public float MinValue;
    public float LossPerPawnHour;
    public float HoldHours;
    public int RecheckTicks;
    public float PredatorHorizonHours;
    public float PositionCover;
    public float TerritoryMarginCells;
    public int StationaryTicks;
    public float RoamCells;
    public float ForecastDays;
    public float GrowthMinDays;
    public int LogLimit;
}

public sealed class ConcernWeights
{
    public float Urgent;
    public float Missing;
    public float Pressing;
    public float Room;
    public float BystanderFactor;
    public float IdleRampHours;
    public float IdleGraceHours;
    public int CaptureRetryTicks;
    public float ClutterItems;
    public float FilthItems;
    public float TidyCeiling;
    public float UpkeepBenefit;
    public int UpkeepTicks;
    public float PassionBonus;
    public float GoalBonus;
    public float NeedBonus;
    public float TaskBonus;
    public Dictionary<string, float> Thresholds;
    public Dictionary<string, float> Progress;
}

public sealed class StageWeights
{
    public int QuietDays;
    public float WealthPerStage;
    public int ColonistsPerStage;
    public int MaxStage;
    public float ThresholdStep;
    public float AmbitionPerStage;
    public float AmbitionCeiling;
    public float IdleHoursPerPoint;
}

public sealed class DeliberationWeights
{
    public float PerDay;
    public float FirstWindowHours;
    public float WakeGapHours;
    public int ViewPeopleTicks;
    public int ViewWorldTicks;
    public int ViewWeatherTicks;
    public float BackoffHours;
    public float BackoffMaxDays;
    public int BackoffDoublings;
    public float BackoffResetUnits;
    public int AttemptsPerDeliberation;
    public float TaskHours;
    public float AskCooldownHours;
    public float AcceptBase;
    public float AcceptOpinion;
    public float AcceptMood;
    public float AcceptThreshold;
    public Dictionary<string, float> AcceptTraits;
    public float SpeakerSocial;
    public float SpeakerOpinion;
    public float RoleMoodMargin;
    public int DecisionsKept;
    public int AsksKept;
}

public sealed class StorageWeights
{
    public float ShelterLossScale;
    public float ShelterMinLoss;
    public float ShelterCut;
    public float InstallValueScale;
}

public sealed class SiteWeights
{
    public int SampleTicks;
    public float DecayDays;
    public float HorizonDays;
    public float FieldRadius;
    public int ReserveRing;
    public int CandidateLimit;
    public float FertileCellTicks;
    public float NoiseTicks;
    public float ClamorRadius;
    public float RefreshHours;
    public float RoofWork;
    public float RockDamagePerHit;
    public float InfestationTicks;
    public float InfestationOpenCells;
}

internal static class PlannerWeights
{
    internal const string FileName = "planner_weights.json";
    internal const string Format = "minds-planner-weights-v2";
    private const string DefKey = "def";
    private static readonly string[] Groups = { "build", "work", "schedule", "supply", "crisis", "concern", "deliberation", "stage", "storage", "threat", "site" };

    private static BuildWeights build;
    private static WorkWeights work;
    private static ScheduleWeights schedule;
    private static SupplyWeights supply;
    private static CrisisWeights crisis;
    private static ConcernWeights concern;
    private static DeliberationWeights deliberation;
    private static StageWeights stage;
    private static StorageWeights storage;
    private static ThreatWeights threat;
    private static SiteWeights site;
    private static bool tried;

    internal static string Failure { get; private set; }

    internal static BuildWeights Build => Loaded(ref build);
    internal static WorkWeights Work => Loaded(ref work);
    internal static ScheduleWeights Schedule => Loaded(ref schedule);
    internal static SupplyWeights Supply => Loaded(ref supply);
    internal static CrisisWeights Crisis => Loaded(ref crisis);
    internal static ConcernWeights Concern => Loaded(ref concern);
    internal static DeliberationWeights Deliberation => Loaded(ref deliberation);
    internal static StageWeights Stage => Loaded(ref stage);
    internal static StorageWeights Storage => Loaded(ref storage);
    internal static ThreatWeights Threat => Loaded(ref threat);
    internal static SiteWeights Site => Loaded(ref site);

    internal static bool Ready
    {
        get
        {
            Ensure();
            return Failure == null;
        }
    }

    private static void Ensure()
    {
        if (tried)
        {
            return;
        }
        tried = true;
        try
        {
            Load(Path.Combine(MindsMod.RootDir, "Minds", FileName));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            Failure = e.Message;
        }
    }

    private static T Loaded<T>(ref T group) where T : class
    {
        Ensure();
        return group ?? throw new InvalidOperationException($"{FileName} did not load: {Failure}");
    }

    private static void Load(string path)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out JsonElement format) || format.ValueKind != JsonValueKind.String || format.GetString() != Format)
        {
            throw new InvalidDataException($"{path} is not a {Format} file");
        }
        string unknown = root.EnumerateObject().Select(p => p.Name).FirstOrDefault(name => name != "format" && !Groups.Contains(name));
        if (unknown != null)
        {
            throw new InvalidDataException($"{path}: {unknown} is not a weight group");
        }
        var loadedBuild = Group<BuildWeights>(root, "build", path);
        var loadedWork = Group<WorkWeights>(root, "work", path);
        var loadedSchedule = Group<ScheduleWeights>(root, "schedule", path);
        var loadedSupply = Group<SupplyWeights>(root, "supply", path);
        var loadedCrisis = Group<CrisisWeights>(root, "crisis", path);
        var loadedConcern = Group<ConcernWeights>(root, "concern", path);
        var loadedDeliberation = Group<DeliberationWeights>(root, "deliberation", path);
        var loadedStage = Group<StageWeights>(root, "stage", path);
        var loadedStorage = Group<StorageWeights>(root, "storage", path);
        var loadedThreat = Group<ThreatWeights>(root, "threat", path);
        var loadedSite = Group<SiteWeights>(root, "site", path);
        CheckConcerns(loadedConcern, path);
        string need = loadedWork.ResearchNeeds.Keys.FirstOrDefault(key => !Research.Needs.Contains(key));
        if (need != null)
        {
            throw new InvalidDataException($"{path}: work.research_needs.{need} is not one of {string.Join(", ", Research.Needs)}");
        }
        build = loadedBuild;
        work = loadedWork;
        schedule = loadedSchedule;
        supply = loadedSupply;
        crisis = loadedCrisis;
        concern = loadedConcern;
        deliberation = loadedDeliberation;
        stage = loadedStage;
        storage = loadedStorage;
        threat = loadedThreat;
        site = loadedSite;
        Failure = null;
    }

    private static void CheckConcerns(ConcernWeights weights, string path)
    {
        string missing = Concerns.Kinds.FirstOrDefault(kind => !weights.Thresholds.ContainsKey(kind));
        if (missing != null)
        {
            throw new InvalidDataException($"{path}: concern.thresholds.{missing} is missing");
        }
        string extra = weights.Thresholds.Keys.FirstOrDefault(kind => !Concerns.Kinds.Contains(kind));
        if (extra != null)
        {
            throw new InvalidDataException($"{path}: concern.thresholds.{extra} is not a concern");
        }
    }

    private static T Group<T>(JsonElement root, string name, string path) where T : new()
    {
        if (!root.TryGetProperty(name, out JsonElement group) || group.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{path}: group {name} is missing");
        }
        if (!group.TryGetProperty(DefKey, out JsonElement def) || def.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException($"{path}: {name}.{DefKey} must be a string");
        }
        var result = new T();
        var known = new HashSet<string> { DefKey };
        foreach (FieldInfo field in typeof(T).GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            string key = SnakeCase(field.Name);
            known.Add(key);
            if (!group.TryGetProperty(key, out JsonElement value))
            {
                throw new InvalidDataException($"{path}: {name}.{key} is missing");
            }
            field.SetValue(result, Value(value, field.FieldType, $"{path}: {name}.{key}"));
        }
        string extra = group.EnumerateObject().Select(p => p.Name).FirstOrDefault(key => !known.Contains(key));
        if (extra != null)
        {
            throw new InvalidDataException($"{path}: {name}.{extra} is not a known weight");
        }
        return result;
    }

    private static object Value(JsonElement value, Type type, string where)
    {
        if (type == typeof(int))
        {
            return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : throw new InvalidDataException($"{where} must be an integer");
        }
        if (type == typeof(float))
        {
            return value.ValueKind == JsonValueKind.Number ? value.GetSingle() : throw new InvalidDataException($"{where} must be a number");
        }
        if (type == typeof(Dictionary<string, float>) && value.ValueKind == JsonValueKind.Object)
        {
            return value.EnumerateObject().ToDictionary(entry => entry.Name, entry => (float)Value(entry.Value, typeof(float), $"{where}.{entry.Name}"));
        }
        if (type == typeof(Dictionary<string, Dictionary<string, float>>) && value.ValueKind == JsonValueKind.Object)
        {
            return value.EnumerateObject().ToDictionary(outer => outer.Name, outer => outer.Value.ValueKind == JsonValueKind.Object
                ? (Dictionary<string, float>)Value(outer.Value, typeof(Dictionary<string, float>), $"{where}.{outer.Name}")
                : throw new InvalidDataException($"{where}.{outer.Name} must be an object of numbers"));
        }
        throw new InvalidDataException($"{where} has an unsupported shape");
    }

    private static string SnakeCase(string name)
    {
        var text = new StringBuilder();
        foreach (char c in name)
        {
            if (char.IsUpper(c) && text.Length > 0)
            {
                text.Append('_');
            }
            text.Append(char.ToLowerInvariant(c));
        }
        return text.ToString();
    }
}
