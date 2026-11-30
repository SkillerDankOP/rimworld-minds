using System;
using System.Collections.Generic;
using RimWorld;
using WaylithMinds.Minds;
using Xunit;

namespace WaylithMinds.Tests;

public class TemperamentTests
{
    [Fact]
    public void StatOffsetMapsToTheContractAxisWithTheOffsetSign()
    {
        PostureContract.Load(TestPaths.ModRoot);
        const string Stat = "WorkSpeedGlobal";
        Assert.True(PostureContract.StatOffsetAxes.TryGetValue(Stat, out float[] weights));
        int axis = SingleAxis(weights);
        float[] positive = Temperament.Generic(Data(new StatModifier { stat = new StatDef { defName = Stat }, value = 0.35f }));
        float[] negative = Temperament.Generic(Data(new StatModifier { stat = new StatDef { defName = Stat }, value = -0.35f }));
        Assert.Equal(weights[axis] * 0.35f, positive[axis], 5);
        Assert.Equal(-weights[axis] * 0.35f, negative[axis], 5);
        Assert.Equal(0f, positive[(axis + 1) % positive.Length]);
    }

    [Fact]
    public void SkillGainMapsToTheContractAxisWithTheLevelSign()
    {
        PostureContract.Load(TestPaths.ModRoot);
        const string Skill = "Melee";
        Assert.True(PostureContract.SkillGainAxes.TryGetValue(Skill, out float[] weights));
        int axis = SingleAxis(weights);
        var data = new TraitDegreeData
        {
            skillGains = new List<SkillGain> { new() { skill = new SkillDef { defName = Skill }, amount = 8 } },
        };
        float[] axes = Temperament.Generic(data);
        Assert.Equal(weights[axis] * 8f, axes[axis], 5);
        Assert.True(axes[axis] > 0f);
    }

    private static TraitDegreeData Data(StatModifier modifier)
    {
        return new TraitDegreeData { statOffsets = new List<StatModifier> { modifier } };
    }

    private static int SingleAxis(float[] weights)
    {
        int axis = Array.FindIndex(weights, w => w != 0f);
        Assert.True(axis >= 0, "the table entry names no axis");
        Assert.Single(Array.FindAll(weights, w => w != 0f));
        return axis;
    }
}
