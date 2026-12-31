using System.Collections.Generic;
using System.Linq;
using WaylithMinds.Narrative;
using Xunit;

namespace WaylithMinds.Tests;

public class ValuesTests
{
    private static ValuesConfig Config() => ValuesConfig.Load(TestPaths.ModRoot);

    [Fact]
    public void TheValueIsTheSumOfItsSourcesHeldWithinTheRange()
    {
        ValuesConfig config = Config();
        int n = config.Axes.Length;
        var culture = Enumerable.Repeat(0.2f, n).ToList();
        var upbringing = Enumerable.Repeat(-0.05f, n).ToList();
        var experience = Enumerable.Repeat(0.1f, n).ToList();
        float[] total = ValueMath.Total(culture, upbringing, experience, n, config.Min, config.Max);
        Assert.All(total, value => Assert.Equal(0.25f, value, 5));
        float[] high = ValueMath.Total(Enumerable.Repeat(config.CultureCap, n).ToList(), Enumerable.Repeat(config.UpbringingCap, n).ToList(),
            Enumerable.Repeat(config.ExperienceCap, n).ToList(), n, config.Min, config.Max);
        Assert.All(high, value => Assert.Equal(config.Max, value));
    }

    [Fact]
    public void ASourceStaysWithinItsCap()
    {
        ValuesConfig config = Config();
        var source = new float[config.Axes.Length];
        float[] weights = Enumerable.Repeat(0.4f, source.Length).ToArray();
        ValueMath.Add(source, weights, 3f);
        ValueMath.Cap(source, config.CultureCap);
        Assert.All(source, value => Assert.Equal(config.CultureCap, value, 5));
    }

    [Fact]
    public void AnExperienceRuleShiftsOncePerMemory()
    {
        ValuesConfig config = Config();
        ValueRule hardship = config.Rules.First(r => r.Kind == "hardship");
        var memories = new List<MindMemory>
        {
            new() { seq = 1, kind = "hardship", importance = 6, text = "I went hungry." },
            new() { seq = 2, kind = "social", importance = 2, text = "Chitchat." },
        };
        var experience = new float[config.Axes.Length];
        var log = new List<(ValueRule, MindMemory, float[])>();
        int seen = ValueMath.Experience(experience, memories, 0, config.Rules, config.ExperienceCap, _ => false, log);
        float[] once = experience.ToArray();
        seen = ValueMath.Experience(experience, memories, seen, config.Rules, config.ExperienceCap, _ => false, log);
        Assert.Equal(2, seen);
        Assert.Single(log);
        Assert.Equal(once, experience);
        int safety = config.Axis("safety");
        Assert.Equal(hardship.Shift[safety], experience[safety], 5);
        memories.Add(new MindMemory { seq = 3, kind = "hardship", importance = 6, text = "Hungry again." });
        ValueMath.Experience(experience, memories, seen, config.Rules, config.ExperienceCap, _ => false, log);
        Assert.Equal(2, log.Count);
        Assert.Equal(2f * hardship.Shift[safety], experience[safety], 5);
    }

    [Fact]
    public void TwoValueVectorsOrderTheSameConcernsDifferently()
    {
        ValuesConfig config = Config();
        var utilities = new Dictionary<string, float> { ["tidy"] = 0.45f, ["projects"] = 0.45f, ["defense"] = 0.45f, ["relief"] = 0.45f };
        float[] careful = Vector(config, ("safety", 0.8f), ("order", 0.8f), ("comfort", -0.5f), ("freedom", -0.5f));
        float[] easy = Vector(config, ("comfort", 0.8f), ("freedom", 0.8f), ("safety", -0.5f), ("order", -0.5f));
        List<string> first = ValueMath.Order(utilities, careful, config.Concerns, config.ConcernCap);
        List<string> second = ValueMath.Order(utilities, easy, config.Concerns, config.ConcernCap);
        Assert.NotEqual(first, second);
        Assert.Contains(first[0], new[] { "tidy", "defense" });
        Assert.Contains(second[0], new[] { "projects", "relief" });
        float bonus = ValueMath.Bonus(Vector(config, ("order", 1f), ("safety", 1f), ("comfort", 1f), ("freedom", 1f), ("craft", 1f)), config.Concerns["tidy"], config.ConcernCap, out _);
        Assert.InRange(bonus, -config.ConcernCap, config.ConcernCap);
    }

    [Fact]
    public void OrderDefersToARequestAndFreedomResentsIt()
    {
        ValuesConfig config = Config();
        float orderly = ValueMath.Acceptance(Vector(config, ("order", 0.8f)), null, config.AcceptConcernScale, config.AcceptAxes, config.ConcernCap, out int axis);
        float free = ValueMath.Acceptance(Vector(config, ("freedom", 0.8f)), null, config.AcceptConcernScale, config.AcceptAxes, config.ConcernCap, out int freeAxis);
        Assert.True(orderly > 0f);
        Assert.True(free < 0f);
        Assert.Equal(config.Axis("order"), axis);
        Assert.Equal(config.Axis("freedom"), freeAxis);
    }

    private static float[] Vector(ValuesConfig config, params (string axis, float value)[] values)
    {
        var vector = new float[config.Axes.Length];
        foreach ((string axis, float value) in values)
        {
            vector[config.Axis(axis)] = value;
        }
        return vector;
    }

    [Fact]
    public void ARelatedRuleNeedsARelation()
    {
        ValuesConfig config = Config();
        var memories = new List<MindMemory> { new() { seq = 1, kind = "death", importance = 9, other = 7, text = "My wife died." } };
        int kin = config.Axis("kin");
        var stranger = new float[config.Axes.Length];
        ValueMath.Experience(stranger, memories, 0, config.Rules, config.ExperienceCap, _ => false, null);
        var family = new float[config.Axes.Length];
        ValueMath.Experience(family, memories, 0, config.Rules, config.ExperienceCap, memory => memory.other == 7, null);
        Assert.Equal(0f, stranger[kin]);
        Assert.True(family[kin] > 0f);
    }
}
