using WaylithMinds.Colony;
using Xunit;

namespace WaylithMinds.Tests;

public class CapabilityEvidenceTests
{
    [Fact]
    public void AnUnmeasuredEffectStaysActionable()
    {
        var proposal = new CapabilityProposal { Action = "stock", Product = "TestGarment", EffectBasis = CapabilityProposal.Unmeasured };
        proposal.Require("effect_unmeasured", true);
        Assert.True(proposal.IsUnmeasured);
        Assert.Equal("ready", proposal.Availability);
        Assert.Empty(proposal.Effects);
    }

    [Fact]
    public void AnUnsatisfiedRequirementStillBlocks()
    {
        var proposal = new CapabilityProposal { Action = "stock", Product = "TestGarment", EffectBasis = CapabilityProposal.Unmeasured };
        proposal.Require("effect_unmeasured", true);
        proposal.Require("access", false);
        Assert.Equal("blocked", proposal.Availability);
        proposal.Require("wearable", false, true);
        Assert.Equal("blocked", proposal.Availability);
    }

    [Fact]
    public void ADeferredRequirementAloneReadsAsFuture()
    {
        var proposal = new CapabilityProposal { Action = "recipe", Product = "TestGarment" };
        proposal.Require("bench", false, true);
        Assert.Equal("future", proposal.Availability);
        Assert.False(proposal.IsUnmeasured);
    }
}
