using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A staircase's width read in one place: whether it is wider than one stair (StairLayout.IsRow) and how many lanes a row
/// takes (StairLayout.Lanes), and the width a staircase's search keeps its lanes and retries at.
/// </summary>
public class StairWidthTests
{
    /// <summary>One stair wide has one lane and no rows; two and three stairs wide are rows of two and three lanes.</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void AStaircaseIsARowWhenItTakesMoreThanOneLane(int stairs, bool row)
    {
        float width = stairs * StairLayout.PieceRun;
        Assert.Equal(stairs, StairLayout.Lanes(width));
        Assert.Equal(row, StairLayout.IsRow(width));
    }

    /// <summary>The keep-outs the road's check makes after the search (StairLayout.LaneKeep: water, another location, its own
    /// road) are kept in the search at every width: a climb whose straight way crosses a
    /// kept-out band goes round it, every walked piece's lane centre outside.</summary>
    [Fact]
    public void ASearchKeepsItsLanesOutAtEveryWidth()
    {
        const float width = 4f;
        float Slope(float x, float z) => 40f + 0.5f * z;
        static bool Kept(Vector2 p) => !(p.y > 8f && p.y < 12f && p.x > -4f && p.x < 4f);
        Vector2 foot = new(0f, 0f), top = new(0f, 24f);
        StairPlan free = StairLayout.Build(foot, top, Slope, width: width);
        Assert.True(free.Reached, free.Reason);
        Assert.Contains(free.Pieces, p => p.Kind == StairPieceKind.Stair && !Kept(Middle(p)));
        StairPlan kept;
        StairLayout.LaneKeep = Kept;
        try { kept = StairLayout.Build(foot, top, Slope, width: width); }
        finally { StairLayout.LaneKeep = null; }
        Assert.True(kept.Reached, kept.Reason);
        foreach (StairPiece p in kept.Pieces)
            if (p.Kind == StairPieceKind.Stair)
                Assert.True(Kept(Middle(p)), $"{p.Kind} at {p.Position} in the kept-out band");
    }

    /// <summary>A walked piece's middle (its lane's centre).</summary>
    private static Vector2 Middle(StairPiece p)
    {
        var (back, heading, _, depth, _) = StairLayout.Footprint(p);
        return back + StairLayout.Forward(heading) * (depth / 2f);
    }

    /// <summary>A staircase that finds no layout is searched again relaxed (its corridor, stall and heuristic: StairLayout.Retry*) at
    /// its width: a climb up a wall too high for any layout
    /// spends the relaxed search's steps too.</summary>
    [Fact]
    public void AStaircaseThatFindsNothingIsRetriedRelaxedAtEveryWidth()
    {
        static float Wall(float x, float z) => z > 6f ? 60f : 0f;
        StairPlan Lay() => StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 12f), Wall, width: StairWidth.TwoStairsMetres, maxExpansions: 2000,
            totalExpansions: 2000, stallExpansions: 500);
        try
        {
            int before = StairLayout.RelaxedRetries;
            Assert.False(Lay().Reached);
            Assert.True(StairLayout.RelaxedRetries > before, "not searched again relaxed");
            // The relaxed search's corridor is wider, at any width (StairLayout.CorridorHalfFor takes no width).
            StairLayout.Relaxing = true;
            Assert.True(StairLayout.CorridorHalfFor() > StairLayout.CorridorHalfWidth);
        }
        finally { StairLayout.Relaxing = false; }
    }
}
