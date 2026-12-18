using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

// The ridge owner's natural-ground section.
// Natural ground (natural draws and ridges are allowed, only the earth the road
// trenches or raises is caught): RoadRidges.Find reads a trench and a ridge as the road builds them (RoadRidges.Built: no
// deeper than the road's own cut, no higher than its own fill, over its ground). A road at its ground on the floor of a
// natural draw, its walls 3.5 m over it 7 m out on both sides for 40 m, is no trench, and a road at its ground along a
// natural crest, the ground 3.5 m under it 7 m out, is no ridge; the same profiles cut into or raised over level ground still
// are. At 2 m and 4 m alike (the judge reads no staircase width).
public sealed partial class RoadRidgesTests
{
    /// <summary>The road along z, 40 m of it, a point a metre; its heights 36 m throughout.</summary>
    private static readonly List<Vector2> NaturalLine = Enumerable.Range(0, 41).Select(i => new Vector2(0f, i)).ToList();
    private static readonly List<float> NaturalHeights = NaturalLine.Select(_ => 36f).ToList();

    /// <summary>A natural draw: its floor at the road's height under the road, its walls 3.5 m higher 7 m out.</summary>
    private static float NaturalDraw(Vector2 p) => 36f + Mathf.Min(Mathf.Abs(p.x), 7f) * 0.5f;

    /// <summary>A natural crest: its top at the road's height under the road, its flanks 3.5 m lower 7 m out.</summary>
    private static float NaturalCrest(Vector2 p) => 36f - Mathf.Min(Mathf.Abs(p.x), 7f) * 0.5f;

    /// <summary>Level ground at 39.5 m: the road 3.5 m down in its own cut.</summary>
    private static float LevelHigh(Vector2 p) => 39.5f;

    /// <summary>Level ground at 32.5 m: the road 3.5 m up on its own fill.</summary>
    private static float LevelLow(Vector2 p) => 32.5f;

    [Fact]
    public void ARoadOnANaturalDrawsFloorIsNoTrenchAndTheSameProfileCutIntoLevelGroundIs()
    {
        Assert.DoesNotContain(RoadRidges.Find(NaturalLine, NaturalHeights, NaturalDraw), s => s.Kind == RoadRidges.Kind.Trench);
        RoadRidges.Stretch trench = Assert.Single(RoadRidges.Find(NaturalLine, NaturalHeights, LevelHigh), s => s.Kind == RoadRidges.Kind.Trench);
        Assert.True(trench.Length >= RoadRidges.TrenchMinLength, $"{trench.Length:F1} m");
        Assert.Equal(3.5f, trench.Worst, 3);
    }

    [Fact]
    public void ARoadAtItsGroundOnANaturalCrestIsNoRidgeAndTheSameProfileBuiltUpOnFillIs()
    {
        Assert.DoesNotContain(RoadRidges.Find(NaturalLine, NaturalHeights, NaturalCrest), s => s.Kind == RoadRidges.Kind.Ridge);
        RoadRidges.Stretch ridge = Assert.Single(RoadRidges.Find(NaturalLine, NaturalHeights, LevelLow), s => s.Kind == RoadRidges.Kind.Ridge);
        Assert.True(ridge.Length >= RoadRidges.MinLength, $"{ridge.Length:F1} m");
        Assert.Equal(3.5f, ridge.Worst, 3);
    }

    /// <summary>A road part way up on fill along a natural crest: its ridge is its own fill (2.5 m, over RoadRidges.Depth), not
    /// the crest's flanks under it (6 m).</summary>
    [Fact]
    public void ARoadOnFillAlongANaturalCrestIsARidgeAsHighAsItsFill()
    {
        List<float> raised = NaturalLine.Select(_ => 38.5f).ToList();
        RoadRidges.Stretch ridge = Assert.Single(RoadRidges.Find(NaturalLine, raised, NaturalCrest), s => s.Kind == RoadRidges.Kind.Ridge);
        Assert.Equal(2.5f, ridge.Worst, 3);
    }

    /// <summary>When the road's own cut and fill under a point are within threshold, RoadRidges.Find skips the six side queries
    /// altogether, sampling only the road point itself.</summary>
    [Fact]
    public void FindSkipsSideQueriesWhenCutAndFillAreWithinThreshold()
    {
        int calls = 0;
        float CountingDraw(Vector2 p) { calls++; return NaturalDraw(p); }
        Assert.Empty(RoadRidges.Find(NaturalLine, NaturalHeights, CountingDraw));
        Assert.Equal(NaturalLine.Count, calls);
    }
}
