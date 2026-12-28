using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using Xunit;
using Valheim.Testing.Doubles;

namespace ProceduralRoads.Tests;

/// <summary>
/// The order a road's stretch asks its ladder of layouts in (RoadStairRuns.LayOnce): every layout searched plainly before
/// any is searched again relaxed. On a generated world's Mountains (the world generator's own heights on its 8 m grid), a
/// road coming down about 114 m to (888, 1976): the ladder's first layout is found only by its relaxed search, and a later one
/// by its plain one.
/// </summary>
[Collection("StairLayout")]
public class StairLadderOrderTests : IDisposable
{
    private const string Path = "752,2040 768,2032 776,2024 792,2016 808,2008 824,2016 832,2008 840,2000 856,1992 872,1984 888,1976 "
        + "904,1968 920,1960 936,1952 944,1936 952,1920 952,1912 944,1896 936,1880 928,1864 920,1848 912,1832 904,1816";

    private readonly ValheimWorldScope _scope = new();

    public StairLadderOrderTests() => Reset();

    public void Dispose()
    {
        Reset();
        _scope.Dispose();
    }

    private static void Reset()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
        RoadStairRuns.ResetCache();
    }

    private sealed class MountainFace : WorldGenerator
    {
        private readonly Func<float, float, float> m_ground = StairLayoutTests.FixtureGround("stair-ladder-mountain-face-8m.txt", 8);
        public override float GetHeight(float wx, float wy) => m_ground(wx, wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 77;
    }

    /// <summary>The road's staircase as Lay lays it, and how many of its searches were made again relaxed.</summary>
    private (StairPlan? plan, int relaxed, string refused) Laid()
    {
        Reset();
        var world = new MountainFace();
        _scope.WithWorld(world);
        List<Vector2> path = Path.Split(' ').Select(p => p.Split(','))
            .Select(f => new Vector2(float.Parse(f[0], CultureInfo.InvariantCulture), float.Parse(f[1], CultureInfo.InvariantCulture))).ToList();
        var steps = new List<(Vector2 from, Vector2 to)>();
        for (int i = 3; i <= 10; i++) steps.Add((path[i - 1], path[i]));
        int before = StairLayout.RelaxedRetries;
        List<RoadStairSpan>? spans = RoadStairRuns.Lay(path, steps, new List<RoadCrossing>(), world, TestRecord.Current, out RoadStairRuns.LayRefusal refused);
        return (spans == null ? null : Assert.Single(spans).Plan, StairLayout.RelaxedRetries - before, $"{refused.Why} at {refused.Stretch}");
    }

    [Fact]
    public void APlainLayoutOfALaterRungIsLaidBeforeARelaxedOneOfTheFirst()
    {
        var (plan, relaxed, notLaid) = Laid();

        Assert.True(plan != null, "not laid: " + notLaid);
        Assert.True(relaxed == 0, $"{relaxed} relaxed search(es) though a later layout is found plainly");
        Assert.True(plan!.Rise > 100f, $"climbs {plan.Rise:F1} m");
    }
}
