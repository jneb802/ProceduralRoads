using System.Collections.Generic;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// A raised causeway: a 4 m road 4 m above flat ground. A 60 % flat core
/// leaves the outer paint cell on the bank; the paint-below rule keeps paint
/// off it, and a flat core as wide as the road puts the paint on flat ground.
/// Built with snapped paint and plain earthworks, so the cells are the ones
/// the fixed cross-section gives, and with the face rule off
/// (RoadTerrainModifier.PaintFace), which would keep that cell's paint off the
/// bank as well.
/// </summary>
public class CausewayPaintTests
{
    private const int Width = 64;
    private const float Lift = 4f;

    private static TerrainComp Build(float paintBelow, float flatCore)
    {
        using var scope = new ValheimWorldScope();
        using var plain = PlainEarthworks.Apply(r => r with { PaintBelow = paintBelow, FlatCoreRatio = flatCore })
            .And(() => RoadRules.AmbientForTests, RoadRules.Ambient with { PaintFace = 0f });
        scope.WithWorld(new SyntheticWorld { HasRiver = false, HasMountain = false });
        var zone = new Vector2s(0, 0);
        Heightmap hm = scope.RegisterHeightmap(zone, Width);
        TerrainComp tc = hm.m_terrainComp!;
        float natural = BiomeBlendedHeight.GetBlendedHeight(0f, 0f, WorldGenerator.instance);
        var points = new List<RoadSpatialGrid.RoadPoint>();
        for (float x = -40f; x <= 40f; x += 1f)
            points.Add(new RoadSpatialGrid.RoadPoint(new Vector2(x, 0.5f), 4f, natural + Lift));
        RoadTerrainModifier.ApplyRoadTerrainModsWithContext(zone, points, hm, tc);
        return tc;
    }

    private static int Index(int x, int z) => (z + Width / 2) * (Width + 1) + (x + Width / 2);

    [Fact]
    public void WithoutPaintBelowTheOuterPaintCellLiesOnTheBank()
    {
        var tc = Build(0f, RoadConstants.RoadFlatCoreRatio);
        // The road runs along z = 0.5, so a cell is a metre out at z = 2 and 2.5 m at z = 3. Its far corner is only ~55 % levelled:
        // ~1.7 m below the deck.
        Assert.True(tc.m_modifiedPaint[Index(0, 2)]);
        Assert.True(tc.m_levelDelta[Index(0, 3)] < tc.m_levelDelta[Index(0, 2)] - 0.5f);
    }

    [Fact]
    public void PaintBelowKeepsPaintOffTheBank()
    {
        var tc = Build(0.1f, RoadConstants.RoadFlatCoreRatio);
        Assert.False(tc.m_modifiedPaint[Index(0, 2)], "the cell reaching down the bank was painted");
        Assert.True(tc.m_modifiedPaint[Index(0, 0)], "the deck itself lost its paint");
    }

    [Fact]
    public void AFullWidthFlatTopCarriesThePaint()
    {
        var tc = Build(0.3f, 1f);
        // The top is level to 2 m out, so the same cell is on flat deck and keeps its paint.
        Assert.True(Mathf.Abs(tc.m_levelDelta[Index(0, 2)] - tc.m_levelDelta[Index(0, 0)]) < 0.05f);
        Assert.True(tc.m_modifiedPaint[Index(0, 2)]);
    }

    [Fact]
    public void FlatCoreChangesLevellingNotThePaintBands()
    {
        using var overrides = StaticOverride.Keep(() => RoadRules.AmbientForTests);
        RoadRules.AmbientForTests = RoadRules.Ambient with { FlatCoreRatio = 1f };
        Assert.Equal(1f, RoadProfile.LevelBlend(1.9f, 4f));
        Assert.Equal(0f, RoadProfile.PaintStrength(1.7f, 4f));
        Assert.Equal(1f, RoadProfile.PaintStrength(1.2f, 4f));
        RoadRules.AmbientForTests = RoadRules.Ambient with { FlatCoreRatio = RoadConstants.RoadFlatCoreRatio };
        Assert.True(RoadProfile.LevelBlend(1.9f, 4f) < 1f);
        Assert.Equal(1f, RoadProfile.PaintStrength(1.2f, 4f));
    }

    [Fact]
    public void AJoinLowerThanTheRoadKeepsTheRoadsPaint()
    {
        // A main road along z = 0, 1 m up, and a joining road from the north
        // ending on it 3 m lower. The levelling blends the two, so the main
        // road's surface at the join sits below its stored height; that is
        // still the road, and it keeps its paint.
        using var scope = new ValheimWorldScope();
        using var overrides = StaticOverride.Keep(() => RoadRules.AmbientForTests);
        RoadRules.AmbientForTests = RoadRules.Ambient with { PaintBelow = 0.5f };
        scope.WithWorld(new SyntheticWorld { HasRiver = false, HasMountain = false });
        var zone = new Vector2s(0, 0);
        Heightmap hm = scope.RegisterHeightmap(zone, Width);
        TerrainComp tc = hm.m_terrainComp!;
        float natural = BiomeBlendedHeight.GetBlendedHeight(0f, 0f, WorldGenerator.instance);
        var points = new List<RoadSpatialGrid.RoadPoint>();
        for (float x = -40f; x <= 40f; x += 1f)
            points.Add(new RoadSpatialGrid.RoadPoint(new Vector2(x, 0f), 4f, natural + 1f));
        for (float z = 30f; z >= 1f; z -= 1f)
            points.Add(new RoadSpatialGrid.RoadPoint(new Vector2(0f, z), 4f, natural - 2f));
        RoadTerrainModifier.ApplyRoadTerrainModsWithContext(zone, points, hm, tc);
        // The main road's centreline through the join stays painted.
        for (int x = -4; x <= 4; x++)
            Assert.True(tc.m_modifiedPaint[Index(x, 0)], $"main road unpainted at x={x}");
    }

    private sealed class CliffRidgeWorld : WorldGenerator
    {
        // A flat ridge at y = 60 for z >= 0, dropping 15 m vertically at z < 0 (exceeding Valheim's +8 m raise cap).
        public override float GetHeight(float x, float z) => z >= 0f ? 60f : 45f;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
    }

    /// <summary>When a road runs beside or over a steep cliff drop exceeding Valheim's +/-8 m terrain delta clamp
    /// (as at (5772.7, 5635.6) on Mistlands ridges), earthwork caps out below the road's height; road paint holds to
    /// the road's planned height instead of the clamped cliff height so cobblestone does not drape down the cliff face.</summary>
    [Fact]
    public void AClampedCliffBeyondValheimsTerrainCapIsNotPainted()
    {
        using var scope = new ValheimWorldScope();
        using var plain = PlainEarthworks.Apply(r => r with { PaintBelow = 0.5f, FlatCoreRatio = 1f })
            .And(() => RoadRules.AmbientForTests, RoadRules.Ambient with { PaintFace = 0f });
        scope.WithWorld(new CliffRidgeWorld());
        var zone = new Vector2s(0, 0);
        Heightmap hm = scope.RegisterHeightmap(zone, Width);
        TerrainComp tc = hm.m_terrainComp!;
        var points = new List<RoadSpatialGrid.RoadPoint>();
        // Road running along the cliff edge at y = 60, z = -0.6 (so center vertex snaps to z = -1, where natural = 45 -> +8 m clamp -> 53, 7 m below road).
        for (float x = -20f; x <= 20f; x += 1f)
            points.Add(new RoadSpatialGrid.RoadPoint(new Vector2(x, -0.6f), 4f, 60f));
        RoadTerrainModifier.ApplyRoadTerrainModsWithContext(zone, points, hm, tc);

        // The clamped cliff vertices at z = -1 and z = -2 (standing at y = 53, 7 m below road y = 60) must NOT be painted cobblestone.
        Assert.False(tc.m_modifiedPaint[Index(0, -1)], "clamped cliff face at z = -1 was painted cobblestone");
        Assert.False(tc.m_modifiedPaint[Index(0, -2)], "clamped cliff face at z = -2 was painted cobblestone");
        // The ridge top at z = 0 (at y = 60, on road grade) IS painted cobblestone.
        Assert.True(tc.m_modifiedPaint[Index(0, 0)], "ridge top at road grade lost its paint");
    }

    private sealed class SmallRaisedRidgeWorld : WorldGenerator
    {
        // A modest narrow ridge spine along z = 0.5: natural ground at y = 46 at centreline, dropping 3 m to y = 43
        // on both sides (|z - 0.5| >= 3), with road running at y = 48 (2 m fill at centreline, 5 m above flanking valley).
        public override float GetHeight(float x, float z)
        {
            float d = Mathf.Abs(z - 0.5f);
            return d <= 1.5f ? 46f : d >= 3.5f ? 43f : Mathf.Lerp(46f, 43f, (d - 1.5f) / 2f);
        }
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
    }

    /// <summary>As at (1881.2, 48.6, -6219.3): on a modest raised ridge/embankment (with FillSpread on, as in game),
    /// the flat crest widens by RidgeShoulderMax (1 m per side, from 2 m to 3 m half-width) so every painted vertex AND its
    /// immediate cardinal neighbours sit on the flat crest — zero cobblestone drapes down the sloping embankment face.</summary>
    [Fact]
    public void RaisedRidgeWidensFlatShoulderSoPaintNeverSpillsOntoSideSlope()
    {
        using var scope = new ValheimWorldScope();
        using var overrides = StaticOverride.Keep(() => RoadRules.AmbientForTests);
        RoadRules.AmbientForTests = RoadRules.Ambient with { FaceNoise = 0f, FillSpread = 1f, PaintBelow = 0.5f, PaintFace = 1.5f, FlatCoreRatio = 1f };
        var world = new SmallRaisedRidgeWorld();
        scope.WithWorld(world);
        var zone = new Vector2s(0, 0);
        Heightmap hm = scope.RegisterHeightmap(zone, Width);
        TerrainComp tc = hm.m_terrainComp!;
        var points = new List<RoadSpatialGrid.RoadPoint>();
        for (float x = -30f; x <= 30f; x += 1f)
            points.Add(new RoadSpatialGrid.RoadPoint(new Vector2(x, 0.5f), 4f, 48f));
        RoadTerrainModifier.ApplyRoadTerrainModsWithContext(zone, points, hm, tc);

        // Flat crest reaches z = -2..+3 (within 2.5 m of z = 0.5, inside flatCore = 3.0 m): all at full road height 48.0 m.
        for (int z = -2; z <= 3; z++)
            Assert.Equal(48f, hm.LastRenderedHeights![Index(0, z)], 2);
        // Every painted vertex along x = 0 has ALL four cardinal neighbours at road height (zero slope drop on any painted quad).
        int paintedCount = 0;
        for (int z = -6; z <= 6; z++)
        {
            if (!tc.m_modifiedPaint[Index(0, z)]) continue;
            paintedCount++;
            float h = hm.LastRenderedHeights![Index(0, z)];
            Assert.Equal(48f, h, 2);
            Assert.Equal(48f, hm.LastRenderedHeights![Index(0, z - 1)], 2);
            Assert.Equal(48f, hm.LastRenderedHeights![Index(0, z + 1)], 2);
        }
        Assert.True(paintedCount >= 3, $"expected road core painted, got {paintedCount}");
    }

    /// <summary>RidgeShoulderExtra widens raised ridges/embankments (ground lower on both sides of an axis) and returns 0 on
    /// flat ground, cuts/trenches, and pure one-sided sidehills (never fanning a sidehill apron).</summary>
    [Fact]
    public void RidgeShoulderExtraAppliesOnlyToRaisedRidgesNotSidehillsOrCuts()
    {
        using var overrides = StaticOverride.Keep(() => RoadRules.AmbientForTests);
        RoadRules.AmbientForTests = RoadRules.Ambient with { FillSpread = 1f };
        var p = new Vector2(0f, 0f);
        // Flat ground at road height: 0.
        Assert.Equal(0f, RoadEarthworkNoise.RidgeShoulderExtra(p, 48f, (_, _) => 48f));
        // Cut / trench (ground higher on both sides): 0.
        Assert.Equal(0f, RoadEarthworkNoise.RidgeShoulderExtra(p, 48f, (_, _) => 52f));
        // Pure one-sided sidehill (tilted plane through road height): 0.
        Assert.Equal(0f, RoadEarthworkNoise.RidgeShoulderExtra(p, 48f, (x, _) => 48f + 0.5f * x));
        Assert.Equal(0f, RoadEarthworkNoise.RidgeShoulderExtra(p, 48f, (x, z) => 48f + 0.4f * x - 0.3f * z));
        // Flat ground or uniform sidehill on fill (no ridge crest): 0.
        Assert.Equal(0f, RoadEarthworkNoise.RidgeShoulderExtra(p, 48f, (_, _) => 47f));
        Assert.Equal(0f, RoadEarthworkNoise.RidgeShoulderExtra(p, 48f, (x, _) => 47f + 0.34f * x));
        // Raised ridge/embankment (drops 2 m on both sides across Z): full RidgeShoulderMax.
        Assert.Equal(RoadEarthworkNoise.RidgeShoulderMax, RoadEarthworkNoise.RidgeShoulderExtra(p, 48f, (_, z) => 48f - Mathf.Min(2.5f, Mathf.Abs(z))), 3);
        // Climbing road on a narrow ridge (ground climbs along +X at 35%, drops 2 m on both sides across Z): still full widening.
        Assert.Equal(RoadEarthworkNoise.RidgeShoulderMax, RoadEarthworkNoise.RidgeShoulderExtra(p, 48f, (x, z) => 48f + 0.35f * x - Mathf.Min(2.5f, Mathf.Abs(z))), 3);
        // Partial ridge drop (1.0 m below on both sides = halfway between 0.5 and 1.5): half widening.
        Assert.Equal(RoadEarthworkNoise.RidgeShoulderMax * 0.5f, RoadEarthworkNoise.RidgeShoulderExtra(p, 48f, (_, z) => 48f - Mathf.Min(1f, Mathf.Abs(z))), 3);
    }
}
