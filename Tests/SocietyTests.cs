using System.Collections.Generic;
using System.Linq;
using WaylithMinds.Narrative;
using WaylithMinds.Society;
using Xunit;

namespace WaylithMinds.Tests;

public class SocietyTests
{
    private static ValuesConfig Values() => ValuesConfig.Load(TestPaths.ModRoot);

    private static SocietyConfig Config() => SocietyConfig.Load(TestPaths.ModRoot, Values().Axes);

    private static float[] Filled(int n, float value) => Enumerable.Repeat(value, n).ToArray();

    [Fact]
    public void ACaptiveWhoseValuesOpposeTheColonyResistsMoreAndBreaksOutSooner()
    {
        CaptiveWeights w = Config().Captives;
        int n = Values().Axes.Length;
        float[] colony = Filled(n, 0.4f);
        CaptiveResponse alike = CaptiveMath.Respond(Filled(n, 0.4f), colony, 0f, w);
        CaptiveResponse opposed = CaptiveMath.Respond(Filled(n, -0.4f), colony, 0f, w);
        Assert.True(opposed.Defiance > alike.Defiance);
        Assert.True(opposed.Resist > alike.Resist);
        Assert.True(opposed.Escape < alike.Escape);
        Assert.Equal(CaptiveResponse.TermAlignment, opposed.Term);
    }

    [Fact]
    public void KindTreatmentSoftensTheSameCaptiveAndHarshTreatmentHardensThem()
    {
        CaptiveWeights w = Config().Captives;
        int n = Values().Axes.Length;
        float[] values = Filled(n, 0f);
        float[] colony = Filled(n, 0.3f);
        CaptiveResponse kind = CaptiveMath.Respond(values, colony, 1f, w);
        CaptiveResponse harsh = CaptiveMath.Respond(values, colony, -1f, w);
        Assert.True(harsh.Defiance > kind.Defiance);
        Assert.True(harsh.Resist > kind.Resist && harsh.Convert > kind.Convert);
        Assert.Equal(CaptiveResponse.TermTreatment, harsh.Term);
        Assert.Equal(CaptiveMath.Willing, CaptiveMath.Stance(kind.Defiance, w));
        Assert.Equal(CaptiveMath.Defiant, CaptiveMath.Stance(harsh.Defiance, w));
    }

    [Fact]
    public void EveryLeverStaysWithinTheContractRange()
    {
        CaptiveWeights w = Config().Captives;
        int n = Values().Axes.Length;
        CaptiveResponse extreme = CaptiveMath.Respond(Filled(n, -1f), Filled(n, 1f), -10f, w);
        Assert.Equal(w.Max, extreme.Resist);
        Assert.InRange(extreme.Escape, w.Min, w.Max);
        Assert.InRange(extreme.Convert, w.Min, w.Max);
    }

    [Fact]
    public void TheWardenRecruitsTheWillingReleasesTheHopelessAndKeepsTheRest()
    {
        CaptiveWeights w = Config().Captives;
        int n = Values().Axes.Length;
        Assert.Equal(CaptiveMath.Recruit, CaptiveMath.Warden(w.RecruitAbove, Filled(n, 0f), w, out _));
        Assert.Equal(CaptiveMath.Keep, CaptiveMath.Warden((w.RecruitAbove + w.ReleaseBelow) / 2f, Filled(n, 0f), w, out _));
        Assert.Equal(CaptiveMath.Release, CaptiveMath.Warden(w.ReleaseBelow - 0.01f, Filled(n, 0f), w, out float releaseAt));
        Assert.Equal(w.ReleaseBelow, releaseAt, 5);
    }

    [Fact]
    public void TheLeaderPressesRegroupsAndCallsItOffAsLossesNearTheirPrice()
    {
        AgendaWeights w = Config().Agenda;
        const float price = 0.5f;
        Assert.Equal(AgendaWeights.Press, AgendaMath.Decide(price, 0f, false, w));
        Assert.Equal(AgendaWeights.Regroup, AgendaMath.Decide(price, price * w.RegroupAt, false, w));
        Assert.Equal(AgendaWeights.Regroup, AgendaMath.Decide(price, 0f, true, w));
        Assert.Equal(AgendaWeights.CallOff, AgendaMath.Decide(price, price, true, w));
        Assert.Equal(0.5f, AgendaMath.Lost(8, 4), 5);
    }

    [Fact]
    public void NamedDeadTurnAnAgendaToRevengeAndRaiseThePrice()
    {
        AgendaWeights w = Config().Agenda;
        float[] values = Filled(Values().Axes.Length, 0f);
        (string calm, _, _) = AgendaMath.Choose(values, new AgendaHistory(0, 0, 0), w);
        (string kind, _, int term) = AgendaMath.Choose(values, new AgendaHistory(6, 2, 0), w);
        Assert.NotEqual("revenge", calm);
        Assert.Equal("revenge", kind);
        Assert.Equal(AgendaMath.TermDead, term);
        Assert.True(AgendaMath.Price(values, "revenge", w) > AgendaMath.Price(values, calm, w));
        Assert.InRange(AgendaMath.Price(Filled(values.Length, -1f), "revenge", w), w.PriceMin, w.PriceMax);
    }

    [Fact]
    public void PastTheCapTheVeteransWithLeastToRememberAreLetGo()
    {
        var kept = new List<(int id, float weight, int left)> { (1, 5f, 100), (2, 1f, 300), (3, 9f, 50), (4, 1f, 200), (5, 3f, 10) };
        Assert.Empty(VeteranMath.Trim(kept, 5));
        Assert.Equal(new List<int> { 4, 2 }, VeteranMath.Trim(kept, 3));
        Assert.Equal(kept.Count, VeteranMath.Trim(kept, 0).Count);
        Assert.True(Config().VeteranCap > 0);
    }

    [Fact]
    public void AcculturationMovesOneStepOnTheWidestGapAndAwayUnderHarshTreatment()
    {
        float[] values = { 0f, 0.5f, -0.2f };
        float[] colony = { 0.1f, -0.3f, 0f };
        (int axis, float toward) = CaptiveMath.Acculturate(values, colony, 1f, 0.03f);
        Assert.Equal(1, axis);
        Assert.Equal(-0.03f, toward, 5);
        Assert.Equal(0.03f, CaptiveMath.Acculturate(values, colony, -0.6f, 0.03f).delta, 5);
    }
}
