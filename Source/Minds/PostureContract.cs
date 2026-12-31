using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WaylithMinds.Minds;

internal static class PostureContract
{
    private const string Note = "def";

    private static Dictionary<string, int> obsIndex;
    private static Dictionary<string, int> actionIndex;
    private static Dictionary<string, Dictionary<string, float>> fields;

    internal static bool Loaded { get; private set; }
    internal static int DecisionInterval { get; private set; }
    internal static int PostureJobExpiry { get; private set; }
    internal static float StickinessLogit { get; private set; }
    internal static float DangerRadius { get; private set; }
    internal static int CombatTimeout { get; private set; }
    internal static float TriageClearCells { get; private set; }
    internal static int SelfCareBleedTicks { get; private set; }
    internal static float SelfCarePainShock { get; private set; }
    internal static float SelfCareConsciousness { get; private set; }
    internal static string[] ObsNames { get; private set; }
    internal static float[] ObsLow { get; private set; }
    internal static float[] ObsHigh { get; private set; }
    internal static float[] ObsScale { get; private set; }
    internal static string[] ActionNames { get; private set; }
    internal static string[] Axes { get; private set; }
    internal static float AxisMin { get; private set; }
    internal static float AxisMax { get; private set; }
    internal static Dictionary<string, float[]> TraitAxes { get; private set; }
    internal static Dictionary<string, float[]> TraitAxesPerDegree { get; private set; }
    internal static Dictionary<string, float[]> StatOffsetAxes { get; private set; }
    internal static Dictionary<string, float[]> SkillGainAxes { get; private set; }
    internal static Dictionary<string, float[]> GeneAxes { get; private set; }
    internal static Dictionary<string, float[]> PreceptAxes { get; private set; }
    internal static float[] MoodBelowMinorBreak { get; private set; }
    internal static float[] PlayerRoleBias { get; private set; }
    internal static float[] HostileRoleBias { get; private set; }

    internal static int Hold { get; private set; }
    internal static int Advance { get; private set; }
    internal static int Charge { get; private set; }
    internal static int Fallback { get; private set; }
    internal static int Flee { get; private set; }
    internal static int HideTend { get; private set; }
    internal static int Rescue { get; private set; }
    internal static int Focus { get; private set; }

    internal static int ObsDim => ObsNames.Length;
    internal static int ActionCount => ActionNames.Length;

    internal static void Load(string modRoot)
    {
        string path = Path.Combine(modRoot, "Minds", "posture_contract.json");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;
        DecisionInterval = Positive(root, "decision_interval_ticks", path);
        PostureJobExpiry = Positive(root, "posture_job_expiry_ticks", path);
        StickinessLogit = root.GetProperty("stickiness_logit").GetSingle();
        DangerRadius = root.GetProperty("danger_radius_cells").GetSingle();
        CombatTimeout = Positive(root.GetProperty("engagement"), "combat_timeout_ticks", path);
        TriageClearCells = PositiveFloat(root.GetProperty("triage"), "hostile_clear_cells", path);
        JsonElement care = root.GetProperty("self_care");
        SelfCareBleedTicks = Positive(care, "bleed_out_ticks_at_or_below", path);
        SelfCarePainShock = PositiveFloat(care, "pain_shock_fraction_at_or_above", path);
        SelfCareConsciousness = PositiveFloat(care, "consciousness_at_or_below", path);
        fields = new Dictionary<string, Dictionary<string, float>>();

        List<JsonElement> obs = root.GetProperty("observation").EnumerateArray().OrderBy(o => o.GetProperty("i").GetInt32()).ToList();
        ObsNames = new string[obs.Count];
        ObsLow = new float[obs.Count];
        ObsHigh = new float[obs.Count];
        ObsScale = new float[obs.Count];
        obsIndex = new Dictionary<string, int>();
        for (int k = 0; k < obs.Count; k++)
        {
            JsonElement o = obs[k];
            if (o.GetProperty("i").GetInt32() != k)
            {
                throw new InvalidDataException($"{path}: observation indices must run 0..{obs.Count - 1} without gaps");
            }
            string name = o.GetProperty("name").GetString();
            ObsNames[k] = name;
            obsIndex[name] = k;
            JsonElement range = o.GetProperty("range");
            ObsLow[k] = range[0].GetSingle();
            ObsHigh[k] = range[1].GetSingle();
            fields[name] = NumericFields(o, "i");
            ObsScale[k] = fields[name].TryGetValue("scale", out float scale) ? scale : 1f;
            if (ObsScale[k] <= 0f)
            {
                throw new InvalidDataException($"{path}: observation {name} has a non-positive scale");
            }
        }

        List<JsonElement> actions = root.GetProperty("actions").EnumerateArray().OrderBy(a => a.GetProperty("id").GetInt32()).ToList();
        ActionNames = new string[actions.Count];
        actionIndex = new Dictionary<string, int>();
        for (int k = 0; k < actions.Count; k++)
        {
            if (actions[k].GetProperty("id").GetInt32() != k)
            {
                throw new InvalidDataException($"{path}: action ids must run 0..{actions.Count - 1} without gaps");
            }
            string name = actions[k].GetProperty("name").GetString();
            ActionNames[k] = name;
            actionIndex[name] = k;
            fields[name] = NumericFields(actions[k], "id");
        }
        Hold = Action("HOLD");
        Advance = Action("ADVANCE");
        Charge = Action("CHARGE");
        Fallback = Action("FALLBACK");
        Flee = Action("FLEE");
        HideTend = Action("HIDE_TEND");
        Rescue = Action("RESCUE");
        Focus = Action("FOCUS");

        Axes = root.GetProperty("temperament_axes").EnumerateArray().Select(a => a.GetString()).ToArray();
        JsonElement axisRange = root.GetProperty("temperament_range");
        AxisMin = axisRange[0].GetSingle();
        AxisMax = axisRange[1].GetSingle();
        TraitAxes = AxisTable(root.GetProperty("temperament_traits"), path);
        TraitAxesPerDegree = AxisTable(root.GetProperty("temperament_traits_per_degree"), path);
        StatOffsetAxes = AxisTable(root.GetProperty("temperament_stat_offsets"), path);
        SkillGainAxes = AxisTable(root.GetProperty("temperament_skill_gains"), path);
        GeneAxes = AxisTable(root.GetProperty("temperament_genes"), path);
        PreceptAxes = AxisTable(root.GetProperty("temperament_precepts"), path);
        UtilityPosturePolicy.Load(modRoot);
        Dictionary<string, float[]> mood = AxisTable(root.GetProperty("temperament_mood"), path);
        MoodBelowMinorBreak = mood.TryGetValue("below_minor_break", out float[] below) ? below : throw new InvalidDataException($"{path}: temperament_mood has no below_minor_break");
        Dictionary<string, float[]> roles = AxisTable(root.GetProperty("temperament_role_bias"), path);
        PlayerRoleBias = roles.TryGetValue("player", out float[] player) ? player : throw new InvalidDataException($"{path}: temperament_role_bias has no player entry");
        HostileRoleBias = roles.TryGetValue("hostile", out float[] hostile) ? hostile : throw new InvalidDataException($"{path}: temperament_role_bias has no hostile entry");
        Loaded = true;
    }

    internal static int Obs(string name)
    {
        return obsIndex.TryGetValue(name, out int i) ? i : throw new KeyNotFoundException($"posture contract has no observation {name}");
    }

    internal static int Action(string name)
    {
        return actionIndex.TryGetValue(name, out int i) ? i : throw new KeyNotFoundException($"posture contract has no action {name}");
    }

    internal static float Field(string entry, string key)
    {
        if (!fields.TryGetValue(entry, out Dictionary<string, float> values) || !values.TryGetValue(key, out float value))
        {
            throw new KeyNotFoundException($"posture contract entry {entry} has no field {key}");
        }
        return value;
    }

    private static int Positive(JsonElement root, string key, string path)
    {
        int value = root.GetProperty(key).GetInt32();
        return value > 0 ? value : throw new InvalidDataException($"{path}: {key} must be positive");
    }

    private static float PositiveFloat(JsonElement root, string key, string path)
    {
        float value = root.GetProperty(key).GetSingle();
        return value > 0f ? value : throw new InvalidDataException($"{path}: {key} must be positive");
    }

    private static Dictionary<string, float> NumericFields(JsonElement entry, string idKey)
    {
        var result = new Dictionary<string, float>();
        foreach (JsonProperty property in entry.EnumerateObject())
        {
            if (property.Name != idKey && property.Value.ValueKind == JsonValueKind.Number)
            {
                result[property.Name] = property.Value.GetSingle();
            }
        }
        return result;
    }

    private static Dictionary<string, float[]> AxisTable(JsonElement table, string path)
    {
        var result = new Dictionary<string, float[]>();
        foreach (JsonProperty entry in table.EnumerateObject())
        {
            if (entry.Name == Note)
            {
                continue;
            }
            var weights = new float[Axes.Length];
            foreach (JsonProperty axis in entry.Value.EnumerateObject())
            {
                if (axis.Name == Note)
                {
                    continue;
                }
                int a = Array.IndexOf(Axes, axis.Name);
                if (a < 0)
                {
                    throw new InvalidDataException($"{path}: {entry.Name} names unknown temperament axis {axis.Name}");
                }
                weights[a] = axis.Value.GetSingle();
            }
            result[entry.Name] = weights;
        }
        return result;
    }
}
