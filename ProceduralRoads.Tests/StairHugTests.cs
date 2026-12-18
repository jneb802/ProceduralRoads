using System;
using System.Linq;
using UnityEngine;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Staircases that hug the slope where their biome says so (RoadRules.HugsSlope: the Mountains and the Mistlands): a steeper
/// battered face, support and digging priced to hug, and an approach shaped outside its Location's footprint; elsewhere a
/// staircase reads the global values.
/// </summary>
public class StairHugTests : IDisposable
{
    public void Dispose()
    {
        StairLayout.HugFootprint = RoadLocationProtection.KeepsGround;
        StairLayout.BiomeForTests = null;
        StairLayout.CutFlight = false;
        StairLayout.OffADeck = false;
    }

    private static Func<float, float, float> Bank(float cross) => (x, z) => 0.5f * z + cross * x;

    private static string Pieces(StairPlan plan) => string.Join(";", plan.Pieces.Select(p => FormattableString.Invariant(
        $"{p.Prefab} {p.Position.x:R} {p.Position.y:R} {p.Position.z:R} {p.YawDegrees:R}"))) + "|" + string.Join(";", plan.Cuts.Select(c => FormattableString.Invariant($"{c.x:R} {c.y:R} {c.z:R}")));

    private static StairPlan Shaped(Func<float, float, float> ground)
    {
        StairLayout.CutFlight = true;
        try
        {
            return StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 24f), ground, 2f * StairLayout.PieceRun, StairKit.Stone,
                totalExpansions: 20000, stallExpansions: 3000, sunkFoot: true, maxBuried: StairCover.RoadStaircase);
        }
        finally { StairLayout.CutFlight = false; }
    }

    /// <summary>The batter's rise has one owner (RoadRules.BatterRiseIn, its values beside the globals): RoadRules.HugBatterRise in
    /// the Mountains and the Mistlands, RoadRules.BatterRise everywhere else.</summary>
    [Fact]
    public void TheBattersRiseIsItsBiomesWhereStaircasesHug()
    {
        Assert.Equal(RoadRules.HugBatterRise, RoadRules.BatterRiseIn(Heightmap.Biome.Mountain));
        Assert.Equal(RoadRules.HugBatterRise, RoadRules.BatterRiseIn(Heightmap.Biome.Mistlands));
        foreach (Heightmap.Biome b in new[] { Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.DeepNorth, Heightmap.Biome.Swamp })
            Assert.Equal(RoadRules.BatterRise, RoadRules.BatterRiseIn(b));
        Assert.True(RoadRules.Mountain.HugsSlope && RoadRules.Mistlands.HugsSlope && !RoadRules.Global.HugsSlope && !RoadRules.Meadows.HugsSlope);
    }

    /// <summary>Where staircases hug, the steeper batter cuts less face, and a slope steeper than the global face (never met
    /// within the reach, refused elsewhere) is shaped.</summary>
    [Fact]
    public void ASteeperBatterCutsLessAndShapesASteeperSlope()
    {
        var bank = Bank(1.1f);
        Vector2 dir = new(0f, 1f), right = new(1f, 0f), start = new(0f, 10f);
        float height = bank(0f, 10f);
        StairLayout.BiomeForTests = (x, z) => Heightmap.Biome.Meadows;
        float plain = StairLayout.ShapedFace(start, dir, right, StairLayout.PieceRun, height, 0f, bank, 1.2f);
        var cliff = Bank(RoadRules.BatterRise + StairLayout.BatterVary + 0.5f);
        Assert.Equal(-1f, StairLayout.ShapedFace(start, dir, right, StairLayout.PieceRun, cliff(0f, 10f), 0f, cliff, 1.2f));
        StairLayout.BiomeForTests = (x, z) => Heightmap.Biome.Mountain;
        float steep = StairLayout.ShapedFace(start, dir, right, StairLayout.PieceRun, height, 0f, bank, 1.2f);
        Assert.True(plain > 0f && steep >= 0f && steep < plain, $"plain {plain} steep {steep}");
        Assert.True(StairLayout.ShapedFace(start, dir, right, StairLayout.PieceRun, cliff(0f, 10f), 0f, cliff, 1.2f) >= 0f);
    }

    /// <summary>Support and digging are priced to hug in the hugging biomes only, and on land only:
    /// the same shaped staircase in the Mountains laid as a flight off a structure's deck (StairLayout.OffADeck, set by
    /// RoadStairRuns.DeckFlight, up or down, through RowLay.Deck) is searched unpriced, and on land, priced, it digs at least as
    /// much and stands no more on support.</summary>
    [Fact]
    public void HugPricesDigMoreAndHoldLessOffTheSlopeOnLandOnly()
    {
        Assert.True(RoadRules.HugPricedIn(Heightmap.Biome.Mountain));
        Assert.True(RoadRules.HugPricedIn(Heightmap.Biome.Mistlands));
        Assert.False(RoadRules.HugPricedIn(Heightmap.Biome.Plains));
        Assert.False(RoadRules.HugPricedIn(Heightmap.Biome.Meadows));
        var ground = Bank(0.9f);
        StairLayout.BiomeForTests = (x, z) => Heightmap.Biome.Mountain;
        StairPlan land = Shaped(ground);
        StairLayout.OffADeck = true;
        StairPlan deck;
        try { deck = Shaped(ground); }
        finally { StairLayout.OffADeck = false; }
        Assert.True(land.Reached && deck.Reached, land.Reason + " / " + deck.Reason);
        Assert.True(land.Expansions != deck.Expansions || Pieces(land) != Pieces(deck), "the hug price changed nothing on land: the test reads nothing");
        Assert.True(land.ShapedRows + land.ShapedWedges >= deck.ShapedRows + deck.ShapedWedges,
            $"shaped {land.ShapedRows}+{land.ShapedWedges} under {deck.ShapedRows}+{deck.ShapedWedges}");
    }

    /// <summary>A climb whose cross slope buries every row past the approach's cover low down, level past z 14, its top past z 18 (the
    /// location's footprint, <see cref="InPrint"/>).</summary>
    private static float ApproachGround(float x, float z) => 0.5f * z + 1.1f * x * Mathf.Clamp01((14f - z) / 4f);
    private static bool InPrint(Vector2 p) => p.y > 18f;
    private static bool InPrint(Vector2 p, float cutTo) => InPrint(p);

    private static StairPlan Approach() => StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 24f), ApproachGround, 2f * StairLayout.PieceRun,
        StairKit.Stone, totalExpansions: 20000, stallExpansions: 3000, maxBuried: StairCover.ApproachSearch);

    /// <summary>An approach where staircases hug is shaped outside the location's footprint, and in it is held to the approach's
    /// cover, no cut made there (the writer leaves a footprint's ground to its location); outside the hugging biomes it is the
    /// approach as searched, never shaped.</summary>
    [Fact]
    public void AHuggingApproachIsShapedOutsideTheFootprintAndNeverInIt()
    {
        StairLayout.HugFootprint = InPrint;
        StairLayout.BiomeForTests = (x, z) => Heightmap.Biome.Meadows;
        StairPlan meadows = Approach();
        Assert.False(meadows.HugApproach);
        Assert.Equal(0, meadows.ShapedRows + meadows.ShapedWedges);
        StairLayout.BiomeForTests = (x, z) => Heightmap.Biome.Mountain;
        StairPlan on = Approach();
        Assert.True(on.HugApproach);
        Assert.True(on.Reached, on.Reason);
        Assert.True(on.ShapedRows + on.ShapedWedges > 0, $"nothing shaped (meadows: {meadows.Reached} {meadows.Reason})");
        // In the footprint only a piece's own cut under its tread (no deeper than the approach's cover allows; the approach keeps none of
        // them there, RoadStairRuns.CutsOutsideFootprints, nor does the writer): no terrace, no face.
        Assert.All(on.Cuts.Where(c => InPrint(new Vector2(c.x, c.z))), c => Assert.True(ApproachGround(c.x, c.z) - c.y <= StairCover.ApproachSearch + StairLayout.CutBelowSurface + 1e-3f,
            $"a cut {ApproachGround(c.x, c.z) - c.y:F2} m deep in the footprint at ({c.x:F1}, {c.z:F1})"));
        Assert.True(RoadStairRuns.Cover(on, ApproachGround, InPrint) <= StairCover.ApproachRefusal, "buried in the footprint");
    }

    /// <summary>Whether staircases hug the slope is read per point, from its biome (StairLayout.HugsSlopeAt).</summary>
    [Fact]
    public void HuggingIsReadFromThePointsBiome()
    {
        StairLayout.BiomeForTests = (x, z) => x > 0f ? Heightmap.Biome.Mountain : Heightmap.Biome.Meadows;
        Assert.True(StairLayout.HugsSlopeAt(new Vector2(5f, 0f)));
        Assert.False(StairLayout.HugsSlopeAt(new Vector2(-5f, 0f)));
    }
}
