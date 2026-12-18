using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Writer line: the ground the terrain writer leaves to a placed Location is the ground under its own built pieces and kept rocks
/// (RoadLocationProtection.KeepsGround over RoadNetworkGenerator.PieceVertices), not its whole footprint. A staircase's cut beside a
/// piece, inside the footprint, is written up to that ground and never lowers or raises it.
/// </summary>
public sealed class WriterLineTests : IDisposable
{
    private const int Width = 64;
    private const float Natural = 34f, Placed = 47f, Radius = 20f, CutHeight = 44f;
    private static readonly Vector2 Centre = new(0f, 0f);
    /// <summary>A built piece 0.5 m square, 9.5 m east of the centre, inside the footprint.</summary>
    private static readonly Vector2 PieceAt = new(9.5f, 0f);
    /// <summary>A staircase's cut 3.5 m west of the piece, 3 m under the ground the Location leaves: its batter (StairLayout.CutRadius
    /// out, then a metre per metre) still asks 0.75 m off the vertex at x = 9, under the piece.</summary>
    private static readonly Vector3 Cut = new(6f, CutHeight, 0f);
    private readonly ValheimWorldScope _scope = new();
    private PlacedLocation _location = null!;

    private sealed class FlatWorld : WorldGenerator
    {
        public override float GetHeight(float x, float z) => Natural;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
    }

    public WriterLineTests()
    {
        _scope.WithWorld(new FlatWorld());
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(Centre, Radius) });
        Func<float, float, float> ground = (_, _) => Placed;
        var pieces = new[] { new LocationRock(PieceAt, 0.25f, 0.25f, 0f, Placed, Placed + 2f, "dvergrprops_wood_wall", built: true) };
        PlacedLocationShape shape = PlacedLocationShape.Of(Centre, 0f, PlacedLocationShape.DoorFlat, 0f, pieces, ground, false, Placed,
            "Mistlands_GuardTower1_ruined_new", bodyKnown: true);
        _location = new PlacedLocation { Record = new PlacedLocationRecord { Centre = Centre, Prefab = "Mistlands_GuardTower1_ruined_new" }, Ground = ground, Shape = shape };
        PlacedLocations.Ready(_location);
    }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        RoadLocationProtection.Reset();
        _scope.Dispose();
    }

    private static int Index(int x, int z) => (z + Width / 2) * (Width + 1) + (x + Width / 2);

    /// <summary>The ground the writer leaves at each vertex of the zone at the origin, the cut alone written.</summary>
    private Func<int, int, float> Written()
    {
        using var plain = PlainEarthworks.Apply();
        var zone = new Vector2s(0, 0);
        Heightmap hm = _scope.RegisterHeightmap(zone, Width);
        TerrainComp tc = hm.m_terrainComp!;
        RoadTerrainModifier.ApplyRoadTerrainModsWithContext(zone, new List<RoadSpatialGrid.RoadPoint> { RoadSpatialGrid.CutPoint(Cut, StairLayout.CutWidth) }, hm, tc);
        return (x, z) =>
        {
            float baseHeight = RoadLocationProtection.Contains(new Vector2(x, z)) ? Placed : Natural;
            int i = Index(x, z);
            return tc.m_modifiedHeight[i] ? baseHeight + tc.m_levelDelta[i] + tc.m_smoothDelta[i] : baseHeight;
        };
    }

    /// <summary>The vertices under the piece (the final check's own: RoadNetworkGenerator.PieceVertices).</summary>
    private List<(int x, int z)> UnderThePiece() => RoadNetworkGenerator.PieceVertices(_location.Shape.Body.Single(r => r.Built), _location.Ground);

    [Fact]
    public void ACutBesideAPieceNeverMovesTheGroundUnderIt()
    {
        Func<int, int, float> written = Written();
        RoadSpatialGrid.CommitCuts(new[] { Cut }, StairLayout.CutWidth);
        Func<int, int, float> predicted = RoadTerrainModifier.FinishedGround((_, _) => Natural, TestRecord.Current);
        List<(int x, int z)> under = UnderThePiece();
        Assert.Contains((9, 0), under);
        foreach (var (x, z) in under)
        {
            Assert.Equal(Placed, written(x, z));
            Assert.Equal(Placed, predicted(x, z));
        }
        // Off the piece's ground, inside the footprint, the cut and its batter are written, and predicted the same.
        Assert.Equal(CutHeight, written(6, 0), 3);
        Assert.Equal(CutHeight + 1.25f, written(8, 0), 3);
        Assert.Equal(written(8, 0), predicted(8, 0), 3);
        Assert.True(RoadLocationProtection.KeepsGround(new Vector2(9f, 0f)));
        Assert.False(RoadLocationProtection.KeepsGround(new Vector2(6f, 0f)));
    }

    /// <summary>A Location's own rocks and boulders keep their ground too, as its built
    /// pieces do (RoadNetworkGenerator.UnderLocationBody, through the rock owner's choice of the rocks it keeps, LocationRock.Kept:
    /// a large one wherever it stands, any round its mouth). The same cut's batter, the wall replaced by a boulder 4 m square
    /// whose west face stands where the wall did, never lowers the ground under the boulder; its batter is written beside it.
    /// A small rock away from its mouth is not one the Location keeps (an approach may clear it): its ground is the writer's.</summary>
    [Theory]
    [InlineData(2f, 0f, true)]
    [InlineData(2f, Radius, true)]
    [InlineData(0.5f, 0f, false)]
    public void ABatterBesideALocationRockNeverCutsTheGroundUnderIt(float half, float rockRadius, bool kept)
    {
        PlacedLocations.Reset();
        Func<float, float, float> ground = (_, _) => Placed;
        var rock = new LocationRock(new Vector2(9f + half, 0f), half, half, 0f, Placed, Placed + 3f, "rock4_coast");
        PlacedLocationShape shape = PlacedLocationShape.Of(Centre, 0f, PlacedLocationShape.DoorFlat, rockRadius, new[] { rock }, ground, false, Placed,
            "Mistlands_GuardTower1_ruined_new", bodyKnown: true);
        Assert.Equal(kept, shape.Body.Contains(rock) || shape.Rocks.Contains(rock));
        _location = new PlacedLocation { Record = new PlacedLocationRecord { Centre = Centre, Prefab = "Mistlands_GuardTower1_ruined_new" }, Ground = ground, Shape = shape };
        PlacedLocations.Ready(_location);
        Func<int, int, float> written = Written();
        List<(int x, int z)> under = RoadNetworkGenerator.PieceVertices(rock, ground);
        Assert.Contains((9, 0), under);
        Assert.Equal(kept, RoadLocationProtection.KeepsGround(new Vector2(9f, 0f)));
        if (kept)
            foreach (var (x, z) in under) Assert.Equal(Placed, written(x, z));
        else
            Assert.True(written(9, 0) < Placed - 0.25f, $"a rock the Location does not keep leaves its ground to the writer: {written(9, 0)}");
        // Beside it (past its ground, StructureGround.HeldReach off its box), inside the footprint, the cut and its batter are written.
        Assert.Equal(CutHeight, written(6, 0), 3);
        Assert.DoesNotContain((7, 0), under);
        Assert.Equal(CutHeight + (7f - Cut.x - StairLayout.CutRadius) * RoadTerrainModifier.CutBatterSlope, written(7, 0), 3);
        Assert.False(RoadLocationProtection.KeepsGround(new Vector2(6f, 0f)));
    }

    /// <summary>A Location whose pieces were not read (not placed first) keeps its whole footprint.</summary>
    [Fact]
    public void ALocationWhosePiecesWereNotReadKeepsItsWholeFootprint()
    {
        PlacedLocations.Reset();
        Assert.True(RoadLocationProtection.KeepsGround(new Vector2(6f, 0f)));
        Assert.False(RoadLocationProtection.KeepsGround(new Vector2(25f, 0f)));
    }

    /// <summary>A staircase's cuts as committed at a Location: off the ground the writer leaves to it, every one beside the piece kept.</summary>
    [Fact]
    public void AStaircasesCutsAreCommittedOffTheGroundUnderItsPieces()
    {
        var plan = new StairPlan();
        plan.Cuts.AddRange(new[] { Cut, new Vector3(7f, CutHeight, 0f), new Vector3(9.5f, CutHeight, 0f) });
        Assert.Equal(2, RoadStairRuns.CutsOutsideFootprints(plan).Count);
    }

    /// <summary>A Location's rock holds the ground only down to its own real top. The same
    /// cut beside a boulder whose real top is known at every metre round x = 9: buried under the ground the Location leaves (top
    /// 45.5, the cut's batter asking 44.75 at x = 9) the dirt over it is cut down to its top, never into it; standing over the
    /// ground (top 48) its ground is kept. The writer and its predictor agree; a staircase's cut over it is committed.</summary>
    [Theory]
    [InlineData(45.5f)]
    [InlineData(48f)]
    public void ACutOverALocationRocksBuriedTopTakesTheDirtDownToItNeverIntoIt(float top)
    {
        PlacedLocations.Reset();
        Func<float, float, float> ground = (_, _) => Placed;
        var cells = new float[5 * 5];
        for (int i = 0; i < cells.Length; i++) cells[i] = top;
        var rock = new LocationRock(new Vector2(11f, 0f), 2f, 2f, 0f, Placed - 10f, top, "rock1_mountain", cells, 9, -2, 5);
        PlacedLocationShape shape = PlacedLocationShape.Of(Centre, 0f, PlacedLocationShape.DoorFlat, Radius, new[] { rock }, ground, false, Placed,
            "Mistlands_GuardTower1_ruined_new", bodyKnown: true);
        Assert.True(shape.Body.Contains(rock) || shape.Rocks.Contains(rock));
        _location = new PlacedLocation { Record = new PlacedLocationRecord { Centre = Centre, Prefab = "Mistlands_GuardTower1_ruined_new" }, Ground = ground, Shape = shape };
        PlacedLocations.Ready(_location);
        Func<int, int, float> written = Written();
        RoadSpatialGrid.CommitCuts(new[] { Cut }, StairLayout.CutWidth);
        Func<int, int, float> predicted = RoadTerrainModifier.FinishedGround((_, _) => Natural, TestRecord.Current);
        Assert.Equal(top, RoadLocationProtection.CutFloor(new Vector2(9f, 0f)), 3);
        float batter = CutHeight + (9f - Cut.x - StairLayout.CutRadius) * RoadTerrainModifier.CutBatterSlope;
        Assert.Equal(Mathf.Min(Placed, Mathf.Max(batter, top)), written(9, 0), 3);
        Assert.Equal(written(9, 0), predicted(9, 0), 3);
        var plan = new StairPlan();
        plan.Cuts.Add(new Vector3(9f, CutHeight, 0f));
        Assert.Single(RoadStairRuns.CutsOutsideFootprints(plan));
    }
}
