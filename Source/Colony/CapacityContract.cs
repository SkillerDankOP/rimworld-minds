using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace WaylithMinds.Colony;

internal sealed class CapacityContract
{
    internal static CapacityContract Current { get; private set; }
    internal static string Hash { get; private set; }
    public string Format { get; set; }
    public int ScanIntervalTicks { get; set; }
    public int PersistenceTicks { get; set; }
    public int RetryTicks { get; set; }
    public int TimeoutTicks { get; set; }
    public int MaxItems { get; set; }
    public int MaxMapThings { get; set; }
    public int MaxStorageCells { get; set; }
    public int MaxGroups { get; set; }
    public int MaxSiteChecks { get; set; }
    public int SiteRadius { get; set; }
    public int MaxAddedCells { get; set; }
    public int MaxBuildingDefs { get; set; }
    public int MaxMaterialOptions { get; set; }
    public int MaxNodes { get; set; }
    public int MaxOwnedDestinations { get; set; }
    public int MaxSourceChecks { get; set; }
    public int MaxBenches { get; set; }
    public int MaxRecipes { get; set; }
    public int MaxBillCount { get; set; }
    public int MaxProductionOptions { get; set; }
    public int ProductionObserveTicks { get; set; }
    public float LandCost { get; set; }
    public float ScarcityWeight { get; set; }
    public float MaterialCost { get; set; }
    public float EffortScaleTicks { get; set; }
    public float ZoneCost { get; set; }
    public float ReuseFactor { get; set; }
    public float ConstructionCost { get; set; }
    public float BillCost { get; set; }
    public float TravelCost { get; set; }
    public float UrgentDemand { get; set; }
    public List<string> AcuteMetrics { get; set; }
    public int OverrunWindow { get; set; }
    public int MaxPlans { get; set; }
    public Dictionary<string, int> DomainPlans { get; set; }
    public AcquisitionLimits Acquisition { get; set; }
    public ShelterLimits Shelter { get; set; }
    public PowerLimits Power { get; set; }
    public InfirmaryLimits Infirmary { get; set; }

    internal int PlansFor(string domain) => DomainPlans.GetValueOrDefault(domain, 1);

    internal static void Load(string root)
    {
        Current = null;
        byte[] bytes = ContractFiles.Read(Path.Combine(root, "Minds", "capacity_contract.json"));
        CapacityContract loaded = JsonSerializer.Deserialize<CapacityContract>(bytes, ColonyDecisionContract.Json);
        if (loaded?.Format != "minds-capacity-v1" || new[] { loaded.ScanIntervalTicks, loaded.PersistenceTicks, loaded.RetryTicks,
            loaded.TimeoutTicks, loaded.MaxItems, loaded.MaxMapThings, loaded.MaxStorageCells, loaded.MaxGroups,
            loaded.MaxSiteChecks, loaded.SiteRadius, loaded.MaxAddedCells, loaded.MaxBuildingDefs, loaded.MaxMaterialOptions,
            loaded.MaxNodes, loaded.MaxOwnedDestinations, loaded.MaxSourceChecks, loaded.MaxBenches, loaded.MaxRecipes,
            loaded.MaxBillCount, loaded.MaxProductionOptions, loaded.ProductionObserveTicks, loaded.OverrunWindow }.Any(n => n <= 0)
            || loaded.AcuteMetrics == null || loaded.AcuteMetrics.Count == 0 || loaded.AcuteMetrics.Any(string.IsNullOrWhiteSpace)
            || new[] { loaded.LandCost, loaded.ScarcityWeight, loaded.MaterialCost, loaded.EffortScaleTicks, loaded.ZoneCost,
                loaded.ConstructionCost, loaded.BillCost, loaded.TravelCost, loaded.UrgentDemand, loaded.ReuseFactor }.Any(n => !float.IsFinite(n) || n <= 0)
            || loaded.UrgentDemand > 1 || loaded.MaxNodes > 128 || loaded.Acquisition?.Valid != true || loaded.Shelter?.Valid != true || loaded.Power?.Valid != true || loaded.Infirmary?.Valid != true
            || loaded.MaxPlans <= 0 || loaded.DomainPlans == null || loaded.DomainPlans.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value <= 0 || p.Value > loaded.MaxPlans)) throw new InvalidDataException("invalid capacity contract");
        Current = loaded;
        Hash = Convert.ToHexString(SHA256.HashData(bytes));
    }
}

internal sealed class AcquisitionLimits
{
    public int TimeoutTicks { get; set; }
    public int MaxDepth { get; set; }
    public int MaxExpansions { get; set; }
    public int MaxTargets { get; set; }
    public int MaxDemands { get; set; }
    public int MaxAlternatives { get; set; }
    public int MaxStalls { get; set; }
    public int MaxIneffective { get; set; }
    public int WantTicks { get; set; }
    public int ReleaseTicks { get; set; }
    public float MaxCost { get; set; }
    public float HarvestCost { get; set; }
    public float HuntCost { get; set; }
    public float TradeCost { get; set; }
    public float UnlockCost { get; set; }
    public float SowCost { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => new[] { TimeoutTicks, MaxDepth, MaxExpansions, MaxTargets, MaxDemands, MaxAlternatives, MaxStalls, MaxIneffective, WantTicks, ReleaseTicks }.All(n => n > 0)
        && new[] { MaxCost, HarvestCost, HuntCost, TradeCost, UnlockCost, SowCost }.All(n => float.IsFinite(n) && n > 0);
}

internal sealed class InfirmaryLimits
{
    public float MinCleanliness { get; set; }
    public float NearQuarters { get; set; }
    public float MinTemperature { get; set; }
    public float LampRadius { get; set; }
    public float FuelDays { get; set; }
    public float HorizonDays { get; set; }
    public float FitTicks { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => new[] { MinCleanliness, MinTemperature }.All(float.IsFinite)
        && new[] { NearQuarters, LampRadius, FuelDays, HorizonDays, FitTicks }.All(n => float.IsFinite(n) && n > 0);
}

internal sealed class PowerLimits
{
    public float UnitWatts { get; set; }
    public float Margin { get; set; }
    public float WindShare { get; set; }
    public int ShedTicks { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => ShedTicks > 0 && new[] { UnitWatts, Margin, WindShare }.All(n => float.IsFinite(n) && n > 0) && Margin >= 1 && WindShare <= 1;
}

internal sealed class ShelterLimits
{
    public float HorizonDays { get; set; }
    public float Margin { get; set; }
    public float LeadDays { get; set; }
    public float WorkSafety { get; set; }
    public float FuelReserveDays { get; set; }
    public float StretchCapDays { get; set; }
    public float MinBuildShare { get; set; }
    public int RateWindowTicks { get; set; }
    public int AssessTicks { get; set; }
    public int SecureTicks { get; set; }
    public int LendBuilders { get; set; }
    public int MaxHeatDevices { get; set; }
    public int CellsPerSleeper { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => new[] { RateWindowTicks, AssessTicks, SecureTicks, LendBuilders, MaxHeatDevices, CellsPerSleeper }.All(n => n > 0)
        && new[] { HorizonDays, Margin, LeadDays, WorkSafety, FuelReserveDays, StretchCapDays, MinBuildShare }.All(n => float.IsFinite(n) && n > 0) && MinBuildShare <= 1;
}
