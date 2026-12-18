using System.Collections.Generic;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A passing road serves a placed Location's landing, so the Location needs no spur of its own, only within the one reach of the
/// landing (RoadNetworkGenerator.LandingReach, 10 m), where the gap is walkable (StairLayout.Walkable), dry (RoadWater.BuiltDry)
/// and at least one of the Location's own built pieces is in sight from a player's eye over the road, the line blocked only by
/// the ground and the rocks the Location keeps (RoadNetworkGenerator.ServesAcross).
/// </summary>
public partial class LocationsFirstTests
{
    /// <summary>The frost cave with <paramref name="rocks"/> in its record, ready.</summary>
    private PlacedLocation CaveWith(params LocationRock[] rocks)
    {
        PlacedLocation cave = Cave();
        cave.Record.Rocks.AddRange(rocks);
        PlacedLocations.Ready(cave);
        return cave;
    }

    /// <summary>Whether a road passing across the cave's front, <paramref name="out_"/> metres out from its landing,
    /// <paramref name="over"/> over the landing's ground, reaches it.</summary>
    private static bool ReachedByAPassingRoad(PlacedLocation cave, float out_, float over)
    {
        RoadSpatialGrid.Clear();
        Vector2 landing = cave.Shape.Landing, front = cave.Shape.Front, side = new(front.y, -front.x);
        Vector2 middle = landing + front * out_;
        float h = cave.Ground(landing.x, landing.y) + over;
        var points = new List<Vector2> { middle - side, middle, middle + side };
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => h), points.ConvertAll(_ => default(RoadPointDebugInfo)), 4f, 6f, false));
        bool reached = RoadNetworkGenerator.LandingReached(cave);
        RoadSpatialGrid.Clear();
        return reached;
    }

    /// <summary>The one reach is 10 m: a level road passing 9.5 m out from the landing, the cave's piece in sight over level
    /// ground, serves it; 10.5 m out it does not.</summary>
    [Fact]
    public void APassingRoadServesALandingWithinTheOneReachOfTenMetres()
    {
        Assert.Equal(10f, RoadNetworkGenerator.LandingReach);
        PlacedLocation cave = CaveWith(Piece(new Vector2(0f, 0f), 50f, 56f));
        Assert.True(ReachedByAPassingRoad(cave, 9.5f, 0f));
        Assert.False(ReachedByAPassingRoad(cave, 10.5f, 0f));
    }

    /// <summary>Walkable is a walker's step (StairLayout.Walkable, 0.2 m): a road 0.15 m over the landing serves it, one 0.3 m
    /// over or under it does not (though within ReachRise, 1.5 m).</summary>
    [Fact]
    public void APassingRoadServesALandingOnlyAStepFromIt()
    {
        PlacedLocation cave = CaveWith(Piece(new Vector2(0f, 0f), 50f, 56f));
        Assert.True(ReachedByAPassingRoad(cave, 6f, 0.15f));
        Assert.True(ReachedByAPassingRoad(cave, 6f, -0.15f));
        Assert.False(ReachedByAPassingRoad(cave, 6f, 0.3f));
        Assert.False(ReachedByAPassingRoad(cave, 6f, -0.3f));
    }

    /// <summary>Visible: with no built piece of its own in sight a passing road does not serve the Location, so it keeps its own
    /// spur: none at all, or its only piece behind a large rock it keeps (LocationRock.KeptAt). Nothing is removed to make it
    /// visible. A road on its landing already (within a walk on's step of it) has no gap to see across.</summary>
    [Fact]
    public void APassingRoadServesALandingOnlyWhereOneOfTheLocationsPiecesIsInSight()
    {
        Assert.False(ReachedByAPassingRoad(CaveWith(), 6f, 0f));
        PlacedLocations.Reset();
        Assert.True(ReachedByAPassingRoad(CaveWith(), WalkOn.Step * 0.5f, 0f));
        PlacedLocations.Reset();

        PlacedLocation probe = Cave();
        Vector2 landing = probe.Shape.Landing, front = probe.Shape.Front;
        // A large rock (LocationRock.LargeRock) between the road and the piece, standing over the line of sight.
        var rock = new LocationRock(landing + front * 2f, 3f, 3f, 0f, 40f, 70f, "rock");
        Assert.True(rock.Large);
        PlacedLocation hidden = CaveWith(Piece(new Vector2(0f, 0f), 50f, 56f), rock);
        Assert.False(ReachedByAPassingRoad(hidden, 9f, 0f));
        PlacedLocations.Reset();
        // A second piece the rock does not hide: in sight.
        Vector2 side = new(front.y, -front.x);
        PlacedLocation seen = CaveWith(Piece(new Vector2(0f, 0f), 50f, 56f), rock, Piece(landing + side * 8f, 50f, 53f));
        Assert.True(ReachedByAPassingRoad(seen, 9f, 0f));
    }

    /// <summary>Dry: water across the gap between the road and the landing (the ground under the sea there) and the road does
    /// not serve it.</summary>
    [Fact]
    public void APassingRoadServesALandingOnlyAcrossDryGround()
    {
        PlacedLocation cave = CaveWith(Piece(new Vector2(0f, 0f), 50f, 56f));
        Assert.True(ReachedByAPassingRoad(cave, 8f, 0f));
        Vector2 landing = cave.Shape.Landing, front = cave.Shape.Front;
        System.Func<float, float, float> dry = cave.Ground;
        cave.Ground = (x, z) =>
        {
            float along = Vector2.Dot(new Vector2(x, z) - landing, front);
            return along > 2f && along < 3.5f ? 0f : dry(x, z);
        };
        Assert.False(ReachedByAPassingRoad(cave, 8f, 0f));
    }
}
