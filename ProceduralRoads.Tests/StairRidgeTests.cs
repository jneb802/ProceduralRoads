using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// The road's trench and ridge judge on a staircase's walk (RoadRidges.OnAWalk): every
/// staircase is judged in its search for the trench and the ridge its walk builds, as a road is (search == build), a flight off
/// a deck for trenches only; a stair end way's steps (StructureEnds.StepsCutFits) are judged by the same owner.
/// </summary>
[Collection("RoadStatics")]
public sealed class StairRidgeTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly ITestOutputHelper _out;
    public StairRidgeTests(ITestOutputHelper output) => _out = output;
    public void Dispose() { StairLayout.BiomeForTests = null; _scope.Dispose(); }

    /// <summary>A walk 40 m along z, a reading a metre, <paramref name="height"/> high.</summary>
    private static (List<Vector2> walk, List<float> heights) Walk(float height)
    {
        List<Vector2> walk = Enumerable.Range(0, 41).Select(i => new Vector2(0f, i)).ToList();
        return (walk, walk.Select(_ => height).ToList());
    }

    /// <summary>A spur along z: its crest at 40 m, the ground falling away <paramref name="fall"/> a metre to both sides; under
    /// the crest from z = 10 to z = 10 + <paramref name="length"/> it dips <paramref name="dip"/> (the walk stands that high over it).</summary>
    private static Func<Vector2, float> Spur(float fall, float length, float dip) =>
        p => 40f - fall * Mathf.Abs(p.x) - (p.y >= 10f && p.y <= 10f + length - 1f ? dip : 0f);

    /// <summary>A walk that stands over a crest whose ground falls away both sides is a ridge by the road's rule: 10 m or more
    /// higher than a player over its ground is refused, shorter is a blip; flights off a deck are not judged for it.</summary>
    [Theory]
    [InlineData(12f, 3f, true)]
    [InlineData(8f, 3f, false)]
    [InlineData(12f, 1.5f, false)]
    public void AWalkOverACrestIsARidgeByTheRoadsRule(float length, float dip, bool ridge)
    {
        var (walk, heights) = Walk(40f);
        Func<Vector2, float> ground = Spur(1f, length, dip);
        RoadRidges.Stretch? found = RoadRidges.OnAWalk(walk, heights, ground, TestRecord.Current, _ => Heightmap.Biome.Meadows, ridges: true, _ => true);
        Assert.Equal(ridge, found?.Kind == RoadRidges.Kind.Ridge);
        Assert.Null(RoadRidges.OnAWalk(walk, heights, ground, TestRecord.Current, _ => Heightmap.Biome.Meadows, ridges: false, _ => true));
    }

    /// <summary>One drop side is never a ridge: a walk along a hillside on supports, the ground up on one side and down on the
    /// other, builds none, however high it stands.</summary>
    [Fact]
    public void OneDropSideIsNeverARidge()
    {
        var (walk, heights) = Walk(40f);
        Func<Vector2, float> hillside = p => 36f + 1f * p.x;
        Assert.Null(RoadRidges.OnAWalk(walk, heights, hillside, TestRecord.Current, _ => Heightmap.Biome.Meadows, ridges: true, _ => true));
    }

    /// <summary>The Mistlands' trench values hold on a staircase's walk as on a road: a trench shorter than the long length and
    /// no deeper than the earthwork cap is kept; past the cap, or long, it counts; elsewhere the global rule counts it.</summary>
    [Theory]
    [InlineData(14f, 5f, Heightmap.Biome.Mistlands, false)]
    [InlineData(22f, 5f, Heightmap.Biome.Mistlands, true)]
    [InlineData(14f, 5f, Heightmap.Biome.Meadows, true)]
    public void AMistlandsTrenchWithinTheLimitsIsKept(float length, float deep, Heightmap.Biome biome, bool counts)
    {
        using var cap = StaticOverride.Set(() => RoadRules.AmbientForTests, RoadRules.Ambient with { EarthworkCap = RoadNetworkGenerator.DefaultEarthworkCap });
        Assert.True(deep < RoadRules.MistlandsTrenchDepth(RoadRules.Ambient));
        var (walk, heights) = Walk(40f);
        Func<Vector2, float> cut = p => p.y >= 10f && p.y <= 10f + length - 1f ? 40f + deep : 40f;
        RoadRidges.Stretch? found = RoadRidges.OnAWalk(walk, heights, cut, RoadRules.Ambient, _ => biome, ridges: true, _ => true);
        Assert.Equal(counts, found?.Kind == RoadRidges.Kind.Trench);
    }

    /// <summary>A spur climbing along z at a flight's 1:2 (20 m over 40 m), with a pit 4 m deep, 28 m wide and 14 m long across
    /// it from z = 12 to 26: a flight straight up its fall line stands 4 m over the pit's floor with the floor 7 m out on both
    /// sides as low, a ridge; one laid 7 m or more off the pit's middle has its far side's ground high, one drop side.</summary>
    private static float SpurOverAPit(float x, float z) => 0.5f * Mathf.Clamp(z, 0f, 40f) - (Mathf.Abs(x) < 14f && z > 12f && z < 26f ? 4f : 0f);

    /// <summary>The walk a plan is laid on, read every metre: its walked stairs and floors, two lanes a row, each row's middle
    /// at its pieces' height.</summary>
    private static (List<Vector2> walk, List<float> heights) WalkOf(StairPlan plan)
    {
        var rows = plan.Pieces.Where(p => p.Walked && p.Kind is StairPieceKind.Stair or StairPieceKind.Landing).ToList();
        var mids = new List<Vector3>();
        for (int i = 0; i + 1 < rows.Count; i += 2) mids.Add((rows[i].Position + rows[i + 1].Position) * 0.5f);
        var walk = new List<Vector2>();
        var heights = new List<float>();
        for (int i = 0; i + 1 < mids.Count; i++)
        {
            Vector2 a = new(mids[i].x, mids[i].z), b = new(mids[i + 1].x, mids[i + 1].z);
            int n = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / RoadRidges.WalkReading));
            for (int k = 0; k < n; k++) { walk.Add(Vector2.Lerp(a, b, (float)k / n)); heights.Add(Mathf.Lerp(mids[i].y, mids[i + 1].y, (float)k / n)); }
        }
        return (walk, heights);
    }

    /// <summary>A staircase searched up a spur's fall line, where a flight straight up it stands over the ground with the ground
    /// falling away on both sides (laid so without the judge: a ridge by the road's rule), has those rows refused as a ridge
    /// (StairLayout.RidgeRows) and is laid another way, kept to the same corridor: the walk it is laid on builds no ridge that
    /// counts.</summary>
    [Fact]
    public void ASpurFallLineStairIsRefusedAsARidgeAndReLaid()
    {
        Vector2[] corridor = { new(0f, 0f), new(0f, 40f) };
        Func<Vector2, float> ground = p => SpurOverAPit(p.x, p.y);
        StairPlan Lay(bool judged)
        {
            StairLayout.RidgeJudgeOffForTests = !judged;
            try { return StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 40f), SpurOverAPit, 4f, StairKit.BlackMarble, corridor: corridor); }
            finally { StairLayout.RidgeJudgeOffForTests = false; }
        }
        RoadRidges.Stretch? Ridge(StairPlan plan)
        {
            var (walk, heights) = WalkOf(plan);
            return RoadRidges.OnAWalk(walk, heights, ground, TestRecord.Current, _ => Heightmap.Biome.Meadows, ridges: true, _ => true);
        }
        StairPlan off = Lay(judged: false);
        Assert.True(off.Reached, off.Reason);
        RoadRidges.Stretch? offRidge = Ridge(off);
        _out.WriteLine($"without the judge: {off.Stairs} stairs, {off.Turns} turns, ridge {offRidge?.Length:F1} m up to {offRidge?.Worst:F1} m");
        Assert.Equal(RoadRidges.Kind.Ridge, offRidge?.Kind);
        int before = StairLayout.RidgeRows;
        StairPlan plan = Lay(judged: true);
        _out.WriteLine($"judged: reached {plan.Reached} {plan.Stairs} stairs, {plan.Turns} turns, rows refused {StairLayout.RidgeRows - before}");
        Assert.True(StairLayout.RidgeRows > before);
        Assert.True(plan.Reached, plan.Reason);
        Assert.Null(Ridge(plan));
    }

    /// <summary>A flight off a structure's deck (StairLayout.OffADeck) is not judged for a ridge, its sides falling away by
    /// nature: laid over the same pit it is laid as without the judge, no row refused for a ridge; its trenches are still judged.</summary>
    [Fact]
    public void ADeckFlightIsNotJudgedForARidge()
    {
        Vector2[] corridor = { new(0f, 0f), new(0f, 40f) };
        StairPlan Lay() => StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 40f), SpurOverAPit, 4f, StairKit.BlackMarble, corridor: corridor);
        StairLayout.RidgeJudgeOffForTests = true;
        StairPlan off;
        try { off = Lay(); } finally { StairLayout.RidgeJudgeOffForTests = false; }
        int before = StairLayout.RidgeRows;
        bool was = StairLayout.OffADeck;
        StairLayout.OffADeck = true;
        StairPlan deck;
        try { deck = Lay(); } finally { StairLayout.OffADeck = was; }
        Assert.Equal(before, StairLayout.RidgeRows);
        Assert.True(deck.Reached, deck.Reason);
        Assert.Equal(off.Pieces.Select(p => p.Position), deck.Pieces.Select(p => p.Position));
    }

    /// <summary>Each row below a searched one keeps its readings (StairLayout's Node.Readings, RoadRidges.Reading), so the walk
    /// under every row tried is not read from the ground again: the verdict is the walk read afresh's (RoadRidges.OnAWalk with no
    /// readings), row for row, up and down, on a spur over a pit, a scarp and a crest, in the Meadows and in the Mistlands (its
    /// own trench and ridge values); and a walk left unjudged because the stretch through its row cannot reach a stretch's least
    /// length is one the walk read afresh finds nothing on.</summary>
    [Theory]
    [InlineData(Heightmap.Biome.Meadows)]
    [InlineData(Heightmap.Biome.Mistlands)]
    public void TheReadingsKeptOnTheRowsGiveTheWalkReadAfreshsVerdict(Heightmap.Biome biome)
    {
        static float Scarp(float x, float z) => 40f + Mathf.Clamp(z * 1.2f, 0f, 24f);
        static float Crest(float x, float z) => 0.5f * z - 2f * Mathf.Abs(x - 0.3f * z);
        StairLayout.BiomeForTests = (_, _) => biome;
        int checkedBefore = StairLayout.RidgeMemoChecked, differedBefore = StairLayout.RidgeMemoDiffered, shortBefore = StairLayout.RidgeShortChecked;
        StairLayout.RidgeMemoCheckForTests = true;
        try
        {
            // A self-check sweep needs rows compared, not layouts finished: each search held to a small budget (thousands of walks
            // compared each, the asserts below ask for a hundred and ten).
            const int Budget = 2000;
            StairLayout.Build(new Vector2(0f, 0f), new Vector2(0f, 40f), SpurOverAPit, 4f, StairKit.BlackMarble,
                maxExpansions: Budget, totalExpansions: Budget, corridor: new[] { new Vector2(0f, 0f), new Vector2(0f, 40f) });
            StairLayout.Build(new Vector2(0f, -10f), new Vector2(0f, 30f), Scarp, 4f, StairKit.BlackMarble, maxExpansions: Budget, totalExpansions: Budget);
            var top = new StairContinuation(new Vector2(7.2f, 24f), 180f, Crest(7.2f, 24f), StairPieceKind.Landing, 1);
            StairLayout.BuildDown(top, new Vector2(0f, 0f), Crest, StairWidth.TwoStairsMetres, StairKit.BlackMarble, maxExpansions: Budget,
                totalExpansions: 2 * Budget, stallExpansions: 800);
        }
        finally { StairLayout.RidgeMemoCheckForTests = false; }
        int compared = StairLayout.RidgeMemoChecked - checkedBefore;
        int unjudged = StairLayout.RidgeShortChecked - shortBefore;
        _out.WriteLine($"{biome}: {compared} walks judged both ways, {unjudged} of them left unjudged as too short");
        Assert.True(compared > 100, $"{compared} walks compared");
        Assert.True(unjudged > 10, $"{unjudged} walks left unjudged");
        Assert.Equal(differedBefore, StairLayout.RidgeMemoDiffered);
    }
}
