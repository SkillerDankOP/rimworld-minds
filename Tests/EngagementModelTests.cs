using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using WaylithMinds.Colony;
using Xunit;

namespace WaylithMinds.Tests;

public class EngagementModelTests
{
    [Fact]
    public void ShippedModelLoadsInShadowAndReproducesItsSelfTest()
    {
        Engagement.Load(TestPaths.ModRoot);
        Assert.Equal("loaded", Engagement.LoadStatus);
        EngagementModelFile model = Engagement.Model;
        Assert.NotNull(model);
        Assert.Equal(Engagement.ContractHash, model.ContractHash);
        var got = Engagement.Probabilities(model, model.SelfTest.Features);
        foreach (string action in Engagement.Contract.Actions)
            foreach (string head in Engagement.Contract.Heads)
                Assert.Equal(model.SelfTest.Probabilities[action][head], got[action][head], 6);
        Assert.Equal(model.Promoted ? Engagement.Decide : Engagement.Shadow, Engagement.Mode);
    }

    [Theory]
    [InlineData("self_test")]
    [InlineData("contract_hash")]
    [InlineData("weights")]
    [InlineData("contract")]
    public void StaleOrMismatchedModelFallsBackToTheMarginsAndNeverDecides(string damage)
    {
        string root = TestPaths.CopyMinds();
        try
        {
            string path = Path.Combine(root, "Minds", "engagement_model.json");
            JsonNode doc = JsonNode.Parse(File.ReadAllText(path));
            double[] probe = doc["self_test"]["features"].AsArray().Select(v => v.GetValue<double>()).ToArray();
            switch (damage)
            {
                case "self_test":
                    doc["self_test"]["probabilities"]["engage"]["downed"] = doc["self_test"]["probabilities"]["engage"]["downed"].GetValue<double>() + 0.01;
                    break;
                case "contract_hash":
                    doc["contract_hash"] = new string('0', 64);
                    break;
                case "weights":
                    doc["actions"]["retreat"]["heads"]["success"]["bias"] = doc["actions"]["retreat"]["heads"]["success"]["bias"].GetValue<double>() + 0.5;
                    break;
                case "contract":
                    string contract = Path.Combine(root, "Minds", "engagement_contract.json");
                    File.WriteAllText(contract, File.ReadAllText(contract).Replace("\"horizon_ticks\": 7500", "\"horizon_ticks\": 7501"));
                    break;
            }
            File.WriteAllText(path, doc.ToJsonString());
            Engagement.Load(root);
            Assert.Equal("rejected_model", Engagement.LoadStatus);
            Assert.Null(Engagement.Model);
            Assert.NotEqual(Engagement.Decide, Engagement.Mode);
            EngagementChoice choice = Engagement.Choose(probe);
            Assert.Equal("no_model", choice.Status);
            Assert.Null(choice.Action);
        }
        finally
        {
            Directory.Delete(root, true);
            Engagement.Load(TestPaths.ModRoot);
        }
    }
}
