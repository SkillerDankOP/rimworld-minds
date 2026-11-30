using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace WaylithMinds;

internal enum Hook
{
    Seam,
    SeamGate,
    ObsBuild,
    Policy,
    Record,
    Planner,
    Chronicle,
    Telemetry,
    Narrative,
}

internal static class HookTimer
{
    private static readonly string[] names = { "seam", "seam_gate", "obs_build", "policy", "record", "planner", "chronicle", "telemetry", "narrative" };
    private static readonly long[] counts = new long[names.Length];
    private static readonly long[] spent = new long[names.Length];
    private static readonly int[] open = new int[names.Length];
    private static int depth;
    private static long outermost;

    internal static long Start(Hook hook)
    {
        depth++;
        open[(int)hook]++;
        return Stopwatch.GetTimestamp();
    }

    internal static void Stop(Hook hook, long started)
    {
        long elapsed = Stopwatch.GetTimestamp() - started;
        int h = (int)hook;
        if (--open[h] == 0)
        {
            counts[h]++;
            spent[h] += elapsed;
        }
        if (--depth == 0)
        {
            outermost += elapsed;
        }
    }

    internal static void Reset()
    {
        Array.Clear(counts);
        Array.Clear(spent);
        outermost = 0;
    }

    internal static double TotalMs => Ms(outermost);

    internal static Dictionary<string, object> Report(double wallMs)
    {
        var report = new Dictionary<string, object>();
        for (int h = 0; h < names.Length; h++)
        {
            double ms = Ms(spent[h]);
            report[names[h]] = new Dictionary<string, object>
            {
                ["count"] = counts[h],
                ["ms"] = Math.Round(ms, 3),
                ["pct"] = Percent(ms, wallMs),
            };
        }
        return report;
    }

    internal static double Percent(double ms, double wallMs)
    {
        return wallMs > 0 ? Math.Round(100.0 * ms / wallMs, 4) : 0.0;
    }

    private static double Ms(long ticks)
    {
        return ticks * 1000.0 / Stopwatch.Frequency;
    }
}
