using System.IO;
using WaylithMinds.Narrative;
using Xunit;

namespace WaylithMinds.Tests;

public class SocialStyleTests
{
    private const string Extension = "{\"format\":\"minds-social-extension-v1\",\"axes\":[\"youth\"],"
        + "\"traits\":{\"Doting\":{\"youth\":1.0,\"appetite\":0.3},\"Curious\":{\"youth\":0.4}},"
        + "\"description_keywords\":{\"children\":{\"youth\":0.8},\"attracted\":{\"appetite\":0.4}},"
        + "\"register\":{\"youth\":{\"low\":\"drawn to older folk\",\"high\":\"drawn to the young\"}},"
        + "\"encounter_jobs\":[\"Meditate\"]}";

    private static string Write(string body)
    {
        string path = Path.Combine(Path.GetTempPath(), $"minds-social-{System.Guid.NewGuid():N}.json");
        File.WriteAllText(path, body);
        return path;
    }

    private static SocialStyleConfig Base()
    {
        return SocialStyle.Load(Path.Combine(TestPaths.ModRoot, "Minds", "social.json"));
    }

    private static SocialStyleConfig Extended()
    {
        SocialStyleConfig config = Base();
        SocialStyle.Extend(config, Write(Extension), "test");
        return config;
    }

    [Fact]
    public void TheShippedFileParsesWithItsAxesAndTables()
    {
        SocialStyleConfig config = Base();
        Assert.NotNull(config);
        Assert.Equal(new[] { "warmth", "dominance", "sociability", "appetite" }, config.Axes);
        Assert.True(config.Traits.ContainsKey("Kind"));
        Assert.True(config.Kinds.ContainsKey("Insult"));
        Assert.Contains("Lovin", config.EncounterJobs);
        Assert.Equal(3, config.RegisterLimit);
    }

    [Fact]
    public void CuratedWeightsLandOnTheNamedAxis()
    {
        SocialStyleConfig config = Base();
        float[] kind = config.Traits["Kind"];
        Assert.Equal(0.6f, kind[System.Array.IndexOf(config.Axes, "warmth")], 3);
        Assert.Equal(0f, kind[System.Array.IndexOf(config.Axes, "dominance")], 3);
    }

    [Fact]
    public void AKindWeightCanBiasEitherWay()
    {
        SocialStyleConfig config = Base();
        int warmth = System.Array.IndexOf(config.Axes, "warmth");
        Assert.True(config.Kinds["KindWords"][warmth] > 0f);
        Assert.True(config.Kinds["Insult"][warmth] < 0f);
    }

    [Fact]
    public void AFileWithoutTheFormatIsRefused()
    {
        Assert.Null(SocialStyle.Load(Write("{\"axes\":[\"warmth\"]}")));
    }

    [Fact]
    public void DuplicateAxesAreRefused()
    {
        Assert.Null(SocialStyle.Load(Write("{\"format\":\"minds-social-style-v1\",\"axes\":[\"warmth\",\"warmth\"]}")));
    }

    [Fact]
    public void AnExtensionTraitLandsOnTheAxisItNames()
    {
        SocialStyleConfig config = Extended();
        int youth = System.Array.IndexOf(config.Axes, "youth");
        Assert.Equal(1.0f, config.Traits["Doting"][youth], 3);
        Assert.Equal(0f, config.Traits["Curious"][System.Array.IndexOf(config.Axes, "dominance")], 3);
        Assert.True(config.Register.ContainsKey("youth"));
    }

    [Fact]
    public void TheExtensionAppendsItsAxisAndPadsTheBaseTables()
    {
        SocialStyleConfig config = Extended();
        Assert.Equal(new[] { "warmth", "dominance", "sociability", "appetite", "youth" }, config.Axes);
        Assert.All(config.Traits.Values, weights => Assert.Equal(config.Axes.Length, weights.Length));
        Assert.All(config.Kinds.Values, weights => Assert.Equal(config.Axes.Length, weights.Length));
        Assert.Contains("Lovin", config.EncounterJobs);
        Assert.Contains("Meditate", config.EncounterJobs);
    }

    [Fact]
    public void AnExtensionWithTheBaseFormatIsSkipped()
    {
        SocialStyleConfig config = Base();
        int axes = config.Axes.Length;
        SocialStyle.Extend(config, Write("{\"format\":\"minds-social-style-v1\",\"axes\":[\"youth\"],\"traits\":{\"Doting\":{\"youth\":1}}}"), "test");
        Assert.Equal(axes, config.Axes.Length);
        Assert.False(config.Traits.ContainsKey("Doting"));
    }

    [Fact]
    public void ADescriptionWithoutNumbersStillMovesTheAxes()
    {
        SocialStyleConfig config = Extended();
        float[] axes = config.Blank();
        SocialStyle.Keywords(axes, config, "Rowan is attracted to and prefers children of almost any age.");
        Assert.True(axes[System.Array.IndexOf(config.Axes, "youth")] > 0f);
        Assert.True(axes[System.Array.IndexOf(config.Axes, "appetite")] > 0f);
    }

    [Fact]
    public void ADescriptionWithNoKeywordLeavesTheAxesAlone()
    {
        SocialStyleConfig config = Base();
        float[] axes = config.Blank();
        SocialStyle.Keywords(axes, config, "Rowan likes turtles.");
        Assert.All(axes, value => Assert.Equal(0f, value));
    }

    [Fact]
    public void AnEncounterPhraseDropsTheTargetPlaceholderAndThePeriod()
    {
        Assert.Equal("joining in bed", EncounterMemoryPatch.EncounterPhrase(new Verse.JobDef { reportString = "joining TargetA in bed." }));
        Assert.Equal("lovin'", EncounterMemoryPatch.EncounterPhrase(new Verse.JobDef { reportString = "lovin'." }));
        Assert.Equal("bedding", EncounterMemoryPatch.EncounterPhrase(new Verse.JobDef { label = "bedding", reportString = "joining TargetA." }));
    }
}
