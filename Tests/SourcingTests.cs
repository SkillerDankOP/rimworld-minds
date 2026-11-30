using System.Collections.Generic;
using System;
using WaylithMinds.Colony;
using Xunit;

namespace WaylithMinds.Tests;

public class SourcingTests
{
    [Fact]
    public void OneStackCannotSatisfyOverlappingRecipeClaimsTwice()
    {
        Assert.False(MaterialAllocation.Fits(new[] { (7, 4, 6), (7, 4, 6) }));
        Assert.True(MaterialAllocation.Fits(new[] { (7, 3, 6), (7, 3, 6) }));
        Assert.False(MaterialAllocation.Fits(new[] { (7, 3, 6), (7, 3, 9) }));
        Assert.False(MaterialAllocation.Fits(new[] { (7, 1, 0) }));
        var requirements = new Func<int, double>[] { _ => 0.25d, _ => 0.25d };
        Assert.False(MaterialAllocation.Covers(new[] { (7, 1, 6, 6) }, requirements, true));
        Assert.True(MaterialAllocation.Covers(new[] { (7, 1, 8, 8) }, requirements, true));
        Assert.False(MaterialAllocation.Covers(new[] { (7, 1, 3, 6), (7, 1, 3, 6) }, requirements, true));
    }

    [Fact]
    public void AValuedGarmentPlanOutlastsAnAcuteNeedWhileATopUpYields()
    {
        CapacityExecution Run(CapacityTarget target) => new() { Proposal = new CapacityProposal { Domain = "acquisition", Targets = new() { target } } };
        var domain = new Acquisition();
        Assert.True(domain.Urgent(Run(new CapacityTarget { Kind = Acquisition.Material, Def = "Leather_Plain", Reason = Acquisition.GarmentReason + "Apparel_Parka", Value = 0.9f })));
        Assert.False(domain.Urgent(Run(new CapacityTarget { Kind = Acquisition.Material, Def = "Leather_Plain", Reason = Acquisition.GarmentReason + "Apparel_Parka" })));
        Assert.False(domain.Urgent(Run(new CapacityTarget { Kind = Acquisition.Material, Def = "WoodLog", Thing = 41, Reason = Acquisition.TopUp, Value = 3f })));
        Assert.True(domain.Urgent(Run(new CapacityTarget { Kind = Acquisition.Sow, Def = "Plant_Rice", Reason = "sow" })));
    }

    [Fact]
    public void AZeroYieldSourceNeverOutranksOneWithYield()
    {
        var trade = new Source { Kind = SourceKind.Trade, Yield = 0f, EffortTicks = 0f };
        var stock = new Source { Kind = SourceKind.Stock, Yield = 4f, EffortTicks = 5000f };
        var plants = new Source { Kind = SourceKind.Plants, Yield = 1f, EffortTicks = 10f };
        List<Source> ranked = Sourcing.Rank(new[] { trade, stock, plants });
        Assert.Equal(SourceKind.Plants, ranked[0].Kind);
        Assert.Equal(SourceKind.Stock, ranked[1].Kind);
        Assert.Equal(SourceKind.Trade, ranked[2].Kind);
        Assert.Equal(0f, trade.PerEffort);
    }
}
