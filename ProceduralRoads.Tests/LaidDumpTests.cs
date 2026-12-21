using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// road_laid_dump's table (LaidDump) over a small synthetic laid network: the roads and their points in laid and travel order,
/// the radius filter, the stretch of the one road nearest both points, and the y of each row being the height the network
/// stores for that point (not the ground under it).
/// </summary>
[Collection("RoadStatics")]
public sealed class LaidDumpTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private const float Ground = 50f;

    private sealed class FlatWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => Ground;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override int GetSeed() => 79;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
    }

    public LaidDumpTests()
    {
        _scope.WithWorld(new FlatWorld());
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        PlacedLocations.Reset();
    }

    public void Dispose()
    {
        RoadNetworkPersistence.Reset();
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.Reset();
        PlacedLocations.Reset();
        _scope.Dispose();
    }

    /// <summary>A piece of <paramref name="count"/> points, 5 m apart from <paramref name="from"/> along <paramref name="dir"/>, the
    /// i-th stored at height <paramref name="h0"/> + i (a slope: the stored surface, not the flat ground).</summary>
    private static RoadSpatialGrid.PlannedPath Piece(Vector2 from, Vector2 dir, int count, float h0)
    {
        var points = new List<Vector2>();
        var heights = new List<float>();
        for (int i = 0; i < count; i++) { points.Add(from + dir * (5f * i)); heights.Add(h0 + i); }
        return new RoadSpatialGrid.PlannedPath(points, heights, points.ConvertAll(_ => default(RoadPointDebugInfo)), RoadConstants.RoadWidth, 5f * (count - 1), false);
    }

    private static int Lay(string label, params RoadSpatialGrid.PlannedPath[] pieces)
    {
        RoadSpatialGrid.CommitRoad(pieces.ToList(), ownChecked: true);
        return RoadSpatialGrid.RecordLaid(pieces, label);
    }

    private static readonly Vector2 East = new(1f, 0f), North = new(0f, 1f);

    /// <summary>Road 0 (A): two pieces east along z = 100 from x = 100 (6 and 4 points); road 1 (B): north along x = 400 from
    /// z = 100 (5 points); road 2 (C): east along z = 100 from x = 1000 (3 points), far from the rest.</summary>
    private static void Network()
    {
        Lay("A", Piece(new Vector2(100f, 100f), East, 6, 60f), Piece(new Vector2(130f, 100f), East, 4, 70f));
        Lay("B", Piece(new Vector2(400f, 100f), North, 5, 80f));
        Lay("C", Piece(new Vector2(1000f, 100f), East, 3, 90f));
    }

    [Fact]
    public void AllRoadsAreListedInLaidOrderAndEachInTravelOrder()
    {
        Network();
        var rows = LaidDump.Roads(null, 0f);
        Assert.Equal(6 + 4 + 5 + 3, rows.Count);
        Assert.Equal(new[] { 0, 1, 2 }, rows.Select(r => r.Road).Distinct().ToArray());
        Assert.Equal(new[] { "A", "B", "C" }, rows.Select(r => r.Label).Distinct().ToArray());
        var a = rows.Where(r => r.Road == 0).ToList();
        Assert.Equal(new[] { 0, 0, 0, 0, 0, 0, 1, 1, 1, 1 }, a.Select(r => r.Piece).ToArray());
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 0, 1, 2, 3 }, a.Select(r => r.Point).ToArray());
        Assert.Equal(new[] { 100f, 105f, 110f, 115f, 120f, 125f, 130f, 135f, 140f, 145f }, a.Select(r => r.X).ToArray());
        Assert.All(a, r => Assert.Equal(100f, r.Z));
    }

    [Fact]
    public void YIsTheStoredRoadHeightNotTheGround()
    {
        Network();
        var a = LaidDump.Roads(null, 0f).Where(r => r.Road == 0).ToList();
        Assert.Equal(new[] { 60f, 61f, 62f, 63f, 64f, 65f, 70f, 71f, 72f, 73f }, a.Select(r => r.Y).ToArray());
        Assert.All(a, r => Assert.NotEqual(Ground, r.Y));
        // The stored height as it stands now: a raise moves it, and the dump reads that.
        var at = RoadSpatialGrid.StoredAt(new[] { new Vector2(110f, 100f) })![0];
        RoadSpatialGrid.SetRoadHeights(new List<(RoadSpatialGrid.RoadPoint at, float to)> { (at, 66.5f) });
        Assert.Equal(66.5f, LaidDump.Roads(null, 0f).Single(r => r.Road == 0 && r.X == 110f).Y);
    }

    [Fact]
    public void TheRadiusKeepsEveryRoadWithAPointInItWhole()
    {
        Network();
        // Within 20 m of (103, 100) lie road A's first points only, but all of road A is listed; B and C are not.
        var near = LaidDump.Roads(new Vector2(103f, 100f), 20f);
        Assert.Equal(10, near.Count);
        Assert.All(near, r => Assert.Equal(0, r.Road));
        // A circle round road B's start lists road B alone, and one round road C's start road C alone.
        Assert.Equal(new[] { 1 }, LaidDump.Roads(new Vector2(400f, 100f), 3f).Select(r => r.Road).Distinct().ToArray());
        Assert.Equal(new[] { 2 }, LaidDump.Roads(new Vector2(1010f, 100f), 6f).Select(r => r.Road).Distinct().ToArray());
        // A wide circle lists several, in laid order.
        Assert.Equal(new[] { 1, 2 }, LaidDump.Roads(new Vector2(700f, 100f), 310f).Select(r => r.Road).Distinct().ToArray());
        Assert.Empty(LaidDump.Roads(new Vector2(-5000f, -5000f), 100f));
    }

    [Fact]
    public void AlongIsTheStretchOfTheNearestRoadBetweenTheTwoPointsInTravelOrder()
    {
        Network();
        // From near x = 112 to near x = 138 on road A: points 110 .. 140, across its two pieces.
        var stretch = LaidDump.Along(new Vector2(112f, 103f), new Vector2(138f, 97f));
        Assert.Equal(new[] { 110f, 115f, 120f, 125f, 130f, 135f, 140f }, stretch.Select(r => r.X).ToArray());
        Assert.All(stretch, r => Assert.Equal(0, r.Road));
        Assert.Equal(new[] { 0, 0, 0, 0, 1, 1, 1 }, stretch.Select(r => r.Piece).ToArray());
        Assert.Equal(new[] { 62f, 63f, 64f, 65f, 70f, 71f, 72f }, stretch.Select(r => r.Y).ToArray());
        // Asked the other way round, still in travel order.
        var back = LaidDump.Along(new Vector2(138f, 97f), new Vector2(112f, 103f));
        Assert.Equal(stretch.Select(r => r.X).ToArray(), back.Select(r => r.X).ToArray());
        // The one road nearest both: road B, for two points along x = 400.
        var b = LaidDump.Along(new Vector2(401f, 105f), new Vector2(399f, 118f));
        Assert.All(b, r => Assert.Equal(1, r.Road));
        Assert.Equal(new[] { 105f, 110f, 115f, 120f }, b.Select(r => r.Z).ToArray());
        Assert.Equal(new[] { 81f, 82f, 83f, 84f }, b.Select(r => r.Y).ToArray());
        // Nothing laid, nothing listed.
        RoadSpatialGrid.ClearLaid();
        Assert.Empty(LaidDump.Along(new Vector2(0f, 0f), new Vector2(10f, 0f)));
    }

    [Fact]
    public void TheTsvHasTheHeaderAndARowPerPoint()
    {
        Network();
        string[] lines = LaidDump.Tsv(LaidDump.Roads(new Vector2(1005f, 100f), 10f)).TrimEnd('\n').Split('\n');
        Assert.Equal(LaidDump.Header, lines[0]);
        Assert.Equal(4, lines.Length);
        Assert.Equal("2\tC\t0\t1\t1005.00\t91.00\t100.00\troad", lines[2]);
    }

    [Fact]
    public void ACrossingNamesThePointsOnItsLine()
    {
        Network();
        var crossings = (List<RoadCrossing>)RoadNetworkGenerator.GetRoadCrossings();
        crossings.Add(new RoadCrossing { Kind = CrossingKind.Bridge, FromBank = new Vector2(400f, 110f), ToBank = new Vector2(400f, 120f) });
        var b = LaidDump.Roads(new Vector2(400f, 110f), 5f).Where(r => r.Road == 1).ToList();
        Assert.Equal(new[] { "road", "road", "bridge", "bridge", "bridge" }, b.Select(r => r.Kind).ToArray());
    }
}
