using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using HarmonyLib;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Minds;

namespace WaylithMinds.Gym;

internal class GymSwitches
{
    public bool Telemetry { get; set; } = true;

    [JsonPropertyName("telemetry_text")]
    public bool TelemetryText { get; set; }

    [JsonPropertyName("llm_off")]
    public bool LlmOff { get; set; }
}

internal static class GymBoot
{
    private const string Developer = "WaylithMinds.Gym";

    internal static GymSwitches Request;
    internal static int SliceItems;
    internal static Action Patch;
    internal static Action PatchControls;

    internal static bool Active => Request != null;
    internal static bool LlmOff => Request?.LlmOff == true;

    internal static void TryLoad()
    {
        Assembly developer = LoadedModManager.RunningModsListForReading.SelectMany(mod => mod.assemblies.loadedAssemblies).FirstOrDefault(assembly => assembly.GetName().Name == Developer);
        developer?.GetType("WaylithMinds.GymMod.GymBoot", true).GetMethod("TryLoad", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
    }
}

[HarmonyPatch]
internal static class GymPatches
{
    private static bool Prepare()
    {
        GymBoot.Patch?.Invoke();
        return false;
    }
}

internal static class GymServer
{
    internal static readonly JsonSerializerOptions Json = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
}

internal static class GymOps
{
    internal static Dictionary<string, object> AxisMap(float[] axes)
    {
        var map = new Dictionary<string, object>();
        for (int a = 0; a < axes.Length; a++)
        {
            map[PostureContract.Axes[a]] = Math.Round(axes[a], 4);
        }
        return map;
    }
}

internal static class GymEpisode
{
    internal static Action<Pawn, PostureContext, int, float, float, float> Recorder;

    internal static void Record(Pawn pawn, PostureContext ctx, int action, float dealt, float taken, float ally) => Recorder?.Invoke(pawn, ctx, action, dealt, taken, ally);
}

internal static class RaidOps
{
    internal static Action<Map, int> Ticked;
    internal static Action<Pawn, int, int, string> Chosen;

    internal static void Tick(Map map, int now) => Ticked?.Invoke(map, now);

    internal static void Decided(Pawn pawn, int from, int to, string source) => Chosen?.Invoke(pawn, from, to, source);
}

internal static class DefenceOps
{
    internal static bool HardRaiders;

    internal static bool FightOn => HardRaiders && GymBoot.Active;
}

internal static class CapacityProbe
{
    internal static bool Enabled;
    internal static Func<ColonyMindComponent, bool> WorkReady;

    internal static bool Admits(string domain) => !Enabled || domain == "storage";

    internal static bool NativeWorkReady(ColonyMindComponent state) => WorkReady?.Invoke(state) != false;
}

internal static class CapabilityExecutionProbe
{
    internal static Map Only;
    internal static bool WorkEnabled;

    internal static bool Isolated(Map map) => GymBoot.Active && Only == map;
}

public class PopulationEvent
{
    internal int seq, tick, id, map, actor = -1, downAt = -1;
    internal string name, kind, detail, presence;
    internal bool carried, rescued, tended, playerFaction;
}
