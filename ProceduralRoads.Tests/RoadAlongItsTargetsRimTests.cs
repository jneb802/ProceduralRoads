using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A road may run along its own target's rim, just outside the footprint (a trimmed arrival grazes its own location's clearance,
/// RoadLocationProtection.ArrivalKeep), while its band reaches inside. Inside a footprint only points stored into that location level
/// and paint (RoadTerrainModifier.EnteringAt, RoadLocationProtection.Admits). A point outside the footprint was stored into no
/// location (RoadLocationProtection.Targets.Holding held only points in it), so the band's part inside the rim kept the location's
/// ground: on a road on a fill the built ground dipped metres under the stored road there (a 1.9 m dip and a 1.02 m walk step
/// beside a Crypt's 30 m rim). A point is stored into its own target where its write reaches it (RoadLocationEntry.InsideReach, the
/// writer's reach in a footprint): the writer and the finished-ground predictor build the road's height across its band.
/// </summary>
public sealed class RoadAlongItsTargetsRimTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private const float Ground = 40f, Road = 41f, Radius = 20f, Width = 4f;
    /// <summary>The road's centreline, 0.3 m outside the rim: its band reaches 1.7 m inside.</summary>
    private const float Along = Radius + 0.3f;
    /// <summary>The location the road runs along, and the other end of its road, another placed location.</summary>
    private static readonly Vector2 Location = new(0f, 0f), Other = new(300f, 0f), NoLocation = new(600f, 0f);

    private sealed class Flat : WorldGenerator { public override float GetHeight(float x, float z) => Ground; }

    public RoadAlongItsTargetsRimTests()
    {
        _scope.WithWorld(new Flat());
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        RoadSpatialGrid.Clear();
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(Location, Radius), new RoadLocationProtection.Footprint(Other, Radius) });
        PlacedLocations.Preload(Location, (_, _) => Ground);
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

    /// <summary>A plain road (not a way in) 1 m above the ground along the rim, planned to or from the location at either end
    /// (mirror as a parameter), stored as generation stores it (RoadSpatialGrid.CommitRoad).</summary>
    private static void CommitAlongTheRim(RoadLocationProtection.Targets targets)
    {
        var points = Enumerable.Range(-15, 31).Select(k => new Vector2(Along, k)).ToList();
        var plan = new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => Road), points.ConvertAll(_ => default(RoadPointDebugInfo)), Width, 35f, false)
            { Locations = targets };
        RoadSpatialGrid.CommitRoad(new List<RoadSpatialGrid.PlannedPath> { plan }, ownChecked: true);
    }

    /// <summary>The ground the writer builds at whole-metre vertices (<paramref name="x"/>, <paramref name="z"/>) of zone (0, 0), and the
    /// finished-ground predictor's there.</summary>
    private static List<(int x, int z, float written, float finished)> Built(params (int x, int z)[] at)
    {
        Vector2s zone = new(0, 0);
        Heightmap hm = Heightmap.CreateForZone(zone);
        TerrainComp tc = hm.m_terrainComp!;
        RoadTerrainModifier.ApplyRoadTerrainModsWithContext(zone, RoadSpatialGrid.GetRoadPointsInZone(zone), hm, tc);
        int grid = tc.m_width + 1;
        float spacing = RoadConstants.ZoneSize / tc.m_width;
        Func<int, int, float> finished = RoadTerrainModifier.FinishedGround((_, _) => Ground, TestRecord.Current);
        return at.Select(v =>
        {
            int i = Mathf.RoundToInt(v.z / spacing + tc.m_width / 2f) * grid + Mathf.RoundToInt(v.x / spacing + tc.m_width / 2f);
            float written = Ground + (tc.m_modifiedHeight[i] ? tc.m_levelDelta[i] + tc.m_smoothDelta[i] : 0f);
            return (v.x, v.z, written, finished(v.x, v.z));
        }).ToList();
    }

    /// <summary>Vertices inside the rim under the road's walked band (within its half width of the centreline).</summary>
    private static readonly (int x, int z)[] UnderTheBand = { (19, -3), (19, 0), (19, 3), (20, 0) };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARoadAlongItsOwnTargetsRimIsBuiltAtItsStoredHeightAcrossItsBand(bool atStart)
    {
        CommitAlongTheRim(atStart ? new RoadLocationProtection.Targets(Location, Other) : new RoadLocationProtection.Targets(Other, Location));

        foreach (var (x, z, written, finished) in Built(UnderTheBand))
        {
            Assert.True(new Vector2(x, z).magnitude <= Radius, "the vertex is inside the footprint");
            Assert.True(Mathf.Abs(written - Road) < 0.05f,
                FormattableString.Invariant($"the writer builds {written:F2} at ({x}, {z}) under the road stored at {Road:F2} along the rim"));
            Assert.Equal(written, finished, 3);
        }

        var reaching = RoadSpatialGrid.SnapshotAllRoadPoints()
            .Where(p => p.p.magnitude <= Radius + RoadLocationEntry.InsideReach(Width)).ToList();
        Assert.NotEmpty(reaching);
        Assert.All(reaching, p => Assert.True(p.intoLocation && p.location == Location,
            FormattableString.Invariant($"the point at ({p.p.x:F1}, {p.p.y:F1}) is stored into {(p.intoLocation ? p.location.ToString() : "no location")}")));
    }

    /// <summary>A road planned to neither end at the location keeps its ground: only the location's own roads change it.</summary>
    [Fact]
    public void ARoadAlongAnotherLocationsRimLeavesItsGround()
    {
        CommitAlongTheRim(new RoadLocationProtection.Targets(Other, NoLocation));

        Assert.All(RoadSpatialGrid.SnapshotAllRoadPoints(), p => Assert.False(p.intoLocation,
            FormattableString.Invariant($"the point at ({p.p.x:F1}, {p.p.y:F1}) is stored into a location")));
        foreach (var (x, z, written, finished) in Built(UnderTheBand))
        {
            Assert.Equal(Ground, written, 3);
            Assert.Equal(written, finished, 3);
        }
    }
}
