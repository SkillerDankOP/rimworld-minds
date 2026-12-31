using System.IO;
using System.Text.Json;
using WaylithMinds.Minds;

namespace WaylithMinds.Colony.Tactics;

internal sealed class DefenceContract
{
    private static DefenceContract loaded;

    internal int FleeAction;
    internal int FleeHp;
    internal int FleeAlliesLost;
    internal float FleeHpAtOrBelow;
    internal float FleeAlliesLostAtOrAbove;
    internal int CycleTicks;
    internal float RadiusMarginCells;
    internal float DpsBucketCells;
    internal float DangerSpreadCells;
    internal float DangerTicksPerPercent;
    internal int DangerCapTicks;
    internal int StaticMinIntervalTicks;
    internal int RouteStrideCells;
    internal float RouteSlack;
    internal int DpsRefreshTicks;
    internal float CasualtyRadiusCells;
    internal float CasualtyDangerWeight;
    internal float CasualtyDistanceWeight;
    internal int TendRecheckTicks;
    internal float DoctorPullOdds;
    internal float SafeRadiusCells;
    internal float SafeDangerWeight;
    internal float SafeDistanceWeight;
    internal float PreparedMinShare;
    internal int PreparedSampleStride;
    internal int PreparedMaxSamples;
    internal float PreparedCoverageWeight;
    internal float MusterLateSeconds;
    internal float MusterLateShare;
    internal float FallbackSearchCells;
    internal float PostHoldCells;

    static DefenceContract()
    {
        GameReset.Register(() => loaded = null);
    }

    internal static DefenceContract Get => loaded ??= Load(Path.Combine(MindsMod.RootDir, "Minds", "posture_contract.json"));

    private static DefenceContract Load(string path)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;
        JsonElement flee = root.GetProperty("action_masks").GetProperty("hostile_flee");
        JsonElement field = root.GetProperty("engagement").GetProperty("tactical_field");
        JsonElement triage = root.GetProperty("triage");
        JsonElement safe = root.GetProperty("safe_point");
        JsonElement doctrine = root.GetProperty("engagement").GetProperty("doctrine");
        return new DefenceContract
        {
            FleeAction = PostureContract.Action(flee.GetProperty("action").GetString()),
            FleeHp = PostureContract.Obs(flee.GetProperty("hp").GetString()),
            FleeAlliesLost = PostureContract.Obs(flee.GetProperty("allies_lost").GetString()),
            FleeHpAtOrBelow = flee.GetProperty("hp_at_or_below").GetSingle(),
            FleeAlliesLostAtOrAbove = flee.GetProperty("allies_lost_at_or_above").GetSingle(),
            CycleTicks = Positive(field, "cycle_ticks", path),
            RadiusMarginCells = field.GetProperty("radius_margin_cells").GetSingle(),
            DpsBucketCells = PositiveFloat(field, "dps_bucket_cells", path),
            DangerSpreadCells = field.GetProperty("danger_spread_cells").GetSingle(),
            DangerTicksPerPercent = PositiveFloat(field, "danger_ticks_per_percent", path),
            DangerCapTicks = Positive(field, "danger_cap_ticks", path),
            StaticMinIntervalTicks = Positive(field, "static_min_interval_ticks", path),
            RouteStrideCells = Positive(field, "route_stride_cells", path),
            RouteSlack = field.GetProperty("route_slack").GetSingle(),
            DpsRefreshTicks = Positive(field, "dps_refresh_ticks", path),
            CasualtyRadiusCells = PositiveFloat(triage, "casualty_radius_cells", path),
            CasualtyDangerWeight = triage.GetProperty("casualty_danger_weight").GetSingle(),
            CasualtyDistanceWeight = triage.GetProperty("casualty_distance_weight").GetSingle(),
            TendRecheckTicks = Positive(triage, "tend_recheck_ticks", path),
            DoctorPullOdds = triage.GetProperty("doctor_pull_odds_at_or_above").GetSingle(),
            SafeRadiusCells = PositiveFloat(safe, "exposure_radius_cells", path),
            SafeDangerWeight = safe.GetProperty("exposure_danger_weight").GetSingle(),
            SafeDistanceWeight = safe.GetProperty("exposure_distance_weight").GetSingle(),
            PreparedMinShare = PositiveFloat(doctrine, "post_min_route_share", path),
            PreparedSampleStride = Positive(doctrine, "post_sample_stride", path),
            PreparedMaxSamples = Positive(doctrine, "post_max_samples", path),
            PreparedCoverageWeight = doctrine.GetProperty("post_coverage_weight").GetSingle(),
            MusterLateSeconds = doctrine.GetProperty("muster_late_seconds").GetSingle(),
            MusterLateShare = doctrine.GetProperty("muster_late_share_above").GetSingle(),
            FallbackSearchCells = PositiveFloat(doctrine, "fallback_search_cells", path),
            PostHoldCells = PositiveFloat(doctrine, "post_hold_cells", path),
        };
    }

    private static int Positive(JsonElement e, string key, string path)
    {
        int value = e.GetProperty(key).GetInt32();
        return value > 0 ? value : throw new InvalidDataException($"{path}: {key} must be positive");
    }

    private static float PositiveFloat(JsonElement e, string key, string path)
    {
        float value = e.GetProperty(key).GetSingle();
        return value > 0f ? value : throw new InvalidDataException($"{path}: {key} must be positive");
    }
}
