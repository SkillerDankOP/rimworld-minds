using System;
using WaylithMinds.Minds;
using WaylithMinds.Narrative;
using Xunit;

namespace WaylithMinds.Tests;

public class ReflectionParseTests
{
    [Fact]
    public void WellFormedAnswerIsAccepted()
    {
        PostureContract.Load(TestPaths.ModRoot);
        const string content = """
            ```json
            {
              "reflection": "the raid broke on our sandbags and nobody ran",
              "relationships": [{"name": "Ash", "delta": 8, "reason": "held the line beside me"}],
              "temperament": {"bravery": 0.2, "discipline": -0.1},
              "goals": [{"kind": "work", "target": "cooking", "weight": 0.5}],
              "wish": "a stone wall"
            }
            ```
            """;
        ParsedReflection parsed = ReflectionParser.Parse(content, out string error);
        Assert.Null(error);
        Assert.Equal("the raid broke on our sandbags and nobody ran", parsed.Text);
        Assert.Equal("Ash", parsed.Relationships[0].name);
        Assert.Equal(8, parsed.Relationships[0].delta);
        Assert.Equal("held the line beside me", parsed.Relationships[0].reason);
        Assert.Contains(parsed.Temperament, t => t.axis == "bravery" && t.delta == 0.2f);
        Assert.Contains(parsed.Temperament, t => t.axis == "discipline" && t.delta == -0.1f);
        Assert.Equal("work", parsed.Goals[0].kind);
        Assert.Equal("cooking", parsed.Goals[0].target);
        Assert.Equal(0.5f, parsed.Goals[0].weight);
        Assert.Equal("a stone wall", parsed.Wish);
        Assert.Equal(0, parsed.Dropped);
    }

    [Fact]
    public void ControlCharactersAreDropped()
    {
        PostureContract.Load(TestPaths.ModRoot);
        ParsedReflection parsed = ReflectionParser.Parse("{\"reflection\": \"held \\u0001the \\u0007line\", \"wish\": \"ok\"}", out string error);
        Assert.Null(error);
        Assert.Equal("held the line", parsed.Text);
    }

    [Fact]
    public void ClippingKeepsWholeSurrogatePairs()
    {
        PostureContract.Load(TestPaths.ModRoot);
        string emoji = char.ConvertFromUtf32(0x1F600);
        int max = ReflectionParser.MaxWishChars;
        ParsedReflection kept = ParseWish(new string('a', max - 2) + emoji);
        Assert.Equal(max, kept.Wish.Length);
        Assert.Equal(emoji, kept.Wish.Substring(max - 2));
        ParsedReflection clipped = ParseWish(new string('a', max - 1) + emoji);
        Assert.Equal(max - 1, clipped.Wish.Length);
        Assert.DoesNotContain(clipped.Wish, char.IsSurrogate);
    }

    [Fact]
    public void AnAxisNameOutsideTheContractIsDropped()
    {
        PostureContract.Load(TestPaths.ModRoot);
        ParsedReflection parsed = ReflectionParser.Parse("{\"reflection\": \"fine\", \"temperament\": {\"aggression\": 0.2, \"aggresion\": 0.2}}", out string error);
        Assert.Null(error);
        Assert.Single(parsed.Temperament);
        Assert.Equal("aggression", parsed.Temperament[0].axis);
        Assert.Equal(1, parsed.Dropped);
    }

    private static ParsedReflection ParseWish(string wish)
    {
        ParsedReflection parsed = ReflectionParser.Parse("{\"reflection\": \"fine\", \"wish\": \"" + wish + "\"}", out string error);
        Assert.Null(error);
        return parsed;
    }
}
