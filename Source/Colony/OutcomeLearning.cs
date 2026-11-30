using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal sealed class LearningLimits
{
    public Dictionary<string, float> Features { get; set; }
    public float PriorFailure { get; set; }
    public float Exploration { get; set; }
    public float ExplorationFloor { get; set; }
    public float Ridge { get; set; }
    public float EnvelopeTolerance { get; set; }
    public int MinimumSamples { get; set; }
    public int MinimumActionSamples { get; set; }
    public float MaximumGain { get; set; }
    public float MaximumLogCorrection { get; set; }
    public float Shrinkage { get; set; }
    public float Uncertainty { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => Features?.Count is > 0 and <= 64 && Features.All(p => !string.IsNullOrWhiteSpace(p.Key) && float.IsFinite(p.Value) && p.Value > 0)
        && PriorFailure is > 0 and < 1 && Exploration is >= 0 and <= 1 && ExplorationFloor is > 0 and <= 1
        && float.IsFinite(Ridge) && Ridge > 0 && float.IsFinite(EnvelopeTolerance) && EnvelopeTolerance >= 0
        && MinimumSamples > 0 && MinimumActionSamples > 0 && float.IsFinite(MaximumGain) && MaximumGain > 0
        && float.IsFinite(MaximumLogCorrection) && MaximumLogCorrection > 0
        && float.IsFinite(Shrinkage) && Shrinkage > 0 && float.IsFinite(Uncertainty) && Uncertainty >= 0;
}

internal sealed class OutcomePrediction
{
    public float Gain { get; set; }
    public float Ticks { get; set; }
    public float Failure { get; set; }
    public float GainResidual { get; set; }
    public float TicksResidual { get; set; }
    public float FailureResidual { get; set; }
    public List<string> Learned { get; set; } = new();
}

internal sealed class OutcomeForecast
{
    public string Action { get; set; }
    public string Model { get; set; }
    public float[] Features { get; set; }
    public float PriorGain { get; set; }
    public float PriorTicks { get; set; }
    public float MaterialShare { get; set; }
    public OutcomePrediction Prediction { get; set; }
}

internal sealed class OutcomeLabel
{
    public bool Settled { get; set; }
    public string Status { get; set; }
    public string Reason { get; set; }
    public bool Delayed { get; set; }
    public float? Gain { get; set; }
    public float? Ticks { get; set; }
    public float? Failure { get; set; }
    public string GainBasis { get; set; }
}

internal sealed class PredictorHead
{
    public float[] Weights { get; set; }
    public float[] Minimum { get; set; }
    public float[] Maximum { get; set; }
    public int Samples { get; set; }
    public float Residual { get; set; }
    public Dictionary<string, int> Actions { get; set; }
}

internal sealed class OutcomeModel
{
    public string Format { get; set; }
    public string ContractHash { get; set; }
    public string Id { get; set; }
    public List<string> Features { get; set; }
    public Dictionary<string, PredictorHead> Heads { get; set; }
}

internal static class OutcomeLearning
{
    private static LearningLimits Limits => ColonyDecisionContract.Current.Learning;
    internal static OutcomeModel Model { get; private set; }
    internal static string Mode { get; private set; } = "shadow";
    internal static string LoadStatus { get; private set; } = "priors_only";
    private static Random random = new(0);

    internal static void Load(string root)
    {
        Model = null;
        Mode = "shadow";
        LoadStatus = "priors_only";
        string path = Path.Combine(root, "Minds", "colony_predictor.json");
        if (!File.Exists(path)) { Log.Message($"{MindsMod.Tag} no colony predictor shipped; using priors"); return; }
        try
        {
            Model = Restore(File.ReadAllText(path));
            LoadStatus = "loaded";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or InvalidOperationException or ArgumentException)
        { LoadStatus = "rejected_model"; Log.Warning($"{MindsMod.Tag} colony predictor rejected; using priors: {error.Message}"); }
    }

    internal static OutcomeModel Restore(string json)
    {
        OutcomeModel model = JsonSerializer.Deserialize<OutcomeModel>(json, ColonyDecisionContract.Json);
        string[] names = Limits.Features.Keys.ToArray();
        if (model == null) throw new InvalidDataException("incompatible outcome predictor: empty file");
        if (model.Format != "minds-outcome-predictor-v1")
            throw new InvalidDataException($"incompatible outcome predictor: format {model.Format ?? "missing"}, expected minds-outcome-predictor-v1");
        if (model.ContractHash != ColonyDecisionContract.ContractHash)
            throw new InvalidDataException($"incompatible outcome predictor: contract_hash {model.ContractHash ?? "missing"}, expected {ColonyDecisionContract.ContractHash}");
        if (string.IsNullOrWhiteSpace(model.Id)) throw new InvalidDataException("incompatible outcome predictor: id missing");
        if (model.Features == null || !model.Features.SequenceEqual(names))
        {
            int at = model.Features == null ? 0 : Enumerable.Range(0, Math.Max(names.Length, model.Features.Count))
                .First(i => i >= names.Length || i >= model.Features.Count || model.Features[i] != names[i]);
            throw new InvalidDataException($"incompatible outcome predictor: features[{at}] {(model.Features != null && at < model.Features.Count ? model.Features[at] : "missing")}, "
                + $"expected {(at < names.Length ? names[at] : "end")} ({model.Features?.Count ?? 0} of {names.Length} features)");
        }
        if (model.Heads == null || model.Heads.Count > 3)
            throw new InvalidDataException($"incompatible outcome predictor: heads {model.Heads?.Count.ToString() ?? "missing"}, expected at most 3");
        foreach (var pair in model.Heads)
        {
            PredictorHead head = pair.Value;
            if (!new[] { "gain", "log_ticks", "failure" }.Contains(pair.Key) || head == null || head.Samples < Limits.MinimumSamples
                || head.Actions == null || head.Actions.Count == 0 || head.Actions.Count > 16
                || head.Actions.Any(a => string.IsNullOrWhiteSpace(a.Key) || a.Value <= 0 || a.Value > head.Samples)
                || head.Weights?.Length != names.Length || head.Minimum?.Length != names.Length || head.Maximum?.Length != names.Length
                || head.Weights.Concat(head.Minimum).Concat(head.Maximum).Any(v => !float.IsFinite(v))
                || !float.IsFinite(head.Residual) || head.Residual < 0
                || Enumerable.Range(0, names.Length).Any(i => head.Minimum[i] > head.Maximum[i]))
                throw new InvalidDataException("invalid predictor head");
        }
        return model;
    }

    internal static void Configure(string mode, int seed, string json = null)
    {
        if (!Gym.GymBoot.Active) throw new InvalidOperationException("predictor controls require gym");
        if (!new[] { "prior", "shadow", "explore", "learned" }.Contains(mode)) throw new ArgumentException("unknown predictor mode");
        OutcomeModel replacement = json == null ? Model : Restore(json);
        if (mode == "learned" && replacement == null) throw new InvalidOperationException("no frozen predictor");
        Model = replacement;
        Mode = mode;
        random = new Random(seed);
    }

    internal static OutcomeForecast Forecast(string action, Dictionary<string, float> values, float gain, float ticks, float materials)
    {
        values["bias"] = 1;
        values["prior_gain"] = gain;
        values["prior_ticks"] = ticks;
        values["materials"] = materials;
        values["action_" + action] = 1;
        float[] features = Limits.Features.Select(p => values.GetValueOrDefault(p.Key) / p.Value).ToArray();
        var result = new OutcomeForecast { Action = action, Model = Model?.Id, Features = features,
            PriorGain = gain, PriorTicks = Math.Max(1, ticks), MaterialShare = materials };
        result.Prediction = Predict(result, Model);
        return result;
    }

    internal static OutcomePrediction Predict(OutcomeForecast forecast, OutcomeModel model)
    {
        var prediction = new OutcomePrediction { Gain = forecast.PriorGain, Ticks = forecast.PriorTicks, Failure = Limits.PriorFailure };
        if (model == null) return prediction;
        string[] names = Limits.Features.Keys.ToArray();
        foreach (var pair in model.Heads)
        {
            PredictorHead head = pair.Value;
            int samples = head.Actions.GetValueOrDefault(forecast.Action);
            if (samples < Limits.MinimumActionSamples) continue;
            if (Enumerable.Range(0, names.Length).Any(i => !names[i].StartsWith("action_", StringComparison.Ordinal)
                && (forecast.Features[i] < head.Minimum[i] - Limits.EnvelopeTolerance || forecast.Features[i] > head.Maximum[i] + Limits.EnvelopeTolerance))) continue;
            double correction = head.Weights.Select((w, i) => (double)w * forecast.Features[i]).Sum() * (samples / (double)(samples + Limits.Shrinkage));
            if (!double.IsFinite(correction)) continue;
            if (pair.Key == "gain")
            { prediction.Gain = Math.Clamp(forecast.PriorGain + (float)correction, 0, Limits.MaximumGain); prediction.GainResidual = head.Residual; }
            if (pair.Key == "log_ticks")
            { prediction.Ticks = Math.Clamp(forecast.PriorTicks * (float)Math.Exp(Math.Clamp(correction,
                -Limits.MaximumLogCorrection, Limits.MaximumLogCorrection)), 1, ColonyDecisionContract.Current.AttemptTimeoutTicks); prediction.TicksResidual = head.Residual; }
            if (pair.Key == "failure")
            { prediction.Failure = Math.Clamp(Limits.PriorFailure + (float)correction, 0, 1); prediction.FailureResidual = head.Residual; }
            prediction.Learned.Add(pair.Key);
        }
        return prediction;
    }

    internal static Dictionary<string, float> Context(Pawn pawn) => new()
    {
        ["health"] = pawn.health?.summaryHealth?.SummaryHealthPercent ?? 0,
        ["food"] = pawn.needs?.food?.CurLevel ?? 0,
        ["rest"] = pawn.needs?.rest?.CurLevel ?? 0,
        ["move_speed"] = pawn.GetStatValue(StatDefOf.MoveSpeed),
    };

    internal static float Score(OutcomeForecast forecast, bool learned)
    {
        OutcomePrediction p = forecast.Prediction;
        float scale = ColonyDecisionContract.Current.Execution.EffortScaleTicks;
        if (!learned) return forecast.PriorGain / (1f + forecast.PriorTicks / scale + forecast.MaterialShare);
        float z = Limits.Uncertainty;
        float gain = Math.Max(0f, p.Gain - z * p.GainResidual);
        float ticks = p.Ticks * (1f + z * p.TicksResidual);
        float failure = Math.Clamp(p.Failure + z * p.FailureResidual, 0f, 1f);
        return gain * (1f - failure) / (1f + ticks / scale + forecast.MaterialShare);
    }

    internal static DecisionCandidate Choose(List<DecisionCandidate> candidates)
    {
        var eligible = candidates.Where(c => c.Capability != null && c.Blocker == null).ToList();
        foreach (DecisionCandidate c in candidates) c.ChoiceProbability = 0;
        if (eligible.Count == 0) return null;
        DecisionCandidate best = eligible.OrderByDescending(c => Mode == "learned" ? Score(c.Forecast, true) : c.Utility).First();
        foreach (DecisionCandidate c in eligible) c.ShadowUtility = Score(c.Forecast, true);
        var explore = eligible.Where(c => c.Utility >= eligible.Max(e => e.Utility) * Limits.ExplorationFloor).ToList();
        float epsilon = Mode == "explore" ? Limits.Exploration : 0;
        foreach (DecisionCandidate c in explore) c.ChoiceProbability = epsilon / explore.Count;
        best.ChoiceProbability += 1f - epsilon;
        double draw = epsilon > 0 ? random.NextDouble() : 0;
        double total = 0;
        foreach (DecisionCandidate c in eligible)
        {
            total += c.ChoiceProbability;
            if (draw < total) return c;
        }
        return best;
    }

    internal static OutcomeLabel Settle(ColonyDecision decision, DecisionAttempt attempt, Pawn pawn, int now)
    {
        var label = new OutcomeLabel { Settled = true, Status = "censored", Reason = attempt.Reason,
            Delayed = attempt.Execution.Dispatches > 1 || now - attempt.Tick > ColonyDecisionContract.Current.Execution.QueryIntervalTicks };
        DecisionCandidate candidate = decision.Candidates.Single(c => c.Action == attempt.Action);
        if (candidate.Forecast == null || decision.PolicyHash != ColonyDecisionContract.PolicyHash) return label;
        if (attempt.State == "expired") { label.Failure = 1; label.Status = "deadline_censored"; return label; }
        if (attempt.State != "succeeded" || pawn == null || attempt.Observed == null || attempt.Execution.HadInterruption) return label;
        label.Status = "observed";
        label.Ticks = Math.Max(1, now - attempt.Tick);
        label.Failure = 0;
        var frozen = new Dictionary<string, float>(decision.Observed);
        if (candidate.Capability.Action == "relocate")
        {
            foreach (ObservationBinding binding in ColonyDecisionContract.Current.Observations.Where(b => b.Source == "temperature"))
                if (attempt.Observed.TryGetValue(binding.Metric, out float value)) frozen[binding.Metric] = value;
        }
        else
        {
            string kind = ObjectiveModel.KindOf(candidate.Capability);
            foreach (EffectMapping mapping in ColonyDecisionContract.Current.EffectMappings.Where(m => m.Kind == kind))
                if (attempt.Observed.TryGetValue(mapping.Metric, out float value)) frozen[mapping.Metric] = value;
        }
        float gain = ObjectiveModel.Improvement(decision.Observed, frozen, attempt.Execution.BaselineRates);
        if (float.IsFinite(gain) && gain >= 0 && gain <= Limits.MaximumGain)
        { label.Gain = gain; label.GainBasis = "bound_effect_in_frozen_context"; }
        return label;
    }

    internal static void Validate(OutcomeForecast forecast, OutcomeLabel label = null)
    {
        if (forecast != null && (string.IsNullOrWhiteSpace(forecast.Action) || forecast.Features == null || forecast.Features.Length > 64
            || forecast.Features.Any(v => !float.IsFinite(v)) || !float.IsFinite(forecast.PriorGain) || forecast.PriorGain < 0
            || !float.IsFinite(forecast.PriorTicks) || forecast.PriorTicks <= 0 || !float.IsFinite(forecast.MaterialShare) || forecast.MaterialShare < 0
            || forecast.Prediction == null || !float.IsFinite(forecast.Prediction.Gain) || !float.IsFinite(forecast.Prediction.Ticks)
            || forecast.Prediction.Gain < 0 || forecast.Prediction.Ticks <= 0 || forecast.Prediction.Failure is < 0 or > 1 || !float.IsFinite(forecast.Prediction.Failure)
            || !float.IsFinite(forecast.Prediction.GainResidual) || forecast.Prediction.GainResidual < 0
            || !float.IsFinite(forecast.Prediction.TicksResidual) || forecast.Prediction.TicksResidual < 0
            || !float.IsFinite(forecast.Prediction.FailureResidual) || forecast.Prediction.FailureResidual < 0))
            throw new InvalidDataException("invalid saved outcome forecast");
        if (label != null && (!label.Settled || !new[] { "observed", "censored", "deadline_censored" }.Contains(label.Status)
            || label.Gain.HasValue && (!float.IsFinite(label.Gain.Value) || label.Gain < 0 || label.GainBasis != "bound_effect_in_frozen_context")
            || label.Ticks.HasValue && (!float.IsFinite(label.Ticks.Value) || label.Ticks <= 0)
            || label.Failure.HasValue && (!float.IsFinite(label.Failure.Value) || label.Failure is < 0 or > 1)))
            throw new InvalidDataException("invalid saved outcome label");
    }
}
