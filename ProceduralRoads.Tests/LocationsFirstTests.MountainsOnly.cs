using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

public partial class LocationsFirstPlateauTests : LocationsFirstTestBase
{
    /// <summary>Outside the Mountains a road to a placed location is still carried on onto its landing where a road gets there,
    /// with no staircase anywhere (<see cref="RoadNetworkGenerator.ApproachStairsAt"/>).</summary>
    [Fact]
    public void APlacedLocationOutsideTheMountainsStillGetsARoadOntoItsLanding()
    {
        _world.Biome = Heightmap.Biome.BlackForest;
        RoadNetworkGenerator.Reset();
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 0f), Footprint) });
        PlacedLocations.Reset();
        PlacedLocation cave = Cave();
        PlacedLocations.Ready(cave);
        LocationLevelling.Source = c => c.magnitude < 0.5f ? CaveFloor : null;
        SetPathfinder(new RoadPathfinder(_world, RoadRules.Plain) { Stairs = true, TerrainVarianceThreshold = 1000f, Meander = 0f });

        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, TestRecord.Current, "to the cave"),
            "last refusal: " + (RoadSpatialGrid.LastRefusal ?? "none"));

        Assert.True(PlacedLocations.Landed(cave.Centre));
        Assert.Empty(StairStructures.Runs);
        Assert.True(RoadNetworkGenerator.Reached(Vector3.zero, 10f, TestRecord.Current));
    }

    /// <summary>A placed location whose landing only a staircase climbs to: in the Mountains the staircase is laid onto it; elsewhere
    /// none is, and the road, which would end at the location's ring 16 m under its landing, is refused: not level with the
    /// location, it does not reach it.</summary>
    [Fact]
    public void APlacedLocationNoRoadClimbsGetsAStaircaseOntoItsLandingInEveryBiome()
    {
        PlacedLocation cave = OnAPlateau();
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, TestRecord.Current, "to the cave"),
            "last refusal: " + (RoadSpatialGrid.LastRefusal ?? "none"));
        Assert.True(PlacedLocations.Landed(cave.Centre));
        Assert.Single(StairStructures.Runs);

        // Outside the Mountains too: a staircase onto a placed Location's landing is tried in every biome (ApproachStairsAt).
        _world.Biome = Heightmap.Biome.Plains;
        cave = OnAPlateau();
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, TestRecord.Current, "to the cave"),
            "last refusal: " + (RoadSpatialGrid.LastRefusal ?? "none"));
        Assert.True(PlacedLocations.Landed(cave.Centre));
        Assert.Single(StairStructures.Runs);
        Assert.True(RoadNetworkGenerator.Reached(Vector3.zero, 10f, TestRecord.Current));
    }

    /// <summary>A boss's entrance keeps its staircase onto its landing outside the Mountains too
    /// (<see cref="RoadNetworkGenerator.ApproachStairsAt"/>): where no road gets onto its landing, a staircase is laid onto it
    /// and it is landed, reached on its own landing (<see cref="RoadNetworkGenerator.OwnLandingOnly"/>).</summary>
    [Fact]
    public void ABossEntranceOutsideTheMountainsWhoseLandingNoRoadGetsOntoGetsItsStaircase()
    {
        _world.Biome = Heightmap.Biome.Mistlands;
        PlacedLocation boss = OnAPlateau("Mistlands_DvergrBossEntrance1");

        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector2(0f, 120f), 0f, new Vector2(0f, 0f), 10f, 4f, TestRecord.Current, "to the entrance"),
            "last refusal: " + (RoadSpatialGrid.LastRefusal ?? "none"));

        Assert.Single(StairStructures.Runs);
        Assert.True(PlacedLocations.Landed(boss.Centre));
        Assert.True(RoadNetworkGenerator.Reached(Vector3.zero, 10f, TestRecord.Current));
    }
}
