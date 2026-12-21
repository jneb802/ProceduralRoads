using System.Collections.Generic;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Two locations close enough that clearing their protected footprints leaves
/// nothing to lay between them. A road there would have ended exactly where
/// the ground already is, so the question is not whether a road exists but
/// whether the network already reaches the location.
/// </summary>
public class AdjacentLocationTests : System.IDisposable
{
    public void Dispose() => RoadSpatialGrid.Clear();

    private sealed class Flat : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 40f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float w, out float width) { w = 0f; width = 0f; }
    }

    private static List<Vector2> Line(float x0, float x1, float z)
    {
        var path = new List<Vector2>();
        for (float x = x0; x <= x1; x += 4f) path.Add(new Vector2(x, z));
        return path;
    }

    [Fact]
    public void ALocationTheNetworkAlreadyReachesCountsAsServed()
    {
        // The project's own rule for "served": a road point inside the location's
        // footprint plus one path-grid step. A road running past the location is
        // what a road TO the location would have amounted to.
        RoadSpatialGrid.Clear();
        RoadSpatialGrid.AddRoadPath(Line(-400f, 400f, 0f), 4f, new Flat(), RoadRules.Plain, null, null);

        Assert.True(RoadNetworkGenerator.Reached(new Vector3(0f, 0f, 20f), 32f, TestRecord.Current),
            "a road through the location's own footprint did not count as reaching it");
        // Just outside the footprint plus a grid step.
        Assert.False(RoadNetworkGenerator.Reached(new Vector3(0f, 0f, 200f), 32f, TestRecord.Current));
    }

    [Fact]
    public void TwoAdjacentLocationsWithNoRoadNearThemAreNotConnected()
    {
        // The case that must NOT be counted: their footprints meet, so nothing
        // can be laid between them, and neither is reached by anything. Two
        // adjacent locations in the wild are still adjacent and still unreached.
        RoadSpatialGrid.Clear();
        Assert.False(RoadNetworkGenerator.Reached(new Vector3(5000f, 0f, 5000f), 32f, TestRecord.Current));
        Assert.False(RoadNetworkGenerator.Reached(new Vector3(5040f, 0f, 5000f), 32f, TestRecord.Current));
    }

    [Fact]
    public void ReachIsWhereARoadWouldHaveStoppedNotTheExteriorRadius()
    {
        // The reach has to follow the TRIMMER. A location whose terrain modifiers
        // reach well past its exterior radius pushes roads out to there, and
        // measuring from the exterior radius would call such a location unreached
        // while a road runs along its edge.
        RoadSpatialGrid.Clear();
        RoadLocationProtection.Reset();
        RoadSpatialGrid.AddRoadPath(Line(-400f, 400f, 0f), 4f, new Flat(), RoadRules.Plain, null, null);

        var centre = new Vector3(0f, 0f, 90f);
        const float exterior = 20f;
        // With only the exterior radius, a road 90 m away is out of reach.
        RoadLocationProtection.Source = () => new RoadLocationProtection.Footprint[0];
        RoadLocationProtection.Prime();
        Assert.False(RoadNetworkGenerator.Reached(centre, exterior, TestRecord.Current));

        // Declare the location's real footprint -- its levelling reaches 80 m --
        // and the same road is where a road to it stops.
        RoadLocationProtection.Reset();
        RoadLocationProtection.Source = () => new[] {
            new RoadLocationProtection.Footprint(new Vector2(centre.x, centre.z), 80f) };
        RoadLocationProtection.Prime();
        Assert.True(RoadNetworkGenerator.Reached(centre, exterior, TestRecord.Current));

        RoadLocationProtection.Source = null;
        RoadLocationProtection.Reset();
    }
}
