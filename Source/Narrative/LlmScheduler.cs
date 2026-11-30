using System;
using System.Collections.Generic;
using System.Linq;

namespace WaylithMinds.Narrative;

internal enum LlmPriority
{
    Manual,
    Event,
    Conversation,
    Nightly,
}

internal enum LlmAdmit
{
    Admitted,
    Shed,
    Coalesced,
}

internal sealed class LlmScheduler
{
    internal const double Smoothing = 0.25;
    internal const int LatencyWindow = 256;

    private readonly List<LlmRequest> queue = new();
    private readonly Dictionary<string, double> serviceMs = new();
    private readonly Queue<double> latencies = new();
    private readonly Queue<double> waits = new();

    internal int Workers = 1;
    internal int Busy;
    internal double TicksPerSecond;

    internal int Count => queue.Count;

    internal IReadOnlyList<LlmRequest> Queued => queue;

    internal bool Measured => serviceMs.Count > 0;

    internal static bool Sheddable(LlmPriority priority) => priority >= LlmPriority.Conversation;

    internal void Observe(string kind, double ms, double waitedMs)
    {
        serviceMs[kind] = serviceMs.TryGetValue(kind, out double old) ? old + Smoothing * (ms - old) : ms;
        Push(latencies, ms);
        Push(waits, waitedMs);
    }

    private static void Push(Queue<double> window, double value)
    {
        window.Enqueue(value);
        while (window.Count > LatencyWindow)
        {
            window.Dequeue();
        }
    }

    internal void ClearWindows()
    {
        latencies.Clear();
        waits.Clear();
    }

    internal double ServiceMs(string kind)
    {
        if (serviceMs.TryGetValue(kind, out double ms))
        {
            return ms;
        }
        return serviceMs.Count == 0 ? 0 : serviceMs.Values.Average();
    }

    internal double PredictMs(LlmPriority priority, string kind)
    {
        double ahead = queue.Where(r => r.Priority <= priority).Sum(r => ServiceMs(r.Kind));
        double running = Busy * ServiceMs(kind) / 2;
        return (ahead + running) / Math.Max(1, Workers) + ServiceMs(kind);
    }

    internal double TicksFor(double ms) => ms / 1000.0 * Math.Max(0, TicksPerSecond);

    internal LlmAdmit Admit(LlmRequest request)
    {
        if (!Sheddable(request.Priority))
        {
            return LlmAdmit.Admitted;
        }
        if (request.Pawns != null && queue.Any(r => r.Kind == request.Kind && r.Pawns != null && r.Pawns.Intersect(request.Pawns).Any()))
        {
            return LlmAdmit.Coalesced;
        }
        if (request.StaleTicks <= 0 || !Measured)
        {
            return LlmAdmit.Admitted;
        }
        return TicksFor(PredictMs(request.Priority, request.Kind)) > request.StaleTicks ? LlmAdmit.Shed : LlmAdmit.Admitted;
    }

    internal void Add(LlmRequest request)
    {
        queue.Add(request);
    }

    internal bool Stale(LlmRequest request, int gameTick)
    {
        if (request.Cancelled)
        {
            return true;
        }
        if (!Sheddable(request.Priority) || request.StaleTicks <= 0)
        {
            return false;
        }
        return gameTick - request.Tick + TicksFor(ServiceMs(request.Kind)) > request.StaleTicks;
    }

    internal LlmRequest Take(int gameTick, List<LlmRequest> dropped)
    {
        for (int i = queue.Count - 1; i >= 0; i--)
        {
            if (Stale(queue[i], gameTick))
            {
                dropped.Add(queue[i]);
                queue.RemoveAt(i);
            }
        }
        if (queue.Count == 0)
        {
            return null;
        }
        int best = 0;
        for (int i = 1; i < queue.Count; i++)
        {
            if (queue[i].Priority < queue[best].Priority)
            {
                best = i;
            }
        }
        LlmRequest next = queue[best];
        queue.RemoveAt(best);
        return next;
    }

    internal List<LlmRequest> RemoveWhere(Func<LlmRequest, bool> test)
    {
        List<LlmRequest> removed = queue.Where(test).ToList();
        queue.RemoveAll(removed.Contains);
        return removed;
    }

    internal static double Percentile(IEnumerable<double> values, double p)
    {
        List<double> sorted = values.OrderBy(v => v).ToList();
        if (sorted.Count == 0)
        {
            return 0;
        }
        int index = (int)Math.Ceiling(p * sorted.Count) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
    }

    internal double LatencyPercentile(double p) => Percentile(latencies, p);

    internal double WaitPercentile(double p) => Percentile(waits, p);

    internal IReadOnlyDictionary<string, double> ServiceByKind => serviceMs;
}
