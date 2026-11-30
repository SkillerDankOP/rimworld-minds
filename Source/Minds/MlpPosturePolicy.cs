using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Verse;

namespace WaylithMinds.Minds;

internal sealed class MlpPosturePolicy : IPosturePolicy
{
    private const double SelfTestTolerance = 1e-4;
    private static readonly string[] Activations = { "tanh", "relu", "none" };

    private sealed class Layer
    {
        internal double[][] W;
        internal double[] B;
        internal string Act;
    }

    private readonly double[] mean;
    private readonly double[] std;
    private readonly Layer[] layers;
    private static double[] buffer0 = Array.Empty<double>();
    private static double[] buffer1 = Array.Empty<double>();
    private static float[] logits = Array.Empty<float>();

    internal string Source { get; }
    internal float Temperature { get; }
    internal float StickinessLogit { get; }
    internal double SelfTestError { get; private set; }

    internal string Summary =>
        $"{Source}: layers {string.Join("-", new[] { mean.Length }.Concat(layers.Select(l => l.B.Length)))} " +
        $"({string.Join(",", layers.Select(l => l.Act))}), temperature {Temperature:0.###}, stickiness_logit {StickinessLogit:0.###}, " +
        $"self_test passed with max logit diff {SelfTestError:0.###e+0} (limit {SelfTestTolerance:0e+0})";

    private MlpPosturePolicy(string source, double[] mean, double[] std, Layer[] layers, float temperature, float stickinessLogit)
    {
        Source = source;
        this.mean = mean;
        this.std = std;
        this.layers = layers;
        Temperature = temperature;
        StickinessLogit = stickinessLogit;
    }

    public int Decide(float[] obs, Pawn pawn)
    {
        long started = HookTimer.Start(Hook.Policy);
        try
        {
            double[] output = Forward(obs, obs.Length);
            int width = layers[layers.Length - 1].B.Length;
            if (logits.Length != width)
            {
                logits = new float[width];
            }
            for (int a = 0; a < width; a++)
            {
                logits[a] = (float)output[a];
            }
            return PosturePolicies.Sample(PosturePolicies.ApplyStickiness(logits, pawn, StickinessLogit), pawn);
        }
        finally
        {
            HookTimer.Stop(Hook.Policy, started);
        }
    }

    private double[] Forward(float[] obs, int length)
    {
        double[] x = Scaled(length);
        for (int i = 0; i < length; i++)
        {
            x[i] = (obs[i] - mean[i]) / std[i];
        }
        return Run(x);
    }

    private double[] Forward(double[] obs)
    {
        double[] x = Scaled(obs.Length);
        for (int i = 0; i < obs.Length; i++)
        {
            x[i] = (obs[i] - mean[i]) / std[i];
        }
        return Run(x);
    }

    private double[] Scaled(int length)
    {
        if (length != mean.Length)
        {
            throw new ArgumentException($"mlp posture policy expects {mean.Length} observations, got {length}");
        }
        return Rent(0, length);
    }

    private double[] Run(double[] x)
    {
        for (int l = 0; l < layers.Length; l++)
        {
            Layer layer = layers[l];
            double[] y = Rent(1 - (l % 2), layer.B.Length);
            for (int o = 0; o < layer.B.Length; o++)
            {
                double[] row = layer.W[o];
                double sum = layer.B[o];
                for (int i = 0; i < row.Length; i++)
                {
                    sum += row[i] * x[i];
                }
                y[o] = layer.Act switch
                {
                    "tanh" => Math.Tanh(sum),
                    "relu" => Math.Max(sum, 0.0),
                    _ => sum,
                };
            }
            x = y;
        }
        return x;
    }

    private static double[] Rent(int slot, int length)
    {
        double[] buffer = slot == 0 ? buffer0 : buffer1;
        if (buffer.Length >= length)
        {
            return buffer;
        }
        buffer = new double[length];
        if (slot == 0)
        {
            buffer0 = buffer;
        }
        else
        {
            buffer1 = buffer;
        }
        return buffer;
    }

    internal static MlpPosturePolicy Load(string modRoot)
    {
        if (!PostureContract.Loaded)
        {
            throw new InvalidOperationException("the posture contract did not load, see the earlier error");
        }
        string contractPath = Path.Combine(modRoot, "Minds", "posture_contract.json");
        string path = Path.Combine(modRoot, "Minds", "posture_policy.json");
        string format;
        int obsDim;
        int actDim;
        using (JsonDocument contract = JsonDocument.Parse(File.ReadAllText(contractPath)))
        {
            JsonElement export = Prop(contract.RootElement, "export", contractPath);
            format = Text(export, "format", contractPath);
            obsDim = Prop(export, "obs_dim", contractPath).GetInt32();
            actDim = Prop(export, "act_dim", contractPath).GetInt32();
        }
        if (obsDim != PostureContract.ObsDim || actDim != PostureContract.ActionCount)
        {
            throw new InvalidDataException($"{contractPath}: export obs_dim {obsDim} and act_dim {actDim} disagree with {PostureContract.ObsDim} observations and {PostureContract.ActionCount} actions");
        }
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"{path} is missing, run trainer/export_to_mod.py");
        }
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;
        string fileFormat = Text(root, "format", path);
        if (fileFormat != format)
        {
            throw new InvalidDataException($"{path}: format {fileFormat}, expected {format}");
        }
        Dim(root, "obs_dim", obsDim, path);
        Dim(root, "act_dim", actDim, path);
        double[] mean = Vector(root, "obs_mean", obsDim, path);
        double[] std = Vector(root, "obs_std", obsDim, path);
        if (std.Any(s => !(s > 0.0)))
        {
            throw new InvalidDataException($"{path}: obs_std must be positive");
        }
        var layers = new List<Layer>();
        int width = obsDim;
        foreach (JsonElement entry in ListProp(root, "layers", path).EnumerateArray())
        {
            string where = $"{path}: layer {layers.Count}";
            JsonElement rows = ListProp(entry, "w", where);
            var w = new double[rows.GetArrayLength()][];
            int o = 0;
            foreach (JsonElement row in rows.EnumerateArray())
            {
                w[o] = Numbers(row, width, $"{where} w row {o}");
                o++;
            }
            string act = Text(entry, "act", where);
            if (!Activations.Contains(act))
            {
                throw new InvalidDataException($"{where}: act {act}, expected tanh, relu or none");
            }
            layers.Add(new Layer { W = w, B = Vector(entry, "b", w.Length, where), Act = act });
            width = w.Length;
        }
        if (layers.Count == 0 || width != actDim)
        {
            throw new InvalidDataException($"{path}: layers must end in {actDim} outputs, got {(layers.Count == 0 ? "no layers" : width.ToString())}");
        }
        float temperature = (float)Scalar(root, "temperature", path);
        if (!(temperature > 0f))
        {
            throw new InvalidDataException($"{path}: temperature must be positive");
        }
        var policy = new MlpPosturePolicy(path, mean, std, layers.ToArray(), temperature, (float)Scalar(root, "stickiness_logit", path));
        JsonElement selfTest = Prop(root, "self_test", path);
        double[] want = Vector(selfTest, "logits", actDim, $"{path}: self_test");
        double[] got = policy.Forward(Vector(selfTest, "obs", obsDim, $"{path}: self_test"));
        policy.SelfTestError = want.Zip(got, (a, b) => Math.Abs(a - b)).Max();
        if (!(policy.SelfTestError <= SelfTestTolerance))
        {
            throw new InvalidDataException($"{path}: self_test failed, recomputed logits [{string.Join(", ", got.Select(v => v.ToString("0.######")))}] differ from the exported [{string.Join(", ", want.Select(v => v.ToString("0.######")))}] by up to {policy.SelfTestError:g4}, limit {SelfTestTolerance:0e+0}");
        }
        return policy;
    }

    private static JsonElement Prop(JsonElement parent, string name, string where)
    {
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement value)
            ? value
            : throw new InvalidDataException($"{where}: missing {name}");
    }

    private static JsonElement ListProp(JsonElement parent, string name, string where)
    {
        JsonElement value = Prop(parent, name, where);
        return value.ValueKind == JsonValueKind.Array ? value : throw new InvalidDataException($"{where}: {name} must be a list");
    }

    private static string Text(JsonElement parent, string name, string where)
    {
        JsonElement value = Prop(parent, name, where);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : throw new InvalidDataException($"{where}: {name} must be a string");
    }

    private static void Dim(JsonElement parent, string name, int expected, string where)
    {
        JsonElement value = Prop(parent, name, where);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int got) || got != expected)
        {
            throw new InvalidDataException($"{where}: {name} {value.GetRawText()}, the contract expects {expected}");
        }
    }

    private static double Scalar(JsonElement parent, string name, string where)
    {
        JsonElement value = Prop(parent, name, where);
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double d) && double.IsFinite(d)
            ? d
            : throw new InvalidDataException($"{where}: {name} must be a finite number");
    }

    private static double[] Vector(JsonElement parent, string name, int length, string where)
    {
        return Numbers(ListProp(parent, name, where), length, $"{where} {name}");
    }

    private static double[] Numbers(JsonElement list, int length, string where)
    {
        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() != length)
        {
            throw new InvalidDataException($"{where}: expected a list of {length} numbers");
        }
        var result = new double[length];
        int k = 0;
        foreach (JsonElement item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out result[k]) || !double.IsFinite(result[k]))
            {
                throw new InvalidDataException($"{where}: entry {k} is not a finite number");
            }
            k++;
        }
        return result;
    }
}
