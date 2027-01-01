using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;
using Xunit.Abstractions;

namespace ProceduralRoads.Tests;

/// <summary>
/// Stone and black marble staircases passing over a lower walking box
/// (own lower flight, another staircase, or a road) with room for an arch above <see cref="BridgeStructures.PassUnderTop"/>
/// span the opening with flanking piers and opposing arches verified by <see cref="SupportGraph"/> (<see cref="DvergrViaduct.HoldMargin"/>).
/// Unbridgeable cases (low clearance, span &gt; <see cref="StairSupport.ArchSpanMaxGap"/>, or SupportGraph instability) fall back
/// cleanly to Option 1 refusal.
/// </summary>
[Collection("RoadStatics")]
public sealed class SpiralArchOverpassTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();
    private readonly ITestOutputHelper _output;

    public SpiralArchOverpassTests(ITestOutputHelper output)
    {
        _output = output;
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        StairStructures.Reset();
    }

    public void Dispose()
    {
        StairLayout.KeptOut = null;
        StairStructures.Reset();
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.Reset();
        _scope.Dispose();
    }

    private sealed class FuncWorld : WorldGenerator
    {
        private readonly Func<float, float, float> _height;
        private readonly Heightmap.Biome _biome;

        public FuncWorld(Func<float, float, float> height, Heightmap.Biome biome = Heightmap.Biome.Mountain)
        {
            _height = height;
            _biome = biome;
        }

        public override float GetHeight(float wx, float wy) => _height(wx, wy);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => _biome;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 1102;
    }

    private static StairRun RunOf(StairKit kit, float width, params StructurePiece[] walking)
    {
        var first = walking[0].Position;
        var last = walking[walking.Length - 1].Position;
        var run = new StairRun
        {
            From = new Vector2(first.x, first.z),
            To = new Vector2(last.x, last.z),
            Width = width,
            Kit = kit,
        };
        foreach (StructurePiece p in walking)
        {
            run.Pieces.Add(p);
            if (StairSupport.WalkOf(p, kit) is StairSupport.Walk w)
            {
                int stretches = w.Stair ? StairLayout.ClearanceStretches : 1;
                float baseH = w.Stair ? w.Underside : w.Underside + kit.FloorThickness;
                for (int i = 0; i < stretches; i++)
                    run.Clearances.Add(StairLayout.ClearanceOf(w.Stair, w.Back, w.Dir, w.Heading, baseH, w.Across, w.Depth, i));
            }
        }
        return run;
    }

    private static StructurePiece Floor(StairKit kit, float x, float y, float z, float yaw) =>
        new() { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor, Position = new Vector3(x, y, z), YawDegrees = yaw };

    private static StructurePiece Stair(StairKit kit, float x, float y, float z, float yaw) =>
        new() { Kind = StructurePieceKind.StairStep, Prefab = kit.Stair, Position = new Vector3(x, y, z), YawDegrees = yaw };

    /// <summary>The pieces of a 2 m flight as a 4 m flight: each piece and its lane-mate, a metre either side of it across the walk
    /// (a piece at yaw 0 walks along z, at yaw 90 along x).</summary>
    private static StructurePiece[] Rows(params StructurePiece[] single)
    {
        var rows = new List<StructurePiece>(single.Length * 2);
        foreach (StructurePiece p in single)
        {
            float radians = p.YawDegrees * Mathf.Deg2Rad;
            var across = new Vector3(Mathf.Cos(radians), 0f, -Mathf.Sin(radians));
            foreach (float lane in new[] { -1f, 1f })
                rows.Add(new StructurePiece { Kind = p.Kind, Prefab = p.Prefab, Position = p.Position + across * lane, YawDegrees = p.YawDegrees });
        }
        return rows.ToArray();
    }

    private static void AssertStableAndClearOfLower(List<StructurePiece> dressed, Func<int, int, float> finished,
        IReadOnlyList<StairClearance> lowerWalks, string expectedArchPrefab, ITestOutputHelper output)
    {
        Assert.Contains(dressed, p => p.Kind == StructurePieceKind.StairSupport && p.Prefab == expectedArchPrefab);

        // Every support and railing piece must stay completely out of every lower walk's PassUnderTop headroom box.
        foreach (StructurePiece p in dressed)
        {
            if (p.Walked || p.Kind == StructurePieceKind.Flair) continue;
            StairKeepOut.Box b = StairKeepOut.BodyOf(p);
            foreach (StairClearance w in lowerWalks)
            {
                if (b.High <= w.Centre.y - w.Half.y + 0.01f) continue;
                // Skip railings standing AT the lower walk's own side edge (not above it).
                if (p.Kind != StructurePieceKind.StairSupport && b.Low < BridgeStructures.PassUnderTop(w) && b.High <= BridgeStructures.PassUnderTop(w)) continue;
                Assert.False(StairKeepOut.BodyMeetsWalk(b, w),
                    $"Piece {p.Kind} {p.Prefab} at {p.Position} (y={b.Low:F2}..{b.High:F2}) intruded into lower walk at {w.Centre} (top={BridgeStructures.PassUnderTop(w):F2})");
            }
        }

        // Real Valheim SupportGraph physics: every masonry piece (walking + supports + arches) must hold >= HoldMargin.
        List<ViaductSupport.Held> held = StairSupport.Holding(dressed, finished);
        Assert.NotEmpty(held);
        float minShare = float.PositiveInfinity;
        StructurePiece? weakest = null;
        foreach (ViaductSupport.Held h in held)
        {
            if (h.Piece.Kind is not (StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller or StructurePieceKind.StairSupport)) continue;
            if (h.Share < minShare) { minShare = h.Share; weakest = h.Piece; }
            Assert.False(h.Falls, $"Piece {h.Piece.Kind} {h.Piece.Prefab} at {h.Piece.Position} falls (support={h.Support:F1}, share={h.Share:F2})");
            Assert.True(h.Share >= DvergrViaduct.HoldMargin,
                $"Piece {h.Piece.Kind} {h.Piece.Prefab} at {h.Piece.Position} weak (support={h.Support:F1}, share={h.Share:F2} < {DvergrViaduct.HoldMargin})");
        }
        output.WriteLine($"SupportGraph OK: {held.Count} pieces checked, minShare={minShare:F2} on {weakest?.Prefab} at {weakest?.Position}");
    }

    /// <summary>Modeled on a Mountain staircase at (-4114.2, 176.8, 5926.2): a 4 m wide stone spiral staircase where the upper flight
    /// (y = 183.5, surface 184.0) crosses directly over its own 4 m wide lower flight (y = 176.8..177.5, PassUnderTop 179.5)
    /// builds a SupportGraph-stable stone_arch overpass with zero blocking supports or railings in the lower walk, and dresses
    /// identically on reload.</summary>
    [Fact]
    public void StoneFourMetreSpiralOverpassBuildsStableArchGapAndReloadsIdentically()
    {
        // Lower flight along x in [-2, +2], z in [-6, +6] at y = 176.8 (surface 177.3, PassUnderTop 179.3).
        // Ground sits at 176.8 under the lower flight's interior (|x| <= 1.9) and rises to 180.0 at the flanking piers (|x| >= 2),
        // matching a 4 m wide stone staircase cut into a mountain slope (pier gap 3.0 m <= WallHeight 4.5 m -> Style.Wall).
        float Ground(float x, float z) => Mathf.Abs(x) <= 1.9f ? 176.8f : 180.0f;
        var world = new FuncWorld(Ground, Heightmap.Biome.Mountain);
        _scope.WithWorld(world);

        StairKit kit = StairKit.Stone;
        var pieces = new List<StructurePiece>();
        // Lower 4 m wide flight running North (yaw = 0 for floors) along x = -1 and x = +1.
        for (float z = -4f; z <= 4f; z += 2f)
        {
            pieces.Add(Floor(kit, -1f, 176.8f, z, 0f));
            pieces.Add(Floor(kit, 1f, 176.8f, z, 0f));
        }
        int lowerCount = pieces.Count;
        // Upper 4 m wide flight running East (yaw = 90) along z = -1 and z = +1 at y = 183.5 (surface 184.0, underside 183.0).
        for (float x = -5f; x <= 5f; x += 2f)
        {
            pieces.Add(Floor(kit, x, 183.5f, -1f, 90f));
            pieces.Add(Floor(kit, x, 183.5f, 1f, 90f));
        }

        StairRun run = RunOf(kit, StairWidth.TwoStairsMetres, pieces.ToArray());
        var lowerWalks = run.Clearances.Take(lowerCount).ToList();

        Func<int, int, float> finished = StructureGround.Vertices(world, RoadRules.Plain);
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> dressed = StairStructures.Dressing(run, world, finished, shortfall, false);
        string? refusal = StairStructures.Refusal(run, world, out Vector2 refAt, RoadRules.Plain);
        Assert.True(refusal == null,
            $"Unexpected refusal '{refusal}' at {refAt}; arches={dressed.Count(p => p.Prefab == BridgeLayout.StoneArchPrefab)}, "
            + $"inWalk={string.Join(",", shortfall.InItsWalk)}, unheld={shortfall.Unheld.Count}, fall={shortfall.Falling.Count}, weak={shortfall.Weak.Count}");
        Assert.Empty(shortfall.Falling);
        Assert.Empty(shortfall.Weak);
        Assert.Empty(shortfall.InItsWalk);
        AssertStableAndClearOfLower(dressed, finished, lowerWalks, BridgeLayout.StoneArchPrefab, _output);

        // Save/reload parity: a freshly reconstructed StairRun from the same layout pieces dresses identically.
        StairRun reloaded = RunOf(kit, StairWidth.TwoStairsMetres, pieces.ToArray());
        List<StructurePiece> redressed = kit.Dress(reloaded, Ground, finished, weathered: false);
        List<StructurePiece> initialUnweathered = kit.Dress(run, Ground, finished, weathered: false);
        Assert.Equal(initialUnweathered.Count, redressed.Count);
        for (int i = 0; i < initialUnweathered.Count; i++)
        {
            Assert.Equal(initialUnweathered[i].Prefab, redressed[i].Prefab);
            Assert.Equal(initialUnweathered[i].Position, redressed[i].Position);
            Assert.Equal(initialUnweathered[i].YawDegrees, redressed[i].YawDegrees);
        }
    }

    /// <summary>A climbing 4 m wide stone flight (stone_stair rising 1 m per 2 m) passing overhead over its own 4 m wide lower
    /// flight spans the opening with stepped stone_arch supports that hold at &gt;= HoldMargin in SupportGraph.</summary>
    [Fact]
    public void ClimbingStoneSpiralOverpassSpansLowerFlightWithSteppedArches()
    {
        float Ground(float x, float z) => Mathf.Abs(x) <= 1.9f ? 176.5f : 180.5f + Mathf.Max(0f, x) * 0.65f;
        var world = new FuncWorld(Ground, Heightmap.Biome.Mountain);
        _scope.WithWorld(world);

        StairKit kit = StairKit.Stone;
        var pieces = new List<StructurePiece>();
        for (float z = -4f; z <= 4f; z += 2f)
        {
            pieces.Add(Floor(kit, -1f, 176.5f, z, 0f));
            pieces.Add(Floor(kit, 1f, 176.5f, z, 0f));
        }
        int lowerCount = pieces.Count;
        // Climbing East (heading = 90 -> stair yaw = 270) from x = -5 (y = 181.0) to x = +5 (y = 186.0).
        // Over x = -2..+2: stairs at x = -1 (foot 183.0) and x = +1 (foot 184.0) both clear PassUnderTop 179.0 + 1.0 m arch.
        for (int s = 0; s < 6; s++)
        {
            float x = -5f + 2f * s;
            float y = 181f + s;
            pieces.Add(Stair(kit, x, y, -1f, 270f));
            pieces.Add(Stair(kit, x, y, 1f, 270f));
        }

        StairRun run = RunOf(kit, StairWidth.TwoStairsMetres, pieces.ToArray());
        var lowerWalks = run.Clearances.Take(lowerCount).ToList();

        Assert.Null(StairStructures.Refusal(run, world, out _, RoadRules.Plain));
        Func<int, int, float> finished = StructureGround.Vertices(world, RoadRules.Plain);
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> dressed = StairStructures.Dressing(run, world, finished, shortfall, false);
        Assert.Empty(shortfall.Falling);
        Assert.Empty(shortfall.InItsWalk);
        AssertStableAndClearOfLower(dressed, finished, lowerWalks, BridgeLayout.StoneArchPrefab, _output);
    }

    /// <summary>A continuous 4 m wide stone staircase crossing over a 4 m wide road (RoadStairRuns.OnRoad = 3 m -> 6 m clear
    /// opening between piers) builds a 6 m stone_arch overpass (ArchNear + 2 m open crown + ArchFar) verified by SupportGraph
    /// for both ownRoads (PlannedPath) and committed network roads (RoadSpatialGrid).</summary>
    [Fact]
    public void StoneStaircaseOverFourMetreRoadBuildsSixMetreArchOverpass()
    {
        float Ground(float x, float z) => 20f;
        var world = new FuncWorld(Ground, Heightmap.Biome.Mountain);
        _scope.WithWorld(world);

        StairKit kit = StairKit.Stone;
        var pieces = new List<StructurePiece>();
        // Continuous 4 m wide flight from x = -12 to x = +12 at y = 24.0 (surface 24.5, underside 23.5 -> arch bottom 22.5 >= PassUnderTop 22.0).
        for (float x = -11f; x <= 11f; x += 2f)
        {
            pieces.Add(Floor(kit, x, 24f, -1f, 90f));
            pieces.Add(Floor(kit, x, 24f, 1f, 90f));
        }
        StairRun upper = RunOf(kit, StairWidth.TwoStairsMetres, pieces.ToArray());

        // 1. Own road (PlannedPath) along x = 0 at y = 20 m.
        var ownRoad = new RoadSpatialGrid.PlannedPath(
            new List<Vector2> { new(0f, -20f), new(0f, 0f), new(0f, 20f) },
            new List<float> { 20f, 20f, 20f },
            RoadConstants.RoadWidth,
            40f,
            false);
        Assert.Null(StairStructures.Refusal(upper, world, out _, RoadRules.Plain, ownRoads: new[] { ownRoad }));

        // 2. Committed network road in RoadSpatialGrid along x = 0 at y = 20 m.
        RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(0f, -24f), new(0f, 0f), new(0f, 24f) }, RoadConstants.RoadWidth, world, RoadRules.Plain);
        Assert.Null(StairStructures.Refusal(upper, world, out _, RoadRules.Plain));

        Func<int, int, float> finished = StructureGround.Vertices(world, RoadRules.Plain);
        List<StructurePiece> dressed = StairStructures.Dressing(upper, world, finished, new StairSupport.Shortfall(), false);
        Assert.Contains(dressed, p => p.Kind == StructurePieceKind.StairSupport && p.Prefab == BridgeLayout.StoneArchPrefab);

        // No support piece may stand inside the committed road's headroom envelope (RoadStairRuns.OnRoad, y < PassUnderTop).
        foreach (StructurePiece p in dressed)
        {
            if (p.Kind != StructurePieceKind.StairSupport) continue;
            StairKeepOut.Box b = StairKeepOut.BodyOf(p);
            RoadStairRuns.RoadHeadroomRange(b, isSupport: true, out float lowest, out float highest);
            Assert.False(RoadSpatialGrid.TryGetRoadWithin(b.Centre, RoadStairRuns.OnRoad, out _, minHeight: lowest, maxHeight: highest),
                $"Support {p.Prefab} at {p.Position} intruded into road headroom (low={b.Low:F2}, high={b.High:F2})");
        }
        List<ViaductSupport.Held> held = StairSupport.Holding(dressed, finished);
        Assert.All(held.Where(h => h.Piece.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor or StructurePieceKind.StairFiller or StructurePieceKind.StairSupport),
            h => Assert.True(h.Share >= DvergrViaduct.HoldMargin, $"{h.Piece.Prefab} at {h.Piece.Position} share={h.Share:F2}"));
    }

    /// <summary>Low-clearance spiral (&lt; 3 m underside-to-lower-surface, e.g. 2.4 m clear under tread leaves only 1.4 m under
    /// a 1 m stone_arch &lt; 2.0 m PassUnderTop) MUST still be refused at both search time and commit time.</summary>
    [Fact]
    public void LowClearanceSpiralWithNoRoomForArchAndHeadroomIsStillRefused()
    {
        float Ground(float x, float z) => Mathf.Abs(x) <= 2f ? 20f : 23.4f;
        var world = new FuncWorld(Ground, Heightmap.Biome.Mountain);
        _scope.WithWorld(world);

        StairKit kit = StairKit.Stone;
        // Lower walk surface = 20.5 (PassUnderTop = 22.5).
        // Upper floor at y = 23.4 -> surface 23.9, underside 22.9 (2.4 m above lower surface -> arch bottom 21.9 < 22.5!).
        var lower = RunOf(kit, StairWidth.TwoStairsMetres, Rows(
            Floor(kit, 0f, 20f, -4f, 0f), Floor(kit, 0f, 20f, -2f, 0f), Floor(kit, 0f, 20f, 0f, 0f),
            Floor(kit, 0f, 20f, 2f, 0f), Floor(kit, 0f, 20f, 4f, 0f)));

        // 1. Search time via StairKeepOut: refuses crossing at y = 23.4 over y = 20.5.
        StairKeepOut? keepOut = StairKeepOut.OfStaircase(lower, world, RoadRules.Plain);
        Assert.NotNull(keepOut);
        StairLayout.KeptOut = keepOut;
        StairPlan searched;
        try
        {
            searched = StairLayout.Build(new Vector2(-6f, 0f), new Vector2(6f, 0f), Ground,
                width: StairWidth.TwoStairsMetres, kit: kit, allowed: p => Mathf.Abs(p.y) <= 3.5f);
        }
        finally { StairLayout.KeptOut = null; }
        Assert.False(searched.Reached, "Search must refuse low-clearance overpass with no room for stone_arch + PassUnderTop");

        // 2. Commit time (both own-walk self-spiral and other-walk): refused!
        var upper = RunOf(kit, StairWidth.TwoStairsMetres, Rows(
            Floor(kit, -4f, 23.4f, 0f, 90f), Floor(kit, -2f, 23.4f, 0f, 90f), Floor(kit, 0f, 23.4f, 0f, 90f),
            Floor(kit, 2f, 23.4f, 0f, 90f), Floor(kit, 4f, 23.4f, 0f, 90f)));
        Assert.Equal(StairStructures.RefusedBySupportInOtherWalk,
            StairStructures.Refusal(upper, world, out _, RoadRules.Plain, besideRuns: new[] { lower }));

        // 3. Self-spiral with same 2.4 m underside-to-lower-surface gap: refused!
        var selfSpiral = RunOf(kit, StairWidth.TwoStairsMetres, Rows(
            Floor(kit, 0f, 20f, -2f, 0f), Floor(kit, 0f, 20f, 0f, 0f), Floor(kit, 0f, 20f, 2f, 0f),
            Floor(kit, -4f, 23.4f, 0f, 90f), Floor(kit, -2f, 23.4f, 0f, 90f), Floor(kit, 0f, 23.4f, 0f, 90f),
            Floor(kit, 2f, 23.4f, 0f, 90f), Floor(kit, 4f, 23.4f, 0f, 90f)));
        Assert.Equal(StairStructures.RefusedBySupportInWalk,
            StairStructures.Refusal(selfSpiral, world, out _, RoadRules.Plain));
    }

    /// <summary>An 8 m wide lower obstacle (&gt; ArchSpanMaxGap = 6 m) with plenty of vertical headroom MUST still be refused at
    /// both search time and commit time.</summary>
    [Fact]
    public void OverWideEightMetreSpanExceedsArchLimitAndIsStillRefused()
    {
        float Ground(float x, float z) => Mathf.Abs(x) <= 4.1f ? 20f : 22f;
        var world = new FuncWorld(Ground, Heightmap.Biome.Mountain);
        _scope.WithWorld(world);

        StairKit kit = StairKit.Stone;
        // 8 m wide lower walk (x in [-4, +4]) at y = 20.0 (surface 20.5, PassUnderTop 22.5).
        var lowerPieces = new List<StructurePiece>();
        for (float x = -3f; x <= 3f; x += 2f)
            for (float z = -6f; z <= 6f; z += 2f)
                lowerPieces.Add(Floor(kit, x, 20f, z, 0f));
        StairRun lower = RunOf(kit, StairWidth.TwoStairsMetres, lowerPieces.ToArray());

        // Upper flight at y = 24.5 (underside 24.0 -> 3.5 m above lower surface, plenty of headroom, but 8 m span > 6 m cap!).
        var upperPieces = new List<StructurePiece>();
        for (float x = -7f; x <= 7f; x += 2f)
            upperPieces.Add(Floor(kit, x, 24.5f, 0f, 90f));
        StairRun upper = RunOf(kit, StairWidth.TwoStairsMetres, Rows(upperPieces.ToArray()));

        Assert.Equal(StairStructures.RefusedBySupportInOtherWalk,
            StairStructures.Refusal(upper, world, out _, RoadRules.Plain, besideRuns: new[] { lower }));

        StairKeepOut? keepOut = StairKeepOut.OfStaircase(lower, world, RoadRules.Plain);
        Assert.NotNull(keepOut);
        StairLayout.KeptOut = keepOut;
        StairPlan searched;
        try
        {
            searched = StairLayout.Build(new Vector2(-8f, 0f), new Vector2(8f, 0f),
                (x, z) => Mathf.Abs(x) <= 4.1f ? 20f : 24.5f,
                width: StairWidth.TwoStairsMetres, kit: kit, allowed: p => Mathf.Abs(p.y) <= 3.5f);
        }
        finally { StairLayout.KeptOut = null; }
        Assert.False(searched.Reached, "Search must refuse an 8 m span wider than ArchSpanMaxGap");
    }

    /// <summary>When a 6 m stone arch opening stands on piers so tall that SupportGraph drops the open crown bay below
    /// DvergrViaduct.HoldMargin, StairSupport reverts the arch gap back to solid walls and falls back cleanly to Option 1
    /// refusal — NEVER shipping a weak or collapsing overpass.</summary>
    [Fact]
    public void UnstableTallSixMetreArchFailsSupportGraphAndFallsBackToRefusal()
    {
        // Natural ground at y = 20.5 (within Stone's WallHeight 4.5 m of underside 24.0 -> Style.Wall), while finished ground
        // under the flanking piers is cut down to y = 11.0 (13 m tall stone piers -> crown bay drops below HoldMargin 1.2!).
        float Natural(float x, float z) => 20.5f;
        float Finished(int x, int z) => 11f;
        var world = new FuncWorld(Natural, Heightmap.Biome.Mountain);
        _scope.WithWorld(world);

        StairKit kit = StairKit.Stone;
        var pieces = new List<StructurePiece>();
        // 6 m wide lower walk (x in [-3, +3]) at y = 20.0 (surface 20.5, PassUnderTop 22.5).
        for (float x = -2f; x <= 2f; x += 2f)
            for (float z = -4f; z <= 4f; z += 2f)
                pieces.Add(Floor(kit, x, 20f, z, 0f));
        // Upper flight from x = -6 to x = +6 at y = 24.5 (underside 24.0, 1.5 m clear above PassUnderTop).
        for (float x = -6f; x <= 6f; x += 2f)
            pieces.AddRange(Rows(Floor(kit, x, 24.5f, 0f, 90f)));

        StairRun run = RunOf(kit, StairWidth.TwoStairsMetres, pieces.ToArray());
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> supports = StairSupport.Lay(kit, run.Pieces, Natural, Finished, shortfall, width: StairWidth.TwoStairsMetres);

        // Must NOT ship an unstable arch gap: reverted to solid walls -> InItsWalk populated (Option 1 refuses it).
        Assert.NotEmpty(shortfall.InItsWalk);
        Assert.DoesNotContain(supports, p => p.Prefab == BridgeLayout.StoneArchPrefab);
    }

    /// <summary>Search == Build parity: StairLayout.Build allows a bridgeable Stone staircase to cross directly over a 4 m
    /// lower staircase with &gt;= 3 m vertical clearance, and StairStructures.Refusal accepts the resulting arch overpass.</summary>
    [Fact]
    public void SearchAndCommitAgreeOnBridgeableStairOverStairOverpass()
    {
        // Trench at x in [-2, +2] at y = 20 m carrying a 4 m wide lower staircase, with solid banks at y = 24.5 m outside.
        float Ground(float x, float z) => Mathf.Abs(x) <= 2f ? 20f : 24.5f;
        var world = new FuncWorld(Ground, Heightmap.Biome.Mountain);
        _scope.WithWorld(world);

        StairKit kit = StairKit.Stone;
        var lowerPieces = new List<StructurePiece>();
        for (float z = -10f; z <= 10f; z += 2f)
            lowerPieces.Add(Floor(kit, 0f, 20f, z, 0f));
        StairRun lower = RunOf(kit, StairWidth.TwoStairsMetres, Rows(lowerPieces.ToArray()));

        StairKeepOut? keepOut = StairKeepOut.OfStaircase(lower, world, RoadRules.Plain);
        Assert.NotNull(keepOut);

        StairLayout.KeptOut = keepOut;
        StairPlan searched;
        try
        {
            searched = StairLayout.Build(
                new Vector2(-6f, 0f),
                new Vector2(6f, 0f),
                Ground,
                width: StairWidth.TwoStairsMetres,
                kit: kit,
                allowed: p => Mathf.Abs(p.y) <= 3.5f);
        }
        finally { StairLayout.KeptOut = null; }

        Assert.True(searched.Reached, $"Bridgeable arch overpass should be found by search (reason: {searched.Reason})");
        StairRun upper = StairRun.FromPlan(new Vector2(-6f, 0f), new Vector2(6f, 0f), searched.Width, searched, kit);
        Assert.Null(StairStructures.Refusal(upper, world, out _, RoadRules.Plain, besideRuns: new[] { lower }));

        StairStructures.Add(lower);
        Assert.Null(StairStructures.Refusal(upper, world, out _, RoadRules.Plain));
        Func<int, int, float> finished = StructureGround.Vertices(world, RoadRules.Plain);
        List<StructurePiece> dressed = StairStructures.Dressing(upper, world, finished, new StairSupport.Shortfall(), false);
        AssertStableAndClearOfLower(dressed, finished, lower.Clearances, BridgeLayout.StoneArchPrefab, _output);
    }

    /// <summary>Black marble (blackmarble_arch height 2 m) requires &gt;= 4 m underside-to-lower-surface clearance (2 m arch +
    /// 2 m PassUnderTop): refused at 3.5 m, built cleanly with blackmarble_arch at 5.0 m.</summary>
    [Fact]
    public void BlackMarbleArchOverpassRequiresFourMetreClearanceAndHoldsInSupportGraph()
    {
        float Ground(float x, float z) => 20f;
        var world = new FuncWorld(Ground, Heightmap.Biome.Mistlands);
        _scope.WithWorld(world);

        StairKit bm = StairKit.BlackMarble;

        // 1. 3.5 m clearance (underside 24.0 over lower surface 20.5 -> 2 m blackmarble_arch reaches 22.0 < PassUnderTop 22.5): refused!
        var tight = RunOf(bm, StairLayout.PieceRun,
            Floor(bm, 0f, 20f, -2f, 0f), Floor(bm, 0f, 20f, 0f, 0f), Floor(bm, 0f, 20f, 2f, 0f),
            Floor(bm, -4f, 24.5f, 0f, 90f), Floor(bm, -2f, 24.5f, 0f, 90f), Floor(bm, 0f, 24.5f, 0f, 90f),
            Floor(bm, 2f, 24.5f, 0f, 90f), Floor(bm, 4f, 24.5f, 0f, 90f));
        Assert.Equal(StairStructures.RefusedBySupportInWalk,
            StairStructures.Refusal(tight, world, out _, RoadRules.Plain));

        // 2. 5.0 m clearance (underside 25.5 over lower surface 20.5 -> 2 m blackmarble_arch reaches 23.5 >= PassUnderTop 22.5): allowed!
        var wide = RunOf(bm, StairLayout.PieceRun,
            Floor(bm, 0f, 20f, -2f, 0f), Floor(bm, 0f, 20f, 0f, 0f), Floor(bm, 0f, 20f, 2f, 0f),
            Floor(bm, -4f, 26f, 0f, 90f), Floor(bm, -2f, 26f, 0f, 90f), Floor(bm, 0f, 26f, 0f, 90f),
            Floor(bm, 2f, 26f, 0f, 90f), Floor(bm, 4f, 26f, 0f, 90f));
        Assert.Null(StairStructures.Refusal(wide, world, out _, RoadRules.Plain));
        Func<int, int, float> finished = StructureGround.Vertices(world, RoadRules.Plain);
        List<StructurePiece> dressed = StairStructures.Dressing(wide, world, finished, new StairSupport.Shortfall(), false);
        AssertStableAndClearOfLower(dressed, finished, wide.Clearances.Take(3).ToList(), DvergrViaduct.Arch, _output);
    }

    /// <summary>Modeled directly on that Mountain staircase's (-4114.2, 176.8, 5926.2) turn-wedge fillers (pieces 316, 317, 318 at
    /// y = 183.97 over lower landing 281/284 at y = 176.97): an upper turn filler sitting directly over its own lower landing
    /// while flanked by supported upper pieces omits its blocking vertical column and stands cleanly in SupportGraph without
    /// intruding into the lower landing's headroom.</summary>
    [Fact]
    public void ASpiralsTurnFillerOverItsLowerLandingClearsItWithoutABlockingWall()
    {
        // Lower 4 m flight climbs North along x in [-4, 0] onto lower landing at z = 3..5 (y = 177.0, surface 177.5, PassUnderTop 179.5).
        // Mountain slope rises to the East (x >= 0) and North (z >= 5) within WallHeight of the upper flight (y = 183.5, underside 183.0),
        // while staying at 177.0 under the lower landing (6.0 m drop under upper filler (-1, 4) > WallHeight).
        float Ground(float x, float z) =>
            x <= -0.1f && z <= 5.05f ? 177.0f
            : z > 5.05f ? 180.5f
            : Mathf.Min(182.5f, 179.5f + x * 1.5f);
        var world = new FuncWorld(Ground, Heightmap.Biome.Mountain);
        _scope.WithWorld(world);

        StairKit kit = StairKit.Stone;
        var pieces = new List<StructurePiece>
        {
            // Lower 4 m stairs + landing climbing North (yaw 180 for stairs, 0 for floors) along x = -3, -1.
            Stair(kit, -3f, 176.0f, 2f, 180f),
            Stair(kit, -1f, 176.0f, 2f, 180f),
            Floor(kit, -3f, 177.0f, 4f, 0f),
            Floor(kit, -1f, 177.0f, 4f, 0f),
            // Upper turn fillers at y = 183.5 (surface 184.0, underside 183.0 -> 5.5 m above lower landing!):
            // (-1, 4) directly over lower landing (-1, 4), flanked by supported pieces at (1, 4), (3, 4), and (-1, 6)/(1, 6).
            Floor(kit, -1f, 183.5f, 4f, 90f),
            Floor(kit, 1f, 183.5f, 4f, 90f),
            Floor(kit, 3f, 183.5f, 4f, 90f),
            Floor(kit, -1f, 183.5f, 6f, 0f),
            Floor(kit, 1f, 183.5f, 6f, 0f),
        };
        StairRun run = RunOf(kit, StairWidth.TwoStairsMetres, pieces.ToArray());
        var lowerWalks = run.Clearances.Take(6).ToList(); // 2 stairs (2 stretches each) + 2 floors = 6 clearances

        Assert.Null(StairStructures.Refusal(run, world, out _, RoadRules.Plain));
        Func<int, int, float> finished = StructureGround.Vertices(world, RoadRules.Plain);
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> dressed = StairStructures.Dressing(run, world, finished, shortfall, false);
        Assert.Empty(shortfall.InItsWalk);
        Assert.Empty(shortfall.Falling);
        AssertStableAndClearOfLower(dressed, finished, lowerWalks, BridgeLayout.StoneArchPrefab, _output);
    }

    /// <summary>Engineering physics sweep: measures SupportGraph min-share for 2 m, 4 m, and 6 m pure stone arch spans across
    /// pier heights 4 m..9 m so we know exact real Valheim WearNTear stability limits (pierH = 4 gives underside 24.0 over
    /// lower walk surface 20.5 -> 3.5 m vertical clearance &gt;= 3.0 m required for stone_arch + PassUnderTop).</summary>
    [Fact]
    public void PhysicsBoundarySweepMeasuresStoneArchStabilityLimits()
    {
        StairKit kit = StairKit.Stone;
        foreach (int span in new[] { 2, 4, 6 })
        {
            var summary = new List<string>();
            for (int pierH = 4; pierH <= 9; pierH++)
            {
                float upperFloorY = 20f + pierH + 0.5f; // underside = 20 + pierH, ground = 20 -> pierH courses
                var pieces = new List<StructurePiece>();
                // Lower walk spans x in [-span/2, +span/2] at y = 20 (surface 20.5, PassUnderTop 22.5).
                for (float x = -span / 2f + 1f; x <= span / 2f - 1f + 0.01f; x += 2f)
                    for (float z = -4f; z <= 4f; z += 2f)
                        pieces.Add(Floor(kit, x, 20f, z, 0f));
                // Upper flight extends 4 m past each side of the gap for solid piers.
                float start = -span / 2f - 3f, end = span / 2f + 3f;
                for (float x = start; x <= end + 0.01f; x += 2f)
                    pieces.AddRange(Rows(Floor(kit, x, upperFloorY, 0f, 90f)));

                float Natural(float x, float z) => upperFloorY - 0.5f - Mathf.Min(pierH, StairSupport.WallHeight);
                float Finished(int x, int z) => 20f;
                var shortfall = new StairSupport.Shortfall();
                List<StructurePiece> supports = StairSupport.Lay(kit, pieces, Natural, Finished, shortfall, width: StairWidth.TwoStairsMetres);
                int archCount = supports.Count(p => p.Prefab == BridgeLayout.StoneArchPrefab);
                bool bridged = shortfall.InItsWalk.Count == 0 && archCount > 0;
                var all = new List<StructurePiece>(pieces);
                all.AddRange(supports);
                var held = StairSupport.Holding(all, Finished);
                var weakest = held.OrderBy(h => h.Share).First();
                summary.Add($"H={pierH}m:{(bridged ? "OK" : "REFUSED")}(arches={archCount},inWalk={shortfall.InItsWalk.Count},fall={shortfall.Falling.Count},min={weakest.Share:F2}@{weakest.Piece.Prefab}@{weakest.Piece.Position.x:F1},{weakest.Piece.Position.y:F1})");
                if (pierH <= 6)
                    Assert.True(bridged, $"Pure stone {span} m arch on {pierH} m piers failed: arches={archCount}, inWalk={shortfall.InItsWalk.Count}, fall={shortfall.Falling.Count}, weak={shortfall.Weak.Count}, min={weakest.Share:F2} on {weakest.Piece.Prefab} at {weakest.Piece.Position}");
            }
            _output.WriteLine($"Stone {span}m arch sweep: " + string.Join(", ", summary));
        }
    }
}
