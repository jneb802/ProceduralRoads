using System.Collections.Generic;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The search to a location's doors (RoadPathfinder.FindPathBetween): several starts and ends, each priced, and the road found
/// ends at the cheapest end with its price counted, not the nearest.
/// </summary>
public class DoorSearchTests
{
    private sealed class Flat : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 40f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float w, out float width) { w = 0f; width = 0f; }
    }

    [Fact]
    public void TheSearchEndsAtTheCheapestDoorWithItsPriceCounted()
    {
        var world = new Flat();
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        var finder = new RoadPathfinder(world, RoadRules.Plain) { Meander = 0f };
        var start = new[] { (new Vector2(0f, 0f), 0f) };
        Vector2 near = new Vector2(80f, 0f), far = new Vector2(160f, 0f);

        Assert.NotNull(finder.FindPathBetween(start, new[] { (near, 200f), (far, 0f) }, null, null));
        Assert.Equal(1, finder.LastEndIndex);
        var path = finder.FindPathBetween(start, new[] { (near, 0f), (far, 0f) }, null, null);
        Assert.NotNull(path);
        Assert.Equal(0, finder.LastEndIndex);
        Assert.Equal(near, path![path.Count - 1]);
    }

    [Fact]
    public void OneStartAndOneEndIsTheOrdinarySearch()
    {
        var world = new Flat();
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        var finder = new RoadPathfinder(world, RoadRules.Plain) { Meander = 0f };
        Vector2 a = new Vector2(0f, 0f), b = new Vector2(120f, 40f);
        var plain = finder.FindPath(a, b);
        float cost = finder.LastPathCost;
        var between = finder.FindPathBetween(new[] { (a, 0f) }, new[] { (b, 0f) }, a, b);
        Assert.Equal(plain, between);
        Assert.Equal(cost, finder.LastPathCost);
    }

    [Fact]
    public void TheSwitchesDefaultAsTheyPlayAndAPointHasNoDoors()
    {
        Assert.Equal(2, RoadNetworkGenerator.DoorTries);
        Assert.Equal(3, RoadNetworkGenerator.DoorWeight);
        Assert.Empty(RoadNetworkGenerator.DoorsOf(new Vector2(0f, 0f), 0f, 4f, TestRecord.Current));
    }

    /// <summary>A door on a location's ring (KeepOutEdge + AimOut) whose nearest 8 m grid cell centre falls inside the location's
    /// clearance is still reached and left directly at the exact door, without stepping into the clearance or needing a straight lead-in.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADoorWhoseGridCellFallsInsideTheLocationsClearanceIsReachedDirectly(bool departing)
    {
        var world = new Flat();
        using var scope = new ValheimWorldScope().WithWorld(world);
        RoadNetworkGenerator.Reset();
        RoadLocationProtection.Reset();
        try
        {
            var centre = new Vector2(0f, 0f);
            float footprint = 20f, clearance = RoadLocationProtection.Clearance(RoadConstants.RoadWidth);
            RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(centre, footprint) });
            // Ring = 20 + 4 + 0.5 = 24.5; WorldToGrid((24.5, 0)) = (3, 0) -> cell centre (24, 0), on/inside the 24.0 keep-out ring.
            Vector2 door = new(footprint + clearance + PlacedLocations.AimOut, 0f);
            Vector2 far = new(120f, 0f);
            var finder = new RoadPathfinder(world, RoadRules.Plain) { Meander = 0f, LocationClearance = clearance };

            List<Vector2>? path = departing
                ? finder.FindPathBetween(new[] { (door, 0f) }, new[] { (far, 0f) }, door, far)
                : finder.FindPathBetween(new[] { (far, 0f) }, new[] { (door, 0f) }, far, door);

            Assert.NotNull(path);
            Assert.Equal(departing ? door : far, path![0]);
            Assert.Equal(departing ? far : door, path[path.Count - 1]);
            Assert.All(path, p => Assert.True((p - centre).magnitude > footprint + clearance,
                $"waypoint {p} entered the location clearance {footprint + clearance}"));
        }
        finally
        {
            RoadLocationProtection.Reset();
        }
    }
}
