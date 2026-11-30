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
    public int MaxPlans { get; set; }
    public Dictionary<string, int> DomainPlans { get; set; }
    public AcquisitionLimits Acquisition { get; set; }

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
            loaded.MaxBillCount, loaded.MaxProductionOptions, loaded.ProductionObserveTicks }.Any(n => n <= 0)
            || new[] { loaded.LandCost, loaded.ScarcityWeight, loaded.MaterialCost, loaded.EffortScaleTicks, loaded.ZoneCost,
                loaded.ConstructionCost, loaded.BillCost, loaded.TravelCost, loaded.UrgentDemand, loaded.ReuseFactor }.Any(n => !float.IsFinite(n) || n <= 0)
            || loaded.UrgentDemand > 1 || loaded.MaxNodes > 128 || loaded.Acquisition?.Valid != true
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

internal sealed class CapacityTarget
{
    public int Thing { get; set; }
    public string Def { get; set; }
    public int Count { get; set; }
    public string Kind { get; set; }
    public string Reason { get; set; }
    public List<string> Alternatives { get; set; }
    public string Builds { get; set; }
    public int[] Site { get; set; }
    public float? Value { get; set; }
}

internal sealed class CapacityLoad
{
    internal int Id, Count, StackLimit;
}

internal sealed class CapacitySlot
{
    internal string Id;
    internal int Representative, Count, Limit;
}

internal static class CapacityAllocation
{
    internal static Dictionary<int, int> Missing(IEnumerable<CapacityLoad> loads, List<CapacitySlot> slots,
        Func<int, string, bool> allows, Func<int, int, bool> stacks)
    {
        var missing = new Dictionary<int, int>();
        foreach (CapacityLoad load in loads)
        {
            int left = load.Count;
            foreach (CapacitySlot slot in slots)
            {
                if (left == 0) break;
                if (slot.Representative != 0 && !stacks(load.Id, slot.Representative) || !allows(load.Id, slot.Id)) continue;
                if (slot.Representative == 0) { slot.Representative = load.Id; slot.Limit = load.StackLimit; }
                int take = Math.Min(left, Math.Max(0, slot.Limit - slot.Count));
                slot.Count += take;
                left -= take;
            }
            missing[load.Id] = left;
        }
        return missing;
    }
}

internal sealed class CapacityNode
{
    public string Id { get; set; }
    public string Action { get; set; }
    public string Product { get; set; }
    public int Count { get; set; }
    public int? Target { get; set; }
    public string Stuff { get; set; }
    public int[] Cell { get; set; }
    public int Rotation { get; set; }
    public List<string> Requires { get; set; } = new();
    public List<int> Targets { get; set; }
    public string Measure { get; set; }
}

internal static class PrerequisiteGraph
{
    internal static List<CapacityNode> Order(IReadOnlyList<CapacityNode> nodes, int limit)
    {
        if (nodes == null || nodes.Count == 0 || nodes.Count > limit || nodes.Any(n => n == null || string.IsNullOrWhiteSpace(n.Id)
            || n.Requires == null || n.Requires.Distinct().Count() != n.Requires.Count)
            || nodes.Select(n => n.Id).Distinct().Count() != nodes.Count) throw new InvalidDataException("invalid prerequisite graph");
        var byId = nodes.ToDictionary(n => n.Id);
        var visiting = new HashSet<string>();
        var done = new HashSet<string>();
        var ordered = new List<CapacityNode>();
        foreach (CapacityNode node in nodes) Visit(node);
        return ordered;

        void Visit(CapacityNode node)
        {
            if (done.Contains(node.Id)) return;
            if (!visiting.Add(node.Id)) throw new InvalidDataException("cyclic prerequisites");
            foreach (string id in node.Requires)
            {
                if (!byId.TryGetValue(id, out CapacityNode dependency)) throw new InvalidDataException("missing prerequisite");
                Visit(dependency);
            }
            visiting.Remove(node.Id);
            done.Add(node.Id);
            ordered.Add(node);
        }
    }
}

internal sealed class CapacityObservation
{
    public string Domain { get; set; } = "storage";
    public int Tick { get; set; }
    public int RequiredSlots { get; set; }
    public int Deficit { get; set; }
    public int AwaitingHaul { get; set; }
    public int PolicyBlocked { get; set; }
    public bool Truncated { get; set; }
    public string Blocker { get; set; }
    public List<CapacityTarget> Targets { get; set; } = new();
}

internal sealed class CapacityProposal
{
    public string Domain { get; set; } = "storage";
    public string Action { get; set; }
    public int Zone { get; set; } = -1;
    public string Ownership { get; set; }
    public List<int[]> Cells { get; set; } = new();
    public List<CapacityNode> Nodes { get; set; } = new();
    public float Gain { get; set; }
    public float Cost { get; set; }
    public string Blocker { get; set; }
    public List<CapacityTarget> Targets { get; set; } = new();
    public Dictionary<string, int> Stock { get; set; } = new();
    public int LeadTicks { get; set; }
}

internal sealed class CapacityExecution
{
    public CapacityProposal Proposal { get; set; }
    public string Contract { get; set; }
    public int BaselineDeficit { get; set; }
    public int ObservedDeficit { get; set; }
    public int StoredUnits { get; set; }
    public int BaselineStoredUnits { get; set; }
    public int Destination { get; set; } = -1;
    public string DestinationKind { get; set; }
    public string DestinationBinding { get; set; }
    public Dictionary<string, string> Stages { get; set; } = new();
    public List<int> Resources { get; set; } = new();
    public List<int> HauledTargets { get; set; } = new();
    public List<WorkLease> WorkLeases { get; set; } = new();
    public bool HasIssued { get; set; }
    public int? Construction { get; set; }
    public string Bill { get; set; }
    public Dictionary<string, int> Baselines { get; set; } = new();
    public Dictionary<string, int> Delivered { get; set; } = new();
    public List<int[]> Claimed { get; set; } = new();
    public List<string> Measures { get; set; } = new();
    public string Failure { get; set; }

    internal void Bind(int id)
    {
        if (!Resources.Contains(id)) Resources.Add(id);
    }
}

internal static class CapacityClaims
{
    internal static string Conflict(IEnumerable<int[]> cells, IEnumerable<int> resources, IEnumerable<string> measures, IEnumerable<CapacityExecution> active)
    {
        var mine = cells.Select(c => (c[0], c[1])).ToHashSet();
        var ids = resources.ToHashSet();
        var made = measures.ToHashSet(StringComparer.Ordinal);
        foreach (CapacityExecution run in active)
        {
            if (run.Claimed.Any(c => mine.Contains((c[0], c[1])))) return "cell_claimed";
            if (run.Resources.Any(ids.Contains)) return "resource_claimed";
            if (run.Measures.Any(made.Contains)) return "measure_claimed";
        }
        return null;
    }
}

internal sealed class CapacityOwnership
{
    public int Id { get; set; }
    public string Kind { get; set; }
    public string Binding { get; set; }
}

internal sealed class CapacityState
{
    public int NextScan { get; set; }
    public Dictionary<string, int> DeficitSince { get; set; } = new();
    public CapacityObservation Observation { get; set; }
    public List<CapacityOwnership> Owned { get; set; } = new();
    public Dictionary<int, int> Stalls { get; set; } = new();
    public List<string> Ineffective { get; set; } = new();
    internal int productionTick = -1;
    internal CapacityObservation productionObservation;

    internal static CapacityState Restore(string json)
    {
        var state = JsonSerializer.Deserialize<CapacityState>(json, ColonyDecisionContract.Json) ?? throw new InvalidDataException("empty capacity state");
        AcquisitionLimits limits = CapacityContract.Current?.Acquisition;
        if (state.Stalls == null || state.Stalls.Count > (limits?.MaxStalls ?? 128) || state.Stalls.Any(p => p.Key <= 0 || p.Value < 0)
            || state.Ineffective == null || state.Ineffective.Count > (limits?.MaxIneffective ?? 128) || state.Ineffective.Any(string.IsNullOrWhiteSpace)
            || state.Ineffective.Distinct().Count() != state.Ineffective.Count) throw new InvalidDataException("invalid acquisition state");
        if (state.NextScan < 0 || state.DeficitSince == null
            || state.DeficitSince.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value < -(CapacityContract.Current?.PersistenceTicks ?? 0)) || state.Owned == null
            || state.Owned.Count > (CapacityContract.Current?.MaxOwnedDestinations ?? 128)
            || state.Owned.Any(o => o.Id < 0 || !new[] { "zone", "building" }.Contains(o.Kind) || string.IsNullOrWhiteSpace(o.Binding))
            || state.Owned.Select(o => (o.Kind, o.Id)).Distinct().Count() != state.Owned.Count) throw new InvalidDataException("invalid capacity ownership");
        return state;
    }
}
