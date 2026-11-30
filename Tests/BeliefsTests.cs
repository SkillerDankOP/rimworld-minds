using System.Linq;
using WaylithMinds.Minds;
using WaylithMinds.Narrative;
using Xunit;

namespace WaylithMinds.Tests;

public class BeliefsTests
{
    [Fact]
    public void BeliefWordsAreOppositesBothWays()
    {
        WaylithMinds.MindsMod.RootDir = TestPaths.ModRoot;
        NarrativeConfig config = NarrativeConfig.Current;
        Assert.NotEmpty(config.Opposites);
        foreach ((string word, string opposite) in config.Opposites)
        {
            Assert.Equal(word, config.Opposites[opposite]);
            Assert.True(Beliefs.Known(word), $"{word} is not a word the parser accepts");
        }
        Assert.Equal(config.Opposites.Count, config.Words.Distinct().Count());
        Assert.Equal(config.Opposites.Count, config.Words.Count);
        Assert.Equal("hard-working", Beliefs.Normalize(" Hard Working "));
        Assert.Equal("hard-working", Beliefs.Normalize("HARD_WORKING"));
    }

    [Fact]
    public void AWordOutsideTheListIsRejected()
    {
        WaylithMinds.MindsMod.RootDir = TestPaths.ModRoot;
        PostureContract.Load(TestPaths.ModRoot);
        ParsedReflection unknown = ReflectionParser.Parse("{\"reflection\": \"fine\", \"beliefs\": [{\"name\": \"Ash\", \"word\": \"sneaky\", \"delta\": 0.2, \"memory\": \"I saw it\"}]}", out string error);
        Assert.Null(error);
        Assert.Empty(unknown.Beliefs);
        Assert.Contains(unknown.Rejected, rejected => rejected.field == "belief" && rejected.reason == "unknown word" && rejected.detail == "sneaky");
        ParsedReflection known = ReflectionParser.Parse("{\"reflection\": \"fine\", \"beliefs\": [{\"name\": \"Ash\", \"word\": \"Hard Working\", \"delta\": 0.2, \"memory\": \"I saw it\"}]}", out error);
        Assert.Null(error);
        Assert.Equal("hard-working", known.Beliefs[0].word);
        Assert.Empty(known.Rejected);
    }
}
