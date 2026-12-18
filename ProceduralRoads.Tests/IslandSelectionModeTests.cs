using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>The island selection mode (RoadRules.IslandSelection): it orders the island
/// draw only. Every mode keeps the starter island, the number of islands and the world's destination budget; the equal spreads
/// keep the chosen land about equal across the road biomes, and a biome with no island left gives its share to the others.</summary>
public class IslandSelectionModeTests
{
    private static readonly IslandSelectionMode[] Modes = (IslandSelectionMode[])Enum.GetValues(typeof(IslandSelectionMode));
    private static readonly IReadOnlyList<Heightmap.Biome> Six = RoadBiome.RoadBiomes;

    /// <summary>A synthetic world of 60 islands (by default most of its land Meadows: islands 0-3 of every ten Meadows, 4-5 Black
    /// Forest, then one each of Swamp, Mountain, Plains and Mistlands, each island 85 % its biome and 15 % the next).</summary>
    private sealed class World
    {
        public readonly List<Island> Islands;
        public readonly Dictionary<Island, Dictionary<Heightmap.Biome, double>> Land = new();
        public World(Func<int, int?> biomeOf, int count = 60)
            : this(id => biomeOf(id) is int at ? new[] { (at, 0.85), ((at + 1) % 6, 0.15) } : Array.Empty<(int, double)>(),
                id => 300_000f + (id * 7919 % 37) * 100_000f, count) { }

        /// <summary>A world whose island <c>id</c> has <paramref name="areaOf"/> square metres, split over the road biomes (their
        /// index in <see cref="RoadBiome.RoadBiomes"/>) by the shares <paramref name="mixOf"/> gives.</summary>
        public World(Func<int, (int biome, double share)[]> mixOf, Func<int, float> areaOf, int count = 60)
        {
            Islands = Enumerable.Range(1, count).Select(i => new Island {
                Id = i, ApproxArea = areaOf(i), Min = new Vector2(i * 1100f, -i * 730f) }).ToList();
            foreach (Island island in Islands)
            {
                var land = new Dictionary<Heightmap.Biome, double>();
                foreach ((int biome, double share) in mixOf(island.Id))
                    land[Six[biome]] = (land.TryGetValue(Six[biome], out double l) ? l : 0) + island.ApproxArea * share;
                Land[island] = land;
            }
        }
        public double LandIn(Island island, Heightmap.Biome biome) => Land[island].TryGetValue(biome, out double l) ? l : 0;
        public List<Island> Pick(IslandSelectionMode mode, int seed, int percentage = 33, Island? starter = null,
            IReadOnlyList<Heightmap.Biome>? over = null, IReadOnlyList<Island>? order = null) =>
            RoadNetworkSelection.Islands(order ?? Islands, _ => 20, percentage, seed, starter: starter, mode: mode, landIn: LandIn,
                spreadOver: over ?? Six);
        public double[] Shares(IEnumerable<Island> picked, IReadOnlyList<Heightmap.Biome>? over = null)
        {
            over ??= Six;
            double[] land = over.Select(b => picked.Sum(i => LandIn(i, b))).ToArray();
            double all = land.Sum();
            return land.Select(l => l / all).ToArray();
        }
    }

    private static int? MostlyMeadows(int id) => (id % 10) switch { < 4 => 0, < 6 => 1, 6 => 2, 7 => 3, 8 => 4, _ => 5 };

    /// <summary>Each mode is the world seed's alone: the same seed picks the same islands whatever order they are found in.</summary>
    [Fact]
    public void EachModeIsDeterministicPerWorldSeed()
    {
        var world = new World(MostlyMeadows);
        foreach (IslandSelectionMode mode in Modes)
        {
            var picked = world.Pick(mode, 1234).Select(i => i.Id).OrderBy(i => i).ToList();
            Assert.Equal(picked, world.Pick(mode, 1234).Select(i => i.Id).OrderBy(i => i));
            Assert.Equal(picked, world.Pick(mode, 1234, order: Enumerable.Reverse(world.Islands).ToList()).Select(i => i.Id).OrderBy(i => i));
        }
        // The random modes follow the seed; the largest-first ones do not depend on it.
        Assert.NotEqual(world.Pick(IslandSelectionMode.Random, 1234).Select(i => i.Id).OrderBy(i => i),
            world.Pick(IslandSelectionMode.Random, 99).Select(i => i.Id).OrderBy(i => i));
        Assert.NotEqual(world.Pick(IslandSelectionMode.RandomBiomeEqualSpread, 1234).Select(i => i.Id).OrderBy(i => i),
            world.Pick(IslandSelectionMode.RandomBiomeEqualSpread, 99).Select(i => i.Id).OrderBy(i => i));
        foreach (var mode in new[] { IslandSelectionMode.LargestFirst, IslandSelectionMode.LargestFirstBiomeEqualSpread })
            Assert.Equal(world.Pick(mode, 1234).Select(i => i.Id).OrderBy(i => i), world.Pick(mode, 99).Select(i => i.Id).OrderBy(i => i));
    }

    /// <summary>Random is the seeded weighted draw the mode replaced, unchanged: the same islands as with no mode named.</summary>
    [Fact]
    public void RandomIsTheSeededWeightedDraw()
    {
        var world = new World(MostlyMeadows);
        Assert.Equal(RoadNetworkSelection.Islands(world.Islands, _ => 20, 33, 1234).Select(i => i.Id),
            world.Pick(IslandSelectionMode.Random, 1234).Select(i => i.Id));
    }

    /// <summary>Every mode keeps the starter island inside the share, picks the same number of islands, and the islands' quotas
    /// add up to the same world budget.</summary>
    [Fact]
    public void EveryModeKeepsTheStarterTheCountAndTheBudget()
    {
        var world = new World(MostlyMeadows);
        Island starter = world.Islands.First(i => MostlyMeadows(i.Id) == 5);
        foreach (IslandSelectionMode mode in Modes)
            foreach (int seed in new[] { 1, 42, 1234 })
            {
                var picked = world.Pick(mode, seed, starter: starter);
                Assert.Equal(20, picked.Count);
                Assert.Equal(20, picked.Distinct().Count());
                Assert.Contains(starter, picked);
                var shared = RoadNetworkSelection.Shared(picked, picked);
                int total = picked.Sum(i => RoadNetworkSelection.Quota(i.ApproxArea, shared.weight, shared.islands, 272));
                Assert.InRange(total, 272 - picked.Count / 2, 272 + picked.Count / 2);
            }
    }

    /// <summary>LargestFirst takes the largest islands; its equal spread chooses among the largest left.</summary>
    [Fact]
    public void LargestFirstTakesTheLargest()
    {
        var world = new World(MostlyMeadows);
        var largest = world.Pick(IslandSelectionMode.LargestFirst, 1);
        Assert.Equal(world.Islands.OrderByDescending(i => i.ApproxArea).ThenBy(i => i.Id).Take(20).Select(i => i.Id), largest.Select(i => i.Id));
        // Its equal spread looks only a few islands down the size order at each pick: the first pick is one of the largest
        // few, and it takes larger islands than the world's average.
        var spread = world.Pick(IslandSelectionMode.LargestFirstBiomeEqualSpread, 1);
        var bySize = world.Islands.OrderByDescending(i => i.ApproxArea).ThenBy(i => i.Id).ToList();
        Assert.Contains(spread[0], bySize.Take(RoadNetworkSelection.SpreadWindow));
        Assert.True(spread.Average(i => i.ApproxArea) > world.Islands.Average(i => i.ApproxArea));
    }

    /// <summary>On a world of mostly Meadows, the equal spreads keep each road biome's share of the chosen land near a sixth,
    /// nearer than the draw alone does.</summary>
    [Fact]
    public void TheEqualSpreadsBalanceTheBiomesLand()
    {
        var world = new World(MostlyMeadows);
        foreach (int seed in new[] { 1, 42, 1234, 301358575 })
        {
            foreach (var mode in new[] { IslandSelectionMode.RandomBiomeEqualSpread, IslandSelectionMode.LargestFirstBiomeEqualSpread })
                Assert.All(world.Shares(world.Pick(mode, seed)), s => Assert.InRange(s, 1 / 6.0 - 0.06, 1 / 6.0 + 0.06));
            double Off(IslandSelectionMode mode) => world.Shares(world.Pick(mode, seed)).Max(s => Math.Abs(s - 1 / 6.0));
            Assert.True(Off(IslandSelectionMode.RandomBiomeEqualSpread) < Off(IslandSelectionMode.Random));
            Assert.True(Off(IslandSelectionMode.LargestFirstBiomeEqualSpread) < Off(IslandSelectionMode.LargestFirst));
        }
    }

    /// <summary>A biome with no island gives its share to the others, and a world too small to balance still gets the full
    /// count: never zero roads.</summary>
    [Fact]
    public void AMissingBiomeGivesItsShareToTheOthers()
    {
        // No Swamp island (Swamp land only as the Black Forest islands' 15 %): the others share the land.
        var noSwamp = new World(id => MostlyMeadows(id) == 2 ? 0 : MostlyMeadows(id));
        foreach (var mode in new[] { IslandSelectionMode.RandomBiomeEqualSpread, IslandSelectionMode.LargestFirstBiomeEqualSpread })
        {
            var picked = noSwamp.Pick(mode, 1234);
            Assert.Equal(20, picked.Count);
            double[] shares = noSwamp.Shares(picked);
            for (int b = 0; b < 6; b++)
                if (b != 2) Assert.True(shares[b] > 1 / 6.0 - 0.06, $"{Six[b]} {shares[b]:P0}");
        }
        // One biome only, and islands with no land read at all: the full count all the same.
        var meadows = new World(_ => 0);
        var unread = new World(_ => null);
        foreach (IslandSelectionMode mode in Modes)
        {
            Assert.Equal(20, meadows.Pick(mode, 7).Count);
            Assert.Equal(20, unread.Pick(mode, 7).Count);
        }
        // A tiny world: one island, still picked.
        var one = new World(MostlyMeadows, count: 1);
        foreach (IslandSelectionMode mode in Modes) Assert.Single(one.Pick(mode, 7));
    }

    /// <summary>The biomes the spread balances are the road biomes the player's rules allow: an excluded biome is not one of
    /// them, and the spread over the other five keeps each near a fifth.</summary>
    [Fact]
    public void TheSpreadIsOverTheAllowedRoadBiomes()
    {
        Assert.Equal(Six, RoadNetworkSelection.SpreadBiomes(RoadRules.Default));
        var over = RoadNetworkSelection.SpreadBiomes(RoadRules.Default with { ExcludedBiomes = Heightmap.Biome.Swamp });
        Assert.Equal(Six.Where(b => b != Heightmap.Biome.Swamp), over);
        var world = new World(MostlyMeadows);
        var picked = world.Pick(IslandSelectionMode.RandomBiomeEqualSpread, 1234, over: over);
        Assert.Equal(20, picked.Count);
        Assert.All(world.Shares(picked, over), s => Assert.InRange(s, 1 / 5.0 - 0.07, 1 / 5.0 + 0.07));
    }

    /// <summary>A world where Swamp is never the most of any island's land: it is
    /// 40 % of the Meadows, Black Forest and Mountain islands mixed with it, and every other island is all one biome. Filing
    /// each island under its largest biome would find no Swamp island and leave Swamp near half its share; counting every island's
    /// whole mix takes the mixed islands while Swamp is short and keeps every biome near a sixth.</summary>
    private static World SwampOnlyMixed() => new(id => (id % 8) switch
    {
        0 => new[] { (0, 0.6), (2, 0.4) },
        1 => new[] { (1, 0.6), (2, 0.4) },
        2 => new[] { (3, 0.6), (2, 0.4) },
        3 => new[] { (0, 1.0) },
        4 => new[] { (1, 1.0) },
        5 => new[] { (3, 1.0) },
        6 => new[] { (4, 1.0) },
        _ => new[] { (5, 1.0) },
    }, id => 1_000_000f + (id * 7919 % 37) * 30_000f);

    [Fact]
    public void TheEqualSpreadsCountEachIslandsWholeMix()
    {
        var world = SwampOnlyMixed();
        foreach (int seed in new[] { 1, 42, 1234, 301358575 })
            foreach (var mode in new[] { IslandSelectionMode.RandomBiomeEqualSpread, IslandSelectionMode.LargestFirstBiomeEqualSpread })
            {
                var picked = world.Pick(mode, seed);
                Assert.Equal(20, picked.Count);
                double[] shares = world.Shares(picked);
                for (int b = 0; b < 6; b++)
                    Assert.True(Math.Abs(shares[b] - 1 / 6.0) < 0.045, $"{mode} seed {seed}: {Six[b]} {shares[b]:P1}");
            }
    }

    /// <summary>The window keeps the random equal spread the seed's: each seed picks its own set, the same set every time, and
    /// the first pick (no starter island) is one of the seed's first few islands.</summary>
    [Fact]
    public void TheRandomEqualSpreadStaysTheSeeds()
    {
        var world = SwampOnlyMixed();
        int[] seeds = { 1, 42, 1234, 301358575, 7, 99 };
        var sets = seeds.Select(seed => string.Join(",", world.Pick(IslandSelectionMode.RandomBiomeEqualSpread, seed)
            .Select(i => i.Id).OrderBy(i => i))).ToList();
        Assert.Equal(seeds.Length, sets.Distinct().Count());
        foreach (int seed in seeds)
        {
            var picked = world.Pick(IslandSelectionMode.RandomBiomeEqualSpread, seed);
            Assert.Equal(picked, world.Pick(IslandSelectionMode.RandomBiomeEqualSpread, seed,
                order: Enumerable.Reverse(world.Islands).ToList()));
            var drawn = world.Pick(IslandSelectionMode.Random, seed, percentage: 100);
            Assert.Contains(picked[0], drawn.Take(RoadNetworkSelection.SpreadWindow));
        }
    }

    /// <summary>The shipped mode is the random equal spread.</summary>
    [Fact]
    public void TheDefaultIsTheRandomEqualSpread() =>
        Assert.Equal(IslandSelectionMode.RandomBiomeEqualSpread, RoadRules.Default.IslandSelection);
}
