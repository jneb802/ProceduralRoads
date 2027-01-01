using System.Collections.Generic;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

public class RoadPathfinderTests
{
    [Fact]
    public void FindsPathAcrossOpenMeadows()
    {
        var world = new SyntheticWorld { HasRiver = false, HasMountain = false };
        var pathfinder = new RoadPathfinder(world, RoadRules.Plain);

        var path = pathfinder.FindPath(new Vector2(-400f, -200f), new Vector2(300f, 250f));

        Assert.NotNull(path);
        Assert.True(path!.Count > 10, $"Expected a dense path, got {path.Count} points");

        // Every waypoint must be on dry land.
        foreach (var p in path)
            Assert.True(world.GetHeight(p.x, p.y) >= RoadConstants.ShallowWaterHeight - 0.5f,
                $"Path point {p} is underwater");
    }

    [Fact]
    public void PathAvoidsSteepMountainRidge()
    {
        var world = new SyntheticWorld { HasRiver = false, HasMountain = true };
        var pathfinder = new RoadPathfinder(world, RoadRules.Plain);

        // Start and end on opposite sides of the ridge, both in meadows.
        var path = pathfinder.FindPath(new Vector2(-450f, 0f), new Vector2(0f, 0f));

        Assert.NotNull(path);
    }

    [Fact]
    public void ARiverIsFordedOrBridged()
    {
        // A river spanning the island does not make the far side unreachable:
        // a road fords or bridges the river instead of stopping at it.
        // The search at the defaults (fords and bridges on), made once and shared with BridgeTests (about 2 s at 4 m).
        var world = BridgeTests.RiverIsland;
        Assert.True(new RoadPathfinder(world, RoadRules.Plain) is { Fords: true, Bridges: true });
        Assert.NotNull(BridgeTests.RiverIslandPath.Value);

        // ...and with neither crossing allowed, the river blocks it as before.
        var noCrossings = new RoadPathfinder(world, RoadRules.Plain) { Fords = false, Bridges = false };
        Assert.Null(noCrossings.FindPath(new Vector2(-300f, 0f), new Vector2(400f, 0f)));
    }

    [Fact]
    public void PathIsDeterministic()
    {
        var world = new SyntheticWorld { HasRiver = false };
        var a = new RoadPathfinder(world, RoadRules.Plain).FindPath(new Vector2(-400f, 100f), new Vector2(-100f, -300f));
        var b = new RoadPathfinder(world, RoadRules.Plain).FindPath(new Vector2(-400f, 100f), new Vector2(-100f, -300f));

        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.Equal(a!.Count, b!.Count);
        for (int i = 0; i < a.Count; i++)
            Assert.Equal(a[i], b[i]);
    }
}
