using System;

namespace WaylithMinds.Colony.Tactics;

internal sealed class FieldLayer
{
    private readonly int[] stamp;
    private readonly float[] exposure;
    private readonly float[] exposurePrev;
    private readonly byte[] watchers;
    private readonly byte[] watchersPrev;
    private readonly float[] threat;
    private readonly float[] threatPrev;
    private readonly short[] facingX;
    private readonly short[] facingZ;
    private readonly short[] facingXPrev;
    private readonly short[] facingZPrev;
    private readonly int[] danger;

    internal FieldLayer(int cells)
    {
        Cells = cells;
        stamp = new int[cells];
        Array.Fill(stamp, -2);
        exposure = new float[cells];
        exposurePrev = new float[cells];
        watchers = new byte[cells];
        watchersPrev = new byte[cells];
        threat = new float[cells];
        threatPrev = new float[cells];
        facingX = new short[cells];
        facingZ = new short[cells];
        facingXPrev = new short[cells];
        facingZPrev = new short[cells];
        danger = new int[cells];
    }

    internal int Cells { get; }

    internal int Cycle { get; private set; }

    internal void NextCycle() => Cycle++;

    private void Touch(int i)
    {
        int s = stamp[i];
        if (s == Cycle)
        {
            return;
        }
        bool last = s == Cycle - 1;
        exposurePrev[i] = last ? exposure[i] : 0f;
        watchersPrev[i] = last ? watchers[i] : (byte)0;
        threatPrev[i] = last ? threat[i] : 0f;
        facingXPrev[i] = last ? facingX[i] : (short)0;
        facingZPrev[i] = last ? facingZ[i] : (short)0;
        exposure[i] = 0f;
        watchers[i] = 0;
        threat[i] = 0f;
        facingX[i] = 0;
        facingZ[i] = 0;
        stamp[i] = Cycle;
    }

    internal void Write(int i, float seen, float dps, float dx, float dz)
    {
        Touch(i);
        exposure[i] += seen;
        if (watchers[i] < byte.MaxValue)
        {
            watchers[i]++;
        }
        threat[i] = Math.Max(threat[i], dps);
        facingX[i] = (short)Math.Clamp(facingX[i] + dx * 100f, short.MinValue, short.MaxValue);
        facingZ[i] = (short)Math.Clamp(facingZ[i] + dz * 100f, short.MinValue, short.MaxValue);
    }

    internal float Exposure(int i)
    {
        int s = stamp[i];
        return s == Cycle ? Math.Max(exposure[i], exposurePrev[i]) : s == Cycle - 1 ? exposure[i] : 0f;
    }

    internal int Watchers(int i)
    {
        int s = stamp[i];
        return s == Cycle ? Math.Max(watchers[i], watchersPrev[i]) : s == Cycle - 1 ? watchers[i] : 0;
    }

    internal float Threat(int i)
    {
        int s = stamp[i];
        return s == Cycle ? Math.Max(threat[i], threatPrev[i]) : s == Cycle - 1 ? threat[i] : 0f;
    }

    internal (float x, float z) Facing(int i)
    {
        int s = stamp[i];
        bool cur = s == Cycle && Math.Abs(facingX[i]) + Math.Abs(facingZ[i]) >= Math.Abs(facingXPrev[i]) + Math.Abs(facingZPrev[i]);
        return s == Cycle ? cur ? (facingX[i] / 100f, facingZ[i] / 100f) : (facingXPrev[i] / 100f, facingZPrev[i] / 100f)
            : s == Cycle - 1 ? (facingX[i] / 100f, facingZ[i] / 100f) : (0f, 0f);
    }

    internal void AddDanger(int i, int now, int ticks, int capTicks)
    {
        danger[i] = Math.Min(Math.Max(danger[i], now) + ticks, now + capTicks);
    }

    internal float Danger(int i, int now, int unitTicks) => danger[i] > now ? (danger[i] - now) / (float)unitTicks : 0f;
}
