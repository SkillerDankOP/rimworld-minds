using System.Text.Json.Serialization;

namespace WaylithMinds.Gym;

internal sealed class GymRequest
{
    public int Port { get; set; }
    public string Mode { get; set; } = "generate";
    public string Save { get; set; }
    public int MapSize { get; set; }
    public int Colonists { get; set; }
    public string Seed { get; set; }
    public string Storyteller { get; set; }
    public string Scenario { get; set; }
    public string Biome { get; set; }
    public string Out { get; set; }
    public bool Telemetry { get; set; } = true;

    [JsonPropertyName("telemetry_text")]
    public bool TelemetryText { get; set; }

    [JsonPropertyName("storyteller_mode")]
    public bool? StorytellerMode { get; set; }
}
