using System;

namespace WaylithMinds.Colony.Tactics;

internal static class CoverModel
{
    private static readonly int[] ax = { 0, 1, 1, 1, 0, -1, -1, -1 };
    private static readonly int[] az = { 1, 1, 0, -1, -1, -1, 0, 1 };
    private static readonly double[] angle = { 90.0, 45.0, 0.0, -45.0, -90.0, -135.0, 180.0, 135.0 };

    internal static byte Neighbours(float[] cover, int width, int height, int x, int z)
    {
        byte mask = 0;
        for (int k = 0; k < 8; k++)
        {
            int nx = x + ax[k];
            int nz = z + az[k];
            if (nx >= 0 && nz >= 0 && nx < width && nz < height && cover[nz * width + nx] > 0f)
            {
                mask |= (byte)(1 << k);
            }
        }
        return mask;
    }

    internal static float Block(float[] cover, int width, byte neighbours, int x, int z, int wx, int wz)
    {
        if (neighbours == 0 || wx == x && wz == z)
        {
            return 0f;
        }
        double toShooter = Math.Atan2(wz - z, wx - x) * (180.0 / Math.PI);
        float total = 0f;
        for (int k = 0; k < 8; k++)
        {
            if ((neighbours & (1 << k)) == 0)
            {
                continue;
            }
            int cx = x + ax[k];
            int cz = z + az[k];
            if (cx == wx && cz == wz)
            {
                continue;
            }
            double diff = Math.Abs(angle[k] - toShooter) % 360.0;
            if (diff > 180.0)
            {
                diff = 360.0 - diff;
            }
            if (ax[k] != 0 && az[k] != 0)
            {
                diff *= 1.75;
            }
            float chance = cover[cz * width + cx];
            if (diff < 15.0)
            {
            }
            else if (diff < 27.0)
            {
                chance *= 0.8f;
            }
            else if (diff < 40.0)
            {
                chance *= 0.6f;
            }
            else if (diff < 52.0)
            {
                chance *= 0.4f;
            }
            else if (diff < 65.0)
            {
                chance *= 0.2f;
            }
            else
            {
                continue;
            }
            float far = (float)Math.Sqrt((wx - cx) * (wx - cx) + (wz - cz) * (wz - cz));
            chance *= far < 1.9f ? 0.3333f : far < 2.9f ? 0.66666f : 1f;
            total += (1f - total) * chance;
        }
        return total;
    }
}
