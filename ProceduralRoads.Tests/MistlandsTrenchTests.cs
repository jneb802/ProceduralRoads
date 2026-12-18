using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The Mistlands' trench rule (RoadRules.Mistlands' trench values, RoadRidges.Limits): a
/// trench up to the earthwork cap deep and shorter than RoadRidges.TrenchMinLength is allowed, whether or not its road has a
/// viaduct. Ridges and every other biome keep their own rules. The road is 2 m and 4 m wide.
/// </summary>
[Collection("RoadStatics")]
public sealed class MistlandsTrenchTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    private readonly IDisposable _earthwork = StaticOverride.Set(() => RoadRules.AmbientForTests, RoadRules.Ambient with { EarthworkCap = RoadNetworkGenerator.DefaultEarthworkCap });

    public void Dispose()
    {
        _earthwork.Dispose();
        _scope.Dispose();
    }

    private static readonly Vector2[] Bank = { new(0f, 0f) };
    private static readonly RoadRidges.Viaducts Own = new(Bank, Array.Empty<Vector2>());
    private static readonly RoadRidges.Viaducts Laid = new(Array.Empty<Vector2>(), Bank);
    private static readonly RoadRidges.Viaducts None = new(Array.Empty<Vector2>(), Array.Empty<Vector2>());

    /// <summary>A road 60 m along z, a point a metre, 40 m high.</summary>
    private static RoadSpatialGrid.PlannedPath Road(float width)
    {
        List<Vector2> points = Enumerable.Range(0, 61).Select(i => new Vector2(0f, i)).ToList();
        return new RoadSpatialGrid.PlannedPath(points, points.Select(_ => 40f).ToList(), new List<RoadPointDebugInfo>(), width, 60f, false);
    }

    /// <summary>Ground <paramref name="over"/> metres over the road (under it where negative) along <paramref name="length"/> metres
    /// from z = 20 on: readings a metre apart, each standing for the road half way to the next, read as that length.</summary>
    private static Func<Vector2, float> Stretch(float length, float over) =>
        p => p.y >= 20f && p.y <= 20f + length - 1f ? 40f + over : 40f;

    private static List<RoadRidges.Stretch> Find(float width, Func<Vector2, float> ground, Func<Vector2, Heightmap.Biome> biome, RoadRidges.Viaducts? viaducts) =>
        RoadRidges.Find(new[] { Road(width) }, ground, biome, viaducts, TestRecord.Current);

    /// <summary>The viaduct contexts a road can be judged in: with one of its own, with one laid beside it, with none, and with
    /// none read (the bridge end's check of its steps, StructureEnds.StepsCutFits, and the offline gate).</summary>
    public static IEnumerable<object[]> Cases()
    {
        foreach (float width in new[] { 2f, 4f })
                foreach (var (length, deep, trench) in new[]
                {
                    (19f, 7.9f, false), (12f, 7.9f, false), (19f, 8f, false), (12f, 4.5f, false), (19f, 8.1f, true), (12f, 8.1f, true),
                    (20f, 7.9f, true), (20f, 2f, true), (24f, 4.5f, true),
                })
                    yield return new object[] { width, length, deep, trench };
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ATrenchIsAllowedToTheCapWhereItIsNotLongWithOrWithoutAViaduct(float width, float length, float deep, bool trench)
    {
        foreach (RoadRidges.Viaducts? viaducts in new[] { Own, Laid, None, null })
        {
            List<RoadRidges.Stretch> found = Find(width, Stretch(length, deep), _ => Heightmap.Biome.Mistlands, viaducts);
            if (!trench) { Assert.Empty(found); continue; }
            RoadRidges.Stretch one = Assert.Single(found);
            Assert.Equal(RoadRidges.Kind.Trench, one.Kind);
            Assert.Equal(length, one.Length, 2);
        }
    }

    /// <summary>One point of a trench deeper than the cap refuses it, however short that part is.</summary>
    [Fact]
    public void ATrenchWithOnePointPastTheCapIsOne()
    {
        const float width = 4f;
        Func<Vector2, float> trench = Stretch(12f, 5f);
        foreach (RoadRidges.Viaducts? viaducts in new[] { Own, None, null })
        {
            Assert.Empty(Find(width, trench, _ => Heightmap.Biome.Mistlands, viaducts));
            Assert.Single(Find(width, p => Mathf.Abs(p.y - 25f) < 0.1f ? 48.1f : trench(p), _ => Heightmap.Biome.Mistlands, viaducts));
        }
    }

    /// <summary>A Mistlands ridge keeps its own rule: a short one no more than 4 m high is allowed only on a road with a
    /// viaduct of its own (or where none is read), a short one higher than 4 m for RoadRidges.MinLength never, and a long one
    /// never.</summary>
    [Theory]
    [InlineData(12f, 3.5f, true)]
    [InlineData(19f, 3.5f, true)]
    [InlineData(12f, 4.5f, false)]
    [InlineData(20f, 3.5f, false)]
    public void ARidgeKeepsItsOwnRule(float length, float high, bool allowedWithAViaduct)
    {
        foreach (float width in new[] { 2f, 4f })
        {
            List<RoadRidges.Stretch> In(RoadRidges.Viaducts? v) => Find(width, Stretch(length, -high), _ => Heightmap.Biome.Mistlands, v);
            Assert.Equal(allowedWithAViaduct, In(Own).Count == 0);
            Assert.Equal(allowedWithAViaduct, In(null).Count == 0);
            Assert.Equal(RoadRidges.Kind.Ridge, Assert.Single(In(None)).Kind);
            Assert.Equal(RoadRidges.Kind.Ridge, Assert.Single(In(Laid)).Kind);
        }
    }

    /// <summary>Every other biome keeps the global rule, whatever viaducts the road has: a trench RoadRidges.TrenchMinDepth deep
    /// or RoadRidges.TrenchMinLength long.</summary>
    [Theory]
    [InlineData(19f, 3.9f, false)]
    [InlineData(12f, 4f, true)]
    [InlineData(12f, 7.9f, true)]
    [InlineData(20f, 3.9f, true)]
    public void EveryOtherBiomeKeepsTheGlobalRule(float length, float deep, bool trench)
    {
        foreach (Heightmap.Biome biome in new[] { Heightmap.Biome.Meadows, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain, Heightmap.Biome.BlackForest, Heightmap.Biome.Plains,
            Heightmap.Biome.AshLands, Heightmap.Biome.DeepNorth, Heightmap.Biome.Ocean, Heightmap.Biome.None })
            foreach (RoadRidges.Viaducts? viaducts in new[] { Own, None, null })
                Assert.Equal(trench, Find(4f, Stretch(length, deep), _ => biome, viaducts).Count == 1);
    }

    /// <summary>At a border the scope is as before: a trench with any one point in the Mistlands is judged by its rule, over all
    /// its length, so one 7.9 m deep whose only Mistlands point is its first is allowed; the same trench with none is not. A long
    /// one is refused either way.</summary>
    [Theory]
    [InlineData(19f, 20f, true)]
    [InlineData(19f, 19f, false)]
    [InlineData(20f, 20f, false)]
    public void AtABorderOnePointInTheMistlandsIsEnough(float length, float mistlandsTo, bool allowed)
    {
        Heightmap.Biome Border(Vector2 p) => p.y <= mistlandsTo ? Heightmap.Biome.Mistlands : Heightmap.Biome.Plains;
        foreach (RoadRidges.Viaducts? viaducts in new[] { Own, None, null })
            Assert.Equal(allowed, Find(4f, Stretch(length, 7.9f), Border, viaducts).Count == 0);
    }

    /// <summary>
    /// The trench rule and the earthwork cap never disagree: the trench depth is the cap (RoadNetworkGenerator.DefaultEarthworkCap),
    /// and both allow a cut exactly that deep. A road cut into level Mistlands ground for 15 m (naturalground: the trench is its
    /// own cut): just under the cap and at it, both allow it; just over, both refuse it, and the list says the earthwork cap,
    /// which it asks first.
    /// </summary>
    [Theory]
    [InlineData(7.99f, false)]
    [InlineData(8f, false)]
    [InlineData(8.01f, true)]
    public void TheTrenchDepthAndTheEarthworkCapAgree(float cut, bool refused)
    {
        Assert.Equal(RoadNetworkGenerator.DefaultEarthworkCap, RoadRules.Mistlands.Ridge!.Of(RoadRidges.Kind.Trench).Depth(TestRecord.Current));
        foreach (float width in new[] { 2f, 4f })
        {
            List<Vector2> points = Enumerable.Range(0, 15).Select(i => new Vector2(0f, i)).ToList();
            var plan = new RoadSpatialGrid.PlannedPath(points, points.Select(_ => 48f - cut).ToList(), new List<RoadPointDebugInfo>(), width, 14f, false);
            var world = new Level();
            _scope.WithWorld(world);
            Func<Vector2, float> ground = RoadNetworkGenerator.GroundBeforeRoads(world);
            Assert.Equal(48f, ground(new Vector2(0f, 7f)));
            Assert.Equal(refused, RoadRidges.Find(new[] { plan }, ground, _ => Heightmap.Biome.Mistlands, None, TestRecord.Current).Count > 0);
            Assert.Equal(refused, RoadNetworkGenerator.EarthworkAcross(plan, ground, RoadRules.Ambient.EarthworkLimit).Past > 0);
            string? said = RoadNetworkGenerator.ShapeRefusal(new List<RoadSpatialGrid.PlannedPath> { plan }, Array.Empty<RoadSpatialGrid.PlannedPath>(),
                new List<RoadCrossing>(), null, Array.Empty<RoadRidges.AtEnd>(), TestRecord.Current)?.Said;
            Assert.Equal(refused ? RoadNetworkGenerator.EarthworkRefusal(TestRecord.Current) : null, said);
        }
    }

    /// <summary>Level Mistlands ground at 48 m.</summary>
    private sealed class Level : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => 48f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 93;
    }
}
