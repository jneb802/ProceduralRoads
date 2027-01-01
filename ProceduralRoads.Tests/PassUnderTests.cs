using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The one pass-under rule asked of a staircase over a road: a piece of it stands
/// over the road only where the road keeps a player's headroom under it (RockClearances.Bottom to RockClearances.Top over the
/// road's surface clear of the piece's body, StairKeepOut.BodyOf), as a road under a deck (BridgeStructures.PassUnder).
/// </summary>
[Collection("RoadStatics")]
public sealed class PassUnderTests
{
    private static float Ground(float x, float z) => 0.5f * Mathf.Max(0f, x);

    private static readonly List<Vector2> Path = new() { new(-16f, 0f), new(-8f, 0f), new(0f, 0f), new(8f, 0f), new(16f, 0f), new(24f, 0f), new(32f, 0f) };

    private static StairPlan One(StairPieceKind kind, float x, float y) => new() { Reached = true, StartHeading = 90f, EndHeading = 90f,
        Pieces = { new StairPiece { Kind = kind, Position = new Vector3(x, y, 0.5f), YawDegrees = 90f } } };

    /// <summary>A floor over its road past its joining step (8 m on from the stretch it replaces): with a player's headroom between
    /// the road's surface and the floor's underside it passes (an arch or a cornice over the road); with less it stands in the
    /// road's headroom and is refused.</summary>
    [Fact]
    public void AStairPieceOverItsRoadPassesOnlyWithAPlayersHeadroomUnderIt()
    {
        float road = Ground(24f, 0f);
        float headroom = RockClearances.Top(0f);
        Assert.False(RoadStairRuns.OverRoad(One(StairPieceKind.Landing, 24f, road + headroom + 0.2f), Path, 2, 4, Ground), "a player's headroom under it");
        Assert.True(RoadStairRuns.OverRoad(One(StairPieceKind.Landing, 24f, road + headroom - 0.2f), Path, 2, 4, Ground), "in the road's headroom");
        Assert.True(RoadStairRuns.OverRoad(One(StairPieceKind.Landing, 24f, road), Path, 2, 4, Ground), "on the road");
        // Under the road's surface (in its fill) is no way under it either.
        Assert.True(RoadStairRuns.OverRoad(One(StairPieceKind.Landing, 24f, road - 1f), Path, 2, 4, Ground), "under the road");
    }

    /// <summary>What holds a piece over the road up is judged by the same rule: a support standing in the road's headroom is
    /// refused; one wholly over it (hanging from a cornice) is not.</summary>
    [Fact]
    public void ASupportInTheRoadsHeadroomIsRefused()
    {
        float road = Ground(24f, 0f);
        Assert.True(RoadStairRuns.OverRoad(One(StairPieceKind.Support, 24f, road + 1f), Path, 2, 4, Ground), "a support in the road");
        Assert.False(RoadStairRuns.OverRoad(One(StairPieceKind.Support, 24f, road + RockClearances.Top(0f) + 0.2f), Path, 2, 4, Ground), "over the road's headroom");
    }

    /// <summary>A floor passing over its road with a player's headroom is held up by its kit's dressing (StairStructures.Dressing,
    /// laid after the plan): a dressed wall or column standing in the road's headroom refuses it as the plan's own support would;
    /// dressed clear of the road, it passes.</summary>
    [Fact]
    public void ADressedSupportInTheRoadsHeadroomRefusesThePieceOverIt()
    {
        float road = Ground(24f, 0f);
        StairPlan over = One(StairPieceKind.Landing, 24f, road + RockClearances.Top(0f) + 0.2f);
        var world = new StoneBridgeTests.ReferenceWorld();
        var dressing = StairStructures.Dressing;
        try
        {
            float at = 24f;
            StairStructures.Dressing = (run, w, finished, shortfall, _) => new List<StructurePiece>
                { new() { Kind = StructurePieceKind.StairSupport, Position = new Vector3(at, road + 1f, 0.5f) } };
            Assert.True(RoadStairRuns.OverRoad(over, Path, 2, 4, Ground, world: world, rules: RoadRules.Plain), "its wall on the road");
            at = 24f + 2f * RoadStairRuns.OnRoad + 4f;
            Assert.False(RoadStairRuns.OverRoad(over, Path, 2, 4, Ground, world: world, rules: RoadRules.Plain), "its wall off the road");
        }
        finally { StairStructures.Dressing = dressing; }
    }

    /// <summary>The same rule the other way (a mirror, one owner): a road under a laid flight passes only with a player's headroom
    /// between its surface and the flight's underside; a road running at the flight's height, or under it within that headroom, is
    /// on it and refused. A flight of three floors 6 m apart climbing 6 m to 14 m; roads crossing its middle floor (10 m).</summary>
    [Fact]
    public void ARoadUnderALaidFlightPassesOnlyWithAPlayersHeadroomOverIt()
    {
        var run = new StairRun();
        foreach (var (z, y) in new[] { (-6f, 6f), (0f, 10f), (6f, 14f) })
            run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Position = new Vector3(0f, y, z) });
        // A flight's foot and top rows are where a road meets it: read past them, crossing the middle row.
        bool On(float h)
        {
            var points = new List<Vector2> { new(-8f, 0f), new(-4f, 0f), new(0f, 0f), new(4f, 0f), new(8f, 0f) };
            var heights = new List<float> { h, h, h, h, h };
            return RoadStairRuns.OnAFlight(new List<StairRun> { run }, points, heights);
        }
        Assert.False(On(10f - RockClearances.Top(0f) - 0.5f), "a player's headroom under the flight");
        Assert.True(On(10f - RockClearances.Top(0f) + 0.5f), "in the road's headroom");
    }

    /// <summary>A laid flight's dressed supports (StairStructures.Dressing: walls, arches, cornices) are judged by the same
    /// pass-under rule as OverRoad: a road under a high flight whose walked pieces clear its player box is still refused when a
    /// dressed support enters that box, and passes when the dressed support hangs wholly above headroom, lies buried under the
    /// road, or stands clear to the side.</summary>
    [Fact]
    public void ARoadUnderALaidFlightIsRefusedWhenADressedSupportStandsInItsHeadroom()
    {
        var world = new FlatWorld(40f);
        using var scope = new ValheimWorldScope().WithWorld(world);
        var dressing = StairStructures.Dressing;
        StairStructures.Reset();
        try
        {
            StairRun HighRun()
            {
                var r = new StairRun { From = new Vector2(0f, -24f), To = new Vector2(0f, 24f), Width = 2f, Kit = StairKit.Stone };
                r.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = "stone_floor_2x2", Position = new Vector3(0f, 42f, -24f) });
                r.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = "stone_floor_2x2", Position = new Vector3(0f, 46f, 0f) });
                r.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = "stone_floor_2x2", Position = new Vector3(0f, 50f, 24f) });
                return r;
            }
            var points = new List<Vector2> { new(-8f, 0f), new(-4f, 0f), new(0f, 0f), new(4f, 0f), new(8f, 0f) };
            var heights = new List<float> { 40f, 40f, 40f, 40f, 40f };

            bool CheckWith(StructurePiece? support)
            {
                StairStructures.Reset();
                StairRun run = HighRun();
                StairStructures.Add(run);
                StairStructures.Dressing = (_, _, _, _, _) => support == null ? new List<StructurePiece>() : new List<StructurePiece> { support };
                return RoadStairRuns.OnALaidFlight(points, heights, out _);
            }

            // Walked piece at 46 m (underside 45 m) clears road headroom (40.1..42.1 m).
            Assert.False(CheckWith(null), "high walked piece alone clears headroom");
            // Dressed wall standing in the road's player box (40.5..41.5 m) refuses the road.
            Assert.True(CheckWith(new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "stone_wall_2x1", Position = new Vector3(0f, 41f, 0f) }),
                "dressed wall in player headroom");
            // Low hanging arch dipping into headroom (41.4..42.4 m) refuses the road.
            Assert.True(CheckWith(new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "stone_arch", Position = new Vector3(0f, 41.9f, 0f) }),
                "low hanging arch in player headroom");
            // Hanging cornice / arch wholly above headroom (43.5..44.5 m) lets the road pass.
            Assert.False(CheckWith(new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "blackmarble_2x1x1", Position = new Vector3(0f, 44f, 0f) }),
                "hanging support above player headroom");
            // Buried support below the road surface (38.5..39.5 m) lets the road pass.
            Assert.False(CheckWith(new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "stone_wall_2x1", Position = new Vector3(0f, 39f, 0f) }),
                "buried support below road");
            // Support standing clear to the side of the 4 m road (z = 5 m, halfV = 0.5 m) lets the road pass.
            Assert.False(CheckWith(new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "stone_wall_2x1", Position = new Vector3(0f, 41f, 5f) }),
                "support clear beside the road");
        }
        finally
        {
            StairStructures.Dressing = dressing;
            StairStructures.Reset();
        }
    }

    /// <summary>The road search (RoadPathfinder) asks the same pass-under judge as the build (RoadStairRuns.OnAFlight) for a
    /// laid staircase: a high flight whose walked pieces and hanging dressed supports clear the road's player box lets the
    /// search route straight under it; when a walked piece or a dressed support (wall/arch/cornice, or real kit dressing)
    /// enters the player box, both search and build refuse the crossing.</summary>
    [Fact]
    public void TheRoadSearchPassesUnderAHighLaidStaircaseOnlyWhereWalkAndSupportsClearHeadroom()
    {
        var world = new FlatWorld(40f);
        using var scope = new ValheimWorldScope().WithWorld(world);
        var dressing = StairStructures.Dressing;
        StairStructures.Reset();
        try
        {
            StairRun MakeFlight(float midY)
            {
                var r = new StairRun { From = new Vector2(0f, -40f), To = new Vector2(0f, 40f), Width = 2f, Kit = StairKit.Stone };
                // Two ends below/above the middle span (within stone wall support for real dressing) so z = -32..32 is strictly mid-flight.
                r.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = "stone_floor_2x2", Position = new Vector3(0f, 40f, -40f) });
                for (float z = -32f; z <= 32f; z += 2f)
                    r.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = "stone_floor_2x2", Position = new Vector3(0f, midY, z) });
                r.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = "stone_floor_2x2", Position = new Vector3(0f, midY + 1f, 40f) });
                return r;
            }

            List<Vector2>? Search(StairRun run, System.Func<StairRun, WorldGenerator, System.Func<int, int, float>, StairSupport.Shortfall, bool, List<StructurePiece>>? customDresser)
            {
                StairStructures.Reset();
                StairStructures.Dressing = customDresser ?? dressing;
                StairStructures.Add(run);
                StairStructures.MarkStanding(run);
                var finder = new RoadPathfinder(world, RoadRules.Plain) { Stairs = false, TerrainVarianceThreshold = 1000f, Meander = 0f, SlopeMultiplier = 0f };
                return finder.FindPath(new Vector2(-24f, 0f), new Vector2(24f, 0f));
            }

            // 1. High flight (floor at 46 m -> underside 45 m) with hanging arch at 44 m (clear of 40.1..42.1 m):
            //    search steps straight through (0, 0) and build (OnALaidFlight) agrees.
            var clearPath = Search(MakeFlight(46f), (_, _, _, _, _) => new List<StructurePiece>
            {
                new() { Kind = StructurePieceKind.StairSupport, Prefab = "stone_arch", Position = new Vector3(0f, 44f, 0f) },
            });
            Assert.NotNull(clearPath);
            Assert.Contains(clearPath!, p => Mathf.Abs(p.x) < 1f && Mathf.Abs(p.y) < 1f);
            Assert.False(RoadStairRuns.OnALaidFlight(clearPath!, clearPath!.Select(_ => 40f).ToList(), out _), "build agrees with search");

            // 2. Same high flight with a dressed wall standing in the road's headroom along the span:
            //    search refuses the middle and routes round the end; a straight line through (0, 0) is refused by build too.
            var wallPath = Search(MakeFlight(46f), (_, _, _, _, _) =>
            {
                var supports = new List<StructurePiece>();
                for (float z = -32f; z <= 32f; z += 2f)
                    supports.Add(new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "stone_wall_2x1", Position = new Vector3(0f, 41f, z) });
                return supports;
            });
            Assert.NotNull(wallPath);
            Assert.DoesNotContain(wallPath!, p => Mathf.Abs(p.x) < 1f && Mathf.Abs(p.y) < 30f);
            Assert.True(RoadStairRuns.OnALaidFlight(
                new List<Vector2> { new(-8f, 0f), new(0f, 0f), new(8f, 0f) },
                new List<float> { 40f, 40f, 40f }, out _), "build also refuses straight through the dressed wall");

            // 3. High flight (4 m up: underside 43.5 m clears 40.1..42.1 m headroom, within stone wall support) with real
            //    Stone kit dressing on flat ground (walls drop to 40 m): search refuses the middle and routes round, agreeing with build.
            StairRun realRun = MakeFlight(44f);
            var realWallPath = Search(realRun, null);
            Assert.Contains(StairStructures.Dressing(realRun, world, StructureGround.Vertices(world, RoadRules.Plain), new StairSupport.Shortfall(), false),
                p => p.Kind == StructurePieceKind.StairSupport);
            Assert.NotNull(realWallPath);
            Assert.DoesNotContain(realWallPath!, p => Mathf.Abs(p.x) < 1f && Mathf.Abs(p.y) < 30f);
            Assert.True(RoadStairRuns.OnALaidFlight(
                new List<Vector2> { new(-8f, 0f), new(0f, 0f), new(8f, 0f) },
                new List<float> { 40f, 40f, 40f }, out _), "build also refuses straight through real dressed walls");

            // 4. Low flight (floor at 42 m -> underside 41 m, inside 40.1..42.1 m) with no supports:
            //    search refuses the middle and routes round, agreeing with build.
            var lowPath = Search(MakeFlight(42f), (_, _, _, _, _) => new List<StructurePiece>());
            Assert.NotNull(lowPath);
            Assert.DoesNotContain(lowPath!, p => Mathf.Abs(p.x) < 1f && Mathf.Abs(p.y) < 30f);
            Assert.True(RoadStairRuns.OnALaidFlight(
                new List<Vector2> { new(-8f, 0f), new(0f, 0f), new(8f, 0f) },
                new List<float> { 40f, 40f, 40f }, out _), "build also refuses low walked piece");
        }
        finally
        {
            StairStructures.Dressing = dressing;
            StairStructures.Reset();
        }
    }

    /// <summary>A laid staircase already saved in BuiltStairs (e.g. a manual road built before joining the network) supplies
    /// its saved support pieces to MarkStanding, OnALaidFlight, and RoadPathfinder without re-calling StairStructures.Dressing.</summary>
    [Fact]
    public void ALaidFlightAlreadyInBuiltStairsUsesItsSavedSupportsWithoutRedressing()
    {
        var world = new FlatWorld(40f);
        using var scope = new ValheimWorldScope().WithWorld(world);
        var dressing = StairStructures.Dressing;
        StairStructures.Reset();
        try
        {
            var run = new StairRun { From = new Vector2(0f, -40f), To = new Vector2(0f, 40f), Width = 2f, Kit = StairKit.Stone };
            run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = "stone_floor_2x2", Position = new Vector3(0f, 40f, -40f) });
            for (float z = -32f; z <= 32f; z += 2f)
                run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = "stone_floor_2x2", Position = new Vector3(0f, 46f, z) });
            run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = "stone_floor_2x2", Position = new Vector3(0f, 47f, 40f) });

            var savedPieces = new List<StructurePiece>(run.Pieces);
            for (float z = -32f; z <= 32f; z += 2f)
                savedPieces.Add(new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "stone_wall_2x1", Position = new Vector3(0f, 41f, z) });
            Assert.NotNull(BuiltStairs.Keep(run, StairKit.Stone, savedPieces, world, RoadRules.Plain));

            int dressingCalls = 0;
            StairStructures.Dressing = (r, w, finished, shortfall, shared) =>
            {
                dressingCalls++;
                return dressing(r, w, finished, shortfall, shared);
            };

            StairStructures.Add(run);
            StairStructures.MarkStanding(run, RoadRules.Plain);
            Assert.True(RoadStairRuns.OnALaidFlight(
                new List<Vector2> { new(-8f, 0f), new(0f, 0f), new(8f, 0f) },
                new List<float> { 40f, 40f, 40f }, out _, world, RoadRules.Plain), "saved built wall blocks road");
            var finder = new RoadPathfinder(world, RoadRules.Plain) { Stairs = false, TerrainVarianceThreshold = 1000f, Meander = 0f, SlopeMultiplier = 0f };
            List<Vector2>? path = finder.FindPath(new Vector2(-24f, 0f), new Vector2(24f, 0f));
            Assert.NotNull(path);
            Assert.DoesNotContain(path!, p => Mathf.Abs(p.x) < 1f && Mathf.Abs(p.y) < 30f);
            Assert.Equal(0, dressingCalls);
        }
        finally
        {
            StairStructures.Dressing = dressing;
            StairStructures.Reset();
        }
    }

    /// <summary>A laid staircase's bodies are worked out once for every search of a road, however far each may search, again under
    /// rules that build differently, and never for a road far from it.</summary>
    [Fact]
    public void ALaidStaircasesBodiesAreReadOnceHoweverHardARoadIsSearched()
    {
        StairRun run = StairRun.FromPlan(new Vector2(24f, -2f), new Vector2(24f, 2f), 4f, One(StairPieceKind.Landing, 24f, 60f));
        RoadRules rules = RoadRules.Plain;
        RoadRules quick = rules with { PathfindingMaxIterations = 7, StairLegExpansions = 7, StairTotalExpansions = 7, StairStall = 7 };
        Assert.True(rules.SameButEffort(quick));
        Assert.False(rules.SameButEffort(quick with { Weathered = !rules.Weathered }));

        int dressed = 0;
        var dressing = StairStructures.Dressing;
        StairStructures.Reset();
        try
        {
            StairStructures.Dressing = (_, _, _, _, _) => { dressed++; return new List<StructurePiece>(); };
            StairStructures.Add(run);
            var world = new FlatWorld(40f);
            using var scope = new ValheimWorldScope().WithWorld(world);
            var far = new List<Vector2> { new(900f, 0f), new(910f, 0f) };
            RoadStairRuns.OnALaidFlight(far, new List<float> { 40f, 40f }, out _, world, rules);
            Assert.Equal(0, dressed);
            foreach (RoadRules asked in new[] { rules, quick, rules, quick })
                RoadStairRuns.OnALaidFlight(Path, Path.ConvertAll(_ => 40f), out _, world, asked);
            Assert.Equal(1, dressed);
            Assert.Same(RoadStairRuns.FlightUnderOf(run, world, rules), RoadStairRuns.FlightUnderOf(run, world, quick));
            // Again among other places that stand there, once.
            using (RoadLocationProtection.UseKeepOutOverlay(new[] { new RoadLocationProtection.Footprint(new Vector2(24f, 0f), 8f) }))
                for (int i = 0; i < 2; i++) RoadStairRuns.FlightUnderOf(run, world, rules);
            Assert.Equal(2, dressed);
        }
        finally
        {
            StairStructures.Dressing = dressing;
            StairStructures.Reset();
        }
    }

    /// <summary>0.10 m flex on the pass-under box top leaves 2.00 m clear above the road or
    /// walk (BridgeStructures.PassUnderTop = RockClearances.Top - BridgeStructures.PassUnderFlex), while rock clearing keeps the
    /// full RockClearances.Top (2.10 m). Passes at 2.00 m clear and is refused below 2.00 m across OverRoad (walked piece and
    /// dressed support), OnAFlight / FlightUnderOf (walked piece and dressed support), and StairLayout.OverItsOwnWalk.</summary>
    [Fact]
    public void PassUnderFlexAllowsTwoMetresClearAndRefusesBelowTwoMetres()
    {
        Assert.Equal(2.0f, BridgeStructures.PassUnderTop(0f), 4);
        Assert.Equal(RockClearances.Top(0f) - BridgeStructures.PassUnderFlex, BridgeStructures.PassUnderTop(0f), 4);
        Assert.Equal(2.1f, RockClearances.Top(0f), 4);

        float road = Ground(24f, 0f);
        float clear = BridgeStructures.PassUnderTop(0f);

        // 1. RoadStairRuns.OverRoad: walked piece at exactly 2.00 m clear passes; at 1.98 m (< 2.00 m) is refused.
        Assert.False(RoadStairRuns.OverRoad(One(StairPieceKind.Landing, 24f, road + clear), Path, 2, 4, Ground), "walked piece at 2.00 m clear");
        Assert.True(RoadStairRuns.OverRoad(One(StairPieceKind.Landing, 24f, road + clear - 0.02f), Path, 2, 4, Ground), "walked piece below 2.00 m");

        // 2. RoadStairRuns.OverRoad: dressed stone_arch support whose underside sits at road + 2.00 m passes
        //    (the TowerPlacedFirstTests boundary); lowered by 0.02 m (< 2.00 m) it is refused.
        float archUnder = -StairKeepOut.BodyOf(new StructurePiece { Kind = StructurePieceKind.StairSupport, Prefab = "stone_arch" }).Low;
        float floorUnder = -StairKeepOut.BodyOf(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = "stone_floor_2x2" }).Low;
        StairPlan highOver = One(StairPieceKind.Landing, 24f, road + 4f);
        var world = new StoneBridgeTests.ReferenceWorld();
        var dressing = StairStructures.Dressing;
        try
        {
            float archY = road + clear + archUnder; // stone_arch body low = road + 2.00 m
            StairStructures.Dressing = (_, _, _, _, _) => new List<StructurePiece>
                { new() { Kind = StructurePieceKind.StairSupport, Prefab = "stone_arch", Position = new Vector3(24f, archY, 0.5f) } };
            Assert.False(RoadStairRuns.OverRoad(highOver, Path, 2, 4, Ground, world: world, rules: RoadRules.Plain), "dressed stone_arch at 2.00 m clear");
            archY = road + clear - 0.02f + archUnder;
            Assert.True(RoadStairRuns.OverRoad(highOver, Path, 2, 4, Ground, world: world, rules: RoadRules.Plain), "dressed stone_arch below 2.00 m");
        }
        finally { StairStructures.Dressing = dressing; }

        // 3. RoadStairRuns.OnAFlight (mirror of OverRoad): walked piece and dressed stone_arch support at 2.00 m pass, < 2.00 m refuse.
        var flatWorld = new FlatWorld(40f);
        using var scope = new ValheimWorldScope().WithWorld(flatWorld);
        StairStructures.Reset();
        try
        {
            var points = new List<Vector2> { new(-8f, 0f), new(-4f, 0f), new(0f, 0f), new(4f, 0f), new(8f, 0f) };
            var heights = new List<float> { 40f, 40f, 40f, 40f, 40f };

            bool CheckFlight(float midFloorY, float? archLow)
            {
                StairStructures.Reset();
                var r = new StairRun { From = new Vector2(0f, -24f), To = new Vector2(0f, 24f), Width = 2f, Kit = StairKit.Stone };
                r.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = "stone_floor_2x2", Position = new Vector3(0f, 40f, -24f) });
                r.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = "stone_floor_2x2", Position = new Vector3(0f, midFloorY, 0f) });
                r.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairFloor, Prefab = "stone_floor_2x2", Position = new Vector3(0f, 50f, 24f) });
                StairStructures.Add(r);
                StairStructures.Dressing = (_, _, _, _, _) => archLow is float low
                    ? new List<StructurePiece> { new() { Kind = StructurePieceKind.StairSupport, Prefab = "stone_arch", Position = new Vector3(0f, low + archUnder, 0f) } }
                    : new List<StructurePiece>();
                return RoadStairRuns.OnALaidFlight(points, heights, out _);
            }

            Assert.False(CheckFlight(40f + clear + floorUnder, null), "flight walked piece at 2.00 m clear");
            Assert.True(CheckFlight(40f + clear - 0.02f + floorUnder, null), "flight walked piece below 2.00 m");
            // Dressed stone_arch support at 2.00 m clear passes, below 2.00 m refused.
            Assert.False(CheckFlight(46f, 40f + clear), "flight dressed arch at 2.00 m clear");
            Assert.True(CheckFlight(46f, 40f + clear - 0.02f), "flight dressed arch below 2.00 m");
        }
        finally
        {
            StairStructures.Dressing = dressing;
            StairStructures.Reset();
        }

        // 4. StairLayout.OverItsOwnWalk: upper floor underside at 2.00 m above lower floor surface passes; at 1.98 m refused.
        StairPlan OwnWalk(float gap)
        {
            float lowerY = 10f;
            float lowerSurface = lowerY + StairKit.BlackMarble.FloorTop;
            float upperY = lowerSurface + gap + (StairKit.BlackMarble.FloorThickness - StairKit.BlackMarble.FloorTop);
            return new StairPlan
            {
                Kit = StairKit.BlackMarble.Name, Reached = true,
                Pieces =
                {
                    new StairPiece { Kind = StairPieceKind.Landing, Prefab = "blackmarble_floor", Position = new Vector3(0f, lowerY, 0f) },
                    new StairPiece { Kind = StairPieceKind.Landing, Prefab = "blackmarble_floor", Position = new Vector3(0f, upperY, 0f) },
                },
            };
        }
        Assert.Null(StairLayout.OverItsOwnWalk(OwnWalk(clear)));
        Assert.NotNull(StairLayout.OverItsOwnWalk(OwnWalk(clear - 0.02f)));
    }

    private sealed class FlatWorld : WorldGenerator
    {
        private readonly float _h;
        public FlatWorld(float h) { _h = h; }
        public override float GetHeight(float x, float z) => _h;
        public override Heightmap.Biome GetBiome(float x, float z, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float x, float z, out float weight, out float width) { weight = 0f; width = 0f; }
    }
}
