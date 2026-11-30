using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal sealed class ObservationBinding
{
    public string Metric { get; set; }
    public string Source { get; set; }
    public string Def { get; set; }
}

internal sealed class ObjectiveSpec
{
    public string Id { get; set; }
    public string Label { get; set; }
    public string Scope { get; set; }
    public string Value { get; set; }
    public float? Lower { get; set; }
    public float? Upper { get; set; }
    public string LowerMetric { get; set; }
    public string UpperMetric { get; set; }
    public float Scale { get; set; }
    public float Margin { get; set; }
    public int HorizonTicks { get; set; }
    public float Weight { get; set; }
    public string WeightMetric { get; set; }
    public float WeightOffset { get; set; }
    public float WeightSlope { get; set; }
    public float WeightFloor { get; set; }
    public string PhysicalValue { get; set; }
    public float? PhysicalLower { get; set; }
    public float? PhysicalUpper { get; set; }
    public string PhysicalLowerMetric { get; set; }
    public string PhysicalUpperMetric { get; set; }
    public string SuccessMetric { get; set; }
    public float SuccessIncrease { get; set; }
    private string fingerprint;
    internal string Fingerprint => fingerprint ??= Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(this, ColonyDecisionContract.Json))));
}

internal sealed class EffectMapping
{
    public string Kind { get; set; }
    public string YieldStat { get; set; }
    public string Stat { get; set; }
    public string Metric { get; set; }
    public float Coefficient { get; set; }
    public string Mode { get; set; }
}

internal readonly record struct ObjectiveState(float Current, float Lower, float Upper, float Rate, float Deficit, float ProjectedDeficit, float Demand);

internal static class ObjectiveModel
{
    internal static bool Valid(ColonyDecisionContract c)
    {
        if (c.Metrics == null || c.Observations == null || c.Objectives == null || c.EffectMappings == null || c.Objectives.Count == 0
            || c.Observations.Any(o => o == null || string.IsNullOrWhiteSpace(o.Metric) || !new[] { "need", "stat", "temperature", "health", "apparel_stat", "owned_bed_stat", "mental_break", FoodSecurity.Source, Readiness.Source, ClimatePreparedness.Source }.Contains(o.Source))
            || c.Observations.Any(o => o.Source == FoodSecurity.Source && !FoodSecurity.Fields.Contains(o.Def))
            || c.Observations.Any(o => o.Source == ClimatePreparedness.Source && !ClimatePreparedness.Fields.Contains(o.Def))
            || c.Observations.Select(o => o.Metric).Distinct().Count() != c.Observations.Count
            || c.Objectives.Select(o => o?.Id).Distinct().Count() != c.Objectives.Count) return false;
        if (c.Observations.Any(o => !c.Metrics.Contains(o.Metric))) return false;
        var metrics = c.Observations.Select(o => o.Metric).ToHashSet();
        bool Metric(string name) => name == null || metrics.Contains(name);
        bool Number(float? value) => !value.HasValue || float.IsFinite(value.Value);
        return c.Objectives.All(o => o != null && !string.IsNullOrWhiteSpace(o.Id) && metrics.Contains(o.Value) && o.Scope is null or ColonyScope
            && new[] { o.LowerMetric, o.UpperMetric, o.WeightMetric, o.PhysicalValue, o.PhysicalLowerMetric, o.PhysicalUpperMetric, o.SuccessMetric }.All(Metric)
            && Number(o.Lower) && Number(o.Upper) && Number(o.PhysicalLower) && Number(o.PhysicalUpper)
            && float.IsFinite(o.Scale) && o.Scale > 0f && float.IsFinite(o.Margin) && o.Margin >= 0f && o.HorizonTicks >= 0
            && float.IsFinite(o.Weight) && o.Weight > 0f && float.IsFinite(o.WeightOffset) && float.IsFinite(o.WeightSlope)
            && float.IsFinite(o.WeightFloor) && o.WeightFloor >= 0f && float.IsFinite(o.SuccessIncrease) && o.SuccessIncrease >= 0f)
            && c.EffectMappings.All(e => e != null && new[] { "apparel", "rest_surface", "need", "prey", "plant", "recipe" }.Contains(e.Kind)
                && !string.IsNullOrWhiteSpace(e.Stat) && metrics.Contains(e.Metric) && float.IsFinite(e.Coefficient) && new[] { "add", "replace" }.Contains(e.Mode));
    }

    internal const string ColonyScope = "colony";

    internal static ObjectiveSpec Find(string id) => ColonyDecisionContract.Current.Objectives.FirstOrDefault(o => o.Id == id);

    internal static IEnumerable<ObjectiveSpec> PawnObjectives => ColonyDecisionContract.Current.Objectives.Where(o => o.Scope == null);

    internal static Dictionary<string, float> Observe(Pawn pawn)
    {
        var result = new Dictionary<string, float>();
        foreach (ObservationBinding binding in ColonyDecisionContract.Current.Observations)
        {
            StatDef stat = binding.Def == null ? null : DefDatabase<StatDef>.GetNamedSilentFail(binding.Def);
            float? value = binding.Source switch
            {
                "temperature" => pawn.Position.GetTemperature(pawn.Map),
                "health" => pawn.health.summaryHealth.SummaryHealthPercent,
                "need" => pawn.needs?.AllNeeds.FirstOrDefault(n => n.def.defName == binding.Def)?.CurLevel,
                "stat" when stat != null => pawn.GetStatValue(stat),
                "apparel_stat" when stat != null => pawn.apparel?.WornApparel.Sum(a => a.GetStatValue(stat)) ?? 0f,
                "owned_bed_stat" when stat != null => CapabilityPlanner.BedEffect(pawn, stat),
                "mental_break" when pawn.needs?.mood != null && Enum.TryParse(binding.Def, out MentalBreakIntensity intensity)
                    => pawn.mindState?.mentalBreaker?.MentalBreakThresholdFor(intensity),
                Readiness.Source => Readiness.Observe(pawn, binding.Def),
                _ => null,
            };
            if (value.HasValue && float.IsFinite(value.Value)) result[binding.Metric] = value.Value;
        }
        if (result.TryGetValue("temperature", out float temperature))
        {
            if (result.TryGetValue("comfortable_min", out float lower)) result["cold_gap"] = Math.Max(0f, lower - temperature);
            if (result.TryGetValue("comfortable_max", out float upper)) result["heat_gap"] = Math.Max(0f, temperature - upper);
        }
        return result;
    }

    internal static float Bound(Dictionary<string, float> observed, string metric, float? constant, float fallback)
        => metric == null ? constant ?? fallback : observed.TryGetValue(metric, out float value) ? value : fallback;

    internal static float Distance(float value, float lower, float upper) => Math.Max(0f, lower - value) + Math.Max(0f, value - upper);

    internal static ObjectiveState State(ObjectiveSpec spec, Dictionary<string, float> observed, float rate = 0f, bool physical = false)
    {
        bool distinctPhysical = physical && spec.PhysicalValue != null;
        string metric = distinctPhysical ? spec.PhysicalValue : spec.Value;
        if (!observed.TryGetValue(metric, out float value)) return new(float.NaN, 0, 0, 0, 0, 0, 0);
        string lowerMetric = distinctPhysical ? spec.PhysicalLowerMetric : spec.LowerMetric;
        string upperMetric = distinctPhysical ? spec.PhysicalUpperMetric : spec.UpperMetric;
        if (lowerMetric != null && !observed.ContainsKey(lowerMetric) || upperMetric != null && !observed.ContainsKey(upperMetric)) return new(float.NaN, 0, 0, 0, 0, 0, 0);
        float lower = Bound(observed, lowerMetric, distinctPhysical ? spec.PhysicalLower : spec.Lower, float.NegativeInfinity);
        float upper = Bound(observed, upperMetric, distinctPhysical ? spec.PhysicalUpper : spec.Upper, float.PositiveInfinity);
        float deficit = Distance(value, lower, upper) / spec.Scale;
        float predicted = value + Math.Clamp(rate * spec.HorizonTicks, -spec.Scale, spec.Scale);
        float margin = physical ? 0f : Math.Min(spec.Margin, Math.Max(0f, (upper - lower) / 2f));
        float forecast = Distance(predicted, lower + margin, upper - margin) / spec.Scale;
        if (!float.IsFinite(deficit) || !float.IsFinite(forecast)) return new(float.NaN, 0, 0, 0, 0, 0, 0);
        float weight = spec.WeightMetric != null && observed.TryGetValue(spec.WeightMetric, out float w)
            ? Math.Max(spec.WeightFloor, spec.WeightOffset + spec.WeightSlope * w) : 1f;
        return new(value, lower, upper, rate, deficit, forecast, Math.Clamp(Math.Max(deficit, forecast) * weight * spec.Weight, 0f, 1f));
    }

    internal static float Improvement(Dictionary<string, float> before, Dictionary<string, float> after, Dictionary<string, float> rates = null)
    {
        float total = 0f;
        foreach (ObjectiveSpec spec in PawnObjectives)
        {
            float rate = rates?.GetValueOrDefault(spec.Id) ?? 0f;
            ObjectiveState a = State(spec, before, rate);
            ObjectiveState b = State(spec, after, rate);
            if (!float.IsFinite(a.Current) || !float.IsFinite(b.Current)) continue;
            if (b.Deficit > a.Deficit + 0.00001f) return float.NegativeInfinity;
            float weight = spec.WeightMetric != null && before.TryGetValue(spec.WeightMetric, out float w)
                ? Math.Max(spec.WeightFloor, spec.WeightOffset + spec.WeightSlope * w) : 1f;
            total += (Math.Max(a.Deficit, a.ProjectedDeficit) - Math.Max(b.Deficit, b.ProjectedDeficit)) * weight * spec.Weight;
        }
        return total;
    }

    internal static string Direction(ObjectiveSpec spec, Dictionary<string, float> observed, float rate)
    {
        ObjectiveState state = State(spec, observed, rate);
        float predicted = state.Current + Math.Clamp(rate * spec.HorizonTicks, -spec.Scale, spec.Scale);
        if (state.Current < state.Lower || predicted < state.Lower + spec.Margin) return "lower";
        if (state.Current > state.Upper || predicted > state.Upper - spec.Margin) return "upper";
        return state.Current - state.Lower < state.Upper - state.Current ? "lower" : "upper";
    }

    internal static float Margin(ObjectiveSpec spec, Dictionary<string, float> observed, string direction)
    {
        ObjectiveState state = State(spec, observed);
        return (direction == "lower" ? state.Current - state.Lower : state.Upper - state.Current) / spec.Scale;
    }

    internal static Dictionary<string, float> Project(Pawn pawn, CapabilityProposal proposal, Dictionary<string, float> observed)
    {
        var after = new Dictionary<string, float>(observed);
        ThingDef def = proposal.Product == null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(proposal.Product);
        string kind = KindOf(proposal);
        foreach (EffectMapping map in ColonyDecisionContract.Current.EffectMappings.Where(m => m.Kind == kind))
        {
            if (!proposal.Effects.TryGetValue(map.Stat, out float value)) continue;
            if (kind == "apparel" && proposal.Action != "remove_apparel")
            {
                StatDef stat = DefDatabase<StatDef>.GetNamedSilentFail(map.Stat);
                if (stat == null) continue;
                value -= Conflicts(pawn, def).Sum(a => a.GetStatValue(stat));
            }
            after[map.Metric] = (map.Mode == "replace" ? 0f : after.GetValueOrDefault(map.Metric)) + value * map.Coefficient;
        }
        if (proposal.ObservationEffects != null)
            foreach (var effect in proposal.ObservationEffects) after[effect.Key] = effect.Value;
        if (Readiness.Project(pawn, proposal) is { } combat)
            foreach (var effect in combat) if (after.ContainsKey(effect.Key)) after[effect.Key] = effect.Value;
        Thing target = CapabilityPlanner.FindThing(pawn.Map, proposal.Target);
        IntVec3 destination = proposal.Cell != null ? new IntVec3(proposal.Cell[0], 0, proposal.Cell[1])
            : target?.Spawned == true ? target.Position : pawn.Position;
        if (destination.InBounds(pawn.Map))
            foreach (ObservationBinding binding in ColonyDecisionContract.Current.Observations.Where(b => b.Source == "temperature"))
                after[binding.Metric] = destination.GetTemperature(pawn.Map);
        return after;
    }

    internal static string KindOf(CapabilityProposal proposal)
    {
        if (proposal.Action == MoodCauses.SatisfyNeed) return "need";
        ThingDef def = proposal.Product == null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(proposal.Product);
        return def?.apparel != null ? "apparel" : def?.IsBed == true ? "rest_surface" : null;
    }

    internal static IEnumerable<Apparel> Conflicts(Pawn pawn, ThingDef apparel) => pawn.apparel?.WornApparel
        .Where(a => !ApparelUtility.CanWearTogether(a.def, apparel, pawn.RaceProps.body)) ?? Enumerable.Empty<Apparel>();

    internal static List<StatDef> Stats => ColonyDecisionContract.Current.EffectMappings.Where(m => m.Kind is "apparel" or "rest_surface").Select(m => DefDatabase<StatDef>.GetNamedSilentFail(m.Stat)).Where(s => s != null).Distinct().ToList();
}
