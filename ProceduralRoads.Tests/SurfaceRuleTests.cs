using System.Collections.Generic;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A walked-surface rule read piece by piece where it cannot refuse: an approach's raised-landing rule
/// refuses only on the landing's cells, so a piece whose surface stays clear of their box is allowed without reading its points
/// (StairLayout.SurfaceRule). Pinned so the skip never changes an answer: every point the landing holds is in its box, and every
/// point of a piece's walked surface in that box is seen by the piece's test.
/// </summary>
public class SurfaceRuleTests
{
    [Fact]
    public void EveryPointALandingHoldsIsInsideItsCellsBox()
    {
        var random = new System.Random(3);
        var cells = new HashSet<(int, int)>();
        for (int k = 0; k < 40; k++) cells.Add((10 + random.Next(9), -5 + random.Next(7)));
        var region = new PlacedLocationShape.LandingRegion(new List<(Vector2, float)> { (new Vector2(12f, -3f), 0f) }, cells,
            new List<(Vector2, Vector2)>(), (_, _) => 0f);
        var (minX, maxX, minZ, maxZ) = region.CellsBox();
        int held = 0;
        for (int n = 0; n < 20000; n++)
        {
            // Points on the half-cell boundaries too, where Contains reads the neighbouring cells.
            var p = n % 2 == 0
                ? new Vector2(5f + random.Next(40) * 0.5f, -10f + random.Next(32) * 0.5f)
                : new Vector2(5f + (float)random.NextDouble() * 20f, -10f + (float)random.NextDouble() * 16f);
            if (!region.Contains(p)) continue;
            held++;
            Assert.InRange(p.x, minX, maxX);
            Assert.InRange(p.y, minZ, maxZ);
        }
        Assert.True(held > 1000, $"{held} points held");
        var none = new PlacedLocationShape.LandingRegion(new List<(Vector2, float)>(), new HashSet<(int, int)>(), new List<(Vector2, Vector2)>(), (_, _) => 0f);
        Assert.False(StairLayout.SurfaceRule.Meets(none.CellsBox(), new Vector2(0f, 0f), 0f, 4f, 4f));
    }

    [Fact]
    public void APieceWhosePointsReachTheBoxMeetsIt()
    {
        var random = new System.Random(7);
        int met = 0, missed = 0;
        for (int n = 0; n < 3000; n++)
        {
            float x = (float)random.NextDouble() * 20f - 10f, z = (float)random.NextDouble() * 20f - 10f;
            var box = (x, x + (float)random.NextDouble() * 3f, z, z + (float)random.NextDouble() * 3f);
            var back = new Vector2((float)random.NextDouble() * 16f - 8f, (float)random.NextDouble() * 16f - 8f);
            float heading = random.Next(16) * 22.5f + (n % 3 == 0 ? (float)random.NextDouble() * 360f : 0f);
            float across = n % 2 == 0 ? 4f : 0.5f + (float)random.NextDouble() * 4f, depth = n % 2 == 0 ? 4f : 0.5f + (float)random.NextDouble() * 4f;
            bool meets = StairLayout.SurfaceRule.Meets(box, back, heading, across, depth);
            // The walked surface's points as StairLayout lays them out (WalkingSurface: SurfaceSpacing apart, edges included).
            Vector2 dir = StairLayout.Forward(heading), right = StairLayout.Right(heading);
            bool inside = false;
            for (float along = 0f; along <= depth + 0.001f && !inside; along += StairLayout.SurfaceSpacing)
                for (float side = -across / 2f; side <= across / 2f + 0.001f; side += StairLayout.SurfaceSpacing)
                {
                    Vector2 p = back + dir * along + right * side;
                    if (p.x >= box.Item1 && p.x <= box.Item2 && p.y >= box.Item3 && p.y <= box.Item4) { inside = true; break; }
                }
            if (inside) Assert.True(meets, $"piece {n} has a point in the box");
            if (meets) met++; else missed++;
        }
        Assert.True(met > 100 && missed > 300, $"{met} met, {missed} clear");
    }
}
