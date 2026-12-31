using System;
using System.Collections.Generic;

namespace WaylithMinds.Colony.Tactics;

internal sealed class ApproachField
{
    internal const int Sides = 4;
    private static readonly int[] dx = { 0, 1, 0, -1, 1, 1, -1, -1 };
    private static readonly int[] dz = { 1, 0, -1, 0, 1, -1, -1, 1 };

    private readonly int width;
    private readonly int height;
    private readonly float[] step;
    private readonly PriorityQueue<int, float> queue = new();

    internal readonly float[] Dist;
    internal readonly int[] Parent;
    internal readonly float[][] Share = new float[Sides][];
    internal readonly int[] Routes = new int[Sides];

    internal ApproachField(int width, int height, float[] step, int anchor)
    {
        this.width = width;
        this.height = height;
        this.step = step;
        Dist = new float[width * height];
        Parent = new int[width * height];
        Array.Fill(Dist, float.PositiveInfinity);
        Array.Fill(Parent, -1);
        for (int s = 0; s < Sides; s++)
        {
            Share[s] = new float[width * height];
        }
        if (anchor >= 0 && anchor < Dist.Length && float.IsFinite(step[anchor]))
        {
            Dist[anchor] = 0f;
            queue.Enqueue(anchor, 0f);
        }
    }

    internal bool Flooded { get; private set; }

    internal bool Done { get; private set; }

    internal bool FloodStep()
    {
        while (queue.TryDequeue(out int index, out float d))
        {
            if (d > Dist[index])
            {
                continue;
            }
            int x = index % width;
            int z = index / width;
            for (int k = 0; k < 8; k++)
            {
                int nx = x + dx[k];
                int nz = z + dz[k];
                if (nx < 0 || nz < 0 || nx >= width || nz >= height)
                {
                    continue;
                }
                int j = nz * width + nx;
                bool diagonal = k >= 4;
                if (!float.IsFinite(step[j]) || diagonal && (!float.IsFinite(step[z * width + nx]) || !float.IsFinite(step[nz * width + x])))
                {
                    continue;
                }
                float nd = d + step[j] * (diagonal ? 1.4142135f : 1f);
                if (nd < Dist[j])
                {
                    Dist[j] = nd;
                    Parent[j] = index;
                    queue.Enqueue(j, nd);
                }
            }
            return true;
        }
        Flooded = true;
        return false;
    }

    internal int EdgeLength(int side) => side % 2 == 0 ? width : height;

    internal int EdgeCell(int side, int i) => side switch
    {
        0 => (height - 1) * width + i,
        1 => i * width + width - 1,
        2 => i,
        _ => i * width,
    };

    internal void TraceRoutes(int stride, float slack)
    {
        for (int side = 0; side < Sides; side++)
        {
            float best = float.PositiveInfinity;
            for (int i = 0; i < EdgeLength(side); i += stride)
            {
                best = Math.Min(best, Dist[EdgeCell(side, i)]);
            }
            Routes[side] = 0;
            if (!float.IsFinite(best))
            {
                continue;
            }
            for (int i = 0; i < EdgeLength(side); i += stride)
            {
                int at = EdgeCell(side, i);
                if (Dist[at] > best * (1f + slack))
                {
                    continue;
                }
                Routes[side]++;
                for (int guard = 0; at >= 0 && guard < Dist.Length; guard++, at = Parent[at])
                {
                    Share[side][at]++;
                }
            }
            if (Routes[side] > 0)
            {
                float[] share = Share[side];
                for (int c = 0; c < share.Length; c++)
                {
                    share[c] /= Routes[side];
                }
            }
        }
        Done = true;
    }

    internal float MaxShare(int index)
    {
        float best = 0f;
        for (int s = 0; s < Sides; s++)
        {
            best = Math.Max(best, Share[s][index]);
        }
        return best;
    }
}
