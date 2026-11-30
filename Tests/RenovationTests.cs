using System.Collections.Generic;
using WaylithMinds.Colony;
using Xunit;

namespace WaylithMinds.Tests;

public class RenovationTests
{
    [Fact]
    public void AZeroBenefitProposalNeverOutranksOneWithBenefit()
    {
        var idle = new RenovationProposal { Kind = Renovation.CleanRoom, TargetKind = "room", TargetId = 1, Benefit = 0f, EffortTicks = 0f };
        var costly = new RenovationProposal { Kind = Renovation.RoofStorage, TargetKind = "zone", TargetId = 2, Benefit = 40f, EffortTicks = 26000f };
        var cheap = new RenovationProposal { Kind = Renovation.RoofRoom, TargetKind = "room", TargetId = 3, Benefit = 2f, EffortTicks = 65f };
        List<RenovationProposal> ranked = Renovation.Rank(new[] { idle, costly, cheap });
        Assert.Equal(cheap, ranked[0]);
        Assert.Equal(costly, ranked[1]);
        Assert.Equal(idle, ranked[2]);
        Assert.True(ranked[1].PerEffort > ranked[2].PerEffort, "a zero benefit proposal outranks one worth 40");
    }
}
