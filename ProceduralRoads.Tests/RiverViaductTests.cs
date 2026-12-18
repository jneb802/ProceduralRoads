using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// River viaducts (at the default share): the valley viaduct's line
/// (DvergrViaduct.ValleyCrossing, RoadPathfinder.ViaductOverTerrain) may cross a river or water where its deck clears
/// DvergrViaduct.MinClearance over the water and its piers keep within the viaduct's rules; such a river viaduct is priced in
/// the bridge price family (DvergrViaduct.Price with the search's bridge price, RoadPathfinder.BridgePrice, at RoadRules.RiverViaductPriceShare), and the river crossing detector leaves
/// its segment to it. Under 6 m over the water it stays a bridge.
/// </summary>
public sealed class RiverViaductTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    /// <summary>A Mistlands valley (DvergrViaductTests.MistValley's shape: rims at <see cref="Top"/>, faces of <see cref="Face"/> (a gorge), a floor
    /// <see cref="FloorHalf"/> each side of x = 0) whose floor at <see cref="Bed"/> lies under the water (sea level 30), a river
    /// wherever the ground is under 31 m. Sea past |x| = 200 and |z| = <see cref="Strip"/>: a search floods the near rim before it
    /// buys a crossing and asks the structure ends' gates of every jump it reaches, so the land runs no further along the valley
    /// than the tests need (60 m: about 2-3 s a generated crossing, not 7).</summary>
    private sealed class RiverValley : WorldGenerator
    {
        public float Top = 50f, Bed = 26f, FloorHalf = 14f, Face = 10f;
        public bool River = true;
        public float Strip = 60f;
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 200f || Mathf.Abs(wy) > Strip) return 0f;
            return Top - Mathf.Clamp(Top - Bed - (Mathf.Abs(wx) - FloorHalf) * Face, 0f, Top - Bed);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            Heightmap.Biome.Mistlands;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = River && GetHeight(wx, wy) < 31f ? 1f : 0f;
            width = 2f * FloorHalf;
        }
        public override int GetSeed() => 76;
    }

    public RiverViaductTests()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        SetPathfinder(null);
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        _scope.Dispose();
    }

    private static void SetPathfinder(RoadPathfinder? pathfinder) =>
        typeof(RoadNetworkGenerator).GetField("m_pathfinder", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, pathfinder);

    private static RoadPathfinder Finder(WorldGenerator world) =>
        new(world, RoadRules.Plain) { Stairs = true, Viaducts = true, TerrainVarianceThreshold = 1000f, Meander = 0f };

    /// <summary>The valley's line at the rims, x = +-<paramref name="half"/>.</summary>
    private static RoadCrossing? Line(WorldGenerator world, float half, out string why) =>
        DvergrViaduct.ValleyCrossing(new Vector2(-half, 0f), new Vector2(half, 0f), world, out why, TestRecord.Current);

    /// <summary>Half the line of the unit tests, well out on the rims: long enough for piers on the bed.</summary>
    private const float Rim = 30f;

    /// <summary>A river 48 m wide: at the default share (a river viaduct pays a bridge's whole price for its span,
    /// RoadRules.DefaultRiverViaductPriceShare) the viaduct wins only where its line saves the road more than its longer span
    /// costs; over the 28 m river of the other cases the search takes no viaduct jump (the river is crossed otherwise), over this one
    /// it takes the viaduct.</summary>
    private const float WideFloorHalf = 24f;

    [Fact]
    public void ARiverCrossingWithTheDeckSixMetresOrMoreOverTheWaterIsOfferedAsAViaduct()
    {
        var world = new RiverValley();
        _scope.WithWorld(world);
        RoadCrossing? c = Line(world, Rim, out string why);
        Assert.True(c != null, why);
        Assert.True(c!.ValleyJump);
        Assert.True(DvergrViaduct.Clearance(c, world, TestRecord.Current) >= DvergrViaduct.MinClearance, $"{DvergrViaduct.Clearance(c, world, TestRecord.Current):F1} m");
        Assert.True(c.RiverbedHeight < c.WaterLevel);
        Assert.True(DvergrViaduct.Applies(c, world, TestRecord.Current));
        float tallest = DvergrViaduct.TallestPier(c, world, TestRecord.Current);
        Assert.InRange(tallest, DvergrViaduct.MinViaductPier, DvergrViaduct.PierCeiling);
        Assert.Contains("over the water", DvergrViaduct.Describe(c, world, TestRecord.Current));
    }

    [Fact]
    public void UnderSixMetresOverTheWaterItIsNoViaduct()
    {
        // Rims at 35 over a bed at 20: piers 15 m tall from the bed, the deck 5 m over the water.
        var world = new RiverValley { Top = 35f, Bed = 20f };
        _scope.WithWorld(world);
        const float half = Rim;
        Assert.Null(Line(world, half, out string why));
        Assert.Contains("under 6 m", why);
        RoadPathfinder finder = Finder(world);
        finder.FindPath(new Vector2(-100f, 0f), new Vector2(100f, 0f));
        Assert.Empty(finder.LastViaductJumps);
    }

    [Fact]
    public void ARiverViaductIsPricedAsABridgeOfItsSpan()
    {
        Assert.Equal(RoadRules.DefaultRiverViaductPriceShare, RoadRules.RiverViaductPriceShare);
        var world = new RiverValley { FloorHalf = WideFloorHalf };
        _scope.WithWorld(world);
        RoadPathfinder finder = Finder(world);
        Assert.NotNull(finder.FindPath(new Vector2(-100f, 0f), new Vector2(100f, 0f)));
        var (from, to) = Assert.Single(finder.LastViaductJumps);
        float span = Vector2.Distance(from, to);
        float bridge = RoadRules.RiverViaductPriceShare * (RoadConstants.DefaultBridgeCostFixed + RoadConstants.DefaultBridgeCostPerMeter * span);
        Assert.True(finder.LastPathCost >= bridge, $"path {finder.LastPathCost:F0} under the river viaduct's {bridge:F0}");
        // Priced as a dry valley it would cost less than a tenth of that (at most 1.67 x (250 + 4 per metre), its end stairs apart).
        Assert.True(bridge > 10f * 1.67f * (RoadConstants.DefaultViaductCostFixed + RoadConstants.DefaultViaductCostPerMeter * span));
    }

    [Fact]
    public void AGeneratedRoadLaysTheRiverViaductAndNoRiverBridge()
    {
        var world = new RiverValley { FloorHalf = WideFloorHalf };
        _scope.WithWorld(world);
        SetPathfinder(Finder(world));
        Assert.True(RoadNetworkGenerator.GenerateRoad(new Vector3(-100f, 0f, 0f), 0f, new Vector3(100f, 0f, 0f), 0f, 4f, TestRecord.Current, "river"), RoadSpatialGrid.LastRefusal);
        RoadCrossing viaduct = Assert.Single(RoadNetworkGenerator.GetRoadCrossings());
        Assert.True(viaduct.ValleyJump);
        Assert.True(BridgeStructures.IsViaduct(viaduct, world, TestRecord.Current));
        Assert.True(viaduct.RiverbedHeight < viaduct.WaterLevel);
        Assert.True(DvergrViaduct.Clearance(viaduct, world, TestRecord.Current) >= DvergrViaduct.MinClearance);
    }

    /// <summary>The river crossing detector owns whether there is water under a valley viaduct's
    /// line (RoadCrossingDetector.LineOverWater). The search's verdict (DvergrViaduct.ValleyCrossing, GradeDeck.OverRiver, which
    /// prices the jump) is the build's detector's on the same line (RoadCrossingDetector.Detect makes a crossing of it), and the
    /// build's crossings of a path through the bought jump (RoadNetworkGenerator.DetectCrossings) are the viaduct alone: a river
    /// under it, a standing pool under it (the detector's standing-water run left to the viaduct as its river is), and a dry floor
    /// under the water's landing floor but over the water (no water: a dry valley's price).</summary>
    [Theory]
    [InlineData("river", true, 26f)]
    [InlineData("pool", false, 26f)]
    [InlineData("dry floor", false, 30.6f)]
    public void TheSearchReadsWaterUnderAViaductAsTheBuildsDetectorDoes(string what, bool river, float bed)
    {
        var world = new RiverValley { River = river, Bed = bed };
        _scope.WithWorld(world);
        Vector2 a = new(-Rim, 0f), b = new(Rim, 0f);
        RoadCrossing? line = DvergrViaduct.ValleyCrossing(a, b, world, out string why, out DvergrViaduct.GradeDeck? grade, TestRecord.Current);
        Assert.True(line != null, $"{what}: {why}");
        bool detector = RoadCrossingDetector.Detect(new List<Vector2> { a, b }, world, RoadRules.Plain, bridges: true).Count > 0;
        Assert.True(detector == grade!.OverRiver, $"{what}: the search reads over water {grade.OverRiver}, the build's detector {detector}");

        RoadPathfinder finder = Finder(world);
        finder.LastViaductJumps.Add((a, b));
        var path = new List<Vector2> { new(-100f, 0f), a, b, new(100f, 0f) };
        List<RoadCrossing> built = RoadNetworkGenerator.DetectCrossings(finder, path, TestRecord.Current);
        Assert.True(built.Count == 1 && built[0].ValleyJump,
            $"{what}: the build makes {string.Join(" | ", built.Select(c => $"{c} [{c.FromIndex}..{c.ToIndex}]"))}");
    }

}
