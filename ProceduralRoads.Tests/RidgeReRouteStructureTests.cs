using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A ridge re-route is held to the same safety as the earthwork re-route (RoadNetworkGenerator.SafetyFaults), the ground
/// under a structure another road planned included (RoadNetworkGenerator.NearAPlannedStructure).
/// </summary>
[Collection("RoadStatics")]
public sealed class RidgeReRouteStructureTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly IDisposable _grade = GradeCap.At(0.35f);
    private readonly int _retries = RoadNetworkGenerator.RidgeRetries;

    public RidgeReRouteStructureTests()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        NetworkCutoff.Forget();
    }

    private IDisposable? _earthwork;

    public void Dispose()
    {
        _earthwork?.Dispose();
        SetPathfinder(null);
        RoadRules.AmbientForTests = RoadRules.Ambient with { RidgeRetries = _retries };
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.Reset();
        NetworkCutoff.Forget();
        _grade.Dispose();
        _scope.Dispose();
    }

    private static void SetPathfinder(RoadPathfinder? pathfinder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, pathfinder);

    /// <summary>Flat ground at 60 m; a block 6 m higher beside a gully 4 m wide along x = <see cref="Floor"/>, its ends ramped
    /// over 20 m; a cliff to the west. The gully's floor is natural ground (RoadRidges.Built): within 10 m of z = 0 a bar 5 m high crosses it, but at the search's cells (RoadPathfinder.CellSize apart from z = 0, within half a
    /// metre), where the search reads the gully's floor, so a road along the floor cuts through the bar in a trench of its own.</summary>
    private sealed class Gully : WorldGenerator
    {
        public const float Floor = 16f;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > 200f) return 0f;
            float d = wx - Floor;
            if (d < -4f) return 90f;
            float block = Mathf.Clamp01((30f - Mathf.Abs(wy)) / 20f + 1f) * Mathf.Clamp01((40f - d) / 20f);
            float wall = Mathf.Clamp01((Mathf.Abs(d) - 2f) / 2f);
            float m = Mathf.Abs(wy) % RoadPathfinder.CellSize;
            float bar = Mathf.Abs(wy) <= 10f && m >= 0.5f && m <= RoadPathfinder.CellSize - 0.5f ? 5f : 0f;
            return 60f + Mathf.Max(6f * block * wall, bar);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 77;
    }

    private List<RoadSpatialGrid.PlannedPath>? Along(int retries, Action? beforeTheRoad = null)
    {
        RoadNetworkGenerator.Reset();
        var world = new Gully();
        _scope.WithWorld(world);
        beforeTheRoad?.Invoke();
        _earthwork?.Dispose();
        _earthwork = StaticOverride.Set(() => RoadRules.AmbientForTests, RoadRules.Ambient with { EarthworkCap = RoadNetworkGenerator.DefaultEarthworkCap });
        SetPathfinder(new RoadPathfinder(world, RoadRules.Ambient) { TerrainVarianceThreshold = 1000f, Meander = 0f, Fords = false, Bridges = false, Stairs = false });
        RoadRules.AmbientForTests = RoadRules.Ambient with { RidgeRetries = retries };
        var pieces = new List<RoadSpatialGrid.PlannedPath>();
        var hook = RoadNetworkGenerator.PieceCommitted;
        RoadNetworkGenerator.PieceCommitted = (plan, _) => pieces.Add(plan);
        try
        {
            return RoadNetworkGenerator.GenerateRoad(new Vector2(Gully.Floor, -80f), 0f, new Vector2(Gully.Floor, 80f), 0f, 4f, TestRecord.Current, "gully") ? pieces : null;
        }
        finally { RoadNetworkGenerator.PieceCommitted = hook; }
    }

    /// <summary>Where another road's staircase foot stands: on the ground the re-route off the trench writes (the point of its
    /// road farthest east of the gully, set by the test's first road).</summary>
    private static Vector2 Foot;

    private void AStaircaseFootOnTheRamp()
    {
        var world = WorldGenerator.instance!;
        Func<int, int, float> vertex = StructureGround.Vertices(world, TestRecord.Current);
        var run = new StairRun { From = Foot, To = Foot + new Vector2(0f, 2f), Width = StairWidth.TwoStairsMetres };
        foreach (float lane in new[] { -1f, 1f })
            run.Pieces.Add(new StructurePiece { Prefab = "StairFoot", Kind = StructurePieceKind.StairStep, Position = new Vector3(Foot.x + lane, vertex((int)(Foot.x + lane), (int)Foot.y), Foot.y) });
        StairStructures.Add(run);
    }

    /// <summary>The finished ground at the foot's vertex now, with the network as stored.</summary>
    private static float GroundAtTheFoot()
    {
        RoadSpatialGrid.FinalizeRoadNetwork();
        return StructureGround.Vertices(WorldGenerator.instance!, TestRecord.Current)((int)Foot.x, (int)Foot.y);
    }

    /// <summary>
    /// A ridge re-route (RoadNetworkGenerator.OffRidges) is held to the safety the earthwork re-route is
    /// (RoadNetworkGenerator.SafetyFaults), the planned structure of another road included (NearAPlannedStructure): a gully
    /// with a block beside it that the road climbs onto to leave the trench it cuts through a bar on the gully's floor; with no structure the re-route is taken and its
    /// climb up the block changes the ground under it; with a staircase's foot another road planned there, the
    /// re-route is not taken, the road along the gully is refused for its trench, and the ground under the foot is as it was. The
    /// re-route is never taken for its ridge metres alone only for the road to be refused for the ground under the foot,
    /// losing a buildable road.
    /// </summary>
    [Fact]
    public void ARidgeReRouteOverTheGroundUnderAnotherRoadsStructureIsNotTaken()
    {
        var taken0 = Along(2);
        Assert.NotNull(taken0);
        Assert.Equal(1, RoadNetworkGenerator.RidgeReroutes);
        Vector2 east = taken0!.SelectMany(p => p.Points).OrderByDescending(p => p.x).First();
        Foot = new Vector2(Mathf.Round(east.x), Mathf.Round(east.y));
        float before = BiomeBlendedHeight.GetBlendedHeight(Foot.x, Foot.y, WorldGenerator.instance!);
        float taken = GroundAtTheFoot();
        Assert.True(Mathf.Abs(taken - before) > RoadConstants.MinHeightDeltaThreshold, "the re-route does not change the ground at the foot: the case is not shown");

        Assert.Null(Along(2, AStaircaseFootOnTheRamp));
        Assert.Equal(0, RoadNetworkGenerator.RidgeReroutes);
        Assert.StartsWith(RoadNetworkGenerator.TrenchRoadRefusal, RoadSpatialGrid.LastRefusal ?? "");
        Assert.Equal(before, GroundAtTheFoot(), 3);
    }
}
