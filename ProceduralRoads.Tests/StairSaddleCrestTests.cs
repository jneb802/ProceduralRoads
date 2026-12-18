using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// A ridge pair met top to top (RoadStairRuns.RidgePair) meets at its crest,
/// the highest reading of the ground along the road between the two (RoadStairRuns.RidgeCrest, RidgeReadings: the reading
/// RidgeTop takes its rims from), where that is not the path point the two share. Over a hump between two of the road's points,
/// the shared point lies on the far slope under the crest, and no staircase of any width reached it: one search climbs one way.
/// Fixtures/stair-saddle-crest-2m.txt is the saddle on a generated Mistlands world's valley route to a Dvergr town entrance,
/// where a way up aimed at the shared point is "not reached (no nearer the goal in 2000 steps of search)" at 2 m and at 4 m alike.
/// </summary>
[Collection("StairLayout")]
public class StairSaddleCrestTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public StairSaddleCrestTests()
    {
        RoadNetworkGenerator.Reset(); RoadSpatialGrid.Clear(); StairStructures.Reset();
    }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        _scope.Dispose();
    }

    private sealed class FixtureWorld : WorldGenerator
    {
        private readonly Func<float, float, float> m_ground = StairLayoutTests.FixtureGround("stair-saddle-crest-2m.txt", 2);
        public override float GetHeight(float wx, float wy) => m_ground(wx, wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 92285445;
    }

    /// <summary>The road's points over the saddle as the route search drew them (8 m cells), and its stair steps: up from
    /// (5752, -5376) to (5744, -5360), on the ridge's far slope, and on down west.</summary>
    private static readonly List<Vector2> Path = new()
    {
        new(5752f, -5392f), new(5752f, -5384f), new(5752f, -5376f), new(5744f, -5360f), new(5736f, -5360f), new(5736f, -5352f),
    };

    private static readonly List<(Vector2 from, Vector2 to)> Steps = new()
    {
        (new(5752f, -5376f), new(5744f, -5360f)), (new(5744f, -5360f), new(5736f, -5360f)), (new(5736f, -5360f), new(5736f, -5352f)),
    };

    /// <summary>The crest the pair meets at: over the shared point, on the ridge between the road's two points.</summary>
    [Fact]
    public void TheSaddlesCrestIsReadBetweenTheRoadsPointsNotAtTheSharedOne()
    {
        var world = new FixtureWorld();
        _scope.WithWorld(world);
        float Ground(Vector2 p) => world.GetHeight(p.x, p.y);
        List<(int from, int to)> stretches = RoadStairRuns.Find(Path, Steps, Ground);
        Assert.Equal(2, stretches.Count);
        Assert.True(RoadStairRuns.RidgePair(Path, stretches[0], stretches[1], Ground));

        var crest = RoadStairRuns.RidgeCrest(Path, stretches[0], stretches[1], Ground);

        Assert.True(crest.HasValue, "the shared point read as the crest");
        Assert.True(Ground(crest!.Value.at) - Ground(Path[3]) > 1f, $"crest {Ground(crest.Value.at):F1} m, shared point {Ground(Path[3]):F1} m");
        Assert.True(Vector2.Distance(crest.Value.at, Path[3]) < 8f, $"crest at {crest.Value.at}");
    }

    /// <summary>The saddle's staircase up from the road's foot (5752, -5376), searched as a road's stretch is (the planning
    /// lattice, the generation's budgets, a sunk foot, no top floors: the first of a ridge pair): to the crest it
    /// is laid.</summary>
    [Fact]
    public void TheSaddleStaircaseIsLaidUpToTheCrest()
    {
        var world = new FixtureWorld();
        _scope.WithWorld(world);
        float width = RoadStairRuns.Width;
        Assert.Equal(4f, width);
        float Ground(Vector2 p) => world.GetHeight(p.x, p.y);
        List<(int from, int to)> stretches = RoadStairRuns.Find(Path, Steps, Ground);
        Vector2 crest = RoadStairRuns.RidgeCrest(Path, stretches[0], stretches[1], Ground)!.Value.at;
        StairPlan Up(Vector2 top) => StairLayout.Build(Path[2], top, RoadStairRuns.LayoutGround.Lattice(world).Read, width, StairKit.BlackMarble,
            RoadStairRuns.GenerationExpansions, corridor: new List<Vector2> { Path[2], top }, totalExpansions: RoadStairRuns.GenerationTotalExpansions,
            stallExpansions: RoadStairRuns.GenerationStall, topLandings: 0, sunkFoot: true);

        StairPlan toCrest = Up(crest);

        Assert.True(toCrest.Reached, $"not laid to the crest at {width} m: {toCrest.Reason}");
        Assert.True(toCrest.Rise > Ground(crest) - Ground(Path[2]) - 1f, $"climbs {toCrest.Rise:F1} m");
    }

}
