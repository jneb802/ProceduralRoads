using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The pieces that fill a turn's wedge are chosen turn by turn (maybe a single large 2x2, or 2x1s side by side,
/// or a 1x1 on the outer part snapped to the upslope stairs; the layout chooses).
/// Geometry here is worked out apart from <see cref="StairFillerSolver"/>, the exact search the filler table is written from.
/// </summary>
public class StairFillerTests
{
    private static readonly Vector2 Pivot = new(10f, 20f);

    private static Vector2 F(float h) => StairLayout.Forward(h);
    private static Vector2 R(float h) => StairLayout.Right(h);

    private static bool InRect(Vector2 p, Vector2 back, float heading, float across, float depth)
    {
        Vector2 d = p - back;
        float along = Vector2.Dot(d, F(heading)), side = Vector2.Dot(d, R(heading));
        return along >= -1e-3f && along <= depth + 1e-3f && Mathf.Abs(side) <= across / 2f + 1e-3f;
    }

    /// <summary>Points on a 5 cm grid inside the wedge, kept 5 cm in from its edges.</summary>
    private static List<Vector2> WedgePoints(float h0, int steps, float width)
    {
        float s = Math.Sign(steps);
        Vector2 o0 = Pivot - R(h0) * (s * width), o1 = Pivot - R(h0 + steps * StairLayout.HeadingStep) * (s * width);
        var points = new List<Vector2>();
        for (float a = 0f; a <= 1f; a += 0.01f)
            for (float b = 0f; a + b <= 1f; b += 0.01f)
            {
                Vector2 p = Pivot + (o0 - Pivot) * a + (o1 - Pivot) * b;
                // Distance in from each edge, through the barycentric weights.
                float inset = 0.05f / width;
                if (a < inset || b < inset || 1f - a - b < inset * 0.5f) continue;
                points.Add(p);
            }
        return points;
    }

    /// <summary>Square metres of the pieces that lie outside the clean corner (the
    /// outer sides of both pieces carried on until they meet), the stair above and a floor below.</summary>
    private static float Shows(List<FillerPiece> pieces, float h0, int steps, float width, bool belowIsFloor)
    {
        float s = Math.Sign(steps), h1 = h0 + steps * StairLayout.HeadingStep;
        Vector2 o0 = Pivot - R(h0) * (s * width), o1 = Pivot - R(h1) * (s * width);
        // Walk the old outer side forward in 1 mm steps until it passes outside the new one.
        Vector2 corner = o0;
        float Outside(Vector2 p) => s * Vector2.Dot(p - o1, R(h1)) * -1f;
        while (Outside(corner) < 0f && Vector2.Distance(corner, o0) < 4f * width) corner += F(h0) * 0.001f;
        Vector2 aboveBack = Pivot - R(h1) * (s * width / 2f);
        Vector2 belowBack = Pivot - R(h0) * (s * width / 2f) - F(h0) * 2f;
        static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            // Same side of each edge as the opposite corner.
            static float Cross(Vector2 a, Vector2 b, Vector2 c) => (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
            float d1 = Cross(a, b, p), d2 = Cross(b, c, p), d3 = Cross(c, a, p);
            return (d1 >= -1e-3f && d2 >= -1e-3f && d3 >= -1e-3f) || (d1 <= 1e-3f && d2 <= 1e-3f && d3 <= 1e-3f);
        }
        bool InWedge(Vector2 p) => InTriangle(p, Pivot, o0, corner) || InTriangle(p, Pivot, corner, o1);
        float shown = 0f;
        const float cell = 0.05f;
        foreach (FillerPiece piece in pieces)
            for (float along = cell / 2f; along < piece.Depth; along += cell)
                for (float side = -piece.Across / 2f + cell / 2f; side < piece.Across / 2f; side += cell)
                {
                    Vector2 p = piece.Back + F(piece.Heading) * along + R(piece.Heading) * side;
                    if (InWedge(p) || InRect(p, aboveBack, h1, width, 2f) || (belowIsFloor && InRect(p, belowBack, h0, width, 2f))) continue;
                    shown += cell * cell;
                }
        return shown;
    }

    /// <summary>Every turn a staircase lays at the release's 4 m width, both signs, onto a floor or not, in stone; black marble,
    /// whose fillers share stone's footprints (2x1, 1x1, 2x2), on representative turns.</summary>
    public static IEnumerable<object[]> Turns()
    {
        foreach (int steps in new[] { 1, 2, 3, 4, -1, -2, -3, -4 })
            foreach (bool floor in new[] { false, true })
                yield return new object[] { StairKit.Stone.Name, 22.5f, steps, floor };
        foreach (int steps in new[] { 2, -3 })
            foreach (bool floor in new[] { false, true })
                yield return new object[] { StairKit.BlackMarble.Name, 22.5f, steps, floor };
    }

    /// <summary>The fillers a staircase lays in a turn's wedge (StairFiller.Choose, read from the filler table that
    /// StairFillerTableTests.EveryRowIsAFreshSolve holds to the exact search) cover every point of it, on the hammer's grid, in the
    /// kit's own pieces.</summary>
    [Theory]
    [MemberData(nameof(Turns))]
    public void EveryWedgeIsCoveredOnTheGrid(string kitName, float h0, int steps, bool belowIsFloor)
    {
        const float width = 4f;
        StairKit kit = StairKit.Named(kitName)!;
        List<FillerPiece> chosen = StairFiller.Choose(Pivot, h0, steps, width, belowIsFloor, kit.Fillers);

        Assert.NotEmpty(chosen);
        Assert.All(WedgePoints(h0, steps, width), p =>
            Assert.True(chosen.Any(f => InRect(p, f.Back, f.Heading, f.Across, f.Depth)),
                $"wedge point {p} is open under {string.Join(", ", chosen.Select(c => $"{c.Prefab}@{c.Heading} {c.Back}"))}"));
        Assert.All(chosen, f => Assert.True(StairLayout.Wrap(f.Heading) % StairLayout.HeadingStep < 1e-3f, $"filler heading {f.Heading} is off the hammer's grid"));
        Assert.All(chosen, f => Assert.Contains(f.Prefab, kit.Fillers.Select(k => k.Prefab)));
    }

    /// <summary>A 4 m stair turning 45 degrees off the stair below: its wedge is filled by three 2x2 floors, two on the stair
    /// below's heading and one on the new flight's, showing about 0.1 m2 past the wedge and the two flights.</summary>
    [Fact]
    public void AFortyFiveDegreeStairTurnIsThreeFloors()
    {
        List<FillerPiece> chosen = StairFiller.Choose(Pivot, 157.5f, 2, 4f, false, StairKit.Stone.Fillers);
        Assert.All(chosen, f => Assert.Equal(StairKit.Stone.Floor, f.Prefab));
        Assert.Equal(new[] { 157.5f, 157.5f, 202.5f }, chosen.Select(c => c.Heading).OrderBy(h => h));
        Assert.InRange(Shows(chosen, 157.5f, 2, 4f, false), 0f, 0.15f);
    }

    /// <summary>A 4 m right-angle turn off a landing: its clean corner is four 2x2 floors squared to the landing, none of
    /// them showing past the wedge and the two flights.</summary>
    [Fact]
    public void ARightAngleTurnIsFourFloorsSquareToTheLanding()
    {
        List<FillerPiece> chosen = StairFiller.Choose(Pivot, 0f, 4, 4f, true, StairKit.Stone.Fillers);
        Assert.Equal(4, chosen.Count);
        Assert.All(chosen, f => Assert.Equal(StairKit.Stone.Floor, f.Prefab));
        Assert.All(chosen, f => Assert.Equal(0f, f.Heading));
        Assert.Equal(0f, Shows(chosen, 0f, 4, 4f, true), 3);
    }
}

/// <summary>Stairs are built of the biome's pieces.</summary>
public class StairKitTests
{
    /// <summary>Stone everywhere except the Mistlands, black marble only there; no new wood stairs.</summary>
    [Theory]
    [InlineData(Heightmap.Biome.Meadows, "stone")]
    [InlineData(Heightmap.Biome.BlackForest, "stone")]
    [InlineData(Heightmap.Biome.Mountain, "stone")]
    [InlineData(Heightmap.Biome.Plains, "stone")]
    [InlineData(Heightmap.Biome.Mistlands, "blackmarble")]
    public void StoneIsBuiltEverywhereButTheMistlands(Heightmap.Biome biome, string kit) =>
        Assert.Equal(kit, StairKit.ForLine(new List<Vector2> { new(0f, 0f), new(20f, 0f) }, (x, z) => biome).Name);

    /// <summary>A staircase that starts in the Mistlands but is 90% in the mountains uses stone; black marble only if it is 50%+ in the
    /// Mistlands, then 40%.</summary>
    [Theory]
    [InlineData(10f, "stone")]
    [InlineData(35f, "stone")]
    [InlineData(45f, "blackmarble")]
    [InlineData(60f, "blackmarble")]
    public void AStaircaseIsBuiltOfTheBiomeMostOfItLiesIn(float mistMetres, string kit)
    {
        var line = new List<Vector2> { new(0f, 0f), new(0f, 100f) };
        Heightmap.Biome At(float x, float z) => z < mistMetres ? Heightmap.Biome.Mistlands : Heightmap.Biome.Mountain;

        Assert.Equal(kit, StairKit.ForLine(line, At).Name);
    }

}
