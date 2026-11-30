using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using WaylithMinds.Minds;
using WaylithMinds.Colony;
using Xunit;

namespace WaylithMinds.Tests;

public class ContractTests
{
    [Fact]
    public void ContractBytesIgnoreLineEndings()
    {
        string lf = Path.Combine(Path.GetTempPath(), "minds-lf-" + Guid.NewGuid().ToString("N") + ".json");
        string crlf = Path.Combine(Path.GetTempPath(), "minds-crlf-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(lf, "{\n  \"a\": 1\n}\n");
            File.WriteAllText(crlf, "{\r\n  \"a\": 1\r\n}\r\n");
            Assert.Equal(ContractFiles.Read(lf), ContractFiles.Read(crlf));
        }
        finally
        {
            File.Delete(lf);
            File.Delete(crlf);
        }
    }

    [Fact]
    public void CapacityCommitmentsCannotReuseSpaceOrCommitCyclicPrerequisites()
    {
        var loads = new[] { new CapacityLoad { Id = 1, Count = 75, StackLimit = 75 }, new CapacityLoad { Id = 2, Count = 75, StackLimit = 75 } };
        var missing = CapacityAllocation.Missing(loads, new() { new() { Id = "slot" } }, (_, _) => true, (_, _) => true);
        Assert.Equal(0, missing[1]);
        Assert.Equal(75, missing[2]);
        missing = CapacityAllocation.Missing(new[] { new CapacityLoad { Id = 1, Count = 30, StackLimit = 75 } },
            new() { new() { Id = "partial", Count = 50, Limit = 75, Representative = 3 } }, (_, _) => true, (_, _) => true);
        Assert.Equal(5, missing[1]);
        var nodes = new List<CapacityNode> { new() { Id = "use", Requires = new() { "build" } }, new() { Id = "build", Requires = new() { "material" } }, new() { Id = "material" } };
        Assert.Equal(new[] { "material", "build", "use" }, PrerequisiteGraph.Order(nodes, 3).Select(n => n.Id));
        nodes[2].Requires.Add("use");
        Assert.Throws<InvalidDataException>(() => PrerequisiteGraph.Order(nodes, 3));
        nodes[2].Requires.Clear();
        Assert.Throws<InvalidDataException>(() => PrerequisiteGraph.Order(nodes, 2));
        nodes[1].Requires[0] = "missing";
        Assert.Throws<InvalidDataException>(() => PrerequisiteGraph.Order(nodes, 3));
    }

    [Fact]
    public void ConcurrentCapacityPlansCannotShareCellsThingsOrMeasuredProducts()
    {
        var live = new[] { new CapacityExecution { Claimed = new() { new[] { 5, 5 } }, Resources = new() { 42 }, Measures = new() { "WoodLog" } } };
        Assert.Equal("cell_claimed", CapacityClaims.Conflict(new[] { new[] { 5, 5 } }, new int[0], new string[0], live));
        Assert.Equal("resource_claimed", CapacityClaims.Conflict(new[] { new[] { 6, 5 } }, new[] { 42 }, new string[0], live));
        Assert.Equal("measure_claimed", CapacityClaims.Conflict(new[] { new[] { 6, 5 } }, new[] { 43 }, new[] { "WoodLog" }, live));
        Assert.Null(CapacityClaims.Conflict(new[] { new[] { 6, 5 } }, new[] { 43 }, new[] { "Cloth" }, live));
    }

    [Fact]
    public void ProductionProposalsNeedABoundBillAndStorageCannotClaimAbsentTargets()
    {
        CapacityContract.Load(TestPaths.ModRoot);
        var production = new CapacityProposal
        {
            Domain = "production", Action = "produce", Gain = 2, Cost = 1,
            Cells = new() { new[] { 1, 1 } },
            Targets = new() { new() { Thing = 0, Def = "MealSimple", Count = 8 } },
            Nodes = new() { new() { Id = "bill", Action = "bill", Product = "CookMealSimple", Target = 42, Count = 8 }, new() { Id = "use", Action = "use", Requires = new() { "bill" } } },
        };
        CapacityPlanner.ValidateProposal(production);
        var billless = new CapacityProposal
        {
            Domain = "production", Action = "produce", Gain = 2, Cost = 1,
            Cells = new() { new[] { 1, 1 } },
            Targets = new() { new() { Thing = 0, Def = "MealSimple", Count = 8 } },
            Nodes = new() { new() { Id = "use", Action = "use" } },
        };
        Assert.Throws<InvalidDataException>(() => CapacityPlanner.ValidateProposal(billless));
        production.Nodes[0].Target = 0;
        Assert.Throws<InvalidDataException>(() => CapacityPlanner.ValidateProposal(production));
        production.Nodes[0].Target = 42;
        production.Nodes[0].Product = null;
        Assert.Throws<InvalidDataException>(() => CapacityPlanner.ValidateProposal(production));
        production.Nodes[0].Product = "CookMealSimple";
        production.Domain = "storage";
        Assert.Throws<InvalidDataException>(() => CapacityPlanner.ValidateProposal(production));
    }

    [Fact]
    public void OutcomePredictorRejectsWrongSchemasAndUsesPriorsForUnsupportedActions()
    {
        ColonyDecisionContract.Load(TestPaths.ModRoot);
        var forecast = OutcomeLearning.Forecast("stock", new(), 0.5f, 1000, 0);
        int count = forecast.Features.Length;
        var weights = new float[count];
        weights[0] = 0.25f;
        var model = new OutcomeModel
        {
            Format = "minds-outcome-predictor-v1", Id = "test-model", ContractHash = ColonyDecisionContract.ContractHash,
            Features = ColonyDecisionContract.Current.Learning.Features.Keys.ToList(),
            Heads = new() { ["gain"] = new() { Weights = weights, Samples = 8, Actions = new() { ["stock"] = 8 },
                Minimum = (float[])forecast.Features.Clone(), Maximum = (float[])forecast.Features.Clone() } },
        };
        string json = JsonSerializer.Serialize(model, ColonyDecisionContract.Json);
        model = OutcomeLearning.Restore(json);
        float shrink = ColonyDecisionContract.Current.Learning.Shrinkage;
        Assert.Equal(0.5f + 0.25f * (8f / (8f + shrink)), OutcomeLearning.Predict(forecast, model).Gain, 4);
        model.Heads["gain"].Actions["stock"] = 3;
        Assert.Equal(0.5f + 0.25f * (3f / (3f + shrink)), OutcomeLearning.Predict(forecast, model).Gain, 4);
        model.Heads["gain"].Actions["stock"] = 8;
        forecast.Action = "native_work";
        Assert.Equal(0.5f, OutcomeLearning.Predict(forecast, model).Gain);
        Assert.Empty(OutcomeLearning.Predict(forecast, model).Learned);
        forecast.Action = "stock";
        forecast.Features[0] = 100;
        Assert.Empty(OutcomeLearning.Predict(forecast, model).Learned);
        model.ContractHash = new string('0', 64);
        Assert.Throws<InvalidDataException>(() => OutcomeLearning.Restore(JsonSerializer.Serialize(model, ColonyDecisionContract.Json)));
        string stale = Path.Combine(Path.GetTempPath(), "minds-stale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(stale, "Minds"));
        try
        {
            File.WriteAllText(Path.Combine(stale, "Minds", "colony_predictor.json"), JsonSerializer.Serialize(model, ColonyDecisionContract.Json));
            OutcomeLearning.Load(stale);
            Assert.Equal("rejected_model", OutcomeLearning.LoadStatus);
            Assert.Null(OutcomeLearning.Model);
        }
        finally
        {
            Directory.Delete(stale, true);
        }
        model.ContractHash = ColonyDecisionContract.ContractHash;
        model.Heads["gain"].Weights = new float[count - 1];
        Assert.Throws<InvalidDataException>(() => OutcomeLearning.Restore(JsonSerializer.Serialize(model, ColonyDecisionContract.Json)));
    }

    [Fact]
    public void ObjectiveRangesPredictDeficitsAndRejectHarmfulTradeoffs()
    {
        ColonyDecisionContract.Load(TestPaths.ModRoot);
        var unknown = new ObjectiveSpec { Id = "unseen_need", Value = "battery", Lower = 0.5f, Scale = 1f, Weight = 1f };
        Assert.Equal(0.1f, ObjectiveModel.State(unknown, new() { ["battery"] = 0.4f }).Deficit, 5);
        var before = new Dictionary<string, float> { ["temperature"] = 45, ["comfortable_min"] = 0, ["comfortable_max"] = 40 };
        var harmful = new Dictionary<string, float>(before) { ["comfortable_min"] = -20, ["comfortable_max"] = 35 };
        Assert.Equal(float.NegativeInfinity, ObjectiveModel.Improvement(before, harmful));
        var helpful = new Dictionary<string, float>(before) { ["comfortable_max"] = 50 };
        Assert.True(ObjectiveModel.Improvement(before, helpful) > 0f);
        ObjectiveSpec thermal = ObjectiveModel.Find(CapabilityPlanner.Thermal);
        before["temperature"] = 35;
        Assert.Equal(0f, ObjectiveModel.State(thermal, before).Deficit);
        Assert.True(ObjectiveModel.State(thermal, before, rate: 0.01f).ProjectedDeficit > 0f);
    }

    [Fact]
    public void ReloadCannotGiveTwoActorsTheSameCapabilityResources()
    {
        ColonyDecisionContract.Load(TestPaths.ModRoot);
        var journal = new DecisionJournal();
        foreach (int actor in new[] { 17, 18 })
        {
            ColonyDecision decision = journal.Begin(actor, 10, new() { ["rest"] = 0.2f },
                new() { new() { Action = "use", Utility = 1f } });
            DecisionAttempt attempt = journal.Plan(decision, "use", 10);
            attempt.Execution = new()
            {
                Goal = CapabilityPlanner.Rest, Phase = "use",
                Proposal = new() { Actor = actor, Action = "use", Product = "TestFurniture", Target = 42 },
                Resources = new() { 42 },
            };
            journal.Advance(attempt, "issued", 10, "native_job");
        }
        Assert.Throws<InvalidDataException>(() => DecisionJournal.Restore(journal.Serialize()));
        DecisionAttempt second = journal.Decisions.Last().Attempts.Single();
        second.Execution.Resources = new() { 43 };
        DecisionJournal restored = DecisionJournal.Restore(journal.Serialize());
        Assert.Equal(42, restored.Decisions.First().Attempts.Single().Execution.Resources.Single());
        Assert.Equal(43, restored.Decisions.Last().Attempts.Single().Execution.Resources.Single());
        journal.Advance(second, "cancelled", 11, "interruption");
        Assert.Throws<InvalidDataException>(() => DecisionJournal.Restore(journal.Serialize()));
        second.Execution.Resources.Clear();
        Assert.Equal("cancelled", DecisionJournal.Restore(journal.Serialize()).Decisions.Last().Attempts.Single().State);
    }

    [Fact]
    public void IssuanceCannotBecomeRewardAndReloadCannotRewardTheSameOutcomeTwice()
    {
        ColonyDecisionContract.Load(TestPaths.ModRoot);
        var journal = new DecisionJournal();
        var observed = new Dictionary<string, float> { ["rest"] = 0.2f };
        ColonyDecision decision = journal.Begin(17, 10, observed,
            new List<DecisionCandidate> { new() { Action = "install", Utility = 1, Threshold = 0 } });
        DecisionAttempt attempt = journal.Plan(decision, "install", 10);
        Assert.True(journal.Advance(attempt, "issued", 10, "blueprint_placed"));
        Assert.False(journal.Consume(attempt));
        Assert.False(journal.Advance(attempt, "succeeded", 11, "job_accepted"));
        journal = DecisionJournal.Restore(journal.Serialize());
        Assert.Equal(decision.Id, journal.Decisions.Single().Id);
        attempt = journal.Decisions.Single().Attempts.Single();
        Assert.Equal("issued", attempt.State);
        Assert.True(journal.Advance(attempt, "running", 12, "construction"));
        Assert.True(journal.Advance(attempt, "succeeded", 15, "observed_use",
            new Dictionary<string, float> { ["rest"] = 0.7f }, "target_built_and_used"));
        Assert.True(journal.Consume(attempt));
        journal = DecisionJournal.Restore(journal.Serialize());
        attempt = journal.Decisions.Single().Attempts.Single();
        Assert.False(journal.Consume(attempt));
        Assert.False(journal.Advance(attempt, "issued", 16, "duplicate"));
        ColonyDecision next = journal.Begin(17, 20, observed, new List<DecisionCandidate>());
        Assert.True(next.Id > attempt.Id);
        Assert.Throws<InvalidDataException>(() => journal.Begin(17, 20,
            new Dictionary<string, float> { ["rest"] = float.NaN }, new List<DecisionCandidate>()));
    }

    [Fact]
    public void MeasuredConcernSettlesOnceAndReloadCannotRelabelOrRecount()
    {
        ColonyDecisionContract.Load(TestPaths.ModRoot);
        var journal = new DecisionJournal();
        ColonyDecision decision = journal.Begin(17, 10, new() { ["rest"] = 0.5f },
            new List<DecisionCandidate> { new() { Action = Concerns.Wood, Utility = 1, Threshold = 0 } });
        DecisionAttempt attempt = journal.Plan(decision, Concerns.Wood, 10);
        Assert.True(journal.Advance(attempt, "issued", 10, "concern_outcome_pending"));
        Assert.True(journal.Measure(attempt, new() { ["wood"] = 10, ["wood_pending"] = 0 }, 10));
        Assert.False(journal.Measure(attempt, new() { ["wood"] = 99, ["wood_pending"] = 0 }, 11));
        journal = DecisionJournal.Restore(journal.Serialize());
        attempt = journal.Decisions.Single().Attempts.Single();
        var after = new Dictionary<string, float> { ["wood"] = 60, ["wood_pending"] = 0 };
        Assert.False(journal.Settle(attempt, ConcernOutcomeLimits.Worsened, 200, "measured_worsened", after));
        Assert.True(journal.Settle(attempt, ConcernOutcomeLimits.Improved, 200, "measured_improved", after, new() { ["rest"] = 0.6f }));
        Assert.Equal("succeeded", attempt.State);
        journal = DecisionJournal.Restore(journal.Serialize());
        attempt = journal.Decisions.Single().Attempts.Single();
        Assert.False(journal.Settle(attempt, ConcernOutcomeLimits.Improved, 300, "measured_improved", after, new() { ["rest"] = 0.6f }));
        Assert.False(journal.Settle(attempt, ConcernOutcomeLimits.Interrupted, 300, "actor_unavailable"));
        Assert.Equal(1, journal.Outcomes[Concerns.Wood][ConcernOutcomeLimits.Improved]);
        attempt.Measure.Label = ConcernOutcomeLimits.Unchanged;
        Assert.Throws<InvalidDataException>(() => DecisionJournal.Restore(journal.Serialize()));
    }

    [Theory]
    [InlineData(1789.36f, 863.8801f, -925.4796f)]
    [InlineData(4487.876f, 9548.049f, 5060.172f)]
    [InlineData(1387.011f, 1022.872f, -364.1383f)]
    public void InGameLargeDeficitDeltasReload(float before, float after, float saved)
    {
        ColonyDecisionContract.Load(TestPaths.ModRoot);
        var journal = new DecisionJournal();
        ColonyDecision decision = journal.Begin(17, 10, new() { ["rest"] = 0.5f },
            new List<DecisionCandidate> { new() { Action = Concerns.Protect, Utility = 1, Threshold = 0 } });
        DecisionAttempt attempt = journal.Plan(decision, Concerns.Protect, 10);
        Assert.True(journal.Advance(attempt, "issued", 10, "concern_outcome_pending"));
        Assert.True(journal.Measure(attempt, new() { ["shelter_loss"] = before }, 10));
        string label = journal.Label(attempt, new() { ["shelter_loss"] = after }, 30054);
        Assert.True(journal.Settle(attempt, label, 30054, "measured_" + label, new() { ["shelter_loss"] = after }, new() { ["rest"] = 0.6f }));
        attempt.Measure.DeficitDelta = saved;
        DecisionJournal.Restore(journal.Serialize());
        attempt.Measure.DeficitDelta = saved + Math.Abs(saved) * 1e-4f;
        Assert.Throws<InvalidDataException>(() => DecisionJournal.Restore(journal.Serialize()));
    }

    [Fact]
    public void ContractParses()
    {
        PostureContract.Load(TestPaths.ModRoot);
        using JsonDocument doc = JsonDocument.Parse(ContractJson());
        Assert.True(PostureContract.Loaded);
        Assert.Equal(doc.RootElement.GetProperty("observation").GetArrayLength(), PostureContract.ObsDim);
        Assert.Equal(doc.RootElement.GetProperty("actions").GetArrayLength(), PostureContract.ActionCount);
        Assert.Equal(PostureContract.ObsDim, PostureContract.ObsNames.Distinct().Count());
        Assert.Equal(PostureContract.ActionCount, PostureContract.ActionNames.Distinct().Count());
        foreach (string action in PostureContract.ActionNames)
        {
            Assert.Equal(action, PostureContract.ActionNames[PostureContract.Action(action)]);
        }
        foreach (string observation in PostureContract.ObsNames)
        {
            Assert.Equal(observation, PostureContract.ObsNames[PostureContract.Obs(observation)]);
        }
    }

    [Fact]
    public void ObservationIndicesAndActionIdsAreContiguous()
    {
        using JsonDocument doc = JsonDocument.Parse(ContractJson());
        AssertContiguous(doc.RootElement.GetProperty("observation"), "i");
        AssertContiguous(doc.RootElement.GetProperty("actions"), "id");
    }

    [Fact]
    public void TemperamentTablesNameOnlyContractAxes()
    {
        using JsonDocument doc = JsonDocument.Parse(ContractJson());
        string[] axes = doc.RootElement.GetProperty("temperament_axes").EnumerateArray().Select(a => a.GetString()).ToArray();
        int seen = 0;
        foreach (string table in Tables)
        {
            foreach (JsonProperty entry in doc.RootElement.GetProperty(table).EnumerateObject())
            {
                if (entry.Name == "def")
                {
                    continue;
                }
                foreach (JsonProperty axis in entry.Value.EnumerateObject())
                {
                    if (axis.Name == "def")
                    {
                        continue;
                    }
                    Assert.True(axes.Contains(axis.Name), $"{table}.{entry.Name} names axis {axis.Name}, which temperament_axes does not hold");
                    seen++;
                }
            }
        }
        Assert.True(seen > 0);
    }

    [Fact]
    public void ATableAxisNameOutsideTheContractIsRefused()
    {
        PostureContract.Load(TestPaths.ModRoot);
        string root = TestPaths.CopyMinds();
        try
        {
            string path = Path.Combine(root, "Minds", "posture_contract.json");
            string json = File.ReadAllText(path);
            string typo = json.Replace("\"aggression\": 0.8", "\"aggresion\": 0.8");
            Assert.NotEqual(json, typo);
            File.WriteAllText(path, typo);
            InvalidDataException error = Assert.Throws<InvalidDataException>(() => PostureContract.Load(root));
            Assert.Contains("unknown temperament axis aggresion", error.Message);
        }
        finally
        {
            Directory.Delete(root, true);
            PostureContract.Load(TestPaths.ModRoot);
        }
    }

    [Fact]
    public void EveryContractOpHasADispatchLine()
    {
        using JsonDocument doc = JsonDocument.Parse(ContractJson());
        HashSet<string> dispatched = Dispatched("GymOps.cs", "return op switch").Concat(Dispatched("GymServer.cs", "result = call.Op switch")).ToHashSet();
        var ops = doc.RootElement.GetProperty("gym").GetProperty("ops").EnumerateObject().Select(op => op.Name).ToList();
        Assert.NotEmpty(ops);
        foreach (string op in ops)
        {
            Assert.True(dispatched.Contains(op), $"gym op {op} has a contract entry but no dispatch line");
        }
    }

    [Fact]
    public void EveryDispatchLineHasAContractEntry()
    {
        using JsonDocument doc = JsonDocument.Parse(ContractJson());
        HashSet<string> ops = doc.RootElement.GetProperty("gym").GetProperty("ops").EnumerateObject().Select(op => op.Name).ToHashSet();
        List<string> dispatched = Dispatched("GymOps.cs", "return op switch").ToList();
        Assert.NotEmpty(dispatched);
        foreach (string op in dispatched)
        {
            Assert.True(ops.Contains(op), $"GymOps dispatches {op}, which the contract does not document");
        }
    }

    private static readonly string[] Tables =
    {
        "temperament_traits", "temperament_traits_per_degree", "temperament_stat_offsets", "temperament_skill_gains",
        "temperament_genes", "temperament_precepts", "temperament_mood", "temperament_role_bias",
    };

    private static string ContractJson()
    {
        return File.ReadAllText(Path.Combine(TestPaths.ModRoot, "Minds", "posture_contract.json"));
    }

    private static readonly Regex Dispatch = new("\"([a-z_]+)\"\\s*=>", RegexOptions.CultureInvariant);

    private static IEnumerable<string> Dispatched(string file, string from)
    {
        string source = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "Source", "Gym", file));
        int start = source.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{file} has no '{from}'");
        int end = source.IndexOf("};", start, StringComparison.Ordinal);
        Assert.True(end > start, $"{file} has no end of the '{from}' block");
        return Dispatch.Matches(source.Substring(start, end - start)).Select(match => match.Groups[1].Value).ToList();
    }

    private static void AssertContiguous(JsonElement entries, string key)
    {
        int[] ids = entries.EnumerateArray().Select(e => e.GetProperty(key).GetInt32()).OrderBy(i => i).ToArray();
        Assert.Equal(Enumerable.Range(0, ids.Length), ids);
    }
}
