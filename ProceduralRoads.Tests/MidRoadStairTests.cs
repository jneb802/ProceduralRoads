using System;
using System.Reflection;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Mid-road staircases as a style where the biome says so (RoadRules.MidRoadStairs: the Mountains only, at the biome's own stair price).
/// The road search's stair step (RoadPathfinder.RoadStepCost,
/// the one owner of a staircase's price) pays the share of a staircase's entry RoadRules.StairEntryShare gives for the rise
/// left to its goal; every other biome pays the whole entry.
/// </summary>
[Collection("RoadStatics")]
public sealed class MidRoadStairTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public void Dispose() => _scope.Dispose();

    private static readonly Heightmap.Biome[] Others =
    {
        Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp, Heightmap.Biome.Plains,
        Heightmap.Biome.DeepNorth, Heightmap.Biome.AshLands, Heightmap.Biome.Mistlands, Heightmap.Biome.Ocean, Heightmap.Biome.None,
    };

    /// <summary>The Mountains alone take mid-road staircases.</summary>
    [Fact]
    public void OnlyTheMountainsTakeMidRoadStaircases()
    {
        Assert.True(RoadRules.Mountain.MidRoadStairs);
        Assert.False(RoadRules.Global.MidRoadStairs);
        foreach (Heightmap.Biome b in Others) Assert.False(RoadRules.For(b).MidRoadStairs, b.ToString());
    }

    /// <summary>A Mountain staircase's entry falls in a straight line with the rise left to the goal, whole at none, free at
    /// RoadRules.StairEntryFreeRise (100 m), and never below free (floor 0). In any other biome the whole entry
    /// is paid.</summary>
    [Fact]
    public void TheEntryFallsWithTheRiseLeftAndIsFreeAtTheFreeRise()
    {
        Assert.Equal(100f, RoadRules.StairEntryFreeRise);
        Assert.Equal(1f, RoadRules.StairEntryShare(Heightmap.Biome.Mountain, 0f));
        Assert.Equal(0.75f, RoadRules.StairEntryShare(Heightmap.Biome.Mountain, 25f));
        Assert.Equal(0.5f, RoadRules.StairEntryShare(Heightmap.Biome.Mountain, 50f));
        Assert.Equal(0f, RoadRules.StairEntryShare(Heightmap.Biome.Mountain, RoadRules.StairEntryFreeRise));
        Assert.Equal(0f, RoadRules.StairEntryShare(Heightmap.Biome.Mountain, 250f));
        foreach (float rise in new[] { 0f, 50f, 100f, 250f })
            foreach (Heightmap.Biome b in Others) Assert.Equal(1f, RoadRules.StairEntryShare(b, rise));
    }

    /// <summary>A climb of 0.42 from x = -60 to 60, all in one biome: a step up it is past the Mountains' steep ground, so the
    /// stair is offered there.</summary>
    private sealed class RampWorld : WorldGenerator
    {
        public Heightmap.Biome Biome;
        public override float GetHeight(float x, float z) => 60f + 0.42f * Mathf.Clamp(x, -60f, 60f);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Biome;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 4242;
    }

    private static readonly FieldInfo GoalHeights = typeof(RoadPathfinder).GetField("m_goalHeights", BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo Terrain = typeof(RoadPathfinder).GetField("m_terrain", BindingFlags.NonPublic | BindingFlags.Instance)!;

    /// <summary>One step up the ramp priced by the search's own step price, the search's goal <paramref name="riseLeft"/> metres
    /// above the step's start (null: no goal, as outside a search or in a join search); returns the stair's price.</summary>
    private float StairStep(Heightmap.Biome biome, float? riseLeft, Action<RoadPathfinder>? before = null)
    {
        var ramp = new RampWorld { Biome = biome };
        _scope.WithWorld(ramp);
        var finder = new RoadPathfinder(ramp, RoadRules.Plain) { TerrainVariancePenalty = 0f };
        before?.Invoke(finder);
        var terrain = (RoadTerrainSamples)Terrain.GetValue(finder)!;
        if (riseLeft is float rise) GoalHeights.SetValue(finder, new[] { terrain.Height(new Vector2i(0, 0)) + rise, 1e6f });
        finder.RoadStepCost(new Vector2i(0, 0), new Vector2i(1, 0), 0, 0, out float stair, out _, out _, null, null);
        Assert.True(!float.IsInfinity(stair) && !float.IsNaN(stair),"the ramp's step is offered as a stair");
        return stair;
    }

    /// <summary>The search pays the entry's share for the rise left to its nearest goal in height, in the Mountains only: with
    /// 100 m left the stair step costs the whole entry (times the biome's price) less, with 50 m half of it, past 100 m no less
    /// than at 100 m; with no goal it is the whole price. In the Meadows and the Mistlands the price is the same at any rise
    /// left.</summary>
    [Fact]
    public void TheSearchPaysTheEntrysShareForTheRiseLeftInTheMountainsOnly()
    {
        float whole = StairStep(Heightmap.Biome.Mountain, null);
        Assert.Equal(whole, StairStep(Heightmap.Biome.Mountain, 0f));
        float free = StairStep(Heightmap.Biome.Mountain, 100f), half = StairStep(Heightmap.Biome.Mountain, 50f);
        float entry = whole - free;
        // The entry is StairCostFixed with its site wobble (+-30 %), times the Mountains' price 0.5.
        Assert.InRange(entry, 0.5f * RoadConstants.DefaultStairCostFixed * 0.7f - 1f, 0.5f * RoadConstants.DefaultStairCostFixed * 1.3f + 1f);
        Assert.Equal(whole - entry / 2f, half, 2);
        Assert.Equal(free, StairStep(Heightmap.Biome.Mountain, 300f));
        // A goal below counts as one above: the rise left is up or down.
        Assert.Equal(free, StairStep(Heightmap.Biome.Mountain, -100f));
        foreach (Heightmap.Biome b in new[] { Heightmap.Biome.Meadows, Heightmap.Biome.Mistlands })
        {
            float plain = StairStep(b, null);
            Assert.Equal(plain, StairStep(b, 0f));
            Assert.Equal(plain, StairStep(b, 100f));
        }
    }

    /// <summary>The discount is offered only while the stair layer lays what the search buys (one judge): once the layer refused a staircase on the road being built (RoadPathfinder.StairLayerRefused, as
    /// RoadNetworkGenerator closes that stretch to stairs), the Mountain stair step pays the whole entry at any rise left, until
    /// that road is done (ClearNoStairs). RoadStairTests.ARidgeOrAGullyIsTwoStaircases is the road it keeps.</summary>
    [Fact]
    public void AfterTheLayerRefusesAStaircaseTheRoadsSearchPaysTheWholeEntry()
    {
        float whole = StairStep(Heightmap.Biome.Mountain, 0f);
        Assert.True(StairStep(Heightmap.Biome.Mountain, 100f) < whole - 1f);
        Assert.Equal(whole, StairStep(Heightmap.Biome.Mountain, 100f, f => f.StairLayerRefused()));
        Assert.True(StairStep(Heightmap.Biome.Mountain, 100f, f => { f.StairLayerRefused(); f.ClearNoStairs(); }) < whole - 1f);
    }
}
