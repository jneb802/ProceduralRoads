using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Whether a bridge is a Mistlands one is the staircases' rule (StairKit.InMistlands: at least 40 % of it in the Mistlands),
/// over its length from bank to bank, not the biome at its centre: a bridge whose first
/// 40 % is in the Mistlands takes the Mistlands kit though its middle is not, and one with less takes the wooden kits.
/// </summary>
public sealed class BridgeBiomeShareTests : System.IDisposable
{
    /// <summary>A structure across a biome edge leans to the more advanced kit: it takes it where at least the share
    /// (RoadBiome.Share, 40 %) stands where that kit belongs. Half in the Meadows, a bridge may be stone; mostly Meadows,
    /// it may not.</summary>
    [Theory]
    [InlineData(5, true)]
    [InlineData(6, true)]
    [InlineData(7, false)]
    public void ABoundaryLeansToTheMoreAdvancedKit(int meadowsOfTen, bool stone)
    {
        var places = new System.Collections.Generic.List<Vector2>();
        for (int i = 0; i < 10; i++) places.Add(new Vector2(i, 0f));
        Heightmap.Biome At(float x, float z) => x < meadowsOfTen ? Heightmap.Biome.Meadows : Heightmap.Biome.BlackForest;
        Assert.Equal(stone, RoadBiome.Leans(places, At, StairKit.StoneOverWoodBelongs));
    }

    private readonly ValheimWorldScope _scope = new();
    public void Dispose() => _scope.Dispose();

    /// <summary>The Mistlands west of x = <see cref="Edge"/>, the Meadows east of it.</summary>
    private sealed class EdgeWorld : WorldGenerator
    {
        public float Edge;
        public override float GetHeight(float x, float z) => 30f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            x < Edge ? Heightmap.Biome.Mistlands : Heightmap.Biome.BlackForest;
    }

    private static RoadCrossing Bridge() => new()
    {
        Kind = CrossingKind.Bridge,
        FromBank = new Vector2(0f, 0f),
        ToBank = new Vector2(40f, 0f),
        Center = new Vector2(20f, 0f),
    };

    [Theory]
    [InlineData(16.5f, true)]   // 40 % of the length (the centre is not in the Mistlands)
    [InlineData(10f, false)]    // a quarter
    [InlineData(30f, true)]     // three quarters, the centre too
    [InlineData(-5f, false)]    // none
    public void ABridgeIsMistlandsByTheShareOfItsLengthAsAStaircaseIs(float edge, bool mistlands)
    {
        var world = new EdgeWorld { Edge = edge };
        RoadCrossing c = Bridge();
        Assert.Equal(mistlands, BridgeStructures.InMistlands(c, world));
        Assert.Equal(mistlands, BridgeStructures.Fits(BridgeStructures.Kit.DvergrWood, c, world, TestRecord.Current));
        Assert.Equal(!mistlands, BridgeStructures.Fits(BridgeStructures.Kit.WoodRail, c, world, TestRecord.Current));
        Assert.Equal(!mistlands, BridgeStructures.Fits(BridgeStructures.Kit.WoodBraced, c, world, TestRecord.Current));
        Assert.Equal(mistlands, StairKit.InMistlands(RoadBiome.Samples(new[] { c.FromBank, c.ToBank }), (x, z) => world.GetBiome(x, z)));
    }

    /// <summary>A line's share read as its samples are walked (RoadBiome.LeansAlong, no list of them made) is the share of its
    /// samples (RoadBiome.Samples read by RoadBiome.Leans), on random lines and biome edges, ties at the share included.</summary>
    [Fact]
    public void ALinesShareReadAsItIsWalkedIsItsSamplesShare()
    {
        var rng = new System.Random(20261207);
        for (int round = 0; round < 2000; round++)
        {
            var line = new Vector2[1 + rng.Next(4)];
            for (int i = 0; i < line.Length; i++) line[i] = new Vector2((float)(rng.NextDouble() * 60 - 30), (float)(rng.NextDouble() * 60 - 30));
            float edge = (float)(rng.NextDouble() * 60 - 30);
            Heightmap.Biome At(float x, float z) => x < edge ? Heightmap.Biome.Mistlands : Heightmap.Biome.Meadows;
            Assert.Equal(RoadBiome.Leans(RoadBiome.Samples(line), At, StairKit.MistlandsKitBelongs),
                RoadBiome.LeansAlong(line, At, StairKit.MistlandsKitBelongs));
        }
    }
}
