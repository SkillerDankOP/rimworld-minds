using WaylithMinds.Colony;
using Xunit;

public sealed class SettlementTravelTests
{
    [Fact]
    public void ASharedSurveyCanProveARequiredDetourInEitherDirection()
    {
        Assert.Equal(57f, SettlementLayout.WalkEstimate(7, 0, 7f, 19f, 76f));
        Assert.Equal(57f, SettlementLayout.WalkEstimate(-7, 0, 7f, 76f, 19f));
    }

    [Fact]
    public void AFlatDiagonalOrMissingSurveyKeepsTheOriginalEstimate()
    {
        Assert.Equal(5f, SettlementLayout.WalkEstimate(3, -4, 5f, 0f, 5.24264f));
        Assert.Equal(5f, SettlementLayout.WalkEstimate(-3, 4, 5f, 90f, 90f));
        Assert.Equal(5f, SettlementLayout.WalkEstimate(3, 4, 5f, float.PositiveInfinity, 90f));
        Assert.Equal(5f, SettlementLayout.WalkEstimate(3, 4, 5f, 0f, float.PositiveInfinity));
    }
}
