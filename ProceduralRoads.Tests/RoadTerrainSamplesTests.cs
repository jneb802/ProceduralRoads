using System;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

public class RoadTerrainSamplesTests
{
    private sealed class CountingWorld : WorldGenerator
    {
        public int Heights, Biomes, Rivers, OriginReads;
        public float Ground = 40;
        public float Flow = 0.1f;
        public bool ThrowOnce;
        public override float GetHeight(float x, float z)
        {
            Heights++;
            if (x == 0 && z == 0) OriginReads++;
            if (ThrowOnce) { ThrowOnce = false; throw new InvalidOperationException("terrain unavailable"); }
            return Ground + x * 0.001f + z * 0.002f;
        }
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) { Biomes++; return Heightmap.Biome.Meadows; }
        public override void GetRiverWeight(float x, float z, out float w, out float width) { Rivers++; w=Flow; width=5; }
    }
    [Fact]
    public void GridComparerPreservesEqualityWithoutConcentratingDiagonalCells()
    {
        var comparer = RoadGridComparer.Instance;
        var hashes = new System.Collections.Generic.HashSet<int>();
        for (int i=-512; i<512; i++) {
            var p = new Vector2i(i,i);
            Assert.True(comparer.Equals(p,new Vector2i(i,i)));
            Assert.False(comparer.Equals(p,new Vector2i(i,i+1)));
            hashes.Add(comparer.GetHashCode(p));
        }
        Assert.True(hashes.Count > 512, "diagonal keys concentrate in too few hash buckets");
    }
    [Fact]
    public void RealSearchReusesTheStartingCellAcrossOutgoingMoves()
    {
        var world = new CountingWorld { Flow=0 };
        var finder = new RoadPathfinder(world, RoadRules.Plain);
        Assert.NotNull(finder.FindPath(new Vector2(0,0), new Vector2(160,0)));
        // Ring samples from neighbouring cells may also hit the origin.
        // The sixteen outgoing moves must not each evaluate it again.
        Assert.InRange(world.OriginReads, 1, 4);
    }
    [Fact]
    public void RepeatedMovesReuseFactsAndVarianceButDoNotReadUnusedFacts()
    {
        var world = new CountingWorld(); var samples = new RoadTerrainSamples(world, RoadRules.Plain); var p = new Vector2i(3, -7);
        float height = samples.Height(p);
        // The rendered ground (BiomeBlendedHeight): its zone's four heightmap corner biomes, then one biome height.
        Assert.Equal(1, world.Heights); Assert.Equal(4, world.Biomes); Assert.Equal(0, world.Rivers);
        float variance = samples.Variance(p);
        for (int i=0;i<16;i++)
        {
            Assert.Equal(height, samples.Height(p)); Assert.Equal(variance, samples.Variance(p));
            Assert.Equal(Heightmap.Biome.Meadows, samples.Biome(p)); Assert.Equal(0.1f, samples.River(p));
        }
        // The ring read once, on the rendered ground (BiomeBlendedHeight.Rendered): its four samples on the axes fall on a
        // vertex (one read each), its four on the diagonals between vertices (their triangle's three each).
        Assert.Equal(1 + 4 + 4 * 3, world.Heights);
        // The biome fact once, and each heightmap corner the ring's samples fall in once (the memo's last heightmap):
        // more than the centre's four, fewer than four for every sample.
        Assert.InRange(world.Biomes, 1 + 4 + 1, 4 * (1 + RoadConstants.TerrainVarianceSampleCount)); Assert.Equal(1, world.Rivers);
    }
    [Fact]
    public void CollidingCoordinatesEvictRatherThanReuseAnotherHeight()
    {
        var world = new CountingWorld(); var samples = new RoadTerrainSamples(world, RoadRules.Plain);
        var a = new Vector2i(0,0); var b = new Vector2i(RoadTerrainSamples.Capacity,0);
        float first = samples.Height(a); float other = samples.Height(b);
        // Evicted from this memo, a's height comes back from the generation's shared
        // terrain, not the world: two reads, not three.
        Assert.NotEqual(first,other); Assert.Equal(first,samples.Height(a)); Assert.Equal(2,world.Heights);
    }
    /// <summary>Pathfinders of one generation share what any of them read: fifteen
    /// workers each reading the same mountains made a world's first load in game
    /// take 15 minutes.</summary>
    [Fact]
    public void ASecondPathfinderReadsWhatTheFirstAlreadyRead()
    {
        var world = new CountingWorld(); var p = new Vector2i(3,4);
        var first = new RoadTerrainSamples(world, RoadRules.Plain); var second = new RoadTerrainSamples(world, RoadRules.Plain);
        first.Height(p); first.Biome(p); first.River(p); first.Variance(p);
        int heights = world.Heights, biomes = world.Biomes, rivers = world.Rivers;
        Assert.Equal(first.Height(p), second.Height(p)); second.Biome(p); second.River(p); second.Variance(p);
        Assert.Equal(heights, world.Heights); Assert.Equal(biomes, world.Biomes); Assert.Equal(rivers, world.Rivers);
    }
    [Fact]
    public void FailedReadIsNotRememberedAsAValidSample()
    {
        var world = new CountingWorld { ThrowOnce=true }; var samples = new RoadTerrainSamples(world, RoadRules.Plain);
        Assert.Throws<InvalidOperationException>(()=>samples.Height(new Vector2i(0,0)));
        Assert.Equal(40,samples.Height(new Vector2i(0,0))); Assert.Equal(2,world.Heights);
    }
    [Fact]
    public void GroundDecidesTheSearchAndAFailedOneLeavesNothingBehind()
    {
        // The memo is kept between searches, so the ground is never moved
        // under a live pathfinder: a pathfinder is built for one world and discarded with it. Each
        // world therefore gets its own pathfinder, as in the mod.
        var start = new Vector2(0,0); var end = new Vector2(160,0);
        Assert.Null(new RoadPathfinder(new CountingWorld { Ground=10, Flow=0 }, RoadRules.Plain).FindPath(start,end));
        Assert.NotNull(new RoadPathfinder(new CountingWorld { Ground=40, Flow=0 }, RoadRules.Plain).FindPath(start,end));
        Assert.Null(new RoadPathfinder(new CountingWorld { Ground=10, Flow=0 }, RoadRules.Plain).FindPath(start,end));
    }

    [Fact]
    public void AFailedSearchDoesNotSpoilTheNextOneOnTheSamePathfinder()
    {
        // The original point of the test above, kept: a search that finds
        // nothing must leave the memo holding facts, not wreckage.
        var world = new CountingWorld { Ground=40, Flow=0 };
        var finder = new RoadPathfinder(world, RoadRules.Plain);
        // Starved of iterations rather than of ground: the ground here is
        // walkable everywhere, so a budget is what makes a search give up.
        Assert.Null(finder.FindPath(new Vector2(0,0), new Vector2(40000,0), 50));
        Assert.NotNull(finder.FindPath(new Vector2(0,0), new Vector2(160,0)));
    }

    [Fact]
    public void TheMemoIsKeptBetweenSearchesOnTheOneWorld()
    {
        var world = new CountingWorld { Flow=0 };
        var finder = new RoadPathfinder(world, RoadRules.Plain);
        var start = new Vector2(0,0); var end = new Vector2(160,0);
        var first = finder.FindPath(start,end);
        Assert.NotNull(first);
        int asked = world.Heights + world.Biomes + world.Rivers;
        Assert.True(asked > 0, "the first search read nothing, so this proves nothing");

        var again = finder.FindPath(start,end);
        int repeat = world.Heights + world.Biomes + world.Rivers - asked;
        // Same ground, mostly already held. Not zero: cells whose hashes
        // collide turn each other out of the one slot they share and are read
        // again, which is what the eviction counter is for and what a bigger
        // memo would answer. Measured on this world: 1387 cold, 484 repeated.
        Assert.True(repeat * 2 < asked,
            $"a repeated search read {repeat} of the first search's {asked}; reuse is not working");
        // And the answer is the one the cold search gave.
        Assert.Equal(first!.Count, again!.Count);
        for (int i = 0; i < first.Count; i++) Assert.Equal(first[i], again[i]);
    }

    [Fact]
    public void KeepingTheMemoDoesNotChangeWhatIsFound()
    {
        // A pathfinder whose memo is warm from an overlapping search must
        // return exactly what a cold one returns. Cached or recomputed is the
        // same fact from the same generator; if it ever were not, the memo
        // would be holding something that does not belong in it.
        var start = new Vector2(-200,40); var end = new Vector2(240,-120);
        var warm = new RoadPathfinder(new CountingWorld { Flow=0 }, RoadRules.Plain);
        warm.FindPath(new Vector2(-200,0), new Vector2(200,0));
        var fromWarm = warm.FindPath(start,end);
        var fromCold = new RoadPathfinder(new CountingWorld { Flow=0 }, RoadRules.Plain).FindPath(start,end);
        Assert.Equal(fromCold == null, fromWarm == null);
        if (fromCold == null) return;
        Assert.Equal(fromCold.Count, fromWarm!.Count);
        for (int i = 0; i < fromCold.Count; i++) Assert.Equal(fromCold[i], fromWarm[i]);
    }
    [Fact]
    public void CacheStorageDoesNotGrowWithExploredArea()
    {
        var samples = new RoadTerrainSamples(new CountingWorld(), RoadRules.Plain);
        for(int i=0;i<RoadTerrainSamples.Capacity*3;i++) samples.Height(new Vector2i(i,-i));
        var array = (Array)typeof(RoadTerrainSamples).GetField("samples",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(samples)!;
        Assert.Equal(RoadTerrainSamples.Capacity,array.Length);
    }

    [Fact]
    public void CountersSeparateFactsHeldFromFactsReadFromTheWorld()
    {
        var world = new CountingWorld(); var samples = new RoadTerrainSamples(world, RoadRules.Plain);
        var p = new Vector2i(3, -7);
        samples.Height(p); samples.Biome(p); samples.River(p); samples.Variance(p);
        // Four different facts, none of them held yet. Variance asks Height
        // for its centre, and that one is already held: the single hit.
        Assert.Equal(4, samples.Misses);
        Assert.Equal(1, samples.Hits);
        // Height, biome and river are one terrain read each; variance is a ring
        // of TerrainVarianceSampleCount on top of the centre height it reuses.
        // A height read is the rendered ground: its heightmap's four corner biomes (each read once while the samples
        // stay in that heightmap) and one biome height.
        Assert.Equal(3 + RoadConstants.TerrainVarianceSampleCount, samples.TerrainCalls);
        int biomes = world.Biomes;
        Assert.InRange(biomes, 1 + 4 + 1, 4 * world.Heights);

        for (int i = 0; i < 10; i++)
        { samples.Height(p); samples.Biome(p); samples.River(p); samples.Variance(p); }
        // Variance asks Height for the centre first, so a round is five hits.
        Assert.Equal(1 + 50, samples.Hits);
        Assert.Equal(4, samples.Misses);
        Assert.Equal(3 + RoadConstants.TerrainVarianceSampleCount, samples.TerrainCalls);
        Assert.Equal(biomes, world.Biomes);
    }

    [Fact]
    public void AnEvictionIsCountedOnlyWhenASlotHeldSomethingElse()
    {
        var world = new CountingWorld(); var samples = new RoadTerrainSamples(world, RoadRules.Plain);
        var a = new Vector2i(0, 0); var b = new Vector2i(RoadTerrainSamples.Capacity, 0);
        // First touch of an empty slot is not an eviction.
        samples.Height(a);
        Assert.Equal(0, samples.Replacements);
        // b hashes to a's slot and turns it out; a then turns b out.
        samples.Height(b);
        Assert.Equal(1, samples.Replacements);
        samples.Height(a);
        Assert.Equal(2, samples.Replacements);
        // A slot asked for what it already holds is neither evicted nor missed.
        samples.Height(a);
        Assert.Equal(2, samples.Replacements);
        Assert.Equal(1, samples.Hits);
    }

    [Fact]
    public void TotalsCollectFromAMemoThatIsAboutToBeDiscarded()
    {
        RoadTerrainSamples.ResetTotals();
        var world = new CountingWorld();
        var first = new RoadTerrainSamples(world, RoadRules.Plain); var second = new RoadTerrainSamples(world, RoadRules.Plain);
        first.Height(new Vector2i(1, 1)); first.Height(new Vector2i(1, 1));
        second.Height(new Vector2i(2, 2));
        first.FoldIntoTotals(); second.FoldIntoTotals();
        Assert.Equal(2, RoadTerrainSamples.TotalMisses);
        Assert.Equal(1, RoadTerrainSamples.TotalHits);
        Assert.Equal(2, RoadTerrainSamples.TotalTerrainCalls);
        // Folding hands the numbers over rather than copying them, so a memo
        // folded twice does not count twice.
        first.FoldIntoTotals();
        Assert.Equal(2, RoadTerrainSamples.TotalMisses);
        RoadTerrainSamples.ResetTotals();
        Assert.Equal(0, RoadTerrainSamples.TotalMisses);
    }

    [Fact]
    public void ARefusedReadIsCountedAsAWorldCallAndStillNotHeld()
    {
        var world = new CountingWorld { ThrowOnce = true };
        var samples = new RoadTerrainSamples(world, RoadRules.Plain);
        Assert.Throws<InvalidOperationException>(() => samples.Height(new Vector2i(0, 0)));
        // The world was asked, and answered with a throw: a call, not a fact.
        Assert.Equal(1, samples.TerrainCalls);
        Assert.Equal(1, samples.Misses);
        Assert.Equal(0, samples.Hits);
        samples.Height(new Vector2i(0, 0));
        Assert.Equal(2, samples.Misses);
        Assert.Equal(0, samples.Hits);
    }

    /// <summary>Off any location's footprint the ground a water test judges is the natural ground the memo already holds: the
    /// same value, and no second read of the world for it.</summary>
    [Fact]
    public void TheGroundOffAFootprintIsTheHeldNaturalGround()
    {
        var world = new CountingWorld(); var samples = new RoadTerrainSamples(world, RoadRules.Plain); var p = new Vector2i(5, 9);
        float height = samples.Height(p);
        int heights = world.Heights, biomes = world.Biomes;
        Assert.Equal(height, samples.Ground(p));
        Assert.Equal(heights, world.Heights);
        Assert.Equal(biomes, world.Biomes);
        Assert.Equal(height, samples.Ground(p));
    }
}
