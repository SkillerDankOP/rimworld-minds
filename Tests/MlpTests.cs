using System;
using System.IO;
using WaylithMinds.Minds;
using Xunit;

namespace WaylithMinds.Tests;

public class MlpTests
{
    [Fact]
    public void ShippedPolicyLoadsAndReproducesItsSelfTest()
    {
        PostureContract.Load(TestPaths.ModRoot);
        MlpPosturePolicy policy = MlpPosturePolicy.Load(TestPaths.ModRoot);
        Assert.True(policy.Temperature > 0f);
        Assert.True(policy.SelfTestError <= 1e-4, $"self_test logits differ by {policy.SelfTestError:g4}");
        Assert.Contains($"self_test passed with max logit diff", policy.Summary);
    }

    [Fact]
    public void APolicyWhoseObsDimLeavesTheContractIsRefused()
    {
        PostureContract.Load(TestPaths.ModRoot);
        string root = TestPaths.CopyMinds();
        try
        {
            string path = Path.Combine(root, "Minds", "posture_policy.json");
            string json = File.ReadAllText(path);
            string stale = json.Replace($"\"obs_dim\": {PostureContract.ObsDim}", $"\"obs_dim\": {PostureContract.ObsDim + 1}");
            Assert.NotEqual(json, stale);
            File.WriteAllText(path, stale);
            InvalidDataException error = Assert.Throws<InvalidDataException>(() => MlpPosturePolicy.Load(root));
            Assert.Contains("obs_dim", error.Message);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
