using System;

namespace WaylithMinds.Colony.Tactics;

internal interface ICellVisitor
{
    void Visit(int x, int z, int index);
}

internal sealed class Shadowcast
{
    private readonly int width;
    private readonly int height;
    private readonly int[] stamp;
    private int cast;

    internal Shadowcast(int width, int height)
    {
        this.width = width;
        this.height = height;
        stamp = new int[width * height];
    }

    internal void Cast<T>(byte[] opaque, int ox, int oz, int radius, ref T visitor) where T : struct, ICellVisitor
    {
        if (ox < 0 || oz < 0 || ox >= width || oz >= height)
        {
            return;
        }
        if (++cast == int.MaxValue)
        {
            Array.Clear(stamp);
            cast = 1;
        }
        Reveal(ox, oz, ref visitor);
        for (int quadrant = 0; quadrant < 4; quadrant++)
        {
            Scan(opaque, quadrant, ox, oz, radius, 1, -1, 1, 1, 1, ref visitor);
        }
    }

    private void Reveal<T>(int x, int z, ref T visitor) where T : struct, ICellVisitor
    {
        int index = z * width + x;
        if (stamp[index] == cast)
        {
            return;
        }
        stamp[index] = cast;
        visitor.Visit(x, z, index);
    }

    private void Transform(int quadrant, int ox, int oz, int depth, int col, out int x, out int z)
    {
        switch (quadrant)
        {
            case 0: x = ox + col; z = oz + depth; break;
            case 1: x = ox + depth; z = oz + col; break;
            case 2: x = ox + col; z = oz - depth; break;
            default: x = ox - depth; z = oz + col; break;
        }
    }

    private bool Opaque(byte[] opaque, int x, int z) => x < 0 || z < 0 || x >= width || z >= height || opaque[z * width + x] != 0;

    private void Scan<T>(byte[] opaque, int quadrant, int ox, int oz, int radius, int depth, long startNum, long startDen, long endNum, long endDen, ref T visitor)
        where T : struct, ICellVisitor
    {
        if (depth > radius)
        {
            return;
        }
        long minCol = FloorDiv(2 * depth * startNum + startDen, 2 * startDen);
        long maxCol = CeilDiv(2 * depth * endNum - endDen, 2 * endDen);
        int r2 = radius * radius;
        bool hasPrev = false;
        bool prevWall = false;
        for (long col = minCol; col <= maxCol; col++)
        {
            Transform(quadrant, ox, oz, depth, (int)col, out int x, out int z);
            bool wall = Opaque(opaque, x, z);
            bool inside = x >= 0 && z >= 0 && x < width && z < height && depth * depth + col * col <= r2;
            bool symmetric = col * startDen >= depth * startNum && col * endDen <= depth * endNum;
            if (inside && (wall || symmetric))
            {
                Reveal(x, z, ref visitor);
            }
            if (hasPrev && prevWall && !wall)
            {
                startNum = 2 * col - 1;
                startDen = 2 * depth;
            }
            if (hasPrev && !prevWall && wall)
            {
                Scan(opaque, quadrant, ox, oz, radius, depth + 1, startNum, startDen, 2 * col - 1, 2 * depth, ref visitor);
            }
            hasPrev = true;
            prevWall = wall;
        }
        if (hasPrev && !prevWall)
        {
            Scan(opaque, quadrant, ox, oz, radius, depth + 1, startNum, startDen, endNum, endDen, ref visitor);
        }
    }

    private static long FloorDiv(long a, long b) => a >= 0 ? a / b : -((-a + b - 1) / b);

    private static long CeilDiv(long a, long b) => -FloorDiv(-a, b);
}
