using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Natural paint: the ground under a laid walking piece (RoadTerrainModifier.PaintUnderWalks,
/// StructurePlans.LaidWalksNear) takes the game's own clear-vegetation paint (Heightmap.m_paintMaskClearVegetation: every channel
/// lerped to nothing, the vegetation mask too) in every biome, whatever the game's clutter grows at a vegetation mask
/// of nothing: there is no fallback to the road's paved paint. A texel the road paints keeps the road's paint, its vegetation
/// mask cleared under a walk.
/// The same rule paints under any walk: a staircase's steps and floors, at any width, a deck flight's,
/// a bridge's deck and end steps (StairGrassPaintTests, BridgeEndPaintTests: the walks are the same list).
/// </summary>
public sealed class NaturalPaintTests : IDisposable
{
    private const int Width = 64;
    /// <summary>The ground's own paint before the write: a little dirt, and the biome's vegetation mask.</summary>
    private static readonly Color Base = new Color(0.25f, 0f, 0f, 0.8f);
    private readonly ValheimWorldScope _scope = new();

    public NaturalPaintTests()
    {
        RoadNetworkGenerator.Reset();
        StairStructures.Reset();
        StructurePlans.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        StairStructures.Reset();
        StructurePlans.Reset();
        RoadSpatialGrid.Clear();
        StructureGround.Rebuild();
        _scope.Dispose();
    }

    private static float Ground(float x, float z) => 0.5f * z;

    private sealed class SlopeWorld : SyntheticWorld
    {
        public override float GetHeight(float x, float z) => Ground(x, z);
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
    }

    private static int Index(int x, int z) => (z + Width / 2) * (Width + 1) + (x + Width / 2);

    private static bool Inside(StairSupport.Walk walk, Vector2 p)
    {
        Vector2 off = p - walk.Back;
        float on = Vector2.Dot(off, walk.Dir), side = Vector2.Dot(off, walk.Right);
        return on >= 0f && on <= walk.Depth && Mathf.Abs(side) <= walk.Across / 2f;
    }

    /// <summary>A clutter of the given vegetation range in <paramref name="biome"/>.</summary>
    private static ClutterSystem.Clutter Clutter(string name, Heightmap.Biome biome, float min, float max) =>
        new ClutterSystem.Clutter { m_name = name, m_biome = biome, m_minVegetation = min, m_maxVegetation = max };

    private static ClutterSystem Clutters(params ClutterSystem.Clutter[] clutters)
    {
        var system = new ClutterSystem();
        system.m_clutter.AddRange(clutters);
        return system;
    }

    /// <summary>The meadows' clutter, all grown only where the vegetation mask holds some (min over 0), and another biome's
    /// grown on bare ground, which the meadows do not read.</summary>
    private static ClutterSystem MeadowsAllOverNothing() => Clutters(
        Clutter("grass", Heightmap.Biome.Meadows, 0.3f, 1f),
        Clutter("flowers", Heightmap.Biome.Meadows | Heightmap.Biome.BlackForest, 0.5f, 1f),
        Clutter("moss", Heightmap.Biome.Mistlands, 0f, 1f));

    /// <summary>A 2 m flight up the slope in zone (0, 0), stored as laid.</summary>
    private StairPlan LayFlight()
    {
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 40), Ground);
        Assert.True(plan.Reached, plan.Reason);
        StairStructures.Add(StairRun.FromPlan(new Vector2(0, 0), new Vector2(0, 40), StairWidth.TwoStairsMetres, plan));
        return plan;
    }

    /// <summary>A 4 m road across the flight along x at <paramref name="z"/>, on the ground.</summary>
    private static List<RoadSpatialGrid.RoadPoint> RoadAcross(float z)
    {
        var points = new List<RoadSpatialGrid.RoadPoint>();
        for (float x = -30f; x <= 30f; x += 1f) points.Add(new RoadSpatialGrid.RoadPoint(new Vector2(x, z), 4f, Ground(x, z)));
        return points;
    }

    /// <summary>Writes zone (0, 0) on a fresh heightmap whose every texel holds <see cref="Base"/>, with
    /// <paramref name="cuts"/> (painting nothing) and <paramref name="road"/> as its road points.</summary>
    private TerrainComp Write(IEnumerable<Vector3> cuts, List<RoadSpatialGrid.RoadPoint> road)
    {
        var zone = new Vector2s(0, 0);
        Heightmap hm = _scope.RegisterHeightmap(zone, Width);
        TerrainComp tc = hm.m_terrainComp!;
        for (int i = 0; i < tc.m_paintMask.Length; i++) tc.m_paintMask[i] = Base;
        var points = cuts.Select(c => RoadSpatialGrid.CutPoint(c, StairLayout.CutWidth)).ToList();
        points.Add(RoadSpatialGrid.CutPoint(new Vector3(-20f, -100f, -20f), StairLayout.CutWidth));
        points.AddRange(road);
        RoadTerrainModifier.ApplyRoadTerrainModsWithContext(zone, points, hm, tc);
        return tc;
    }

    /// <summary>The texels clear of the border whose grass cell's middle stands inside one of the zone's laid walks, over
    /// ground within PaintBelow of its underside (those under a piece held off the ground, or too close to that limit to call,
    /// left out), and every other texel clear of the border.</summary>
    private static (List<int> under, List<int> outside) Texels(TerrainComp tc, List<StairSupport.Walk> walks)
    {
        var under = new List<int>();
        var outside = new List<int>();
        for (int z = -Width / 2 + 1; z < Width / 2; z++)
            for (int x = -Width / 2 + 1; x < Width / 2; x++)
            {
                int i = Index(x, z);
                var middle = new Vector2(x + 0.5f, z + 0.5f);
                List<StairSupport.Walk> over = walks.Where(w => Inside(w, middle)).ToList();
                if (over.Count == 0) { outside.Add(i); continue; }
                float ground = BiomeBlendedHeight.GetBlendedHeight(x, z, WorldGenerator.instance)
                    + (tc.m_modifiedHeight[i] ? tc.m_levelDelta[i] + tc.m_smoothDelta[i] : 0f);
                if (over.Any(w => Mathf.Abs(ground - (w.Underside - RoadTerrainModifier.PaintBelow)) < 0.05f)) continue;
                if (over.Any(w => ground >= w.Underside - RoadTerrainModifier.PaintBelow)) under.Add(i);
            }
        return (under, outside);
    }

    /// <summary>
    /// Every clutter the meadows grow needs some vegetation mask here: under every laid walking piece the ground takes the game's
    /// clear-vegetation paint (the dirt and the vegetation mask lerped to nothing, nothing paved), so the biome's own texture
    /// shows and no clutter grows; every texel outside the pieces is left as it was.
    /// </summary>
    [Fact]
    public void UnderAWalkTheGroundTakesTheClearVegetationPaint()
    {
        using var plain = PlainEarthworks.Apply();
        using var clutter = ClutterSystem.Use(MeadowsAllOverNothing());
        _scope.WithWorld(new SlopeWorld());
        StairPlan plan = LayFlight();

        TerrainComp tc = Write(plan.Cuts, new List<RoadSpatialGrid.RoadPoint>());
        var (under, outside) = Texels(tc, StructurePlans.LaidWalksNear(new Vector2s(0, 0)));
        Assert.True(under.Count > 40, $"only {under.Count} texels under the flight");
        foreach (int i in under)
        {
            Assert.True(tc.m_modifiedPaint[i], $"texel {i} under a piece left unpainted");
            Assert.Equal(Heightmap.m_paintMaskClearVegetation, tc.m_paintMask[i]);
        }
        foreach (int i in outside) Assert.False(tc.m_modifiedPaint[i], $"texel {i} outside every piece painted");
    }

    /// <summary>
    /// A clutter the meadows grow where the vegetation mask holds nothing (its range holds 0, or it has no range, so the mask
    /// is not read), or no clutter list at all: the ground under the pieces still takes the clear-vegetation paint, never the
    /// road's paved paint (no fallback), so where grass shows can be seen.
    /// </summary>
    [Theory]
    [InlineData(0f, 1f, true)]
    [InlineData(0.4f, 0.4f, true)]
    [InlineData(0f, 0f, false)]
    public void WhereAClutterGrowsOnNothingTheGroundStillTakesTheClearVegetationPaint(float min, float max, bool list)
    {
        using var plain = PlainEarthworks.Apply();
        ClutterSystem? system = null;
        if (list)
        {
            system = MeadowsAllOverNothing();
            system.m_clutter.Add(Clutter("stones", Heightmap.Biome.Meadows, min, max));
        }
        using var clutter = ClutterSystem.Use(system);
        _scope.WithWorld(new SlopeWorld());
        StairPlan plan = LayFlight();

        TerrainComp tc = Write(plan.Cuts, new List<RoadSpatialGrid.RoadPoint>());
        var (under, outside) = Texels(tc, StructurePlans.LaidWalksNear(new Vector2s(0, 0)));
        Assert.True(under.Count > 40, $"only {under.Count} texels under the flight");
        foreach (int i in under)
        {
            Assert.True(tc.m_modifiedPaint[i], $"texel {i} under a piece left unpainted");
            Assert.Equal(Heightmap.m_paintMaskClearVegetation, tc.m_paintMask[i]);
        }
        foreach (int i in outside) Assert.False(tc.m_modifiedPaint[i], $"texel {i} outside every piece painted");
    }

    /// <summary>
    /// A road across the flight: every texel the road paints keeps the road's paint, as written with no flight there, and
    /// under a walk only its vegetation mask is cleared; a texel only a walk paints takes the clear-vegetation paint.
    /// </summary>
    [Fact]
    public void ATexelTheRoadPaintsKeepsTheRoadsPaint()
    {
        using var plain = PlainEarthworks.Apply();
        using var clutter = ClutterSystem.Use(MeadowsAllOverNothing());
        _scope.WithWorld(new SlopeWorld());
        StairPlan plan = StairLayout.Build(new Vector2(0, 0), new Vector2(0, 40), Ground);
        Assert.True(plan.Reached, plan.Reason);
        List<RoadSpatialGrid.RoadPoint> road = RoadAcross(12f);
        // The road alone first, then the same write with the flight laid.
        TerrainComp alone = Write(plan.Cuts, road);
        StairStructures.Add(StairRun.FromPlan(new Vector2(0, 0), new Vector2(0, 40), StairWidth.TwoStairsMetres, plan));
        TerrainComp both = Write(plan.Cuts, road);
        var (under, _) = Texels(both, StructurePlans.LaidWalksNear(new Vector2s(0, 0)));

        int shared = 0, walkOnly = 0;
        var underSet = new HashSet<int>(under);
        for (int i = 0; i < both.m_paintMask.Length; i++)
        {
            if (!alone.m_modifiedPaint[i]) continue;
            Color r = alone.m_paintMask[i], c = both.m_paintMask[i];
            Assert.True(both.m_modifiedPaint[i], $"texel {i} the road paints left unpainted");
            Assert.Equal((r.r, r.g, r.b), (c.r, c.g, c.b));
            if (underSet.Contains(i)) { Assert.Equal(0f, c.a); shared++; }
        }
        foreach (int i in under)
            if (!alone.m_modifiedPaint[i]) { Assert.Equal(Heightmap.m_paintMaskClearVegetation, both.m_paintMask[i]); walkOnly++; }
        Assert.True(shared > 4, $"only {shared} texels both the road and a walk paint");
        Assert.True(walkOnly > 20, $"only {walkOnly} texels only a walk paints");
    }
}
