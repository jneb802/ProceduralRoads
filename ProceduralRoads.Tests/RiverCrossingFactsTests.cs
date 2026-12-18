using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A river crossing's terrain facts, kept per pathfinder, cell and direction (RoadPathfinder.TryGetRiverCrossing): asked
/// again, a crossing gives the landing and the price a fresh pathfinder gives, to the bit, and reads nothing of the world.
/// </summary>
public sealed class RiverCrossingFactsTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public RiverCrossingFactsTests()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        _scope.Dispose();
    }

    /// <summary>Another world, its reads counted.</summary>
    private sealed class Counting : WorldGenerator
    {
        private readonly WorldGenerator m_world;
        public int Reads;
        public Counting(WorldGenerator world) => m_world = world;
        public override float GetHeight(float wx, float wy) { Reads++; return m_world.GetHeight(wx, wy); }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false)
        { Reads++; return m_world.GetBiome(wx, wy, oceanLevel, waterAlwaysOcean); }
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        { Reads++; m_world.GetRiverWeight(wx, wy, out weight, out width); }
        public override float GetBiomeHeight(Heightmap.Biome biome, float wx, float wy, out Color mask, bool preGeneration = false, bool riverPreDN = true)
        { Reads++; return m_world.GetBiomeHeight(biome, wx, wy, out mask, preGeneration, riverPreDN); }
        public override float GetBaseHeight(float wx, float wy, bool menuTerrain) { Reads++; return m_world.GetBaseHeight(wx, wy, menuTerrain); }
        public override int GetSeed() => m_world.GetSeed();
    }

    private static int Bits(float f) => BitConverter.ToInt32(BitConverter.GetBytes(f), 0);

    private static (bool found, Vector2i landing, int cost) Ask(RoadPathfinder finder, Vector2i cell, Vector2? leaving, Vector2Int direction)
    {
        bool found = finder.TryGetRiverCrossing(cell, leaving, direction, out Vector2i landing, out float cost);
        return (found, landing, Bits(cost));
    }

    private static IEnumerable<Vector2Int> Principal()
    {
        for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++)
                if (dx != 0 || dz != 0) yield return new Vector2Int(dx, dz);
    }

    private static RoadPathfinder Finder(WorldGenerator world, bool fords, bool bridges) =>
        new(world, RoadRules.Plain) { Fords = fords, Bridges = bridges };

    public static IEnumerable<object[]> Worlds()
    {
        yield return new object[] { "wide" };
        yield return new object[] { "synthetic" };
    }

    private static WorldGenerator World(string name) =>
        name == "wide" ? new BridgeTests.WideRiverWorld { EastRise = 1f } : new SyntheticWorld { HasRiver = true, HasMountain = false };

    /// <summary>The z rows swept, out to <paramref name="reach"/> either side of the river's middle row: on the wide river
    /// two (z 0 and -1: within |y| 120 m its ground and its river read x alone, so every further row is one of these again,
    /// keyed apart by TheFactsKeyTellsEveryCellDirectionAndSwitchApart); on the synthetic world every row (its dome, its
    /// noise and its channel's meander change with z).</summary>
    private static (int minX, int maxX) RiverBand(WorldGenerator world)
    {
        if (world is SyntheticWorld s)
        {
            int c = Mathf.RoundToInt(s.RiverX / RoadConstants.PathfindingCellSize);
            int half = Mathf.CeilToInt(s.RiverHalfWidth / RoadConstants.PathfindingCellSize) + 6;
            return (c - half, c + half);
        }
        return (-12, 12);
    }

    private static IEnumerable<int> Rows(string name, int reach)
    {
        if (name == "wide") { yield return -1; yield return 0; yield break; }
        for (int z = -reach; z <= reach; z++) yield return z;
    }

    /// <summary>Cells across the river band and its banks, every principal direction, with bridges and fords, bridges only and fords only:
    /// a pathfinder asked a second time gives what a fresh one gives the first time, and the exact start (left from a point
    /// that is not the cell's centre) is judged afresh.</summary>
    [Theory]
    [MemberData(nameof(Worlds))]
    public void ACrossingAskedAgainIsTheCrossingAFreshSearchFinds(string name)
    {
        WorldGenerator world = World(name);
        var (minX, maxX) = RiverBand(world);
        int found = 0;
        foreach (var (fords, bridges) in new[] { (true, true), (false, true), (true, false) })
        {
            var kept = Finder(world, fords, bridges);
            var freshFinder = Finder(world, fords, bridges);
            for (int x = minX; x <= maxX; x++)
                foreach (int z in Rows(name, 2))
                    foreach (Vector2Int d in Principal())
                    {
                        var cell = new Vector2i(x, z);
                        freshFinder.ClearCrossingFactsForTests();
                        var fresh = Ask(freshFinder, cell, null, d);
                        Assert.Equal(fresh, Ask(kept, cell, null, d));
                        Assert.Equal(fresh, Ask(kept, cell, null, d));
                        if (fresh.found) found++;
                        if (z == 0 && d.y == 0)
                        {
                            Vector2 leaving = new(x * RoadConstants.PathfindingCellSize + 1.5f, 0.75f);
                            freshFinder.ClearCrossingFactsForTests();
                            Assert.Equal(Ask(freshFinder, cell, leaving, d), Ask(kept, cell, leaving, d));
                        }
                    }
            // One pathfinder whose crossings were asked with bridges on, asked with them off, gives what one with them off gives.
            kept.Bridges = !bridges;
            kept.Fords = true;
            var toggledFresh = Finder(world, true, !bridges);
            for (int x = minX; x <= maxX; x++)
                foreach (Vector2Int d in Principal())
                {
                    toggledFresh.ClearCrossingFactsForTests();
                    Assert.Equal(Ask(toggledFresh, new Vector2i(x, 0), null, d), Ask(kept, new Vector2i(x, 0), null, d));
                }
        }
        Assert.True(found > 0, "the sweep should find crossings");
    }

    private static bool InteriorWater(RoadPathfinder finder, Vector2i cell, Vector2Int direction, bool whole) =>
        finder.CrossingFactsFor(cell, null, direction, whole).InteriorWater;

    private static IEnumerable<Vector2Int> AllMoves() => RoadPathfinder.Directions;

    /// <summary>An ordinary move asks only whether water lies inside it (RoadPathfinder.RoadStepCost); the facts memo then
    /// holds that answer alone. The same answer as the whole facts give, and a crossing asked after it is the crossing a
    /// fresh pathfinder finds, in every direction a search moves.</summary>
    [Theory]
    [MemberData(nameof(Worlds))]
    public void AMovesWaterProbeAskedFirstLeavesTheCrossingAFreshSearchFinds(string name)
    {
        WorldGenerator world = World(name);
        var (minX, maxX) = RiverBand(world);
        var probed = Finder(world, true, true);
        var freshFinder = Finder(world, true, true);
        int wet = 0;
        for (int x = minX; x <= maxX; x++)
            foreach (int z in Rows(name, 1))
                foreach (Vector2Int d in AllMoves())
                {
                    var cell = new Vector2i(x, z);
                    bool water = InteriorWater(probed, cell, d, whole: false);
                    freshFinder.ClearCrossingFactsForTests();
                    Assert.Equal(InteriorWater(freshFinder, cell, d, whole: true), water);
                    Assert.Equal(water, InteriorWater(probed, cell, d, whole: false));
                    freshFinder.ClearCrossingFactsForTests();
                    Assert.Equal(Ask(freshFinder, cell, null, d), Ask(probed, cell, null, d));
                    Assert.Equal(water, InteriorWater(probed, cell, d, whole: false));
                    if (water) wet++;
                }
        Assert.True(wet > 0, "the sweep should find moves over water");
    }

    /// <summary>The facts memo's packed key keeps every cell, direction and switch apart, negative cells included.</summary>
    [Fact]
    public void TheFactsKeyTellsEveryCellDirectionAndSwitchApart()
    {
        var seen = new HashSet<long>();
        int count = 0;
        foreach (int x in new[] { -1313, -2, -1, 0, 1, 2, 1313 })
            foreach (int z in new[] { -1313, -1, 0, 1, 1313 })
                foreach (Vector2Int d in AllMoves())
                    for (int switches = 0; switches < 8; switches++)
                    {
                        count++;
                        Assert.True(seen.Add(RoadPathfinder.CrossingKey(new Vector2i(x, z), d, (switches & 4) != 0, (switches & 2) != 0, (switches & 1) != 0)));
                    }
        Assert.Equal(count, seen.Count);
    }

    /// <summary>A crossing asked again reads nothing of the world: its scan, its ford-or-bridge class, its banks and its
    /// squeezes are this pathfinder's facts.</summary>
    [Fact]
    public void ACrossingAskedAgainReadsNothingOfTheWorld()
    {
        var world = new Counting(new BridgeTests.WideRiverWorld { EastRise = 1f });
        var finder = Finder(world, true, true);
        int crossings = 0;
        var (minX, maxX) = RiverBand(world);
        for (int x = minX; x <= maxX; x++)
            foreach (Vector2Int d in Principal())
            {
                var cell = new Vector2i(x, 0);
                var first = Ask(finder, cell, null, d);
                world.Reads = 0;
                Assert.Equal(first, Ask(finder, cell, null, d));
                Assert.Equal(0, world.Reads);
                if (first.found) crossings++;
            }
        Assert.True(crossings > 0);
    }
}
