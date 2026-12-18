using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A road to a location is carried on over the ground the location only paints, up to the
/// ground it shapes, instead of stopping at the edge of everything its terrain modifiers touch.
/// </summary>
public class LocationDoorTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    /// <summary>Level meadow at 40 m.</summary>
    private sealed class Level : WorldGenerator
    {
        public override float GetHeight(float x, float z) => 40f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 24;
    }

    /// <summary>Crypt4's levelling round its centre: a disc 5 m across (its mound's 3 m left out: a crypt is entered at its
    /// root, at its door, and is placed first to find it, PlacedLocationShape.DoorLandings),
    /// exterior radius 18 m, and paints cleared ground out to 30 m.</summary>
    private static readonly IReadOnlyList<LevelOp> Crypt4 = new[] { new LevelOp(0f, 0f, 0f, 5f, false, 0f, 20f) };
    private const float Crypt4Exterior = 18f, Crypt4Paint = 30f;
    /// <summary>A cave's floor off its centre (MountainCave02): where it lies turns with the cave.</summary>
    private static readonly IReadOnlyList<LevelOp> CaveFloor = new[] { new LevelOp(-0.06f, -4.75f, -4.09f, 4f, false, 7f, 3f) };

    public LocationDoorTests()
    {
        _scope.WithWorld(new Level());
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        PlacedLocations.Reset();
    }

    public void Dispose()
    {
        SetPathfinder(null);
        LocationLevelling.Source = null;
        RoadLocationProtection.Reset();
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    private static void SetPathfinder(RoadPathfinder? pathfinder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, pathfinder);

    private static void Place(Vector2 centre, IReadOnlyList<LevelOp> ops)
    {
        // A crypt turns with its door, so the game places it first: on the preload list (RoadLocationProtection.Enterable).
        PlacedLocations.Preload(centre);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(centre, Crypt4Paint,
            LocationLevelling.ArrivalReach(ops, Crypt4Exterior, Crypt4Paint)) });
        LocationLevelling.Source = c => (c - centre).magnitude < 0.5f ? ops : null;
        SetPathfinder(new RoadPathfinder(WorldGenerator.instance, RoadRules.Plain) { Stairs = false, TerrainVarianceThreshold = 1000f, Meander = 0f });
    }

    private static float NearestRoad(Vector2 centre, out RoadSpatialGrid.RoadPoint nearest)
    {
        nearest = default;
        float best = float.PositiveInfinity;
        foreach (var rp in RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(centre.x, 0f, centre.y), 80f))
        {
            if (!rp.IsRoad) continue;
            float d = Vector2.Distance(rp.p, centre);
            if (d < best) { best = d; nearest = rp; }
        }
        return best;
    }

    /// <summary>The reach the reached test measures at a ring (the keep-out edge and a path cell past it), read without the
    /// footprint index: the same answer as with it, from a placed location's saved levelling, and for a location with no record
    /// the answer the index gives before it is built (its exterior radius).</summary>
    [Fact]
    public void TheReachedReachIsTheKeepOutEdgeWithoutTheFootprintIndex()
    {
        var crypt = new Vector2(0f, 0f);
        var cave = new Vector2(400f, 0f);
        var other = new Vector2(-400f, 0f);
        float caveWhole = LocationLevelling.GroundReach(CaveFloor);
        Assert.Equal(new Vector2(-0.06f, -4.75f).magnitude + 7f, caveWhole, 4);
        foreach (var (centre, ops) in new[] { (crypt, Crypt4), (cave, CaveFloor) })
        {
            PlacedLocations.Preload(centre);
            PlacedLocations.Remember(new PlacedLocationRecord { Prefab = "Test", Centre = centre, Ops = new List<LevelOp>(ops) });
        }
        // The index as a prefab read builds it: the crypt's paint out to 30 m; the cave (exterior 5 m) shapes ground off its
        // centre out past its exterior, and paints no farther.
        const float CaveExterior = 5f;
        RoadLocationProtection.Set(new[]
        {
            new RoadLocationProtection.Footprint(crypt, Crypt4Paint, LocationLevelling.ArrivalReach(Crypt4, Crypt4Exterior, Crypt4Paint)),
            new RoadLocationProtection.Footprint(cave, caveWhole, LocationLevelling.ArrivalReach(CaveFloor, CaveExterior, caveWhole)),
        });
        float WithIndex(Vector2 c, float r) => RoadNetworkGenerator.KeepOutEdge(c, r, RoadConstants.RoadWidth) + RoadNetworkGenerator.ReachPastEdge;
        float past = RoadLocationProtection.Clearance(RoadConstants.RoadWidth) + RoadNetworkGenerator.ReachPastEdge;
        float crypts = WithIndex(crypt, Crypt4Exterior), caves = WithIndex(cave, CaveExterior);
        Assert.Equal(Crypt4Exterior + past, crypts, 4);
        Assert.Equal(caveWhole + past, caves, 4);
        Assert.Equal(crypts, RoadNetworkGenerator.ArrivalReach(crypt, Crypt4Exterior), 4);
        Assert.Equal(caves, RoadNetworkGenerator.ArrivalReach(cave, CaveExterior), 4);
        // Without the index: the same, read from the records alone.
        RoadLocationProtection.Reset();
        Assert.Equal(crypts, RoadNetworkGenerator.ArrivalReach(crypt, Crypt4Exterior), 4);
        Assert.Equal(caves, RoadNetworkGenerator.ArrivalReach(cave, CaveExterior), 4);
        // No record: its exterior radius, as the keep-out edge answers with no footprint for it.
        Assert.Equal(WithIndex(other, Crypt4Exterior), RoadNetworkGenerator.ArrivalReach(other, Crypt4Exterior), 4);
    }

    [Fact]
    public void ACrypt4sOwnRoadStopsAtItsStructureNotAtItsPaint()
    {
        Assert.Equal(Crypt4Exterior, LocationLevelling.ArrivalReach(Crypt4, Crypt4Exterior, Crypt4Paint), 3);
        Assert.Equal(Crypt4Paint, LocationLevelling.ArrivalReach(CaveFloor, Crypt4Exterior, Crypt4Paint), 3);
        Assert.Equal(Crypt4Paint, LocationLevelling.ArrivalReach(null, Crypt4Exterior, Crypt4Paint), 3);
        // A smoothing reach past the exterior is shaped ground too.
        Assert.Equal(25f, LocationLevelling.ArrivalReach(new[] { new LevelOp(0f, 0f, 0f, 10f, false, 25f, 3f) }, Crypt4Exterior, Crypt4Paint), 3);

        var crypt = new Vector2(0f, 0f);
        Place(crypt, Crypt4);
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(200f, 0f), 0f, crypt, Crypt4Exterior, 4f, TestRecord.Current, "to the crypt"));
        // The structure's edge (18) + 4, not the paint ring (30) + half the width + 2 m.
        float end = NearestRoad(crypt, out _);
        Assert.InRange(end, 21f, 23f);
        // Its stretch over the crypt's paint is stored into the location: the terrain writer levels and paints it
        // there along itself only, and every other point inside a footprint is left alone.
        var inside = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(0f, 0f, 0f), Crypt4Paint)
            .Where(rp => rp.IsRoad && Vector2.Distance(rp.p, crypt) < Crypt4Paint - 0.5f).ToList();
        Assert.NotEmpty(inside);
        Assert.All(inside, rp => Assert.True(rp.intoLocation));
        Assert.All(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(150f, 0f, 0f), 20f).Where(rp => rp.IsRoad), rp => Assert.False(rp.intoLocation));
        Assert.True(RoadNetworkGenerator.Reached(new Vector3(0f, 40f, 0f), Crypt4Exterior, TestRecord.Current));
    }

    [Fact]
    public void ALocationWhoseGroundTurnsWithItKeepsItsWholeFootprint()
    {
        var cave = new Vector2(0f, 0f);
        Place(cave, CaveFloor);
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(200f, 0f), 0f, cave, Crypt4Exterior, 4f, TestRecord.Current, "to the cave"));
        Assert.True(NearestRoad(cave, out _) >= Crypt4Paint + 4f - 0.5f);
    }

    [Fact]
    public void AnotherRoadStillKeepsOutOfTheLocationsPaint()
    {
        var crypt = new Vector2(0f, 0f);
        Place(crypt, Crypt4);
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(-200f, 10f), 0f, new Vector2(200f, 10f), 0f, 4f, TestRecord.Current, "past the crypt"));
        Assert.True(NearestRoad(crypt, out _) >= Crypt4Paint, "a road past the crypt ran over its paint");
        // And it does not count as reaching it: only a road to the crypt's own edge does.
        Assert.False(RoadNetworkGenerator.Reached(new Vector3(0f, 40f, 0f), Crypt4Exterior, TestRecord.Current));
    }

    [Fact]
    public void AnArrivalCarriedInStillCannotCrossTheStructure()
    {
        var crypt = new Vector2(0f, 0f);
        Place(crypt, Crypt4);
        // Ends at the carried-in edge (18 + 4) on the far side, having crossed the structure: refused.
        var across = new List<Vector2> { new(60f, 0f), new(-22f, 0f) };
        var toCrypt = new RoadLocationProtection.Targets(null, crypt);
        Assert.Null(RoadSpatialGrid.PlanRoadPath(across, 4f, WorldGenerator.instance, RoadRules.Plain, locations: toCrypt));
        // Straight in to that edge: built.
        var straight = new List<Vector2> { new(60f, 0f), new(22f, 0f) };
        Assert.NotNull(RoadSpatialGrid.PlanRoadPath(straight, 4f, WorldGenerator.instance, RoadRules.Plain, locations: toCrypt));
    }
}
