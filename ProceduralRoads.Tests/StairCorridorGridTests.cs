using System;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// StairLayout.CorridorGrid files a route's corridor segment boxes by grid cell: every segment whose box holds a point is among
/// the segments the grid gives for that point (so the corridor's verdict over them is its verdict over all), on boxes at a
/// world's coordinates, points on their edges and corners, a single segment, and a corridor too long for the least cell.
/// </summary>
public sealed class StairCorridorGridTests
{
    private static float[] BoxesOf(Vector2[] line, float grow)
    {
        var boxes = new float[4 * (line.Length - 1)];
        for (int i = 1; i < line.Length; i++)
        {
            Vector2 a = line[i - 1], c = line[i];
            int b = 4 * (i - 1);
            boxes[b] = Mathf.Min(a.x, c.x) - grow; boxes[b + 1] = Mathf.Max(a.x, c.x) + grow;
            boxes[b + 2] = Mathf.Min(a.y, c.y) - grow; boxes[b + 3] = Mathf.Max(a.y, c.y) + grow;
        }
        return boxes;
    }

    private static void EveryHoldingBoxIsNear(float[] boxes, Vector2 p)
    {
        int[]? near = new StairLayout.CorridorGrid(boxes).Near(p);
        for (int s = 0; s < boxes.Length / 4; s++)
        {
            int b = 4 * s;
            bool holds = !(p.x < boxes[b] || p.x > boxes[b + 1] || p.y < boxes[b + 2] || p.y > boxes[b + 3]);
            if (holds) Assert.True(near != null && Array.IndexOf(near, s + 1) >= 0, $"segment {s + 1} holds ({p.x}, {p.y}) but is not near it");
        }
    }

    [Theory]
    [InlineData(1, 6f, 1)]
    [InlineData(2, 6f, 40)]
    [InlineData(3, 1f, 250)]
    [InlineData(4, 6f, 400)]
    public void EverySegmentWhoseBoxHoldsAPointIsNearIt(int seed, float step, int points)
    {
        var random = new System.Random(seed);
        var line = new Vector2[points + 1];
        line[0] = new Vector2(-7726.6f + (float)random.NextDouble(), 3977.2f);
        for (int i = 1; i < line.Length; i++)
        {
            double a = random.NextDouble() * Math.PI * 2;
            line[i] = line[i - 1] + new Vector2((float)Math.Cos(a), (float)Math.Sin(a)) * step * (float)(0.2 + random.NextDouble());
        }
        float[] boxes = BoxesOf(line, StairLayout.CorridorHalfWidth + 0.01f);
        for (int k = 0; k < 4000; k++)
        {
            Vector2 at = line[random.Next(line.Length)] + new Vector2((float)(random.NextDouble() * 30 - 15), (float)(random.NextDouble() * 30 - 15));
            EveryHoldingBoxIsNear(boxes, at);
        }
        // On every box's edges and corners, to the bit.
        for (int s = 0; s < boxes.Length / 4; s++)
        {
            int b = 4 * s;
            foreach (float x in new[] { boxes[b], boxes[b + 1] })
                foreach (float z in new[] { boxes[b + 2], boxes[b + 3] })
                    EveryHoldingBoxIsNear(boxes, new Vector2(x, z));
        }
    }

    [Fact]
    public void APointOutsideEveryBoxHasNoSegmentNear()
    {
        float[] boxes = BoxesOf(new[] { new Vector2(100f, 100f), new Vector2(130f, 110f) }, 10.01f);
        Assert.Null(new StairLayout.CorridorGrid(boxes).Near(new Vector2(50f, 50f)));
        Assert.Null(new StairLayout.CorridorGrid(boxes).Near(new Vector2(float.NaN, 105f)));
        Assert.Equal(new[] { 1 }, new StairLayout.CorridorGrid(boxes).Near(new Vector2(115f, 105f)));
    }
}
