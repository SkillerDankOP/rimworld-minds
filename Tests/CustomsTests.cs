using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WaylithMinds.Customs;
using Xunit;

namespace WaylithMinds.Tests;

public class CustomsTests
{
    private static CustomsContract Contract()
    {
        string path = Path.Combine(TestPaths.ModRoot, "Minds", CustomsContract.FileName);
        return CustomsContract.Parse(File.ReadAllText(path), path, null);
    }

    [Fact]
    public void ARecentHuntDoesNotExplainAnUnrelatedPredatorDeath()
    {
        var related = new HuntRecord { hunter = 1, prey = 4, tick = 100, escorts = new List<int> { 2 } };
        var other = new HuntRecord { hunter = 1, prey = 5, tick = 115, outcome = "killed" };
        var records = new List<HuntRecord> { related, other };

        Assert.Null(Experience.LinkedHunt(records, 1, 6, 125, 25));
        Assert.Null(Experience.LinkedHunt(records, 3, 4, 125, 25));
        Assert.Null(Experience.LinkedHunt(records, 1, -1, 125, 25));
        Assert.Null(Experience.LinkedHunt(records, 1, 4, 126, 25));
        Assert.Null(Experience.LinkedHunt(records, 1, 4, 99, 25));
        Assert.Same(related, Experience.LinkedHunt(records, 1, 4, 125, 25));
        Assert.Same(related, Experience.LinkedHunt(records, 2, 4, 125, 25));
        related.outcome = "stopped";
        Assert.Null(Experience.LinkedHunt(records, 1, 4, 125, 25));
    }

    [Fact]
    public void HuntCustomForbidsALoneHunterAgainstDangerousPreyOnly()
    {
        CustomTemplate hunt = Contract().Templates["hunt"];
        var p = new Dictionary<string, float> { ["danger"] = 80f, ["party"] = 2f, ["reach"] = 24f };
        Ruling alone = CustomRules.Judge(hunt, p, new OptionFacts { PreyPower = 100f, WeaponRange = 30f, Party = 1 });
        Ruling party = CustomRules.Judge(hunt, p, new OptionFacts { PreyPower = 100f, WeaponRange = 30f, Party = 2 });
        Ruling shortReach = CustomRules.Judge(hunt, p, new OptionFacts { PreyPower = 100f, WeaponRange = 20f, Party = 3 });
        Ruling weak = CustomRules.Judge(hunt, p, new OptionFacts { PreyPower = 50f, WeaponRange = 0f, Party = 1 });
        Assert.True(alone.Applies && alone.Forbids);
        Assert.True(party.Applies && !party.Forbids);
        Assert.True(shortReach.Forbids);
        Assert.False(weak.Applies);
    }

    [Fact]
    public void HuntProposalTakesItsParametersFromTheDeath()
    {
        CustomsContract contract = Contract();
        Dictionary<string, float> p = CustomRules.Derive(contract.Templates["hunt"], new EventFacts { Kind = "hunt_death", PreyPower = 100f, HunterReach = 12f, Party = 1 }, contract.Experience);
        Assert.Equal(MathF.Round(100f * contract.Experience["danger_share"]), p["danger"]);
        Assert.Equal(2f, p["party"]);
        Assert.Equal(contract.Experience["ranged_reach"], p["reach"]);
    }

    [Fact]
    public void LeaderLedSocietyFollowsItsLeaderAndFreeSocietyNeedsConsensus()
    {
        Dictionary<string, float> decide = Contract().Decide;
        Assert.Equal(CustomRules.LeaderLed, CustomRules.Mode(0.8f, -0.6f, decide));
        Assert.Equal(CustomRules.ConsensusLed, CustomRules.Mode(-0.6f, 0.8f, decide));
        Assert.Equal(CustomRules.MajorityLed, CustomRules.Mode(0f, 0f, decide));
        Assert.True(CustomRules.Carried(CustomRules.LeaderLed, 1, 4, true, decide));
        Assert.False(CustomRules.Carried(CustomRules.LeaderLed, 4, 1, false, decide));
        Assert.True(CustomRules.Carried(CustomRules.MajorityLed, 3, 2, null, decide));
        Assert.False(CustomRules.Carried(CustomRules.ConsensusLed, 3, 2, null, decide));
        Assert.True(CustomRules.Carried(CustomRules.ConsensusLed, 4, 1, null, decide));
    }

    [Fact]
    public void KeptCustomStrengthensAndBrokenCostlyCustomLapses()
    {
        Dictionary<string, float> s = Contract().Strength;
        float kept = CustomRules.Strengthen(0.5f, true, true, 0, 0, false, false, s);
        Assert.Equal(0.5f + s["keep_gain"] + s["prove_gain"], kept, 5);
        float strength = 0.5f;
        int days = 0;
        while (!CustomRules.Lapses(strength, s) && days < 100)
        {
            strength = CustomRules.Strengthen(strength, false, false, 1, 0, true, false, s);
            days++;
        }
        Assert.True(CustomRules.Lapses(strength, s));
        Assert.Equal((int)Math.Ceiling((0.5f - s["lapse_below"]) / (s["breach_loss"] + s["cost_loss"]) - 1e-4), days);
    }

    [Fact]
    public void NewcomerLearnsFromNeighboursAndChildrenLearnFaster()
    {
        Dictionary<string, float> t = Contract().Teaching;
        float adult = CustomRules.Learn(0f, 2f, false, 1f, t);
        float child = CustomRules.Learn(0f, 2f, true, 1f, t);
        Assert.Equal(1f - MathF.Exp(-t["rate"] * 2f), adult, 5);
        Assert.True(child > adult);
        Assert.Equal(0f, CustomRules.Learn(0f, 0f, false, 1f, t));
    }

    [Fact]
    public void TeachingHistoryRetainsTheFirstAndMostRecentHandoffs()
    {
        var custom = new Custom();
        int teachings = Custom.TeachingHistoryLimit + 3;
        for (int i = 1; i <= teachings; i++)
        {
            custom.RecordTeaching(new Holding { pawn = i + 1, teacher = i, teacherName = $"teacher {i}", learnedAt = i * 100 }, $"learner {i}");
        }

        Assert.Equal(3, custom.omittedTeachings);
        Assert.Equal(Custom.TeachingHistoryLimit, custom.teachings.Count);
        Assert.Equal(new[] { 1 }.Concat(Enumerable.Range(5, Custom.TeachingHistoryLimit - 1)), custom.teachings.Select(t => t.teacher));
        CustomTeaching latest = custom.teachings.Last();
        Assert.Equal(teachings + 1, latest.learner);
        Assert.Equal($"teacher {teachings}", latest.teacherName);
        Assert.Equal($"learner {teachings}", latest.learnerName);
        Assert.Equal(teachings * 100, latest.tick);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(15000, true)]
    [InlineData(15001, false)]
    [InlineData(int.MaxValue, false)]
    [InlineData(-1, false)]
    public void RescueQualifiesWhenBleedingIsAThreatWithinTheConfiguredHorizon(int deathInTicks, bool expected)
    {
        Assert.Equal(expected, RescueCare.AcuteBleeding(deathInTicks, Contract().Experience["rescue_bleed_hours"]));
    }

    [Theory]
    [InlineData(4f, 0f, false)]
    [InlineData(4f, 0.9f, false)]
    [InlineData(4f, 1f, true)]
    [InlineData(0f, 1f, false)]
    public void RescueRequiresTheTendedWoundsToAccountForMaterialBleeding(float before, float stopped, bool expected)
    {
        Assert.Equal(expected, RescueCare.MaterialTend(before, stopped, Contract().Experience["rescue_tended_bleed_share"]));
    }
}
