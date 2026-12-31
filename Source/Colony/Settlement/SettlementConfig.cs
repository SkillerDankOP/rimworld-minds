using System.IO;
using System.Linq;
using System.Text.Json;

namespace WaylithMinds.Colony;

internal sealed class SettlementConfig
{
    internal const string FileName = "settlement.json";
    internal static SettlementConfig Current { get; private set; }
    internal static bool Ready => Current != null;

    public string Format { get; set; }
    public string Def { get; set; }
    public TickConfig Tick { get; set; }
    public SurveyConfig Survey { get; set; }
    public PlanConfig Plan { get; set; }
    public DefenceConfig Defence { get; set; }
    public OrderConfig Order { get; set; }

    internal static void Load(string root)
    {
        Current = null;
        SettlementConfig loaded = JsonSerializer.Deserialize<SettlementConfig>(ContractFiles.Read(Path.Combine(root, "Minds", FileName)), ColonyDecisionContract.Json);
        string problem = loaded?.Format != "minds-settlement-v1" ? "format is not minds-settlement-v1" : loaded.Problem();
        if (problem != null)
        {
            throw new InvalidDataException($"{FileName}: {problem}");
        }
        Current = loaded;
    }

    private string Problem() =>
        string.IsNullOrWhiteSpace(Def) ? "def is missing"
        : Tick == null ? "tick is missing"
        : Survey == null ? "survey is missing"
        : Plan == null ? "plan is missing"
        : Defence == null ? "defence is missing"
        : Order == null ? "order is missing"
        : Tick.Problem() ?? Survey.Problem() ?? Plan.Problem() ?? Defence.Problem() ?? Order.Problem();

    internal static string Check(string group, string def, params (string name, float value, float min, float max)[] values) =>
        string.IsNullOrWhiteSpace(def) ? $"{group}.def is missing"
        : values.Where(v => !float.IsFinite(v.value) || v.value < v.min || v.value > v.max).Select(v => $"{group}.{v.name} must lie in [{v.min}, {v.max}]").FirstOrDefault();
}

internal sealed class TickConfig
{
    public string Def { get; set; }
    public float ReviewHours { get; set; }
    public float SurveyDays { get; set; }

    internal string Problem() => SettlementConfig.Check("tick", Def, ("review_hours", ReviewHours, 0.1f, 48f), ("survey_days", SurveyDays, 0.5f, 120f));
}

internal sealed class SurveyConfig
{
    public string Def { get; set; }
    public float GridRefreshHours { get; set; }
    public int RuinRadius { get; set; }
    public int RuinMinWalls { get; set; }
    public int RuinJoinCells { get; set; }
    public int RuinMinSide { get; set; }
    public int RuinMaxSide { get; set; }
    public float RuinMinStanding { get; set; }
    public float RuinMissingWeight { get; set; }
    public int GapMaxWidth { get; set; }
    public float GapMinShare { get; set; }
    public int GapMinDistance { get; set; }
    public int GapMaxDistance { get; set; }
    public int GapMinMass { get; set; }
    public int GapKeep { get; set; }
    public int RouteStride { get; set; }
    public float RouteSlack { get; set; }
    public int SunSamples { get; set; }

    internal string Problem() =>
        SettlementConfig.Check("survey", Def, ("grid_refresh_hours", GridRefreshHours, 0.1f, 240f), ("ruin_radius", RuinRadius, 5, 200), ("ruin_min_walls", RuinMinWalls, 3, 400),
            ("ruin_join_cells", RuinJoinCells, 1, 4), ("ruin_min_side", RuinMinSide, 3, 13), ("ruin_max_side", RuinMaxSide, RuinMinSide, 13),
            ("ruin_min_standing", RuinMinStanding, 0.05f, 1f), ("ruin_missing_weight", RuinMissingWeight, 0f, 20f), ("gap_max_width", GapMaxWidth, 1, 20),
            ("gap_min_share", GapMinShare, 0.01f, 1f), ("gap_min_distance", GapMinDistance, 1, 200), ("gap_max_distance", GapMaxDistance, GapMinDistance + 1, 400),
            ("gap_min_mass", GapMinMass, 1, 25), ("gap_keep", GapKeep, 1, 16), ("route_stride", RouteStride, 1, 16), ("route_slack", RouteSlack, 0f, 4f),
            ("sun_samples", SunSamples, 1, 96));
}

internal sealed class OrderConfig
{
    public string Def { get; set; }
    public System.Collections.Generic.List<string> Stages { get; set; }
    public int Parallel { get; set; }
    public float Slack { get; set; }
    public float PriorDays { get; set; }
    public float BuildHoursPerDay { get; set; }
    public int FurnitureCells { get; set; }
    public float FurnitureWork { get; set; }
    public int BedroomsAtOnce { get; set; }
    public int RestuffReserve { get; set; }

    internal string Problem() =>
        Stages == null || Stages.Count == 0 ? "order.stages is missing"
        : Stages.FirstOrDefault(s => !BuildOrder.Known.Contains(s)) is string unknown ? $"order.stages names unknown stage {unknown}"
        : SettlementConfig.Check("order", Def, ("parallel", Parallel, 1, 7), ("slack", Slack, 0f, 5f), ("prior_days", PriorDays, 0.1f, 30f), ("build_hours_per_day", BuildHoursPerDay, 0.1f, 24f),
            ("furniture_cells", FurnitureCells, 0, 40), ("furniture_work", FurnitureWork, 0f, 1e5f), ("bedrooms_at_once", BedroomsAtOnce, 1, 10), ("restuff_reserve", RestuffReserve, 0, 1000));
}

internal sealed class DefenceConfig
{
    public string Def { get; set; }
    public int Margin { get; set; }
    public int FieldReach { get; set; }
    public int MaxGaps { get; set; }
    public int MaxGapDistance { get; set; }
    public float LeakCells { get; set; }
    public int Posts { get; set; }
    public int PostMin { get; set; }
    public int PostMax { get; set; }
    public int PostSpacing { get; set; }
    public float CoverMinFill { get; set; }
    public int SegmentCells { get; set; }

    internal string Problem() =>
        SettlementConfig.Check("defence", Def, ("margin", Margin, 1, 20), ("field_reach", FieldReach, 0, 60), ("max_gaps", MaxGaps, 0, 6), ("max_gap_distance", MaxGapDistance, 1, 400),
            ("leak_cells", LeakCells, 0f, 1000f), ("posts", Posts, 0, 12), ("post_min", PostMin, 1, 20), ("post_max", PostMax, PostMin, 30), ("post_spacing", PostSpacing, 1, 10),
            ("cover_min_fill", CoverMinFill, 0.05f, 1f), ("segment_cells", SegmentCells, 1, 200));
}

internal sealed class PlanConfig
{
    public string Def { get; set; }
    public int Window { get; set; }
    public int PathCells { get; set; }
    public float PathShare { get; set; }
    public float GrowthShare { get; set; }
    public int GrowthRing { get; set; }
    public float WalkDays { get; set; }
    public float FertileCellTicks { get; set; }
    public float GrowthCellTicks { get; set; }
    public float OutsideCellTicks { get; set; }
    public float OccupiedCellTicks { get; set; }
    public int FieldWindow { get; set; }
    public float FieldMinShare { get; set; }
    public float WalkWeight { get; set; }
    public float BuildWeight { get; set; }
    public float DefenceWeight { get; set; }
    public float GrowthWeight { get; set; }
    public int Candidates { get; set; }
    public int CandidateSpacing { get; set; }
    public int CandidateReach { get; set; }
    public float ReviseDays { get; set; }
    public System.Collections.Generic.List<DistrictConfig> Districts { get; set; }

    internal string Problem()
    {
        string bad = SettlementConfig.Check("plan", Def, ("window", Window, 5, 80), ("path_cells", PathCells, 0, 4), ("path_share", PathShare, 0f, 2f),
            ("growth_share", GrowthShare, 0f, 4f), ("growth_ring", GrowthRing, 0, 30), ("walk_days", WalkDays, 0f, 600f), ("fertile_cell_ticks", FertileCellTicks, 0f, 1e6f),
            ("growth_cell_ticks", GrowthCellTicks, 0f, 1e6f), ("outside_cell_ticks", OutsideCellTicks, 0f, 1e7f), ("occupied_cell_ticks", OccupiedCellTicks, 0f, 1e7f),
            ("field_window", FieldWindow, 5, 120), ("field_min_share", FieldMinShare, 0f, 1f), ("walk_weight", WalkWeight, 0f, 100f), ("build_weight", BuildWeight, 0f, 100f),
            ("defence_weight", DefenceWeight, 0f, 100f), ("growth_weight", GrowthWeight, 0f, 100f), ("candidates", Candidates, 1, 32),
            ("candidate_spacing", CandidateSpacing, 1, 40), ("candidate_reach", CandidateReach, 4, 80), ("revise_days", ReviseDays, 0.1f, 120f));
        if (bad != null)
        {
            return bad;
        }
        if (Districts == null || Districts.Count == 0)
        {
            return "plan.districts is empty";
        }
        if (Districts.Count(d => d.Name == SettlementPlan.Commons) != 1)
        {
            return $"plan.districts needs exactly one {SettlementPlan.Commons}";
        }
        return Districts.Select(d => d.Problem()).FirstOrDefault(p => p != null);
    }
}

internal sealed class DistrictConfig
{
    public string Name { get; set; }
    public float Trips { get; set; }
    public bool Fertile { get; set; }
    public float CellsPerColonist { get; set; }
    public System.Collections.Generic.List<RoomNeedConfig> Rooms { get; set; }

    internal string Problem() =>
        string.IsNullOrWhiteSpace(Name) ? "plan.districts entry has no name"
        : !float.IsFinite(Trips) || Trips < 0f ? $"plan.districts.{Name}.trips must be at least 0"
        : Fertile ? (CellsPerColonist > 0f && (Rooms == null || Rooms.Count == 0) ? null : $"plan.districts.{Name} is fertile: cells_per_colonist above 0 and no rooms")
        : Rooms == null || Rooms.Count == 0 ? $"plan.districts.{Name}.rooms is empty"
        : Rooms.Select(r => r.Problem(Name)).FirstOrDefault(p => p != null);
}

internal sealed class RoomNeedConfig
{
    public string Role { get; set; }
    public string Spec { get; set; }
    public int Fixed { get; set; }
    public float PerColonist { get; set; }
    public int Furniture { get; set; }
    public float FurniturePerColonist { get; set; }

    internal string Problem(string district) =>
        string.IsNullOrWhiteSpace(Role) || string.IsNullOrWhiteSpace(Spec) ? $"plan.districts.{district} has a room without role or spec"
        : Fixed < 0 || PerColonist < 0f || Furniture < 0 || FurniturePerColonist < 0f || Fixed == 0 && PerColonist <= 0f ? $"plan.districts.{district}.{Role} counts must be positive"
        : null;
}
