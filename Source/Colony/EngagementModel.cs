using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace WaylithMinds.Colony;

internal sealed class EngagementFeature
{
    public string Name { get; set; }
    public string Transform { get; set; }
}

internal sealed class EngagementContract
{
    public string Format { get; set; }
    public string Def { get; set; }
    public string ModelFormat { get; set; }
    public List<string> Actions { get; set; }
    public List<string> Contexts { get; set; }
    public List<string> Heads { get; set; }
    public Dictionary<string, float> Utility { get; set; }
    public int HorizonTicks { get; set; }
    public float Exploration { get; set; }
    public float EnvelopeTolerance { get; set; }
    public int MinimumActionSamples { get; set; }
    public double SelfTestTolerance { get; set; }
    public int SegmentsPerEncounter { get; set; }
    public int LogLimit { get; set; }
    public List<EngagementFeature> Features { get; set; }

    internal bool Valid => Format == "minds-engagement-contract-v1" && !string.IsNullOrWhiteSpace(ModelFormat)
        && Actions != null && Actions.SequenceEqual(new[] { Engagement.Engage, Engagement.Retreat })
        && Contexts != null && Contexts.SequenceEqual(new[] { Engagement.Wild, Engagement.Tame })
        && Heads?.Count > 0 && Heads.Distinct().Count() == Heads.Count && Utility != null && Utility.Keys.ToHashSet().SetEquals(Heads)
        && Utility.Values.All(float.IsFinite) && HorizonTicks > 0 && Exploration is >= 0 and <= 1
        && float.IsFinite(EnvelopeTolerance) && EnvelopeTolerance >= 0 && MinimumActionSamples > 0
        && SelfTestTolerance is > 0 and < 1 && SegmentsPerEncounter > 0 && LogLimit > 0
        && Features?.Count is > 0 and <= 64 && Features.All(f => !string.IsNullOrWhiteSpace(f?.Name) && f.Transform is "linear" or "log1p")
        && Features.Select(f => f.Name).Distinct().Count() == Features.Count && Features.All(f => Wildlife.FeatureNames.Contains(f.Name));
}

internal sealed class EngagementHead
{
    public double[] Weights { get; set; }
    public double Bias { get; set; }
    public double Scale { get; set; }
    public double Offset { get; set; }
}

internal sealed class EngagementActionModel
{
    public int Samples { get; set; }
    public double[] Minimum { get; set; }
    public double[] Maximum { get; set; }
    public Dictionary<string, EngagementHead> Heads { get; set; }
}

internal sealed class EngagementSelfTest
{
    public double[] Features { get; set; }
    public Dictionary<string, Dictionary<string, double>> Probabilities { get; set; }
    public string Choice { get; set; }
}

internal sealed class EngagementModelFile
{
    public string Format { get; set; }
    public string ContractHash { get; set; }
    public string Id { get; set; }
    public bool Promoted { get; set; }
    public List<string> Contexts { get; set; }
    public List<string> Features { get; set; }
    public double[] Mean { get; set; }
    public double[] Std { get; set; }
    public Dictionary<string, EngagementActionModel> Actions { get; set; }
    public EngagementSelfTest SelfTest { get; set; }
    public JsonElement Evidence { get; set; }
}

internal sealed class EngagementChoice
{
    internal string Action;
    internal string Status;
    internal Dictionary<string, Dictionary<string, double>> Probabilities;
    internal Dictionary<string, double> Utility;
}

internal static class Engagement
{
    internal const string Engage = "engage";
    internal const string Retreat = "retreat";
    internal const string Wild = "wild";
    internal const string Tame = "tame";
    internal const string Margins = "margins";
    internal const string Shadow = "shadow";
    internal const string Explore = "explore";
    internal const string Decide = "model";
    private static readonly string[] Modes = { Margins, Shadow, Explore, Decide };

    internal static EngagementContract Contract { get; private set; }
    internal static string ContractHash { get; private set; }
    internal static EngagementModelFile Model { get; private set; }
    internal static string LoadStatus { get; private set; } = "not_loaded";
    internal static string LoadError { get; private set; }
    private static string modeOverride;
    private static bool loaded;

    internal static string Mode => modeOverride ?? (Model?.Promoted == true ? Decide : Shadow);

    internal static bool Ready
    {
        get
        {
            if (!loaded)
            {
                loaded = true;
                try
                {
                    Load(Verse.LoadedModManager.GetMod<MindsMod>().Content.RootDir);
                    if (LoadStatus == "rejected_model") Verse.Log.Warning($"{MindsMod.Tag} engagement model rejected; wildlife uses the margins: {LoadError}");
                }
                catch (Exception error) when (error is IOException or InvalidDataException or JsonException or NullReferenceException)
                {
                    Contract = null;
                    LoadStatus = "contract_rejected";
                    LoadError = error.Message;
                    Verse.Log.Warning($"{MindsMod.Tag} engagement contract rejected; wildlife uses the margins only: {error.Message}");
                }
                if (Gym.GymBoot.Active && Environment.GetEnvironmentVariable("MINDS_ENGAGEMENT") is { Length: > 0 } mode) SetMode(mode);
            }
            return Contract != null;
        }
    }

    internal static void Load(string root)
    {
        loaded = true;
        Contract = null;
        Model = null;
        LoadError = null;
        string contractPath = Path.Combine(root, "Minds", "engagement_contract.json");
        byte[] bytes = ContractFiles.Read(contractPath);
        EngagementContract contract = JsonSerializer.Deserialize<EngagementContract>(bytes, ColonyDecisionContract.Json);
        if (contract?.Valid != true) throw new InvalidDataException($"invalid engagement contract: {contractPath}");
        Contract = contract;
        ContractHash = Convert.ToHexString(SHA256.HashData(bytes));
        LoadStatus = "margins_only";
        string path = Path.Combine(root, "Minds", "engagement_model.json");
        if (!File.Exists(path)) return;
        try
        {
            Model = Restore(File.ReadAllText(path));
            LoadStatus = "loaded";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or ArgumentException)
        {
            Model = null;
            LoadStatus = "rejected_model";
            LoadError = error.Message;
        }
    }

    internal static EngagementModelFile Restore(string json)
    {
        EngagementContract c = Contract ?? throw new InvalidOperationException("engagement contract not loaded");
        EngagementModelFile model = JsonSerializer.Deserialize<EngagementModelFile>(json, ColonyDecisionContract.Json);
        int n = c.Features.Count;
        if (model?.Format != c.ModelFormat) throw new InvalidDataException($"engagement model format {model?.Format}, expected {c.ModelFormat}");
        if (model.ContractHash != ContractHash) throw new InvalidDataException("engagement model was trained on another contract");
        if (model.Contexts == null || model.Contexts.Count == 0 || model.Contexts.Any(x => !c.Contexts.Contains(x)) || model.Contexts.Distinct().Count() != model.Contexts.Count)
            throw new InvalidDataException("engagement model contexts differ from the contract");
        if (string.IsNullOrWhiteSpace(model.Id) || model.Features == null || !model.Features.SequenceEqual(c.Features.Select(f => f.Name)))
            throw new InvalidDataException("engagement model features differ from the contract");
        if (!Finite(model.Mean, n) || !Finite(model.Std, n) || model.Std.Any(s => !(s > 0))) throw new InvalidDataException("engagement model scaling is invalid");
        if (model.Actions == null || !model.Actions.Keys.ToHashSet().SetEquals(c.Actions)) throw new InvalidDataException("engagement model actions differ from the contract");
        foreach ((string action, EngagementActionModel a) in model.Actions)
        {
            if (a == null || a.Samples <= 0 || !Finite(a.Minimum, n) || !Finite(a.Maximum, n) || Enumerable.Range(0, n).Any(i => a.Minimum[i] > a.Maximum[i])
                || a.Heads == null || !a.Heads.Keys.ToHashSet().SetEquals(c.Heads)
                || a.Heads.Values.Any(h => h == null || !Finite(h.Weights, n) || !double.IsFinite(h.Bias) || !double.IsFinite(h.Scale) || !(h.Scale > 0) || !double.IsFinite(h.Offset)))
                throw new InvalidDataException($"engagement model action {action} is invalid");
        }
        EngagementSelfTest test = model.SelfTest;
        if (test == null || !Finite(test.Features, n) || test.Probabilities == null || !test.Probabilities.Keys.ToHashSet().SetEquals(c.Actions)
            || test.Probabilities.Values.Any(p => p == null || !p.Keys.ToHashSet().SetEquals(c.Heads)) || !c.Actions.Contains(test.Choice))
            throw new InvalidDataException("engagement model self_test is incomplete");
        Dictionary<string, Dictionary<string, double>> got = Probabilities(model, test.Features);
        double error = c.Actions.SelectMany(a => c.Heads.Select(h => Math.Abs(got[a][h] - test.Probabilities[a][h]))).Max();
        if (!(error <= c.SelfTestTolerance)) throw new InvalidDataException($"engagement model self_test differs by {error:g4}, limit {c.SelfTestTolerance:g4}");
        string choice = Best(Utility(got));
        if (choice != test.Choice) throw new InvalidDataException($"engagement model self_test chose {choice}, exported {test.Choice}");
        return model;
    }

    private static bool Finite(double[] values, int n) => values?.Length == n && values.All(double.IsFinite);

    internal static double Transform(string transform, double raw) => transform == "log1p" ? Math.Log(1 + Math.Max(0, raw)) : raw;

    internal static double[] Scaled(EngagementModelFile model, double[] raw)
    {
        var x = new double[raw.Length];
        for (int i = 0; i < raw.Length; i++) x[i] = (Transform(Contract.Features[i].Transform, raw[i]) - model.Mean[i]) / model.Std[i];
        return x;
    }

    internal static Dictionary<string, Dictionary<string, double>> Probabilities(EngagementModelFile model, double[] raw)
    {
        double[] x = Scaled(model, raw);
        var result = new Dictionary<string, Dictionary<string, double>>();
        foreach ((string action, EngagementActionModel a) in model.Actions)
        {
            var heads = new Dictionary<string, double>();
            foreach ((string name, EngagementHead h) in a.Heads)
            {
                double z = h.Bias;
                for (int i = 0; i < x.Length; i++) z += h.Weights[i] * x[i];
                heads[name] = 1 / (1 + Math.Exp(-(h.Scale * z + h.Offset)));
            }
            result[action] = heads;
        }
        return result;
    }

    internal static Dictionary<string, double> Utility(Dictionary<string, Dictionary<string, double>> probabilities) =>
        Contract.Actions.ToDictionary(a => a, a => Contract.Heads.Sum(h => Contract.Utility[h] * probabilities[a][h]));

    private static string Best(Dictionary<string, double> utility) => utility[Engage] > utility[Retreat] ? Engage : Retreat;

    internal static EngagementChoice Choose(double[] raw, string context = Wild, EngagementModelFile model = null)
    {
        model ??= Model;
        if (Contract == null || model == null) return new EngagementChoice { Status = "no_model" };
        var choice = new EngagementChoice { Probabilities = Probabilities(model, raw) };
        choice.Utility = Utility(choice.Probabilities);
        if (!model.Contexts.Contains(context)) { choice.Status = "out_of_support:context"; return choice; }
        double[] x = Scaled(model, raw);
        foreach (EngagementActionModel a in model.Actions.Values)
        {
            if (a.Samples < Contract.MinimumActionSamples) { choice.Status = "thin_support"; return choice; }
            for (int i = 0; i < x.Length; i++)
                if (x[i] < a.Minimum[i] - Contract.EnvelopeTolerance || x[i] > a.Maximum[i] + Contract.EnvelopeTolerance) { choice.Status = "out_of_support:" + Contract.Features[i].Name; return choice; }
        }
        choice.Status = "ok";
        choice.Action = Best(choice.Utility);
        return choice;
    }

    internal static void SetMode(string mode, string json = null)
    {
        if (!Gym.GymBoot.Active) throw new InvalidOperationException("engagement controls require gym");
        if (mode != null && !Modes.Contains(mode)) throw new ArgumentException($"unknown engagement mode {mode}");
        if (!Ready) throw new InvalidOperationException("engagement contract not loaded");
        if (json != null) { Model = Restore(json); LoadStatus = "loaded"; }
        modeOverride = mode;
    }

    internal static Dictionary<string, object> Status() => new()
    {
        ["mode"] = Ready ? Mode : Margins,
        ["status"] = LoadStatus,
        ["error"] = LoadError,
        ["model"] = Model?.Id,
        ["promoted"] = Model?.Promoted ?? false,
        ["contract_hash"] = ContractHash,
    };
}
