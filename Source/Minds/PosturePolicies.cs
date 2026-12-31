using System;
using UnityEngine;
using Verse;

namespace WaylithMinds.Minds;

public enum PostureMode
{
    Vanilla,
    Utility,
    Mlp,
}

[StaticConstructorOnStartup]
internal static class MlpPolicyStartup
{
    static MlpPolicyStartup()
    {
        PosturePolicies.LoadMlp();
    }
}

internal static class PosturePolicies
{
    private static readonly IPosturePolicy utility = new UtilityPosturePolicy();
    private static MlpPosturePolicy mlp;
    private static string mlpRefusal = "the mlp posture policy has not loaded yet";
    private static bool[] aggression;
    private static bool[] barred;

    private const float MinTemperature = 0.01f;

    internal static PostureMode Mode { get; private set; }
    internal static float Temperature { get; private set; }
    internal static (float[] Weights, float Total) LastSample { get; private set; }

    internal static bool Active => Mode != PostureMode.Vanilla && PostureContract.Loaded;

    internal static IPosturePolicy Current => Mode switch
    {
        PostureMode.Utility => utility,
        PostureMode.Mlp => mlp ?? throw new InvalidOperationException(mlpRefusal),
        _ => throw new InvalidOperationException("the vanilla posture mode makes no decisions"),
    };

    internal static void LoadMlp()
    {
        try
        {
            mlp = MlpPosturePolicy.Load(LoadedModManager.GetMod<MindsMod>().Content.RootDir);
            Log.Message($"{MindsMod.Tag} mlp posture policy loaded from {mlp.Summary}");
        }
        catch (Exception e)
        {
            mlp = null;
            mlpRefusal = $"mlp posture policy refused, the mlp mode falls back to utility: {e.Message}";
            Log.Error($"{MindsMod.Tag} {mlpRefusal}");
        }
        Apply(MindsMod.Settings);
    }

    internal static void Apply(MindsSettings settings)
    {
        Mode = settings.policyMode == PostureMode.Mlp && mlp == null ? PostureMode.Utility : settings.policyMode;
        Temperature = Mathf.Max(settings.temperature, MinTemperature);
    }

    internal static PostureMode Parse(string name)
    {
        return name switch
        {
            "vanilla" => PostureMode.Vanilla,
            "utility" => PostureMode.Utility,
            "mlp" => PostureMode.Mlp,
            _ => throw new ArgumentException($"unknown posture policy {name}, expected vanilla, utility or mlp"),
        };
    }

    internal static string Name(PostureMode mode)
    {
        return mode.ToString().ToLowerInvariant();
    }

    internal static void Set(PostureMode mode, float? temperature)
    {
        if (temperature.HasValue && !(temperature.Value >= MinTemperature))
        {
            throw new ArgumentException($"temperature must be at least {MinTemperature}, got {temperature.Value}");
        }
        if (mode == PostureMode.Mlp && mlp == null)
        {
            Mode = PostureMode.Utility;
            throw new InvalidOperationException(mlpRefusal);
        }
        Mode = mode;
        if (temperature.HasValue)
        {
            Temperature = temperature.Value;
        }
    }

    internal static void Restore(PostureMode mode, float temperature)
    {
        Mode = mode;
        Temperature = temperature;
    }

    internal static float[] ApplyStickiness(float[] logits, Pawn pawn, float bonus)
    {
        int current = pawn.Spawned ? CombatState.For(pawn.Map).CurrentPosture(pawn) : -1;
        if (current >= 0 && current < logits.Length)
        {
            logits[current] += bonus;
        }
        return logits;
    }

    internal static bool[] AggressionBarred(bool beatable)
    {
        if (beatable)
        {
            return null;
        }
        if (aggression == null || aggression.Length != PostureContract.ActionCount)
        {
            var bar = new bool[PostureContract.ActionCount];
            bar[PostureContract.Advance] = true;
            bar[PostureContract.Charge] = true;
            bar[PostureContract.Focus] = true;
            aggression = bar;
        }
        return aggression;
    }

    internal static bool[] HoldFire(bool allyDown)
    {
        bool[] bar = (bool[])AggressionBarred(false).Clone();
        bar[PostureContract.Hold] = true;
        bar[PostureContract.Fallback] = true;
        bar[PostureContract.Rescue] = !allyDown;
        return bar;
    }

    internal static bool[] Engaged(bool allyDown)
    {
        var bar = new bool[PostureContract.ActionCount];
        bar[PostureContract.Flee] = true;
        bar[PostureContract.Fallback] = true;
        bar[PostureContract.HideTend] = true;
        bar[PostureContract.Rescue] = !allyDown;
        return bar;
    }

    internal static bool[] PredatorBar(bool aggro, bool hunted, bool inReach, bool escapable, bool allyDown, bool armed)
    {
        if (!hunted)
        {
            return aggro ? AggressionBarred(false) : HoldFire(allyDown);
        }
        var bar = new bool[PostureContract.ActionCount];
        for (int a = 0; a < bar.Length; a++)
        {
            bar[a] = a != PostureContract.Flee;
        }
        if (inReach && !escapable)
        {
            bar[PostureContract.Hold] = !armed;
            bar[PostureContract.Charge] = false;
        }
        return bar;
    }

    internal static bool[] Bar(bool[] bar, int action)
    {
        var merged = bar == null ? new bool[PostureContract.ActionCount] : (bool[])bar.Clone();
        merged[action] = true;
        return Array.IndexOf(merged, false) >= 0 ? merged : bar;
    }

    internal static int Decide(float[] obs, Pawn pawn, bool[] bar)
    {
        barred = bar;
        try
        {
            return Current.Decide(obs, pawn);
        }
        finally
        {
            barred = null;
        }
    }

    internal static float[] Weights(float[] scores, bool[] bar, float temperature, out float total)
    {
        float max = float.MinValue;
        for (int a = 0; a < scores.Length; a++)
        {
            if (!Barred(bar, a))
            {
                max = Mathf.Max(max, scores[a]);
            }
        }
        var weights = new float[scores.Length];
        total = 0f;
        for (int a = 0; a < scores.Length; a++)
        {
            weights[a] = Barred(bar, a) ? 0f : Mathf.Exp((scores[a] - max) / temperature);
            total += weights[a];
        }
        return weights;
    }

    private static bool Barred(bool[] bar, int action)
    {
        return bar != null && action < bar.Length && bar[action];
    }

    internal static int Sample(float[] scores, Pawn pawn)
    {
        float[] weights = Weights(scores, barred, Temperature, out float total);
        LastSample = (weights, total);
        Rand.PushState(Gen.HashCombineInt(pawn.thingIDNumber, Find.TickManager.TicksGame));
        float pick;
        try
        {
            pick = Rand.Value * total;
        }
        finally
        {
            Rand.PopState();
        }
        for (int a = 0; a < weights.Length; a++)
        {
            pick -= weights[a];
            if (pick <= 0f)
            {
                return a;
            }
        }
        return weights.Length - 1;
    }
}
