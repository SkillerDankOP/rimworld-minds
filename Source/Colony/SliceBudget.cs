using System;
using System.Diagnostics;
using Verse;

namespace WaylithMinds.Colony;

internal sealed class SliceBudget
{
    internal const int Window = GenTicks.TickRareInterval / 2;
    private const double OverheadShare = 0.2;
    private double itemMs = -1, overheadMs;
    internal double WorstStepMs;
    internal int Passes;

    internal double ItemMs => itemMs;

    internal void Overhead(double ms)
    {
        overheadMs = overheadMs <= 0 ? ms : overheadMs * 0.8 + ms * 0.2;
    }

    internal int Run(int remaining, int deadline, int now, Func<bool> step)
    {
        if (remaining <= 0) return 0;
        int ticksLeft = Math.Max(1, deadline - now);
        int share = (int)Math.Ceiling(remaining / (double)ticksLeft);
        var clock = Stopwatch.StartNew();
        int done = 0;
        if (Gym.GymBoot.Active)
        {
            int count = Math.Min(remaining, Math.Max(share, Gym.GymBoot.SliceItems));
            while (done < count && step()) done++;
        }
        else
        {
            double budgetMs = itemMs <= 0 ? 0 : Math.Max(Math.Max(itemMs, overheadMs / OverheadShare), remaining * itemMs / ticksLeft);
            while (done < remaining && (done < share || clock.Elapsed.TotalMilliseconds < budgetMs))
            {
                if (!step()) break;
                done++;
            }
        }
        double ms = clock.Elapsed.TotalMilliseconds;
        if (done > 0)
        {
            double per = ms / done;
            itemMs = itemMs < 0 ? per : itemMs * 0.8 + per * 0.2;
        }
        WorstStepMs = Math.Max(WorstStepMs, ms);
        return done;
    }
}
