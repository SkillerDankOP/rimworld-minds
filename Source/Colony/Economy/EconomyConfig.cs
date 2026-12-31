using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WaylithMinds.Colony.Economy;

public sealed class ProductionWeights
{
    public float ReconcileHours;
    public float RemoveAfterHours;
    public float SpareBelow;
    public float WorkHourCost;
    public int ScarceStock;
    public float ScarceFactor;
    public float ArmourMargin;
}

public sealed class LabourWeights
{
    public float RefreshHours;
    public int TopItems;
    public float BoostPerCost;
    public float BoostMax;
    public float CraftCap;
    public int SmallCraftNeed;
    public float HungryDays;
    public float FoodFloorDays;
    public float Shelter;
    public float ShelterFloorDays;
    public float Food;
    public float RotPerSilver;
    public float HaulPerItem;
    public int HaulCap;
    public float Build;
    public float BuildLateHours;
    public float RepairPerBuilding;
    public int RepairCap;
    public float Patient;
    public float CraftPerItem;
    public float Comfort;
    public float Growth;
    public int MaxThings;
}

public sealed class GrowthWeights
{
    public float CheckHours;
    public float SlackFloor;
    public float SlackHours;
    public float FoodDays;
    public float FoodCalm;
}

internal static class EconomyConfig
{
    internal const string FileName = "economy.json";
    internal const string Format = "minds-economy-v1";

    internal static ProductionWeights Production { get; private set; }
    internal static LabourWeights Labour { get; private set; }
    internal static GrowthWeights Growth { get; private set; }
    internal static bool Ready => Production != null && Labour != null && Growth != null;

    internal static void Load(string root)
    {
        Production = null;
        Labour = null;
        Growth = null;
        JsonObject doc = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "Minds", FileName)))?.AsObject() ?? throw new InvalidDataException(FileName + " is empty");
        if (doc["format"]?.GetValue<string>() != Format) throw new InvalidDataException($"{FileName} format is not {Format}");
        string[] unknown = doc.Select(p => p.Key).Except(new[] { "format", "production", "labour", "growth" }).ToArray();
        if (unknown.Length > 0) throw new InvalidDataException($"{FileName} has unknown groups {string.Join(", ", unknown)}");
        var production = Group<ProductionWeights>(doc, "production");
        var labour = Group<LabourWeights>(doc, "labour");
        var growth = Group<GrowthWeights>(doc, "growth");
        (Production, Labour, Growth) = (production, labour, growth);
    }

    private static T Group<T>(JsonObject doc, string name) where T : new()
    {
        JsonObject group = doc[name] as JsonObject ?? throw new InvalidDataException($"{FileName} lacks group {name}");
        var result = new T();
        FieldInfo[] fields = typeof(T).GetFields(BindingFlags.Public | BindingFlags.Instance);
        var keys = fields.ToDictionary(f => JsonNamingPolicy.SnakeCaseLower.ConvertName(f.Name), f => f);
        foreach ((string key, JsonNode value) in group)
        {
            if (!keys.TryGetValue(key, out FieldInfo field)) throw new InvalidDataException($"{FileName} {name}.{key} is no setting");
            object parsed = field.FieldType == typeof(int) ? (object)value!.GetValue<int>() : value!.GetValue<float>();
            if (parsed is float f && !float.IsFinite(f) || Convert.ToDouble(parsed) < 0d) throw new InvalidDataException($"{FileName} {name}.{key} must be a finite number of at least 0");
            field.SetValue(result, parsed);
        }
        string[] missing = keys.Keys.Where(k => !group.ContainsKey(k)).ToArray();
        if (missing.Length > 0) throw new InvalidDataException($"{FileName} {name} lacks {string.Join(", ", missing)}");
        return result;
    }
}
