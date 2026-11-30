using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using WaylithMinds.Compat;
using Xunit;

namespace WaylithMinds.Tests;

public class CompatTests
{
    private static readonly HashSet<string> Statuses = new(StringComparer.Ordinal) { "overlap", "watch", "cleared", "unchecked", "refuse" };

    [Fact]
    public void RegistryParsesAndEveryEntryIsComplete()
    {
        Assert.NotEmpty(Check(Path.Combine(TestPaths.ModRoot, "Minds", "compat.json"), "minds-compat-v1"));
    }

    [Fact]
    public void AnExtensionParsesAndRepeatsNoBaseId()
    {
        HashSet<string> baseIds = Check(Path.Combine(TestPaths.ModRoot, "Minds", "compat.json"), "minds-compat-v1");
        string path = Path.Combine(Path.GetTempPath(), $"minds-compat-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{\"format\":\"minds-compat-extension-v1\",\"mods\":{\"someone.mod\":{\"class\":\"jobs\",\"status\":\"watch\",\"note\":\"a note\"}}}");
        HashSet<string> extensionIds = Check(path, "minds-compat-extension-v1");
        Assert.NotEmpty(extensionIds);
        Assert.DoesNotContain(extensionIds, id => baseIds.Contains(id));
    }

    [Fact]
    public void RefusalMatchesForksWhateverTheCaseOrSuffix()
    {
        Assert.True(Refusal.Matches("rwmt.Multiplayer", "rwmt.Multiplayer"));
        Assert.True(Refusal.Matches("RWMT.Multiplayer", "rwmt.Multiplayer"));
        Assert.True(Refusal.Matches("rwmt.Multiplayer.Fork", "rwmt.Multiplayer"));
        Assert.True(Refusal.Matches("rwmt.MultiplayerContinued", "rwmt.Multiplayer"));
        Assert.True(Refusal.Matches("rwmt.multiplayer_steam", "rwmt.Multiplayer"));
        Assert.False(Refusal.Matches("rwmt.OtherMod", "rwmt.Multiplayer"));
        Assert.False(Refusal.Matches("someone.Multiplayer", "rwmt.Multiplayer"));
        Assert.Equal(new List<string> { "rwmt.Multiplayer.Fork" }, Refusal.Overlaps(new[] { "ludeon.rimworld", "rwmt.Multiplayer.Fork" }, new[] { "rwmt.Multiplayer" }));
    }

    private static HashSet<string> Check(string path, string format)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;
        Assert.Equal(format, root.GetProperty("format").GetString());
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty entry in root.GetProperty("mods").EnumerateObject())
        {
            string where = $"{Path.GetFileName(path)} {entry.Name}";
            JsonElement value = entry.Value;
            Assert.True(value.TryGetProperty("class", out JsonElement cls) && cls.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(cls.GetString()), $"{where} has no class");
            Assert.True(value.TryGetProperty("status", out JsonElement status) && status.ValueKind == JsonValueKind.String && Statuses.Contains(status.GetString()), $"{where} has a status outside overlap, watch, cleared, unchecked and refuse");
            Assert.True(value.TryGetProperty("note", out JsonElement note) && note.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(note.GetString()), $"{where} has no note");
            Assert.True(ids.Add(entry.Name), $"{where} repeats a package id that another entry matches case-insensitively");
        }
        return ids;
    }
}
