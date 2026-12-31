using System.Collections.Generic;
using WaylithMinds.Colony.Tactics;
using Xunit;

namespace WaylithMinds.Tests;

public class TacticalFieldTests
{
    private struct Collect : ICellVisitor
    {
        internal HashSet<int> Seen;

        public void Visit(int x, int z, int index) => Seen.Add(index);
    }

    [Fact]
    public void OldValuesAgeOutAfterOneFullCycle()
    {
        var layer = new FieldLayer(4);
        layer.Write(1, 0.8f, 3f, 1f, 0f);
        Assert.Equal(0.8f, layer.Exposure(1), 5);
        layer.NextCycle();
        Assert.Equal(0.8f, layer.Exposure(1), 5);
        Assert.Equal(1, layer.Watchers(1));
        layer.Write(1, 0.3f, 1f, 0f, 1f);
        Assert.Equal(0.8f, layer.Exposure(1), 5);
        Assert.Equal(3f, layer.Threat(1), 5);
        layer.NextCycle();
        Assert.Equal(0.3f, layer.Exposure(1), 5);
        Assert.Equal(1f, layer.Threat(1), 5);
        layer.NextCycle();
        Assert.Equal(0f, layer.Exposure(1));
        Assert.Equal(0, layer.Watchers(1));
        Assert.Equal(0f, layer.Exposure(2));
    }

    [Fact]
    public void DangerDecaysToNothingAndStaysCapped()
    {
        var layer = new FieldLayer(1);
        layer.AddDanger(0, 100, 600, 1000);
        layer.AddDanger(0, 100, 600, 1000);
        Assert.Equal(1000f / 60f, layer.Danger(0, 100, 60), 4);
        Assert.Equal(0f, layer.Danger(0, 1100, 60));
    }

    [Fact]
    public void VisibilityIsSymmetricOnAHandBuiltGrid()
    {
        string[] rows =
        {
            "..........",
            "..#.......",
            "..#..##...",
            "......#...",
            ".#........",
            "....#.....",
            "....#..#..",
            ".......#..",
            "..##......",
            "..........",
        };
        int width = rows[0].Length;
        int height = rows.Length;
        var opaque = new byte[width * height];
        for (int z = 0; z < height; z++)
        {
            for (int x = 0; x < width; x++)
            {
                opaque[z * width + x] = rows[z][x] == '#' ? (byte)1 : (byte)0;
            }
        }
        var caster = new Shadowcast(width, height);
        var seen = new HashSet<int>[width * height];
        for (int i = 0; i < seen.Length; i++)
        {
            if (opaque[i] != 0)
            {
                continue;
            }
            var visitor = new Collect { Seen = new HashSet<int>() };
            caster.Cast(opaque, i % width, i / width, 20, ref visitor);
            seen[i] = visitor.Seen;
        }
        int pairs = 0;
        for (int a = 0; a < seen.Length; a++)
        {
            for (int b = 0; b < seen.Length; b++)
            {
                if (seen[a] == null || seen[b] == null)
                {
                    continue;
                }
                Assert.True(seen[a].Contains(b) == seen[b].Contains(a), $"cell {a % width},{a / width} and {b % width},{b / width} disagree");
                pairs += seen[a].Contains(b) ? 1 : 0;
            }
        }
        Assert.Contains(9 * width + 9, seen[9 * width]);
        Assert.DoesNotContain(2 * width + 3, seen[2 * width + 1]);
        Assert.True(pairs > 0);
    }

    [Fact]
    public void OnlyCorridorCarriesEveryRouteFromTheFarSide()
    {
        int width = 15;
        int height = 9;
        var step = new float[width * height];
        for (int z = 0; z < height; z++)
        {
            for (int x = 0; x < width; x++)
            {
                step[z * width + x] = x == 7 && z != 4 ? float.PositiveInfinity : 1f;
            }
        }
        var field = new ApproachField(width, height, step, 4 * width + 12);
        while (field.FloodStep())
        {
        }
        field.TraceRoutes(1, 10f);
        Assert.True(field.Flooded);
        const int west = 3;
        Assert.Equal(height, field.Routes[west]);
        Assert.Equal(1f, field.Share[west][4 * width + 7], 5);
        Assert.Equal(1f, field.Share[west][4 * width + 12], 5);
        Assert.True(field.Share[west][1 * width + 3] < 0.5f);
        Assert.True(field.Share[1][4 * width + 7] == 0f);
    }
}
