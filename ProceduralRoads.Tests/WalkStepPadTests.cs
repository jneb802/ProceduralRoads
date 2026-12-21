using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The walk judge (RoadNetworkGenerator.WalkStep) reads a road's staircases' start pads as it stores them, each its own piece, as the
/// walk gate reads every stored point. A turned 4 m staircase climbing 1 m laid its foot's pad under its own walked pieces up to
/// its top's edge (offline, on a generated world): 0.9 m between the pad and the top's road, half a metre apart, which the judge must
/// read: the road is refused (reject, never protect), so another layout or route is found.
/// </summary>
public class WalkStepPadTests
{
    private static RoadSpatialGrid.PlannedPath Line(Vector2 from, Vector2 to, float height)
    {
        int n = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(from, to)));
        var points = Enumerable.Range(0, n + 1).Select(k => Vector2.Lerp(from, to, (float)k / n)).ToList();
        return new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => height), points.ConvertAll(_ => default(RoadPointDebugInfo)), 4f, n, false);
    }

    /// <summary>A pad: a 3 m square of points every half metre, level.</summary>
    private static RoadSpatialGrid.PlannedPath Pad(Vector2 corner, float height)
    {
        var points = new List<Vector2>();
        for (float x = 0f; x <= 3f; x += 0.5f) for (float z = 0f; z <= 3f; z += 0.5f) points.Add(corner + new Vector2(x, z));
        return new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => height), points.ConvertAll(_ => default(RoadPointDebugInfo)), 0.5f, 0f, false);
    }

    [Fact]
    public void AStartPadAStepBelowTheRoadBesideItIsAStepNoOneWalksUp()
    {
        // The top's road runs along z = 3.5, 0.9 m over the foot's pad that reaches z = 3.
        var road = new List<RoadSpatialGrid.PlannedPath> { Line(new Vector2(-5f, 3.5f), new Vector2(10f, 3.5f), 43.34f) };
        Assert.Null(RoadNetworkGenerator.WalkStep(road, out _));
        string? step = RoadNetworkGenerator.WalkStep(road, out Vector2 at, new[] { Pad(new Vector2(0f, 0f), 42.44f) });
        Assert.NotNull(step);
        Assert.StartsWith(RoadNetworkGenerator.WalkStepRefusal, step);
        Assert.True(at.y >= 1.9f, $"at {at}"); // a pad point within the reach of the road
    }

    [Fact]
    public void APadLevelWithItsRoadsEndIsNoStep()
    {
        // The road ends on the pad's edge at the pad's height and climbs away from it within the cap.
        var road = new List<RoadSpatialGrid.PlannedPath> { Line(new Vector2(1.5f, 3f), new Vector2(1.5f, 12f), 42.44f) };
        Assert.Null(RoadNetworkGenerator.WalkStep(road, out _, new[] { Pad(new Vector2(0f, 0f), 42.44f) }));
        // Two pads of one road, each its own piece, level: nothing between their points.
        Assert.Null(RoadNetworkGenerator.WalkStep(road, out _, new[] { Pad(new Vector2(0f, 0f), 42.44f), Pad(new Vector2(3.5f, 0f), 42.5f) }));
    }
}
