using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WaylithMinds.Colony;

internal sealed class ColonyDecisionContract
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };
    private static ColonyDecisionContract current;
    internal static string PolicyHash { get; private set; }
    internal static string Definition { get; private set; }
    public string Format { get; set; }
    public string Policy { get; set; }
    public string EvaluationFormat { get; set; }
    public int MaxDecisions { get; set; }
    public int MaxCandidates { get; set; }
    public int AttemptTimeoutTicks { get; set; }
    public List<string> Metrics { get; set; }
    public DiscoveryLimits Discovery { get; set; }
    public ExecutionLimits Execution { get; set; }
    public List<ObservationBinding> Observations { get; set; }
    public List<ObjectiveSpec> Objectives { get; set; }
    public List<EffectMapping> EffectMappings { get; set; }
    public WorkOpportunityLimits WorkOpportunities { get; set; }
    public LearningLimits Learning { get; set; }
    public ConcernOutcomeLimits ConcernOutcomes { get; set; }
    internal static string ContractHash { get; private set; }
    public Dictionary<string, List<string>> Transitions { get; set; }
    internal static bool Ready => current != null;
    internal static ColonyDecisionContract Current => current ?? throw new InvalidOperationException("colony decision contract not loaded");

    internal static void Load(string modRoot)
    {
        current = null;
        string path = Path.Combine(modRoot, "Minds", "colony_contract.json");
        string definition = File.ReadAllText(path);
        var loaded = JsonSerializer.Deserialize<ColonyDecisionContract>(definition, Json);
        if (loaded?.Format != "minds-colony-decisions-v1" || string.IsNullOrWhiteSpace(loaded.Policy) || string.IsNullOrWhiteSpace(loaded.EvaluationFormat)
            || loaded.MaxDecisions <= 0 || loaded.MaxCandidates <= 0 || loaded.AttemptTimeoutTicks <= 0
            || loaded.Discovery == null || !loaded.Discovery.Valid || loaded.Execution == null || !loaded.Execution.Valid
            || !ObjectiveModel.Valid(loaded) || loaded.WorkOpportunities?.Valid != true || loaded.Learning?.Valid != true
            || loaded.Transitions == null || loaded.ConcernOutcomes?.Valid(loaded.AttemptTimeoutTicks, loaded.Transitions) != true
            || loaded.Metrics == null || loaded.Metrics.Count == 0 || loaded.Metrics.Any(string.IsNullOrWhiteSpace)
            || loaded.Metrics.Distinct().Count() != loaded.Metrics.Count || loaded.Transitions == null
            || !loaded.Transitions.ContainsKey("planned") || !loaded.Transitions.ContainsKey("succeeded")
            || loaded.Transitions.Any(pair => pair.Value == null || pair.Value.Any(state => !loaded.Transitions.ContainsKey(state)))
            || loaded.Transitions["succeeded"].Count != 0
            || new[] { "planned", "issued", "running", "blocked", "failed", "cancelled", "expired" }.Any(s => !loaded.Transitions.ContainsKey(s))
            || new[] { "blocked", "failed", "cancelled", "expired" }.Any(s => loaded.Transitions[s].Count != 0)
            || loaded.Transitions.Any(pair => pair.Value.Distinct().Count() != pair.Value.Count))
        {
            throw new InvalidDataException($"invalid colony decision contract: {path}");
        }
        PolicyHash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join(":",
            new[] { path, Path.Combine(modRoot, "Minds", "planner_weights.json"), typeof(DecisionJournal).Assembly.Location }
                .Select(file => Convert.ToHexString(SHA256.HashData(file.EndsWith(".json") ? ContractFiles.Read(file) : File.ReadAllBytes(file))))))));
        current = loaded;
        Definition = definition;
        ContractHash = Convert.ToHexString(SHA256.HashData(ContractFiles.Read(path)));
    }

    internal bool Terminal(string state) => Transitions.TryGetValue(state, out List<string> next) && next.Count == 0;

    internal void ValidateMetrics(Dictionary<string, float> values)
    {
        if (values == null || values.Any(pair => !Metrics.Contains(pair.Key) || !float.IsFinite(pair.Value)))
        {
            throw new InvalidDataException("colony observation has unknown or non-finite metrics");
        }
    }
}

internal sealed class InputBinding
{
    public string Input { get; set; }
    public int Sign { get; set; }
    public float Unit { get; set; }
    public float DriftPerDay { get; set; }
}

internal sealed class ConcernBinding
{
    public int HorizonTicks { get; set; }
    public List<string> Work { get; set; }
    public List<InputBinding> Inputs { get; set; }
    [JsonIgnore]
    internal IEnumerable<string> Names => Inputs.Select(i => i.Input).Distinct();
}

internal sealed class ConcernOutcomeLimits
{
    internal const string Improved = "improved";
    internal const string Unchanged = "unchanged";
    internal const string Worsened = "worsened";
    internal const string Interrupted = "interrupted";
    internal const string Blocked = "blocked";
    internal const string Failed = "failed";
    private static readonly string[] Known = { Improved, Unchanged, Worsened, Interrupted, Blocked, Failed };
    public float ChangeUnits { get; set; }
    public int BackoffAfter { get; set; }
    public float UrgentBackoffHours { get; set; }
    public Dictionary<string, string> Labels { get; set; }
    public Dictionary<string, ConcernBinding> Bindings { get; set; }

    internal bool Valid(int timeout, Dictionary<string, List<string>> transitions) => float.IsFinite(ChangeUnits) && ChangeUnits > 0 && BackoffAfter > 0
        && float.IsFinite(UrgentBackoffHours) && UrgentBackoffHours > 0
        && Labels != null && Labels.Keys.ToHashSet().SetEquals(Known)
        && Labels.Values.All(state => state != null && transitions.TryGetValue(state, out List<string> next) && next.Count == 0 && state != "expired")
        && Labels[Improved] == "succeeded" && Labels.Where(p => p.Key != Improved).All(p => p.Value != "succeeded")
        && Bindings != null && Bindings.Keys.ToHashSet().SetEquals(Concerns.Kinds.Append(Concerns.Rest).Append(Concerns.Burial))
        && Bindings.Values.All(b => b != null && b.HorizonTicks > 0 && b.HorizonTicks <= timeout
            && b.Work != null && b.Work.All(w => !string.IsNullOrWhiteSpace(w)) && b.Inputs?.Count > 0
            && b.Inputs.All(i => i != null && ConcernBindings.Field(i.Input) != null && i.Sign is 1 or -1
                && float.IsFinite(i.Unit) && i.Unit > 0 && float.IsFinite(i.DriftPerDay)));

    internal static float Deficit(ConcernBinding binding, Dictionary<string, float> values, int elapsed) =>
        binding.Inputs.Sum(i => -i.Sign * (values[i.Input] - i.DriftPerDay * elapsed / (float)RimWorld.GenDate.TicksPerDay) / i.Unit);

    internal string Classify(float delta) => delta <= -ChangeUnits ? Improved : delta >= ChangeUnits ? Worsened : Unchanged;

    internal string StateOf(string label) => label is Improved or Unchanged or Worsened or Interrupted ? Labels[label] : null;
}

internal sealed class ConcernMeasure
{
    public int Horizon { get; set; }
    public Dictionary<string, float> Before { get; set; }
    public float DeficitBefore { get; set; }
    public float Effort { get; set; }
    public bool ThreatSeen { get; set; }
    public string Label { get; set; }
    public Dictionary<string, float> After { get; set; }
    public float? DeficitAfter { get; set; }
    public float? DeficitDelta { get; set; }
    public int? Ticks { get; set; }
}

internal sealed class DecisionCandidate
{
    public string Action { get; set; }
    public int Authority { get; set; }
    public float Utility { get; set; }
    public float Threshold { get; set; }
    public string Reason { get; set; }
    public string Blocker { get; set; }
    public string Feasibility { get; set; } = "unchecked";
    public Dictionary<string, float> PredictedEffects { get; set; }
    public CapabilityProposal Capability { get; set; }
    public CapacityProposal Capacity { get; set; }
    public OutcomeForecast Forecast { get; set; }
    public float ChoiceProbability { get; set; }
    public float ShadowUtility { get; set; }
}

internal sealed class DecisionAttempt
{
    [JsonRequired]
    public long Id { get; set; }
    public string Action { get; set; }
    public int Tick { get; set; }
    public int UpdatedTick { get; set; }
    public int Deadline { get; set; }
    [JsonRequired]
    public string State { get; set; } = "planned";
    public string Reason { get; set; }
    public Dictionary<string, float> Observed { get; set; }
    public string Evidence { get; set; }
    [JsonRequired]
    public bool Consumed { get; set; }
    public float SelectionProbability { get; set; } = 1f;
    public CapabilityExecution Execution { get; set; }
    public CapacityExecution Capacity { get; set; }
    public OutcomeLabel Outcome { get; set; }
    public ConcernMeasure Measure { get; set; }
}

internal sealed class ColonyDecision
{
    [JsonRequired]
    public long Id { get; set; }
    [JsonRequired]
    public int Actor { get; set; }
    [JsonRequired]
    public int Tick { get; set; }
    public string Policy { get; set; }
    public string PolicyHash { get; set; }
    public string Scope { get; set; } = "legacy_concern";
    public Dictionary<string, float> Observed { get; set; }
    public List<DecisionCandidate> Candidates { get; set; } = new();
    public List<DecisionAttempt> Attempts { get; set; } = new();
}

internal sealed class DecisionJournal
{
    [JsonRequired]
    public string Format { get; set; } = ColonyDecisionContract.Current.Format;
    [JsonRequired]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [JsonRequired]
    public long NextId { get; set; } = 1;
    [JsonRequired]
    public long Dropped { get; set; }
    [JsonRequired]
    public List<ColonyDecision> Decisions { get; set; } = new();
    [JsonRequired]
    public Dictionary<string, Dictionary<string, int>> Outcomes { get; set; } = new();

    internal ColonyDecision Begin(int actor, int tick, Dictionary<string, float> observed, List<DecisionCandidate> candidates)
    {
        ColonyDecisionContract contract = ColonyDecisionContract.Current;
        contract.ValidateMetrics(observed);
        if (actor < 0 || tick < 0 || candidates == null || candidates.Count > contract.MaxCandidates
            || candidates.Any(c => c == null) || candidates.Select(c => c.Action).Distinct().Count() != candidates.Count)
        {
            throw new InvalidDataException("invalid colony decision candidates");
        }
        foreach (DecisionCandidate candidate in candidates)
        {
            ValidateCandidate(candidate);
        }
        while (Decisions.Count >= contract.MaxDecisions)
        {
            int removable = Decisions.FindIndex(d => d.Attempts.Count == 0);
            if (removable < 0) removable = Decisions.FindIndex(d => d.Attempts.All(a => contract.Terminal(a.State)));
            if (removable < 0)
            {
                removable = Decisions.FindIndex(d => d.Attempts.All(a => contract.Terminal(a.State) || a.Execution == null && a.Capacity == null));
                if (removable >= 0)
                    foreach (DecisionAttempt live in Decisions[removable].Attempts.Where(a => !contract.Terminal(a.State)))
                        Interrupt(live, Math.Max(tick, live.UpdatedTick), "journal_full");
            }
            if (removable < 0)
            {
                Dropped++;
                return null;
            }
            Decisions.RemoveAt(removable);
        }
        var decision = new ColonyDecision
        {
            Id = Allocate(), Actor = actor, Tick = tick, Policy = contract.Policy, PolicyHash = ColonyDecisionContract.PolicyHash,
            Observed = new(observed), Candidates = candidates,
        };
        Decisions.Add(decision);
        return decision;
    }

    internal DecisionAttempt Plan(ColonyDecision decision, string action, int now)
    {
        if (decision == null)
        {
            return null;
        }
        DecisionCandidate candidate = decision.Candidates.SingleOrDefault(c => c.Action == action);
        if (!Decisions.Contains(decision) || now < decision.Tick || candidate == null
            || decision.Attempts.Any(a => a.Action == action))
        {
            throw new InvalidOperationException("candidate cannot be attempted");
        }
        var attempt = new DecisionAttempt
        {
            Id = Allocate(), Action = action, Tick = now, UpdatedTick = now,
            Deadline = checked(now + ColonyDecisionContract.Current.AttemptTimeoutTicks),
        };
        decision.Attempts.Add(attempt);
        return attempt;
    }

    internal bool Advance(DecisionAttempt attempt, string state, int now, string reason,
        Dictionary<string, float> observed = null, string evidence = null)
    {
        ColonyDecisionContract contract = ColonyDecisionContract.Current;
        if (attempt == null || !Decisions.Any(d => d.Attempts.Contains(attempt)) || now < attempt.UpdatedTick
            || !contract.Transitions.TryGetValue(attempt.State, out List<string> next) || !next.Contains(state))
        {
            return false;
        }
        if (state == "succeeded" && (observed == null || observed.Count == 0 || string.IsNullOrWhiteSpace(evidence)))
        {
            return false;
        }
        if (observed != null)
        {
            contract.ValidateMetrics(observed);
        }
        attempt.State = state;
        attempt.UpdatedTick = now;
        attempt.Reason = reason;
        attempt.Observed = observed == null ? null : new(observed);
        attempt.Evidence = evidence;
        return true;
    }

    internal bool Consume(DecisionAttempt attempt)
    {
        if (attempt == null || !Decisions.Any(d => d.Attempts.Contains(attempt)) || attempt.State != "succeeded" || attempt.Consumed)
        {
            return false;
        }
        attempt.Consumed = true;
        return true;
    }

    internal bool Measure(DecisionAttempt attempt, Dictionary<string, float> before, int now)
    {
        ConcernOutcomeLimits limits = ColonyDecisionContract.Current.ConcernOutcomes;
        ColonyDecision decision = Decisions.FirstOrDefault(d => d.Attempts.Contains(attempt));
        if (decision?.Scope != "legacy_concern" || attempt.State != "issued" || attempt.Measure != null
            || !limits.Bindings.TryGetValue(attempt.Action, out ConcernBinding binding) || !Valid(binding, before))
        {
            return false;
        }
        attempt.Measure = new ConcernMeasure
        {
            Horizon = Math.Min(attempt.Deadline, checked(now + binding.HorizonTicks)),
            Before = new(before),
            DeficitBefore = ConcernOutcomeLimits.Deficit(binding, before, 0),
        };
        return true;
    }

    internal bool Settle(DecisionAttempt attempt, string label, int now, string reason, Dictionary<string, float> after = null,
        Dictionary<string, float> observed = null)
    {
        ConcernOutcomeLimits limits = ColonyDecisionContract.Current.ConcernOutcomes;
        ConcernMeasure measure = attempt?.Measure;
        string state = limits.StateOf(label);
        if (measure == null || measure.Label != null || state == null || !limits.Bindings.TryGetValue(attempt.Action, out ConcernBinding binding)
            || (label != ConcernOutcomeLimits.Interrupted && !Valid(binding, after)))
        {
            return false;
        }
        float? deficit = label == ConcernOutcomeLimits.Interrupted ? null : ConcernOutcomeLimits.Deficit(binding, after, now - attempt.Tick);
        float? delta = deficit.HasValue ? Delta(deficit.Value, measure.DeficitBefore) : null;
        if (delta.HasValue && label != limits.Classify(delta.Value))
        {
            return false;
        }
        if (!Advance(attempt, state, now, reason, observed, state == "succeeded" ? "measured_" + label : null))
        {
            return false;
        }
        measure.Label = label;
        measure.After = after == null ? null : new(after);
        measure.DeficitAfter = deficit;
        measure.DeficitDelta = delta;
        measure.Ticks = Math.Max(1, now - attempt.Tick);
        Tally(attempt.Action, label);
        return true;
    }

    internal static float Delta(float after, float before) => (float)((double)after - before);

    internal static bool Matches(float delta, float after, float before) =>
        Math.Abs((double)delta - Delta(after, before)) <= 1e-6 * Math.Max(1.0, Math.Max(Math.Abs(after), Math.Abs(before)));

    internal string Label(DecisionAttempt attempt, Dictionary<string, float> after, int now)
    {
        ConcernOutcomeLimits limits = ColonyDecisionContract.Current.ConcernOutcomes;
        return attempt?.Measure == null || !limits.Bindings.TryGetValue(attempt.Action, out ConcernBinding binding) || !Valid(binding, after) ? null
            : limits.Classify(Delta(ConcernOutcomeLimits.Deficit(binding, after, now - attempt.Tick), attempt.Measure.DeficitBefore));
    }

    internal bool Interrupt(DecisionAttempt attempt, int now, string reason) => attempt.Measure != null
        ? Settle(attempt, ConcernOutcomeLimits.Interrupted, now, reason)
        : Advance(attempt, "cancelled", now, reason);

    internal List<ColonyDecision> Supersede(ColonyDecision decision, DecisionAttempt current, int now)
    {
        ColonyDecisionContract contract = ColonyDecisionContract.Current;
        var changed = new List<ColonyDecision>();
        foreach (ColonyDecision other in Decisions.Where(d => d.Actor == decision.Actor && d.Scope == decision.Scope))
        {
            List<DecisionAttempt> older = other.Attempts.Where(a => a != current && a.Action == current.Action
                && a.Execution == null && a.Capacity == null && !contract.Terminal(a.State)).ToList();
            if (older.Count(a => Interrupt(a, now, "superseded")) > 0) changed.Add(other);
        }
        return changed;
    }

    internal void Tally(string kind, string label)
    {
        if (label == null || !ColonyDecisionContract.Current.ConcernOutcomes.Labels.ContainsKey(label)) throw new ArgumentException("unknown outcome label");
        if (!Outcomes.TryGetValue(kind, out Dictionary<string, int> counts)) Outcomes[kind] = counts = new();
        counts[label] = checked(counts.GetValueOrDefault(label) + 1);
    }

    private static bool Valid(ConcernBinding binding, Dictionary<string, float> values) =>
        values != null && values.Keys.ToHashSet().SetEquals(binding.Names) && values.Values.All(float.IsFinite);

    internal string Serialize() => JsonSerializer.Serialize(this, ColonyDecisionContract.Json);

    internal static DecisionJournal Restore(string json)
    {
        DecisionJournal journal = JsonSerializer.Deserialize<DecisionJournal>(json, ColonyDecisionContract.Json)
            ?? throw new InvalidDataException("empty colony decision journal");
        ColonyDecisionContract contract = ColonyDecisionContract.Current;
        if (journal.Format != contract.Format || !Guid.TryParseExact(journal.Id, "N", out _) || journal.Dropped < 0
            || journal.Decisions == null || journal.Decisions.Count > contract.MaxDecisions)
        {
            throw new InvalidDataException("invalid colony decision journal");
        }
        var ids = new HashSet<long>();
        foreach (ColonyDecision decision in journal.Decisions)
        {
            if (decision == null || decision.Id <= 0 || !ids.Add(decision.Id) || decision.Actor < 0 || decision.Tick < 0
                || string.IsNullOrWhiteSpace(decision.Policy) || decision.PolicyHash?.Length != 64 || decision.Candidates == null || decision.Attempts == null
                || decision.Candidates.Count > contract.MaxCandidates || decision.Attempts.Count > decision.Candidates.Count
                || decision.Candidates.Any(c => c == null) || decision.Candidates.Select(c => c.Action).Distinct().Count() != decision.Candidates.Count)
            {
                throw new InvalidDataException("invalid saved colony decision");
            }
            contract.ValidateMetrics(decision.Observed);
            foreach (DecisionCandidate candidate in decision.Candidates)
            {
                ValidateCandidate(candidate);
            }
            var actions = new HashSet<string>();
            foreach (DecisionAttempt attempt in decision.Attempts)
            {
                if (attempt == null || attempt.Id <= decision.Id || !ids.Add(attempt.Id) || !actions.Add(attempt.Action)
                    || !decision.Candidates.Any(c => c.Action == attempt.Action)
                    || attempt.Tick < decision.Tick || attempt.UpdatedTick < attempt.Tick || attempt.Deadline <= attempt.Tick
                    || attempt.State == null || !contract.Transitions.ContainsKey(attempt.State)
                    || !float.IsFinite(attempt.SelectionProbability) || attempt.SelectionProbability <= 0 || attempt.SelectionProbability > 1
                    || (attempt.Consumed && attempt.State != "succeeded")
                    || (attempt.State == "succeeded" && (attempt.Observed == null || attempt.Observed.Count == 0 || string.IsNullOrWhiteSpace(attempt.Evidence))))
                {
                    throw new InvalidDataException("invalid saved colony attempt");
                }
                if (attempt.Observed != null)
                {
                    contract.ValidateMetrics(attempt.Observed);
                }
                OutcomeLearning.Validate(null, attempt.Outcome);
                ValidateMeasure(decision, attempt);
                if (attempt.Outcome != null && !contract.Terminal(attempt.State)) throw new InvalidDataException("active attempt has an outcome label");
                DecisionCandidate chosen = decision.Candidates.Single(c => c.Action == attempt.Action);
                if (chosen.Forecast != null && (Math.Abs(chosen.ChoiceProbability - attempt.SelectionProbability) > 0.00001f
                    || Math.Abs(decision.Candidates.Sum(c => c.ChoiceProbability) - 1f) > 0.00001f))
                    throw new InvalidDataException("invalid saved selection distribution");
            }
        }
        ConcernOutcomeLimits limits = contract.ConcernOutcomes;
        if (journal.Outcomes == null || journal.Outcomes.Any(pair => !limits.Bindings.ContainsKey(pair.Key) || pair.Value == null
            || pair.Value.Any(count => !limits.Labels.ContainsKey(count.Key) || count.Value <= 0)))
        {
            throw new InvalidDataException("invalid saved concern outcome tally");
        }
        if (journal.NextId <= ids.DefaultIfEmpty(0).Max())
        {
            throw new InvalidDataException("colony journal would reuse an id");
        }
        var resources = new HashSet<int>();
        var actors = new HashSet<int>();
        int capacityActive = 0;
        var capacityByDomain = new Dictionary<string, int>();
        CapacityContract capacityLimits = CapacityContract.Current;
        foreach (ColonyDecision decision in journal.Decisions)
        {
            foreach (DecisionAttempt attempt in decision.Attempts.Where(a => a.Capacity != null))
            {
                if (!contract.Terminal(attempt.State))
                {
                    string domain = attempt.Capacity.Proposal?.Domain ?? "";
                    capacityByDomain[domain] = capacityByDomain.GetValueOrDefault(domain) + 1;
                    if (++capacityActive > capacityLimits.MaxPlans || capacityByDomain[domain] > capacityLimits.PlansFor(domain))
                        throw new InvalidDataException("more active capacity plans than the capacity contract allows");
                }
                CapacityPlanner.ValidateExecution(attempt.Capacity, contract.Terminal(attempt.State));
                CapacityProposal selected = decision.Candidates.Single(c => c.Action == attempt.Action).Capacity;
                if (selected == null || JsonSerializer.Serialize(selected, ColonyDecisionContract.Json) != JsonSerializer.Serialize(attempt.Capacity.Proposal, ColonyDecisionContract.Json))
                    throw new InvalidDataException("capacity execution changed its chosen binding");
                if (attempt.Execution != null || !contract.Terminal(attempt.State) && attempt.Capacity.Resources.Any(id => !resources.Add(id)))
                    throw new InvalidDataException("overlapping capacity commitments");
            }
            foreach (DecisionAttempt attempt in decision.Attempts.Where(a => a.Execution != null))
            {
                CapabilityExecution run = attempt.Execution;
                if (string.IsNullOrWhiteSpace(run.Goal) || run.Proposal?.Actor != decision.Actor
                    || string.IsNullOrWhiteSpace(run.Proposal.Product) || run.Proposal.Ingredients == null
                    || run.Resources == null || run.Resources.Any(id => id <= 0) || run.Resources.Distinct().Count() != run.Resources.Count
                    || !new[] { "stock", "use", "recipe", "install", "consume", "remove_apparel", "relocate", MoodCauses.SatisfyNeed }.Contains(run.Phase)
                    || !float.IsFinite(run.Baseline) || !float.IsFinite(run.RestAtUse)
                    || run.Dispatches < 0 || run.Dispatches > contract.Execution.MaxDispatches
                    || (run.ProducedTick.HasValue && (run.ProducedTick < attempt.Tick || run.Product == null))
                    || (run.UsedTick.HasValue && run.UsedTick < attempt.Tick))
                    throw new InvalidDataException("invalid saved capability execution");
                if (run.BaselineObservation != null) contract.ValidateMetrics(run.BaselineObservation);
                if (contract.Terminal(attempt.State))
                {
                    if (run.Resources.Count != 0) throw new InvalidDataException("terminal capability retains claims");
                }
                else if (!actors.Add(decision.Actor) || run.Resources.Any(id => !resources.Add(id)))
                    throw new InvalidDataException("overlapping saved capability commitments");
            }
        }
        return journal;
    }

    private static void ValidateMeasure(ColonyDecision decision, DecisionAttempt attempt)
    {
        ColonyDecisionContract contract = ColonyDecisionContract.Current;
        ConcernMeasure measure = attempt.Measure;
        bool legacy = decision.Scope == "legacy_concern" && attempt.Execution == null && attempt.Capacity == null;
        if (measure == null)
        {
            return;
        }
        bool terminal = contract.Terminal(attempt.State);
        if (!legacy || !contract.ConcernOutcomes.Bindings.TryGetValue(attempt.Action, out ConcernBinding binding) || !Valid(binding, measure.Before)
            || measure.Horizon <= attempt.Tick || measure.Horizon > attempt.Deadline || !float.IsFinite(measure.DeficitBefore)
            || !float.IsFinite(measure.Effort) || measure.Effort < 0 || terminal != (measure.Label != null)
            || (!terminal && (measure.After != null || measure.DeficitAfter != null || measure.DeficitDelta != null || measure.Ticks != null))
            || (terminal && (contract.ConcernOutcomes.StateOf(measure.Label) != attempt.State || measure.Ticks is not > 0
                || (measure.Label == ConcernOutcomeLimits.Interrupted
                    ? measure.After != null || measure.DeficitAfter != null || measure.DeficitDelta != null
                    : !Valid(binding, measure.After) || measure.DeficitAfter is not float after || !float.IsFinite(after)
                        || measure.DeficitDelta is not float delta || !float.IsFinite(delta) || !Matches(delta, after, measure.DeficitBefore)
                        || contract.ConcernOutcomes.Classify(delta) != measure.Label))))
        {
            throw new InvalidDataException($"invalid saved concern measurement: attempt {attempt.Id} {attempt.Action} {attempt.State} tick {attempt.Tick} "
                + $"deadline {attempt.Deadline} measure {JsonSerializer.Serialize(measure, ColonyDecisionContract.Json)}");
        }
    }

    private static void ValidateCandidate(DecisionCandidate candidate)
    {
        if (candidate == null || string.IsNullOrWhiteSpace(candidate.Action) || !float.IsFinite(candidate.Utility)
            || !float.IsFinite(candidate.Threshold))
        {
            throw new InvalidDataException("invalid colony decision candidate");
        }
        if (candidate.PredictedEffects != null)
        {
            ColonyDecisionContract.Current.ValidateMetrics(candidate.PredictedEffects);
        }
        OutcomeLearning.Validate(candidate.Forecast);
        if (candidate.Capacity != null) CapacityPlanner.ValidateProposal(candidate.Capacity);
        if (!float.IsFinite(candidate.ChoiceProbability) || candidate.ChoiceProbability is < 0 or > 1 || !float.IsFinite(candidate.ShadowUtility))
            throw new InvalidDataException("invalid candidate propensity");
    }

    private long Allocate()
    {
        long id = NextId;
        NextId = checked(NextId + 1);
        return id;
    }
}
