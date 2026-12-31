using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using RimWorld;

namespace WaylithMinds.Colony;

internal sealed class StoresConfig
{
    internal static StoresConfig Current { get; private set; }
    internal static string Failure { get; private set; }

    public string Format { get; set; }
    public PassGroup Pass { get; set; }
    public LayoutGroup Layout { get; set; }
    public Dictionary<string, string> Priorities { get; set; }
    public FollowGroup Follow { get; set; }
    public HaulGroup Haul { get; set; }
    public OpenGroup Open { get; set; }
    public WildGroup Wild { get; set; }

    internal sealed class PassGroup
    {
        public string Def { get; set; }
        public int CadenceTicks { get; set; }
        public int FirstTicks { get; set; }
    }

    internal sealed class LayoutGroup
    {
        public string Def { get; set; }
        public float Radius { get; set; }
        public int SiteChecks { get; set; }
        public float Margin { get; set; }
        public int MinCells { get; set; }
        public int MaxCells { get; set; }
        public int ChunkCells { get; set; }
        public int GrowCells { get; set; }
        public float HarvestGrowth { get; set; }
        public float HazardClearance { get; set; }
    }

    internal sealed class FollowGroup
    {
        public string Def { get; set; }
        public List<string> Roofed { get; set; }
        public int MaxPillars { get; set; }
        public int InterimStacks { get; set; }
        public float InterimMinLoss { get; set; }
        public float BuiltShare { get; set; }
    }

    internal sealed class HaulGroup
    {
        public string Def { get; set; }
        public float LossScale { get; set; }
        public int CountScale { get; set; }
        public float Demand { get; set; }
        public float PromptLoss { get; set; }
        public int Prompts { get; set; }
        public int RetryTicks { get; set; }
    }

    internal sealed class OpenGroup
    {
        public string Def { get; set; }
        public int PerPass { get; set; }
        public int RetryTicks { get; set; }
    }

    internal sealed class WildGroup
    {
        public string Def { get; set; }
        public int WindowTicks { get; set; }
        public float MinNutrition { get; set; }
        public int AnimalTicks { get; set; }
    }

    internal const string Interim = "interim";
    internal const string Exposed = "exposed";

    internal StoragePriority Priority(string kind) => Enum.Parse<StoragePriority>(Priorities[kind]);

    internal static void Load(string root)
    {
        Current = null;
        byte[] bytes = ContractFiles.Read(Path.Combine(root, "Minds", "stores.json"));
        StoresConfig loaded = JsonSerializer.Deserialize<StoresConfig>(bytes, ColonyDecisionContract.Json);
        string[] kinds = StoreKinds.All.Append(Interim).Append(Exposed).ToArray();
        if (loaded?.Format != "minds-stores-v1" || loaded.Pass == null || loaded.Layout == null || loaded.Follow == null || loaded.Haul == null || loaded.Open == null || loaded.Wild == null
            || new[] { loaded.Pass.CadenceTicks, loaded.Pass.FirstTicks, loaded.Layout.SiteChecks, loaded.Layout.MinCells, loaded.Layout.MaxCells, loaded.Layout.ChunkCells, loaded.Layout.GrowCells,
                loaded.Follow.MaxPillars, loaded.Follow.InterimStacks, loaded.Haul.Prompts, loaded.Haul.CountScale, loaded.Haul.RetryTicks, loaded.Open.PerPass, loaded.Open.RetryTicks, loaded.Wild.WindowTicks, loaded.Wild.AnimalTicks }.Any(n => n <= 0)
            || new[] { loaded.Layout.Radius, loaded.Layout.Margin, loaded.Layout.HarvestGrowth, loaded.Layout.HazardClearance, loaded.Follow.InterimMinLoss, loaded.Follow.BuiltShare,
                loaded.Haul.LossScale, loaded.Haul.Demand, loaded.Haul.PromptLoss, loaded.Wild.MinNutrition }.Any(n => !float.IsFinite(n) || n <= 0)
            || loaded.Layout.MinCells > loaded.Layout.MaxCells || loaded.Follow.BuiltShare > 1 || loaded.Haul.Demand > 1 || loaded.Layout.HarvestGrowth > 1
            || loaded.Priorities == null || !kinds.All(k => loaded.Priorities.TryGetValue(k, out string p) && Enum.TryParse(p, out StoragePriority parsed) && parsed > StoragePriority.Unstored)
            || loaded.Follow.Roofed == null || loaded.Follow.Roofed.Any(k => !StoreKinds.All.Contains(k)))
            throw new InvalidDataException("invalid stores config");
        Current = loaded;
    }

    internal static void TryLoad(string root)
    {
        try { Load(root); Failure = null; }
        catch (Exception error) { Failure = error.Message; Verse.Log.Error($"{MindsMod.Tag} stores config failed to load; the colony lays out no stores: {error}"); }
    }
}
