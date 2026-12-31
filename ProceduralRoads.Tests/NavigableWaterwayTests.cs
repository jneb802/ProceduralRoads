using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// Two-sided waterway connectivity heuristic (<see cref="BridgeLayout.IsNavigableWaterway"/>):
/// keeps a ship's navigation gap over genuine straits, ocean-connected rivers (even without <c>m_rivers</c>),
/// navigable sea fjords and major inland lakes, while building continuous bridges end-to-end over isolated
/// inland ponds and tiny dead-end coves.
/// </summary>
public sealed class NavigableWaterwayTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly ITestOutputHelper _output;

    public NavigableWaterwayTests(ITestOutputHelper output)
    {
        _output = output;
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
    }

    public void Dispose()
    {
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        _scope.Dispose();
    }

    private sealed class FuncWorld : WorldGenerator
    {
        private readonly Func<float, float, float> _height;
        private readonly Func<float, float, Heightmap.Biome> _biome;
        private readonly Func<float, float, (float weight, float width)>? _river;

        public FuncWorld(
            Func<float, float, float> height,
            Func<float, float, Heightmap.Biome>? biome = null,
            Func<float, float, (float weight, float width)>? river = null)
        {
            _height = height;
            _biome = biome ?? ((_, _) => Heightmap.Biome.Meadows);
            _river = river;
        }

        public override float GetHeight(float wx, float wy) => _height(wx, wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => _biome(wx, wy);
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            if (_river == null) { weight = 0f; width = 0f; return; }
            (weight, width) = _river(wx, wy);
        }
        public override int GetSeed() => 83;
    }

    private static RoadCrossing Bridge(float fromX, float fromZ, float toX, float toZ, float bed = 24.8f)
    {
        var from = new Vector2(fromX, fromZ);
        var to = new Vector2(toX, toZ);
        float width = Vector2.Distance(from, to);
        return RoadCrossing.Between(from, to, bed, (from + to) * 0.5f, Mathf.Max(0f, width - 4f), CrossingKind.Bridge);
    }

    private static float Along(RoadCrossing c, StructurePiece p) => c.Along(new Vector2(p.Position.x, p.Position.z));

    // ---- (a) Narrow ocean-connected river / strait (even without m_rivers) -> SAILABLE ----

    [Fact]
    public void NarrowOceanConnectedChannelWithoutRiverDataKeepsNavigationGap()
    {
        // A 12 m wide channel (|x| <= 6) running north-south with zero m_rivers weight,
        // opening into Ocean biome at |z| >= 140 m on both sides.
        var w = new FuncWorld(
            height: (x, z) => Mathf.Abs(z) >= 140f || Mathf.Abs(x) <= 6f ? 25f : 34f,
            biome: (x, z) => Mathf.Abs(z) >= 140f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows);
        _scope.WithWorld(w);

        RoadCrossing c = Bridge(-20f, 0f, 20f, 0f, bed: 25f);
        var (a, b) = BridgeLayout.ProbeWaterway(c, w, 14f, 26f);
        Assert.True(a.ReachesOpenWater, $"side A failed to reach ocean: max={a.MaxDistance:F1}m, cells={a.NavigableCells}");
        Assert.True(b.ReachesOpenWater, $"side B failed to reach ocean: max={b.MaxDistance:F1}m, cells={b.NavigableCells}");

        BridgeLayout.ShipWay? way = BridgeLayout.NavigationGap(c, w);
        Assert.True(way.HasValue, "narrow ocean-connected strait without m_rivers must keep a navigation gap");
        for (int s = 1; s <= 5; s++)
            Assert.DoesNotContain(BridgeStructures.Solve(c, w, s, TestRecord.Current), p => BridgeLayout.InNavigationGap(way, Along(c, p)));
    }

    [Fact]
    public void NarrowWindingChannelWithoutRiverDataNeverAliasesBetweenGridCells()
    {
        // A 12 m wide sinuous channel snaking 350 m on both sides, with no Ocean biome and no m_rivers.
        // Centreline x(z) = 40 * sin(z / 60).
        var w = new FuncWorld(
            height: (x, z) =>
            {
                float cx = 40f * Mathf.Sin(z / 60f);
                return Mathf.Abs(x - cx) <= 6f ? 26f : 34f;
            });
        _scope.WithWorld(w);

        RoadCrossing c = Bridge(-20f, 0f, 20f, 0f, bed: 26f);
        BridgeLayout.ShipWay? way = BridgeLayout.NavigationGap(c, w);
        Assert.True(way.HasValue, "narrow winding 12 m waterway must not alias away on the 8 m probe grid");
    }

    [Fact]
    public void SeaConnectedNavigableFjordKeepsNavigationGap()
    {
        // Side A (+z): open Ocean from z >= 60 m outward.
        // Side B (-z): a 160 m long, 40 m wide navigable fjord ending at z = -160 m (>= 120 m, >= 12 cells).
        var w = new FuncWorld(
            height: (x, z) =>
            {
                if (z >= 60f) return 22f;
                if (z >= -160f && Mathf.Abs(x) <= 20f) return 25f;
                return 34f;
            },
            biome: (x, z) => z >= 60f ? Heightmap.Biome.Ocean : Heightmap.Biome.BlackForest);
        _scope.WithWorld(w);

        RoadCrossing c = Bridge(-25f, 0f, 25f, 0f, bed: 25f);
        var (a, b) = BridgeLayout.ProbeWaterway(c, w, 5f, 45f);
        Assert.True(a.ReachesOpenWater);
        Assert.False(b.ReachesOpenWater);
        Assert.True(b.MaxDistance >= BridgeLayout.WaterwaySideMinReach, $"fjord reach {b.MaxDistance:F1}m");
        Assert.True(b.NavigableCells >= BridgeLayout.WaterwaySideMinCells, $"fjord cells {b.NavigableCells}");
        Assert.NotNull(BridgeLayout.NavigationGap(c, w));
    }

    // ---- (b) Isolated small inland pond -> NOT sailable (continuous bridge) ----

    [Fact]
    public void IsolatedInlandPondBuildsContinuousBridgeInEveryKit()
    {
        // Shaped like an 86 m wide, 5.2 m deep landlocked inland pond (100 m long north-south: 50 m each side).
        var w = new FuncWorld(
            height: (x, z) =>
            {
                float rx = x / 41f, rz = z / 50f;
                return rx * rx + rz * rz <= 1f ? 24.8f : 33f;
            },
            biome: (_, _) => Heightmap.Biome.BlackForest);
        _scope.WithWorld(w);

        RoadCrossing c = Bridge(-43f, 0f, 43f, 0f, bed: 24.8f);
        Assert.Equal(86f, c.Width, 3);
        Assert.Null(BridgeLayout.NavigationGap(c, w));
        Assert.Null(BridgeLayout.StoneShipWay(c, w));
        Assert.Null(DvergrWoodBridge.NavigationBays(c, w));

        // Continuous deck spans across the middle of the crossing in every kit.
        foreach (BridgeStructures.Kit kit in new[] { BridgeStructures.Kit.WoodRail, BridgeStructures.Kit.WoodBraced, BridgeStructures.Kit.Stone })
        {
            c.Kit = kit;
            var whole = BridgeStructures.Solve(c, w, 1, weathered: false, TestRecord.Current);
            Assert.Contains(whole, p => p.Kind == StructurePieceKind.Deck && Mathf.Abs(Along(c, p) - c.Width * 0.5f) <= 2f);
        }

        // Mistlands kits (DvergrWood and DvergrViaduct) also keep a continuous deck.
        var mw = new FuncWorld(
            height: (x, z) =>
            {
                float rx = x / 41f, rz = z / 50f;
                return rx * rx + rz * rz <= 1f ? 24.8f : 40f;
            },
            biome: (_, _) => Heightmap.Biome.Mistlands);
        _scope.WithWorld(mw);
        Assert.Null(DvergrWoodBridge.NavigationBays(c, mw));
        Assert.Null(DvergrViaduct.ShipWayUnder(c, mw));
        Assert.False(DvergrViaduct.HasNavigationBay(c, mw));
    }

    [Fact]
    public void DeepIsolatedCraterPondTouchingOceanBiomeAtCenterIsNotSailable()
    {
        // Even if Valheim's baseHeight dips below oceanLevel inside a small 100 m diameter crater pond,
        // neither side reaches WaterwaySideMinReach (120 m), so it must NOT be mistaken for open sea.
        var w = new FuncWorld(
            height: (x, z) => x * x + z * z <= 50f * 50f ? 20f : 35f,
            biome: (x, z) => x * x + z * z <= 35f * 35f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows);
        _scope.WithWorld(w);

        RoadCrossing c = Bridge(-52f, 0f, 52f, 0f, bed: 20f);
        Assert.Null(BridgeLayout.NavigationGap(c, w));
    }

    [Fact]
    public void MediumEnclosedInlandLakeUnderThresholdIsNotSailable()
    {
        // Enclosed 180 m reach on both sides (< 250 m lake threshold, no ocean connection).
        var w = new FuncWorld(
            height: (x, z) => Mathf.Abs(x) <= 40f && Mathf.Abs(z) <= 180f ? 24f : 34f);
        _scope.WithWorld(w);

        RoadCrossing c = Bridge(-44f, 0f, 44f, 0f, bed: 24f);
        var (a, b) = BridgeLayout.ProbeWaterway(c, w, 4f, 84f);
        Assert.False(a.ReachesOpenWater);
        Assert.False(b.ReachesOpenWater);
        Assert.True(a.MaxDistance < BridgeLayout.WaterwayLakeReach);
        Assert.True(b.MaxDistance < BridgeLayout.WaterwayLakeReach);
        Assert.Null(BridgeLayout.NavigationGap(c, w));
    }

    // ---- (c) Bay with open ocean on one side and tiny 30 m dead-end cove on the other -> NOT sailable ----

    [Fact]
    public void OceanBayWithTinyDeadEndCoveBuildsContinuousBridge()
    {
        // Side A (+z): open Ocean forever.
        // Side B (-z): tiny 30 m dead-end cove enclosed by land.
        var w = new FuncWorld(
            height: (x, z) =>
            {
                if (z >= 0f) return 22f;
                if (z >= -30f && Mathf.Abs(x) <= 25f) return 25f;
                return 34f;
            },
            biome: (x, z) => z >= 40f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows);
        _scope.WithWorld(w);

        RoadCrossing c = Bridge(-30f, 0f, 30f, 0f, bed: 25f);
        var (a, b) = BridgeLayout.ProbeWaterway(c, w, 5f, 55f);
        Assert.True(a.ReachesOpenWater);
        Assert.False(b.ReachesOpenWater);
        Assert.True(b.MaxDistance <= 40f, $"dead-end cove reach should stay small ({b.MaxDistance:F1}m)");
        Assert.Null(BridgeLayout.NavigationGap(c, w));
    }

    [Fact]
    public void WideBridgeAcrossShallowDeadEndCoveIsNotFooledByBridgeSpan()
    {
        // A 200 m wide bridge across the mouth of a 200 m wide bay that is only 30 m deep behind the bridge!
        // Measuring distance to the crossing segment [FromBank, ToBank] keeps cove reach <= 32 m (NOT 105 m from midpoint).
        var w = new FuncWorld(
            height: (x, z) =>
            {
                if (z >= 0f) return 20f;
                if (z >= -30f && Mathf.Abs(x) <= 98f) return 24f;
                return 34f;
            },
            biome: (x, z) => z >= 30f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows);
        _scope.WithWorld(w);

        RoadCrossing c = Bridge(-100f, 0f, 100f, 0f, bed: 24f);
        var (a, b) = BridgeLayout.ProbeWaterway(c, w, 2f, 198f);
        Assert.True(a.ReachesOpenWater);
        Assert.False(b.ReachesOpenWater);
        Assert.True(b.MaxDistance <= 36f, $"wide bay cove reach should stay ~30 m, got {b.MaxDistance:F1}m");
        Assert.Null(BridgeLayout.NavigationGap(c, w));
    }

    [Fact]
    public void RiverEndingInTinyDeadEndPoolRightBehindBridgeIsNotSailable()
    {
        // Even with m_rivers weight at the crossing, if one side ends immediately in a 30 m dead-end pool,
        // a boat cannot sail through to anywhere behind the bridge.
        var w = new FuncWorld(
            height: (x, z) =>
            {
                if (z >= 0f && Mathf.Abs(x) <= 20f) return 25f;
                if (z >= -30f && Mathf.Abs(x) <= 20f) return 25f;
                return 34f;
            },
            river: (x, z) => (Mathf.Max(0f, 1f - Mathf.Abs(x) / 30f), 60f));
        _scope.WithWorld(w);

        RoadCrossing c = Bridge(-24f, 0f, 24f, 0f, bed: 25f);
        Assert.Null(BridgeLayout.NavigationGap(c, w));
    }

    // ---- (d) Giant inland lake / sound (>= 250 m on both sides) -> SAILABLE ----

    [Fact]
    public void GiantInlandLakeExtendingPastLakeReachOnBothSidesIsSailable()
    {
        // Enclosed inland sound extending 270 m on both sides: under WaterwayOpenReach (300 m) and no Ocean biome,
        // so Case 1 does not trigger, while Case 2 (>= 250 m on both sides) keeps the ship gap.
        var w = new FuncWorld(
            height: (x, z) => Mathf.Abs(x) <= 60f && Mathf.Abs(z) <= 270f ? 24f : 34f);
        _scope.WithWorld(w);

        RoadCrossing c = Bridge(-64f, 0f, 64f, 0f, bed: 24f);
        var (a, b) = BridgeLayout.ProbeWaterway(c, w, 4f, 124f);
        Assert.False(a.ReachesOpenWater);
        Assert.False(b.ReachesOpenWater);
        Assert.True(a.MaxDistance >= BridgeLayout.WaterwayLakeReach, $"side A {a.MaxDistance:F1}m");
        Assert.True(b.MaxDistance >= BridgeLayout.WaterwayLakeReach, $"side B {b.MaxDistance:F1}m");
        Assert.NotNull(BridgeLayout.NavigationGap(c, w));
    }

    // ---- Caching & ground invalidation ----

    [Fact]
    public void WaterwayMemoSharesVerdictAcrossKitsAndClearsWhenGroundChanges()
    {
        bool open = false;
        int samples = 0;
        var w = new FuncWorld(
            height: (x, z) =>
            {
                samples++;
                if (Mathf.Abs(x) <= 20f && (open || Mathf.Abs(z) <= 45f)) return 25f;
                return 34f;
            });
        _scope.WithWorld(w);

        RoadCrossing c = Bridge(-24f, 0f, 24f, 0f, bed: 25f);
        BridgeLayout.ForgetThreadChannels();
        Assert.Null(BridgeLayout.NavigationGap(c, w));
        int afterFirst = samples;
        // Asking Stone and DvergrWood at different deck depths reuses the waterway memo.
        Assert.Null(BridgeLayout.StoneShipWay(c, w));
        Assert.Null(DvergrWoodBridge.NavigationBays(c, w));
        int afterOtherKits = samples;
        // Only the 1 m crossing line (~50 samples each) runs per distinct deck/shipWay; the 2D probe is NOT repeated.
        Assert.True(afterOtherKits - afterFirst < 140, $"expected memo hit across kits, extra samples={afterOtherKits - afterFirst}");

        // When the ground changes, both memos invalidate and the now-open channel gets a gap.
        open = true;
        RoadStairRuns.ForgetGround();
        Assert.NotNull(BridgeLayout.NavigationGap(c, w));
    }

    // ---- (e) Survey of shaped crossings, and the per-side cell cap ----

    [Fact]
    public void ShapedCrossingSurveyKeepsGapsWhereShipsPassAndStaysWithinTheCellCap()
    {
        // 48 hand-shaped basins (ponds, coves, straits, lakes) set in rolling dry ground: multi-octave Perlin held at
        // 32 m or higher, so all the water is the basin's own and the noise only varies the banks' height.
        float BaseHeight(float x, float z)
        {
            float n1 = RoadEarthworkNoise.Perlin01((x + 4100f) * 0.0012f, (z + 2300f) * 0.0012f);
            float n2 = RoadEarthworkNoise.Perlin01((x + 900f) * 0.0035f, (z - 1700f) * 0.0035f);
            float n3 = RoadEarthworkNoise.Perlin01((x - 500f) * 0.009f, (z + 600f) * 0.009f);
            return 22f + n1 * 18f + (n2 - 0.5f) * 10f + (n3 - 0.5f) * 3f;
        }

        // Add representative crossings on top of the Perlin landscape:
        // 1) 12 isolated inland ponds (varied radii 30..90 m)
        // 2) 12 dead-end coastal coves (ocean on +z, 25..75 m cove on -z)
        // 3) 12 narrow straits / sea channels (12..30 m wide, open sea on both sides)
        // 4) 12 major inland lakes (>= 280 m both sides)
        var cases = new List<(string kind, RoadCrossing crossing, WorldGenerator world, bool expectGap)>();
        for (int i = 0; i < 12; i++)
        {
            float ox = i * 600f, oz = 0f;
            float rx = 25f + i * 3f, rz = 30f + i * 5f; // 30..85 m pond half-length
            var pondWorld = new FuncWorld(
                height: (x, z) =>
                {
                    float dx = (x - ox) / rx, dz = (z - oz) / rz;
                    float bowl = dx * dx + dz * dz;
                    return bowl <= 1f ? 24.5f + bowl * 2f : Mathf.Max(32f, BaseHeight(x, z));
                });
            cases.Add(("inland-pond", Bridge(ox - rx - 3f, oz, ox + rx + 3f, oz, 24.5f), pondWorld, false));

            float coveDepth = 24f + i * 4f; // 24..68 m cove
            float coveHalfW = 18f + i * 3f;
            var coveWorld = new FuncWorld(
                height: (x, z) =>
                {
                    float lx = x - ox, lz = z - oz;
                    if (lz >= 0f) return 22f;
                    if (lz >= -coveDepth && Mathf.Abs(lx) <= coveHalfW) return 25f;
                    return Mathf.Max(32f, BaseHeight(x, z));
                },
                biome: (x, z) => z - oz >= 30f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows);
            cases.Add(("dead-end-cove", Bridge(ox - coveHalfW - 3f, oz, ox + coveHalfW + 3f, oz, 25f), coveWorld, false));

            float halfCh = 6f + i * 1.5f; // 12..45 m wide strait
            var straitWorld = new FuncWorld(
                height: (x, z) =>
                {
                    float lx = x - ox, lz = z - oz;
                    if (Mathf.Abs(lz) >= 150f || Mathf.Abs(lx) <= halfCh) return 24f;
                    return Mathf.Max(32f, BaseHeight(x, z));
                },
                biome: (x, z) => Mathf.Abs(z - oz) >= 150f ? Heightmap.Biome.Ocean : Heightmap.Biome.BlackForest);
            cases.Add(("strait", Bridge(ox - halfCh - 4f, oz, ox + halfCh + 4f, oz, 24f), straitWorld, true));

            float lakeHalfL = 270f + i * 15f;
            var lakeWorld = new FuncWorld(
                height: (x, z) =>
                {
                    float lx = x - ox, lz = z - oz;
                    if (Mathf.Abs(lx) <= 45f && Mathf.Abs(lz) <= lakeHalfL) return 24f;
                    return Mathf.Max(32f, BaseHeight(x, z));
                });
            cases.Add(("major-lake", Bridge(ox - 48f, oz, ox + 48f, oz, 24f), lakeWorld, true));
        }

        int totalSamples = 0;
        foreach (var (kind, crossing, world, expectGap) in cases)
        {
            _scope.WithWorld(world);
            BridgeLayout.ForgetThreadChannels();
            bool hasGap = BridgeLayout.NavigationGap(crossing, world).HasValue;
            Assert.True(expectGap == hasGap, $"{kind} at x={crossing.FromBank.x:F0}: expected gap={expectGap}, got {hasGap}");
            float runStart = 4f, runEnd = crossing.Width - 4f;
            var (sa, sb) = BridgeLayout.ProbeWaterway(crossing, world, runStart, runEnd);
            // Seeds along the crossing, one per cell of the run, each counted once.
            int seeds = (int)((runEnd - runStart) / BridgeLayout.WaterwayCellSize) + 3;
            foreach (var side in new[] { sa, sb })
            {
                Assert.True(side.NavigableCells <= BridgeLayout.WaterwayMaxCellsPerSide,
                    $"{kind}: {side.NavigableCells} water cells taken past the cap of {BridgeLayout.WaterwayMaxCellsPerSide}");
                Assert.True(side.Samples <= seeds + 8 * side.NavigableCells,
                    $"{kind}: {side.Samples} ground reads for {side.NavigableCells} water cells and {seeds} seeds");
            }
            totalSamples += sa.Samples + sb.Samples;
        }

        _output.WriteLine($"Waterway survey: {cases.Count} crossings (12 ponds, 12 coves, 12 straits, 12 major lakes), avg {(double)totalSamples / cases.Count:F1} ground reads/crossing");
    }
}
