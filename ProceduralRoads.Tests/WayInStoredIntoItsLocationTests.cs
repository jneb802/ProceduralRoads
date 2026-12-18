using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A way onto a placed Location's landing is stored into the Location it is carried into (RoadLocationProtection.Targets.Into, set by
/// RoadNetworkGenerator.PlanWayIn), at the road's start as at its end (RoadLocationProtection.Targets.Location, read by
/// RoadSpatialGrid.PointsOf for every road carried on into a Location). A way in at a road's start is planned with the road's end
/// as its other target; where that end was a placed Location too, its points were stored into the end's Location, and inside the
/// start's footprint the terrain writer (RoadLocationProtection.Admits) left the ground to the Location: the road stored up to
/// 4.3 m off the ground a player meets there, the stored-point gates blind to it.
/// </summary>
public sealed class WayInStoredIntoItsLocationTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private const float Ground = 40f, Road = 41f, Radius = 20f, Width = 4f;
    /// <summary>The Location the way in is carried into, and the other end of its road, another placed Location.</summary>
    private static readonly Vector2 Into = new(0f, 0f), Other = new(300f, 0f);

    private sealed class Flat : WorldGenerator { public override float GetHeight(float x, float z) => Ground; }

    public WayInStoredIntoItsLocationTests()
    {
        _scope.WithWorld(new Flat());
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        RoadSpatialGrid.Clear();
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(Into, Radius), new RoadLocationProtection.Footprint(Other, Radius) });
        PlacedLocations.Preload(Into, (_, _) => Ground);
        PlacedLocations.Preload(Other, (_, _) => Ground);
    }

    public void Dispose()
    {
        PlacedLocations.Reset();
        RoadLocationProtection.Reset();
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    /// <summary>The way in's targets as PlanWayIn plans them: the Location at the road's start or end, the road's other end, Into.</summary>
    private static RoadLocationProtection.Targets WayInTargets(bool atStart) =>
        atStart ? new RoadLocationProtection.Targets(Into, Other, Into) : new RoadLocationProtection.Targets(Other, Into, Into);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWayInIsPlannedIntoTheLocationItIsCarriedIntoAtEitherEndOfItsRoad(bool atStart) =>
        Assert.Equal(Into, WayInTargets(atStart).Location);

    /// <summary>The way in stored as generation stores it (RoadSpatialGrid.CommitRoad, into its Location) 1 m above the Location's
    /// ground: every point in its footprint is stored into it, and the terrain writer and the finished-ground predictor both build
    /// the road's height there, not the Location's ground.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWayInAtEitherEndIsBuiltAtItsStoredHeightInItsLocation(bool atStart)
    {
        var points = Enumerable.Range(0, 36).Select(k => new Vector2(0f, 5f + k)).ToList();
        var plan = new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => Road), points.ConvertAll(_ => default(RoadPointDebugInfo)), Width, 35f, false)
            { Locations = WayInTargets(atStart) };

        RoadSpatialGrid.CommitRoad(new List<RoadSpatialGrid.PlannedPath> { plan }, intoLocation: true, ownChecked: true);

        var inside = RoadSpatialGrid.SnapshotAllRoadPoints().Where(p => p.p.magnitude <= Radius).ToList();
        Assert.NotEmpty(inside);
        Assert.All(inside, p => Assert.True(p.intoLocation && p.location == Into,
            FormattableString.Invariant($"the point at ({p.p.x:F1}, {p.p.y:F1}) is stored into {(p.intoLocation ? p.location.ToString() : "no Location")}")));

        Vector2s zone = new(0, 0);
        Heightmap hm = Heightmap.CreateForZone(zone);
        TerrainComp tc = hm.m_terrainComp!;
        RoadTerrainModifier.ApplyRoadTerrainModsWithContext(zone, RoadSpatialGrid.GetRoadPointsInZone(zone), hm, tc);
        int grid = tc.m_width + 1;
        float spacing = RoadConstants.ZoneSize / tc.m_width;
        Func<int, int, float> finished = RoadTerrainModifier.FinishedGround((_, _) => Ground, TestRecord.Current);
        foreach (int z in new[] { 8, 12, 16 })
        {
            int at = Mathf.RoundToInt(z / spacing + tc.m_width / 2f) * grid + Mathf.RoundToInt(tc.m_width / 2f);
            float written = Ground + (tc.m_modifiedHeight[at] ? tc.m_levelDelta[at] + tc.m_smoothDelta[at] : 0f);
            Assert.True(Mathf.Abs(written - Road) < 0.05f, FormattableString.Invariant($"the writer builds {written:F2} at (0, {z}) under the way in stored at {Road:F2}"));
            Assert.Equal(written, finished(0, z), 3);
        }
    }
}
