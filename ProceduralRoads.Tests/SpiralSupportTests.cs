using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// No staircase support (wall, wide inside wall, arch/corbel, cornice, or wood post)
/// may drop through or stand in the pass-under walking headroom of its own lower flight (even with > 4 m vertical separation),
/// another staircase's walk, or a road — enforced at both search time (StairLayout via StairSupport.SupportBoxesOf and
/// StairKeepOut.SupportMeetsWalk) and dress/commit time (StairSupport.Lay Shortfall.InItsWalk and StairStructures.Refusal).
/// Hanging arches clear of the walk and viaduct pier-weaving / under-deck flights remain allowed.
/// </summary>
[Collection("RoadStatics")]
public sealed class SpiralSupportTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    public SpiralSupportTests()
    {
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
        public override int GetSeed() => 110;
    }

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

    /// <summary>An upper stone stair and turn filler pass > 4 m above
    /// the lower flight (> 2 m headroom so StairLayout.OverItsOwnWalk passes), while ground stays within Stone's WallHeight
    /// (4.5 m) so its vertical stone wall drops straight down through the lower flight's walking box. Refused at generation
    /// by StairStructures.Refusal, while StairKit.Dress still returns pieces so already-saved worlds load intact.</summary>
    [Fact]
    public void SteepSelfSpiralWallDroppingThroughLowerFlightIsRefusedEvenOverFourMetresClear()
    {
        // Lower flight sits on ground y = 176; upper flight + turn filler sit 4.5 m higher (surface 181.0 over 176.5,
        // underside 180.5 -> gap 4.5 m <= Stone's WallHeight 4.5 m -> Style.Wall, while headroom clearance is 2.0 m over the
        // lower walk's 178.5 m pass-under top so StairLayout.OverItsOwnWalk passes).
        float Ground(float x, float z) => 176f;
        var world = new FuncWorld(Ground, Heightmap.Biome.Mountain);
        _scope.WithWorld(world);

        StairKit kit = StairKit.Stone;
        var plan = new StairPlan
        {
            Kit = kit.Name,
            Reached = true,
            Width = StairWidth.TwoStairsMetres,
            Pieces =
            {
                new StairPiece { Kind = StairPieceKind.Landing, Prefab = kit.Floor, Position = new Vector3(-1f, 175.5f, 0f), YawDegrees = 0f },
                new StairPiece { Kind = StairPieceKind.Landing, Prefab = kit.Floor, Position = new Vector3(1f, 175.5f, 0f), YawDegrees = 0f },
                new StairPiece { Kind = StairPieceKind.Stair, Prefab = kit.Stair, Position = new Vector3(-1f, 176.0f, 2f), YawDegrees = 180f },
                new StairPiece { Kind = StairPieceKind.Stair, Prefab = kit.Stair, Position = new Vector3(1f, 176.0f, 2f), YawDegrees = 180f },
                new StairPiece { Kind = StairPieceKind.Filler, Prefab = kit.Floor, Position = new Vector3(-1f, 180.5f, 0f), YawDegrees = 0f },
                new StairPiece { Kind = StairPieceKind.Filler, Prefab = kit.Floor, Position = new Vector3(1f, 180.5f, 0f), YawDegrees = 0f },
                new StairPiece { Kind = StairPieceKind.Stair, Prefab = kit.Stair, Position = new Vector3(-1f, 180.5f, 2f), YawDegrees = 180f },
                new StairPiece { Kind = StairPieceKind.Stair, Prefab = kit.Stair, Position = new Vector3(1f, 180.5f, 2f), YawDegrees = 180f },
            },
        };

        // Headroom alone (> 4 m vertical separation) does not catch this: the support box does.
        Assert.Null(StairLayout.OverItsOwnWalk(plan));

        StairRun run = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 2f), StairWidth.TwoStairsMetres, plan, kit);
        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> dressed = StairStructures.Dressing(run, world, StructureGround.Vertices(world, RoadRules.Plain), shortfall, false);

        Assert.Empty(shortfall.Falling);
        Assert.NotEmpty(shortfall.InItsWalk);
        Assert.NotEmpty(dressed); // Saved staircases still dress on load.

        string? refusal = StairStructures.Refusal(run, world, out _, RoadRules.Plain);
        Assert.Equal(StairStructures.RefusedBySupportInWalk, refusal);
    }

    /// <summary>Search-time parity: on a steep spiral/coil where the upper flight is > 4 m above its own lower flight and its
    /// supports drop through the lower walk (Stone wall at 4 m, 4 m wide BlackMarble inside-lane wall at 8 m, Wood posts at
    /// 8 m), StairLayout.CoilForTests refuses the upper row rather than letting supports block its own lower walk.</summary>
    [Fact]
    public void SearchRefusesSelfSpiralRowWhoseWallDropsOntoOwnLowerFlightOverFourMetresBelow()
    {
        float PillarGround(int sideStairs, float x, float z)
        {
            float far = 2f + 2f * sideStairs + StairLayout.PieceRun;
            return x >= -0.05f && x <= far + 0.05f && z >= -2.05f && z <= 2f * sideStairs + 0.05f ? 1000f : 0f;
        }

        // 4 m vertical separation (well above 2 m headroom): Stone wall drops onto own lower walk -> search refuses.
        var (stoneSearch, _) = StairLayout.CoilForTests("s", 1, "s", StairWidth.TwoStairsMetres, StairKit.Stone, (x, z) => PillarGround(1, x, z));
        Assert.False(stoneSearch);

        // 8 m vertical separation (> 4 m): 4 m wide BlackMarble inside-lane wall drops onto own lower walk -> search refuses.
        var (bmSearch, _) = StairLayout.CoilForTests("ss", 1, "s", StairWidth.TwoStairsMetres, StairKit.BlackMarble, (x, z) => PillarGround(2, x, z));
        Assert.False(bmSearch);

        // 8 m vertical separation (> 4 m): Wood posts drop onto own lower walk -> search refuses.
        var (woodSearch, _) = StairLayout.CoilForTests("ss", 1, "s", StairWidth.TwoStairsMetres, StairKit.Wood, (x, z) => PillarGround(2, x, z));
        Assert.False(woodSearch);
    }

    /// <summary>The rule applies to every support style: a 4 m wide BlackMarble staircase's inside-lane wall
    /// AND a wooden staircase's post column dropping through their own lower flight (> 4 m below) are both recorded in
    /// Shortfall.InItsWalk and refused by StairStructures.Refusal.</summary>
    [Fact]
    public void WideBlackMarbleAndWoodSupportsDroppingThroughOwnLowerWalkAreRefused()
    {
        // 1. Wood post column dropping 5 m through its own lower landing (flat ground y = 20 m).
        var flatWorld = new FuncWorld((_, _) => 20f, Heightmap.Biome.Meadows);
        _scope.WithWorld(flatWorld);
        StairRun woodRun = RunOf(StairKit.Wood, StairWidth.TwoStairsMetres,
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = StairKit.Wood.Floor, Position = new Vector3(-1f, 20f, 0f), YawDegrees = 0f },
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = StairKit.Wood.Floor, Position = new Vector3(1f, 20f, 0f), YawDegrees = 0f },
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = StairKit.Wood.Floor, Position = new Vector3(-1f, 25f, 0f), YawDegrees = 0f },
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = StairKit.Wood.Floor, Position = new Vector3(1f, 25f, 0f), YawDegrees = 0f });
        var woodShortfall = new StairSupport.Shortfall();
        StairStructures.Dressing(woodRun, flatWorld, StructureGround.Vertices(flatWorld, RoadRules.Plain), woodShortfall, false);
        Assert.NotEmpty(woodShortfall.InItsWalk);
        Assert.Equal(StairStructures.RefusedBySupportInWalk, StairStructures.Refusal(woodRun, flatWorld, out _, RoadRules.Plain));

        // 2. Wide (4 m) BlackMarble row at y = 25 m directly over its own lower 4 m row at y = 20 m on flat ground:
        //    its standing walls drop straight down through the lower walk (> 4 m below).
        var mistWorld = new FuncWorld((_, _) => 20f, Heightmap.Biome.Mistlands);
        _scope.WithWorld(mistWorld);
        StairKit bm = StairKit.BlackMarble;
        StairRun bmRun = RunOf(bm, StairWidth.TwoStairsMetres,
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = bm.Floor, Position = new Vector3(-1f, 20f, 0f), YawDegrees = 0f },
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = bm.Floor, Position = new Vector3(1f, 20f, 0f), YawDegrees = 0f },
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = bm.Floor, Position = new Vector3(-1f, 25f, 0f), YawDegrees = 0f },
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = bm.Floor, Position = new Vector3(1f, 25f, 0f), YawDegrees = 0f });
        var bmShortfall = new StairSupport.Shortfall();
        StairStructures.Dressing(bmRun, mistWorld, StructureGround.Vertices(mistWorld, RoadRules.Plain), bmShortfall, false);
        Assert.NotEmpty(bmShortfall.InItsWalk);
        Assert.Equal(StairStructures.RefusedBySupportInWalk, StairStructures.Refusal(bmRun, mistWorld, out _, RoadRules.Plain));
    }

    /// <summary>When a stone stair passes over its own lower floor and a steep cliff beside it lets HangClearOfItsWalk hold it
    /// with a hanging stone arch completely clear of the lower walk's headroom, Shortfall.InItsWalk stays empty and
    /// StairStructures.Refusal accepts it.</summary>
    [Fact]
    public void HangingArchClearOfOwnLowerWalkRemainsAllowed()
    {
        var world = new FuncWorld((x, _) => x >= 2f ? 100f : 20f, Heightmap.Biome.Mountain);
        _scope.WithWorld(world);
        StairKit kit = StairKit.Stone;
        StairRun run = RunOf(kit, StairWidth.TwoStairsMetres,
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor, Position = new Vector3(-3f, 20f - kit.FloorTop, 0f), YawDegrees = 0f },
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor, Position = new Vector3(-1f, 20f - kit.FloorTop, 0f), YawDegrees = 0f },
            new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = kit.Stair, Position = new Vector3(-1f, 24.5f, 0f), YawDegrees = 0f },
            new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = kit.Stair, Position = new Vector3(1f, 24.5f, 0f), YawDegrees = 0f });

        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> dressed = StairStructures.Dressing(run, world, StructureGround.Vertices(world, RoadRules.Plain), shortfall, false);
        Assert.Empty(shortfall.InItsWalk);
        Assert.Contains(dressed, p => p.Prefab == "stone_arch");
        Assert.Null(StairStructures.Refusal(run, world, out _, RoadRules.Plain));
    }

    /// <summary>An upper staircase whose supports would drop onto an existing lower staircase's walk (> 4 m below) is caught
    /// at BOTH search time (StairKeepOut.OfStaircase HasWalks/HasWalkUnder/SupportMeetsWalk in StairLayout.Build) AND commit
    /// time (StairStructures.Refusal returning RefusedBySupportInOtherWalk for both network Runs and sibling besideRuns).</summary>
    [Fact]
    public void UpperStaircaseWhoseSupportsDropOntoLowerStaircaseIsRefusedAtSearchAndCommit()
    {
        // Flat shelf at y = 20 m along the lower staircase (x = 0, z = -12..12), rising to y = 24 m on either side of the
        // trench so an upper staircase crossing East-West at y = 24..25 m passes > 4 m above the lower walk while its walls
        // drop down onto the lower staircase at x = 0.
        float Ground(float x, float z) => Mathf.Abs(x) <= 2f ? 20f : 24f;
        var world = new FuncWorld(Ground, Heightmap.Biome.Mountain);
        _scope.WithWorld(world);

        StairKit kit = StairKit.Stone;
        var lowerPieces = new List<StructurePiece>();
        for (float z = -10f; z <= 10f; z += StairLayout.PieceRun)
            lowerPieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor, Position = new Vector3(0f, 20f, z), YawDegrees = 0f });
        StairRun lower = RunOf(kit, StairWidth.TwoStairsMetres, Rows(lowerPieces.ToArray()));

        // 1. StairKeepOut.OfStaircase exposes Source.Walk boxes (HasWalks == true) and detects footprints overhead.
        StairKeepOut? keepOut = StairKeepOut.OfStaircase(lower, world, RoadRules.Plain);
        Assert.NotNull(keepOut);
        Assert.True(keepOut!.HasWalks);
        Assert.True(keepOut.HasWalkUnder(new Vector2(0f, 0f), 90f, StairLayout.PieceRun, StairLayout.PieceRun, 25f));

        // 2. Search time: constrain an upper staircase to cross directly over the lower staircase's trench at x = 0, y = 24 m.
        //    Its walked pieces clear 20.1..22.0 m headroom, but its stone walls drop to y = 20 m straight through the lower walk.
        //    Search must refuse (cannot cross straight over with blocking walls). Asked within a budget the free crossing reaches
        //    in (about 200 expansions): the refusal is the keep-out's, and the search is not run to its whole budget to show it.
        const int Budget = 1000;
        StairPlan Crossing() => StairLayout.Build(new Vector2(-6f, 0f), new Vector2(6f, 0f), Ground, width: StairWidth.TwoStairsMetres, kit: kit,
            maxExpansions: Budget, totalExpansions: Budget, allowed: p => Mathf.Abs(p.y) <= 3.5f);
        StairPlan free = Crossing();
        Assert.True(free.Reached, "with nothing kept out the crossing is reached within the budget: " + free.Reason);
        StairLayout.KeptOut = keepOut;
        StairPlan searched;
        try { searched = Crossing(); }
        finally { StairLayout.KeptOut = null; }
        Assert.False(searched.Reached, "Search must refuse an upper staircase whose wall drops through a lower staircase's walk");

        // 3. Commit time (network StairStructures.Runs): an upper StairRun passing at surface y = 24.0 m (Position.y = 23.5,
        //    underside 23.0 -> only 2.5 m over lower surface 20.5, no room for a 1 m stone_arch above 22.5 PassUnderTop) is refused.
        StairRun upper = RunOf(kit, StairWidth.TwoStairsMetres, Rows(
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor, Position = new Vector3(-4f, 23.5f, 0f), YawDegrees = 90f },
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor, Position = new Vector3(-2f, 23.5f, 0f), YawDegrees = 90f },
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor, Position = new Vector3(0f, 23.5f, 0f), YawDegrees = 90f },
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor, Position = new Vector3(2f, 23.5f, 0f), YawDegrees = 90f },
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor, Position = new Vector3(4f, 23.5f, 0f), YawDegrees = 90f }));

        // First check via sibling besideRuns (before lower is added to StairStructures.Runs).
        Assert.Equal(StairStructures.RefusedBySupportInOtherWalk,
            StairStructures.Refusal(upper, world, out _, RoadRules.Plain, besideRuns: new[] { lower }));

        // Then check via network StairStructures.Runs.
        StairStructures.Add(lower);
        Assert.Equal(StairStructures.RefusedBySupportInOtherWalk,
            StairStructures.Refusal(upper, world, out _, RoadRules.Plain));
    }

    /// <summary>An upper staircase whose dressed supports drop into the pass-under headroom of an existing network road
    /// (RoadSpatialGrid) or its own road (ownRoads PlannedPath) is refused by StairStructures.Refusal with
    /// RefusedBySupportOnRoad; when supports stand clear of the road, it passes.</summary>
    [Fact]
    public void UpperStaircaseWhoseSupportsDropOntoExistingOrOwnRoadIsRefused()
    {
        // Flat road bed at y = 20 m along x = 0, z = -30..30. Upper staircase crosses East-West at y = 24 m (underside 23.5 m
        // clears road headroom 20.1..22.0 m), but its stone wall drops down to y = 20 m directly across the road.
        float Ground(float x, float z) => 20f;
        var world = new FuncWorld(Ground, Heightmap.Biome.Mountain);
        _scope.WithWorld(world);

        StairKit kit = StairKit.Stone;
        StairRun upper = RunOf(kit, StairWidth.TwoStairsMetres, Rows(
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor, Position = new Vector3(-12f, 24f, 0f), YawDegrees = 90f },
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor, Position = new Vector3(-6f, 24f, 0f), YawDegrees = 90f },
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor, Position = new Vector3(0f, 24f, 0f), YawDegrees = 90f },
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor, Position = new Vector3(6f, 24f, 0f), YawDegrees = 90f },
            new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = kit.Floor, Position = new Vector3(12f, 24f, 0f), YawDegrees = 90f }));

        // 1. No road yet -> allowed.
        Assert.Null(StairStructures.Refusal(upper, world, out _, RoadRules.Plain));

        // 2. Own road (PlannedPath) passing beneath at x = 0 -> refused with RefusedBySupportOnRoad.
        var ownRoad = new RoadSpatialGrid.PlannedPath(
            new List<Vector2> { new(0f, -20f), new(0f, 0f), new(0f, 20f) },
            new List<float> { 20f, 20f, 20f },
            RoadConstants.RoadWidth,
            40f,
            false);
        Assert.Equal(StairStructures.RefusedBySupportOnRoad,
            StairStructures.Refusal(upper, world, out _, RoadRules.Plain, ownRoads: new[] { ownRoad }));

        // 3. Road shifted clear to x = 40 -> allowed.
        var farRoad = new RoadSpatialGrid.PlannedPath(
            new List<Vector2> { new(40f, -20f), new(40f, 0f), new(40f, 20f) },
            new List<float> { 20f, 20f, 20f },
            RoadConstants.RoadWidth,
            40f,
            false);
        Assert.Null(StairStructures.Refusal(upper, world, out _, RoadRules.Plain, ownRoads: new[] { farRoad }));

        // 4. Existing network road in RoadSpatialGrid passing beneath at x = 0 -> refused with RefusedBySupportOnRoad.
        RoadSpatialGrid.AddRoadPath(new List<Vector2> { new(0f, -24f), new(0f, 0f), new(0f, 24f) }, RoadConstants.RoadWidth, world, RoadRules.Plain);
        Assert.Equal(StairStructures.RefusedBySupportOnRoad,
            StairStructures.Refusal(upper, world, out _, RoadRules.Plain));
    }

    /// <summary>Viaduct keep-out sets hold only Source.Structure bodies (HasWalks == false): a staircase or deck flight passing
    /// under a viaduct deck between piers (with wide pier spans) remains 100% allowed at search time and commit time.</summary>
    [Fact]
    public void ViaductPierKeepOutHasNoWalksAndAllowsFlightUnderDeckBetweenPiers()
    {
        // Mistlands slope climbing along +z from y = 32 m at z = -16 m to y = 40 m at z = 0 m, passing directly beneath a
        // high viaduct deck at y = 52..54 m whose piers stand at x = -8 m and x = +8 m (leaving an open bay over x = 0).
        float Ground(float x, float z) => 40f + 0.5f * Mathf.Clamp(z, -16f, 0f);
        var world = new FuncWorld(Ground, Heightmap.Biome.Mistlands);
        _scope.WithWorld(world);

        var viaductKeepOut = new StairKeepOut(new[]
        {
            // Overhead deck spanning x = -12..12, z = -12..-4 at y = 52..54 m
            new StairKeepOut.Box(new Vector2(0f, -8f), new Vector2(1f, 0f), 12f, 4f, 52f, 54f, StructurePieceKind.ViaductDeck, StairKeepOut.Source.Structure),
            // Two piers flanking the open bay at x = -8 and x = +8
            new StairKeepOut.Box(new Vector2(-8f, -8f), new Vector2(1f, 0f), 2f, 2f, 20f, 52f, StructurePieceKind.ViaductPier, StairKeepOut.Source.Structure),
            new StairKeepOut.Box(new Vector2(8f, -8f), new Vector2(1f, 0f), 2f, 2f, 20f, 52f, StructurePieceKind.ViaductPier, StairKeepOut.Source.Structure),
        });

        Assert.False(viaductKeepOut.HasWalks);

        StairLayout.KeptOut = viaductKeepOut;
        StairPlan plan;
        try
        {
            plan = StairLayout.Build(new Vector2(0f, -16f), new Vector2(0f, 0f), Ground, width: StairWidth.TwoStairsMetres, kit: StairKit.BlackMarble);
        }
        finally { StairLayout.KeptOut = null; }

        Assert.True(plan.Reached, plan.Reason);
        Assert.Equal(0, viaductKeepOut.CountMet(plan.Clearances));
        Assert.Contains(plan.Pieces, p => p.Position.z > -12f && p.Position.z < -4f);

        StairRun run = StairRun.FromPlan(new Vector2(0f, -16f), new Vector2(0f, 0f), plan.Width, plan, StairKit.BlackMarble);
        Assert.Null(StairStructures.Refusal(run, world, out _, RoadRules.Plain));
    }
}
