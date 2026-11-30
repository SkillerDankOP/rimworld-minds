using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using WaylithMinds.Narrative;
using Xunit;

namespace WaylithMinds.Tests;

public class NarrativeConfigTests
{
    private static readonly Regex Placeholder = new(@"\{([a-z_]+)\}", RegexOptions.CultureInvariant);
    private static readonly Regex Filled = new(@"\.Replace\(""\{([a-z_]+)\}""|^\s*\(""([a-z_]+)"",", RegexOptions.CultureInvariant | RegexOptions.Multiline);
    private static readonly string[] Targets = { "none", "pawn", "work", "build" };

    [Fact]
    public void NarrativeAndWhimsParse()
    {
        WaylithMinds.MindsMod.RootDir = TestPaths.ModRoot;
        NarrativeConfig config = NarrativeConfig.Current;
        Assert.NotEmpty(config.Words);
        Assert.NotEmpty(config.Opposites);
        Assert.NotEmpty(config.Events);
        Assert.NotEmpty(config.Interactions);
        Assert.NotEmpty(config.FleeJobs);
        Assert.NotEmpty(config.FightJobs);
        List<WhimDef> whims = Whims.All;
        Assert.NotEmpty(whims);
        Assert.Equal(whims.Count, whims.Select(whim => whim.Kind).Distinct().Count());
        foreach (WhimDef whim in whims)
        {
            Assert.True(whim.CooldownDays > 0f, $"whim {whim.Kind} names no cooldown");
            Assert.True(whim.FromHour >= 0 && whim.FromHour < whim.ToHour && whim.ToHour <= 24, $"whim {whim.Kind} has hours that do not run forward");
            Assert.True(whim.JobName != null || whim.InteractionName != null || whim.Effect != null, $"whim {whim.Kind} names no job, interaction or effect");
            Assert.Contains(whim.Target, Targets);
        }
    }

    [Fact]
    public void PromptTemplatesFillEveryPlaceholderTheBuildersUse()
    {
        HashSet<string> reflection = BuilderPlaceholders("Reflection.cs");
        Assert.NotEmpty(reflection);
        AssertFilled(JoinTemplate("reflection_prompt.json"), reflection, "reflection_prompt.json");
        HashSet<string> conversation = BuilderPlaceholders("Conversations.cs");
        Assert.NotEmpty(conversation);
        AssertFilled(JoinTemplate("conversation_prompt.json"), conversation, "conversation_prompt.json");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestPaths.ModRoot, "Minds", "conversation_prompt.json")));
        foreach (string group in new[] { "kinds", "texts" })
        {
            foreach (JsonProperty phrase in doc.RootElement.GetProperty(group).EnumerateObject())
            {
                AssertFilled(phrase.Value.GetString(), conversation, $"conversation_prompt.json {group}.{phrase.Name}");
            }
        }
    }

    private static void AssertFilled(string template, HashSet<string> filled, string where)
    {
        List<string> placeholders = Placeholder.Matches(template).Select(match => match.Groups[1].Value).ToList();
        foreach (string placeholder in placeholders)
        {
            Assert.True(filled.Contains(placeholder), $"{where} holds {{{placeholder}}}, which no builder replaces");
        }
    }

    private static HashSet<string> BuilderPlaceholders(string file)
    {
        string source = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "Source", "Narrative", file));
        return Filled.Matches(source).Select(match => match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).ToHashSet();
    }

    private static string JoinTemplate(string file)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestPaths.ModRoot, "Minds", file)));
        return string.Join("\n", doc.RootElement.GetProperty("template").EnumerateArray().Select(line => line.GetString()));
    }
}
