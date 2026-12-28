using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// What each builder does when the game's support rule, read over the structure as it is built (SupportGraph.Settle through
/// StairSupport.Holding), breaks a piece it needs: it takes its remedies, and where none holds it, it refuses the structure,
/// laying nothing; never a piece built to fall and said in the log (docs/OWNERS.md, a structure's final support).
/// </summary>
public sealed class SupportResponseTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new();

    // The fixtures here are kits' structure cases whose water only raises a deck (standing it just under the deck, over ground
    // above the sea) or lies under a valley deepened past the sea: none is water a ship is meant to sail, so no lane off a
    // river here (BridgeLayout.DeepWaterLanes; ShipGapTests has the lanes, river or not).
    public SupportResponseTests()
    {
        RoadRules.AmbientForTests = RoadRules.Ambient with { DeepWaterLanes = false };
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        PlacedLocations.Reset();
    }

    public void Dispose()
    {
        RoadRules.AmbientForTests = RoadRules.Ambient with { DeepWaterLanes = true };
        RoadLocationProtection.Reset();
        PlacedLocations.Reset();
        RoadNetworkGenerator.Reset();
        RoadSpatialGrid.Clear();
        _scope.Dispose();
    }

    /// <summary>Level ground at <see cref="Height"/>.</summary>
    private sealed class LevelWorld : WorldGenerator
    {
        public float Height = 10f;
        public override float GetHeight(float wx, float wy) => Height;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mountain;
        public override int GetSeed() => 81;
    }

    /// <summary>One stone stair climbing +z, its back edge's middle at the origin, its underside at <paramref name="underside"/>.</summary>
    private static StairRun OneStair(float underside)
    {
        var run = new StairRun { From = new Vector2(0f, 0f), To = new Vector2(0f, 2f), Width = RoadStairRuns.Width, Kit = StairKit.Stone };
        run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = StairKit.Stone.Stair, Position = new Vector3(0f, underside, 1f), YawDegrees = 180f });
        return run;
    }

    private static string Say(IEnumerable<ViaductSupport.Held> held) => string.Join(", ", held.OrderBy(h => h.Share).Take(4)
        .Select(h => FormattableString.Invariant($"{h.Piece.Prefab} at {h.Piece.Position} {h.Support:F0} ({h.Share:F2})")));

    /// <summary>
    /// A stair whose layout's ground had it lying on the slope (held by nothing), the finished ground 3 m under it (a road's cut
    /// the search did not see): held as its layout's ground chose, nothing holds it and the rule breaks it. The kit holds it
    /// again as chosen on the finished ground it stands on: walled down to it, and every piece stands.
    /// </summary>
    [Fact]
    public void AStairTheRuleBreaksAsChosenIsHeldAgainOnTheGroundItStandsOn()
    {
        StairRun run = OneStair(20f);
        Func<float, float, float> planning = (x, z) => 20f;
        Func<int, int, float> finished = (x, z) => 17f;
        StairSupport.Walk w = StairSupport.WalkOf(run.Pieces[0], StairKit.Stone)!.Value;
        Assert.Equal(StairSupport.Style.Ground, StairSupport.Choose(StairKit.Stone, w, planning).Style);

        var shortfall = new StairSupport.Shortfall();
        List<StructurePiece> laid = StairKit.Stone.Dress(run, planning, finished, false, shortfall);
        Assert.Contains(laid, p => p.Kind == StructurePieceKind.StairSupport && p.Prefab.StartsWith("stone_wall_"));
        List<ViaductSupport.Held> held = StairSupport.Holding(laid, finished);
        Assert.True(held.All(h => !h.Falls), Say(held));
        Assert.Empty(shortfall.Falling);
    }

    /// <summary>
    /// A stair 30 m over level ground with nothing within reach to hold it (an older layout's; the search never lays one): the
    /// rule breaks it however it is held, so the staircase is refused at its first build: nothing laid, nothing saved, and
    /// said where.
    /// </summary>
    [Fact]
    public void AStaircaseTheRuleBreaksHoweverHeldIsRefusedNotBuiltToFall()
    {
        var world = new LevelWorld { Height = 10f };
        _scope.WithWorld(world);
        StairRun run = OneStair(40f);
        Assert.Empty(StairStructures.Build(run, world, TestRecord.Current));
        Assert.Null(BuiltStairs.Of(run));

        var shortfall = new StairSupport.Shortfall();
        Assert.Empty(StairKit.Stone.Dress(run, (x, z) => 10f, (x, z) => 10f, false, shortfall));
        Assert.Equal(new Vector3(0f, 40f, 1f), Assert.Single(shortfall.Falling));
    }

    /// <summary>
    /// A staircase not stored yet is read by its kit's support response before its road is (StairStructures.Refusal, decision
    /// 6p): a stair 30 m over level ground that nothing holds would be refused, and is said so with where; a stair lying on
    /// the ground is laid. That it reads the finished ground as its road would be stored (RoadTerrainModifier.AsStored, as
    /// RoadNetworkGenerator.StairsRefusal reads it) is <see cref="AStaircaseReadBeforeItsRoadIsStoredReadsItsOwnWalksOverItsCuts"/>.
    /// (A staircase's own cuts are floored under its walks, StairStructures.CutFloor; a cut is capped at 8 m, and a stair laid
    /// out lying on the ground is held again on the finished ground it stands on, walled down to it,
    /// <see cref="AStairTheRuleBreaksAsChosenIsHeldAgainOnTheGroundItStandsOn"/>: with the ground 8 m under it as stored, it
    /// stands.)
    /// </summary>
    [Fact]
    public void AStaircaseIsReadBeforeItsRoadIsStoredOnTheGroundItsCutsWillLeave()
    {
        var world = new LevelWorld { Height = 10f };
        _scope.WithWorld(world);
        Assert.Equal(StairStructures.RefusedBySupport, StairStructures.Refusal(OneStair(40f), world, out Vector2 at, TestRecord.Current));
        Assert.Equal(new Vector2(0f, 1f), at);

        StairRun lying = OneStair(10f);
        Assert.Null(StairStructures.Refusal(lying, world, out _, TestRecord.Current));
    }

    /// <summary>
    /// A staircase read before its road is stored reads the ground its own walks leave once it is (StairStructures.CutFloor,
    /// through RoadTerrainModifier.AsStored): a cut under a lower stair sunk 2 m into the ground, whose batter reaches under the higher stair beside
    /// it is floored under that higher walk as once the staircase is stored, so the ground and the verdict its kit reads
    /// before (RoadNetworkGenerator.StairsRefusal) are the ground and verdict it reads after it is stored as generation stores
    /// it (JoinNetwork: its cuts, then StairStructures.Add): the read before storing never digs the batter out under the
    /// higher stair.
    /// </summary>
    [Fact]
    public void AStaircaseReadBeforeItsRoadIsStoredReadsItsOwnWalksOverItsCuts()
    {
        var world = new LevelWorld { Height = 10f };
        _scope.WithWorld(world);
        var run = new StairRun { From = new Vector2(0f, 0f), To = new Vector2(0f, 4f), Width = RoadStairRuns.Width, Kit = StairKit.Stone };
        run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = StairKit.Stone.Stair, Position = new Vector3(0f, 8f, 1f), YawDegrees = 180f });
        run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = StairKit.Stone.Stair, Position = new Vector3(0f, 10.5f, 3f), YawDegrees = 180f });
        var cuts = new List<Vector3> { new(0f, 7f, 1f) };
        var written = new RoadNetworkGenerator.ManualAppend();
        written.Runs.Add((run, new StairPlan(), StairKit.Stone));
        written.StairCuts.AddRange(cuts);

        var read = new List<(Dictionary<(int, int), float> ground, string? verdict)>();
        var dressing = StairStructures.Dressing;
        StairStructures.Dressing = (r, w, finished, shortfall, shared) =>
        {
            var ground = new Dictionary<(int, int), float>();
            for (int x = -3; x <= 3; x++) for (int z = -3; z <= 7; z++) ground[(x, z)] = finished(x, z);
            List<StructurePiece> laid = dressing(r, w, finished, shortfall, shared);
            read.Add((ground, shortfall.Falling.Count > 0 ? StairStructures.RefusedBySupport : null));
            return laid;
        };
        try
        {
            string? before = RoadNetworkGenerator.StairsRefusal(written, out _, TestRecord.Current);
            RoadSpatialGrid.CommitCuts(cuts, StairLayout.CutWidth);
            StairStructures.Add(run);
            string? after = StairStructures.Refusal(run, world, out _, TestRecord.Current);
            Assert.Equal(2, read.Count);
            Assert.Equal(after, before);
            Assert.Equal(read[1].verdict, read[0].verdict);
            var differ = read[1].ground.Where(kv => Mathf.Abs(kv.Value - read[0].ground[kv.Key]) > 1e-4f)
                .Select(kv => FormattableString.Invariant($"({kv.Key.Item1}, {kv.Key.Item2}) {read[0].ground[kv.Key]:F2} before, {kv.Value:F2} stored")).ToList();
            Assert.True(differ.Count == 0, string.Join("; ", differ));
            // The cut reaches under the higher stair: floored there, not dug to its batter.
            Assert.True(read[1].ground[(0, 3)] > 9.9f, $"ground under the higher stair {read[1].ground[(0, 3)]:F2}");
            Assert.True(read[1].ground[(0, 1)] < 9.9f, $"ground under the lower stair {read[1].ground[(0, 1)]:F2}");
        }
        finally
        {
            StairStructures.Dressing = dressing;
            StairStructures.Reset();
        }
    }

    /// <summary>
    /// A marked road's staircase is settled and built on the ground its check read (RoadNetworkGenerator.AppendManualRoad,
    /// StairStructures.Settle and Build, inside RoadTerrainModifier.AsStored with its walks): the overlapping-cut staircase of
    /// <see cref="AStaircaseReadBeforeItsRoadIsStoredReadsItsOwnWalksOverItsCuts"/>, appended with a road, reads at its build
    /// the ground its check read before the road was stored (RoadNetworkGenerator.StairsRefusal), its batter floored under
    /// the higher stair, and the ground it is saved on is that ground, never the batter dug out under the higher stair.
    /// </summary>
    [Fact]
    public void AMarkedRoadsStaircaseIsBuiltOnTheGroundItsCheckRead()
    {
        var world = new LevelWorld { Height = 10f };
        _scope.WithWorld(world).WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.MarkLocationsReady();
        var far = new List<Vector2> { new(100f, 100f), new(140f, 100f) };
        RoadSpatialGrid.Commit(new RoadSpatialGrid.PlannedPath(far, far.ConvertAll(_ => 10f), 4f, 40f, false));
        RoadSpatialGrid.FinalizeRoadNetwork(); RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        int version = RoadSpatialGrid.RoadNetworkVersion;
        var run = new StairRun { From = new Vector2(0f, 0f), To = new Vector2(0f, 4f), Width = RoadStairRuns.Width, Kit = StairKit.Stone };
        run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = StairKit.Stone.Stair, Position = new Vector3(0f, 8f, 1f), YawDegrees = 180f });
        run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = StairKit.Stone.Stair, Position = new Vector3(0f, 10.5f, 3f), YawDegrees = 180f });
        var road = new List<Vector2> { new(0f, -12f), new(0f, -8f), new(0f, -4f) };
        var piece = new RoadSpatialGrid.PlannedPath(road, road.ConvertAll(_ => 10f), 4f, 8f, false);
        var append = new RoadNetworkGenerator.ManualAppend();
        append.WithFills.Add(piece);
        append.Runs.Add((run, new StairPlan(), StairKit.Stone));
        append.StairCuts.Add(new Vector3(0f, 7f, 1f));

        var read = new List<Dictionary<(int, int), float>>();
        var dressing = StairStructures.Dressing;
        StairStructures.Dressing = (r, w, finished, shortfall, shared) =>
        {
            var ground = new Dictionary<(int, int), float>();
            for (int x = -3; x <= 3; x++) for (int z = -3; z <= 7; z++) ground[(x, z)] = finished(x, z);
            read.Add(ground);
            return dressing(r, w, finished, shortfall, shared);
        };
        try
        {
            RoadNetworkGenerator.StairsRefusal(append, out _, TestRecord.Current);
            RoadNetworkGenerator.AppendManualRoad(new[] { piece }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(), road[0], version, TestRecord.Current, append);
            Assert.Equal(2, read.Count);
            var differ = read[1].Where(kv => Mathf.Abs(kv.Value - read[0][kv.Key]) > 1e-4f)
                .Select(kv => FormattableString.Invariant($"({kv.Key.Item1}, {kv.Key.Item2}) {read[0][kv.Key]:F2} checked, {kv.Value:F2} built")).ToList();
            Assert.True(differ.Count == 0, string.Join("; ", differ));
            Assert.True(read[1][(0, 3)] > 9.9f, $"ground under the higher stair at its build {read[1][(0, 3)]:F2}");
            // Saved on that ground.
            Assert.All(run.Ground.Where(pin => read[0].ContainsKey((pin.X, pin.Z))),
                pin => Assert.True(Mathf.Abs(pin.Height - read[0][(pin.X, pin.Z)]) < 1e-3f, FormattableString.Invariant($"saved ({pin.X}, {pin.Z}) {pin.Height:F2}")));
        }
        finally
        {
            StairStructures.Dressing = dressing;
            StairStructures.Reset();
        }
    }

    /// <summary>
    /// Ground not known under a staircase read before its road is stored is never a verdict (StructureGround.FirstOnUnknownGround)
    /// and a bug under the preload-list rule: its build would lay nothing (StairStructures.Dresser, StructureGround.NotLaid), so
    /// the read before its road is stored refuses the road for it (StairStructures.UnknownGroundRefusal, at the piece on it),
    /// and the build lays nothing, said as an error. A stair 30 m over level ground that the rule would refuse, in its road's own
    /// location, on the preload list with its ground not published under its step (the state the rule makes a bug: a location
    /// not on the list is refused first as one its road does not go to). The staircase does not wait.
    /// </summary>
    [Fact]
    public void AStaircaseOnGroundNotKnownRefusesItsRoadAndLaysNothing()
    {
        var world = new LevelWorld { Height = 10f };
        _scope.WithWorld(world);
        var location = new Vector2(0f, 1f);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(location, 0.4f) });
        PlacedLocations.Preload(location);
        StairRun run = OneStair(40f);
        string? refused = StairStructures.Refusal(run, world, out Vector2 at, TestRecord.Current,
            ownRoads: new List<RoadSpatialGrid.PlannedPath> { RoadInto(location) });
        Assert.True(refused != null && refused.StartsWith(StairStructures.UnknownGroundRefusal), refused ?? "not refused");
        Assert.Contains("is not known", refused);
        Assert.Equal(new Vector2(0f, 1f), at);

        var lines = new List<string>();
        BepInEx.Logging.ManualLogSource.Captured = lines;
        try { Assert.Empty(StairStructures.Build(run, world, TestRecord.Current)); }
        finally { BepInEx.Logging.ManualLogSource.Captured = null; }
        Assert.Single(lines, l => l.Contains("not laid") && l.Contains("is not known"));
    }

    /// <summary>
    /// A staircase whose step stands in a Location its road does not go to, not on the preload list (a Location no generation
    /// chose, its ground never published on any path: a first load, road_generate or road_regen_islands): the final read
    /// before its road is stored refuses it as the location owner does (NetworkGround.StructureRefusal, "in a location its road
    /// does not go to"), as a crossing's is (RoadNetworkGenerator.InAnotherLocation), not as ground not known: no preload-list
    /// bug, so no error (a tower at -8834.9,196.4 has two such staircases).
    /// </summary>
    [Fact]
    public void AStaircaseInALocationItsRoadDoesNotGoToIsRefusedByTheLocationOwnerWithNoError()
    {
        var world = new LevelWorld { Height = 10f };
        _scope.WithWorld(world);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 1f), 0.4f) });
        StairRun run = OneStair(10f);
        string? refused = StairStructures.Refusal(run, world, out Vector2 at, TestRecord.Current);
        Assert.True(refused != null && refused.StartsWith(NetworkGround.InALocation, StringComparison.Ordinal), refused ?? "not refused");

        var lines = new List<string>();
        BepInEx.Logging.ManualLogSource.Captured = lines;
        string? inStairs;
        try
        {
            inStairs = RoadNetworkGenerator.StairsRefusal(new RoadNetworkGenerator.ManualAppend(), out at, TestRecord.Current,
                new List<(StairRun run, StairPlan plan)> { (run, new StairPlan()) });
        }
        finally { BepInEx.Logging.ManualLogSource.Captured = null; }
        Assert.True(inStairs != null && inStairs.StartsWith(NetworkGround.InALocation, StringComparison.Ordinal), inStairs ?? "not refused");
        Assert.DoesNotContain(lines, l => l.Contains("a structure stands only in a location on the preload list"));
    }

    /// <summary>A road's piece arriving at <paramref name="location"/>: the road's targets a staircase on it may enter.</summary>
    private static RoadSpatialGrid.PlannedPath RoadInto(Vector2 location) =>
        new(new List<Vector2> { new(0f, -20f), location }, new List<float> { 10f, 10f },
            RoadConstants.RoadWidth, 0f, false) { Locations = new RoadLocationProtection.Targets(null, location) };

    /// <summary>
    /// Generation-time unknown-ground parity: a deck flight (<see cref="RoadNetworkGenerator.DeckFlightRuns"/>)
    /// whose piece has a vertex inside its road's own location, on the preload list with its ground not published, is refused by
    /// <see cref="RoadNetworkGenerator.StairsRefusal"/> before commit with <see cref="StairStructures.UnknownGroundRefusal"/>,
    /// matching <see cref="StairStructures.Dresser"/> at load time.
    /// </summary>
    [Fact]
    public void ADeckFlightOnGroundNotKnownRefusesItsRoadInStairsRefusal()
    {
        var world = new LevelWorld { Height = 10f };
        _scope.WithWorld(world);
        var location = new Vector2(0f, 1f);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(location, 0.4f) });
        PlacedLocations.Preload(location);
        StairRun flightRun = OneStair(10f);
        var flights = new List<(StairRun run, StairPlan plan)> { (flightRun, new StairPlan()) };
        var emptyAppend = new RoadNetworkGenerator.ManualAppend();

        string? refused = RoadNetworkGenerator.StairsRefusal(emptyAppend, out Vector2 at, TestRecord.Current, flights,
            new List<RoadSpatialGrid.PlannedPath> { RoadInto(location) });
        Assert.True(refused != null && refused.StartsWith(StairStructures.UnknownGroundRefusal), refused ?? "deck flight on unknown ground was not refused");
        Assert.Equal(new Vector2(0f, 1f), at);
        Assert.Empty(StairStructures.Build(flightRun, world, TestRecord.Current));
    }

    /// <summary>
    /// <see cref="RoadStairRuns.OnKeptGround"/> enforces <see cref="RoadLocationProtection.StructureEnters"/> even during fresh
    /// world generation when <see cref="NetworkCutoff.AvoidsAny"/> is false, so post-search pieces added by top/foot finishes
    /// never enter a location footprint.
    /// </summary>
    [Fact]
    public void OnKeptGroundEnforcesLocationFootprintsWithoutExploredZones()
    {
        var world = new LevelWorld { Height = 10f };
        _scope.WithWorld(world);
        NetworkCutoff.Forget();
        Assert.False(NetworkCutoff.AvoidsAny);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(-8953.523f, 2550.045f), 16f) });

        var inside = new StairPlan
        {
            Reached = true,
            Pieces = { new StairPiece { Kind = StairPieceKind.Filler, Prefab = "blackmarble_2x1x1", Position = new Vector3(-8951.667f, 80.942f, 2567.835f) } },
        };
        var clear = new StairPlan
        {
            Reached = true,
            Pieces = { new StairPiece { Kind = StairPieceKind.Filler, Prefab = "blackmarble_2x1x1", Position = new Vector3(-8951.667f, 80.942f, 2575.0f) } },
        };
        Assert.True(RoadStairRuns.OnKeptGround(inside));
        Assert.False(RoadStairRuns.OnKeptGround(clear));
    }

    /// <summary>
    /// <see cref="RoadNetworkGenerator.InAnotherLocation"/> refuses a crossing whose structure stands on unknown ground
    /// (<see cref="StructureGround.FirstOnUnknownGround"/>) even if the unpreloaded location is listed as one of the road's own
    /// targets, matching <see cref="BridgeStructures.Solve"/> at load time.
    /// </summary>
    [Fact]
    public void ABridgeOnGroundNotKnownIsRefusedByInAnotherLocation()
    {
        var world = new DvergrViaductTests.MistValley();
        _scope.WithWorld(world);
        RoadCrossing c = DvergrViaduct.ValleyCrossing(new Vector2(-24f, 0f), new Vector2(24f, 0f), world, out string why, TestRecord.Current)!;
        Assert.True(c != null, why);
        StructurePiece piece = BridgeStructures.EveryPieceItMayLay(c!, world, TestRecord.Current).First();
        var loc = new Vector2(Mathf.Round(piece.Position.x), Mathf.Round(piece.Position.z));
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(loc, 1f) });
        var plan = new RoadSpatialGrid.PlannedPath(
            new List<Vector2> { new(-40f, 0f), new(40f, 0f) },
            new List<float> { world.GetHeight(-40f, 0f), world.GetHeight(40f, 0f) },
            RoadConstants.RoadWidth, 0f, false)
        {
            Locations = new RoadLocationProtection.Targets(loc, null),
        };

        RoadCrossing? refused = RoadNetworkGenerator.InAnotherLocation(new List<RoadSpatialGrid.PlannedPath> { plan },
            new List<RoadCrossing> { c! }, out Vector2 at, out string reason, TestRecord.Current);
        Assert.Same(c, refused);
        Assert.StartsWith(RoadNetworkGenerator.StructureInAnotherLocation, reason);
        Assert.Empty(BridgeStructures.Solve(c!, world, 1, TestRecord.Current));
    }

    /// <summary>
    /// A Dvergr viaduct laid over a valley 14 m deep, then the valley floor 50 m under its deck (a stored viaduct on ground
    /// deeper than the pier ceiling it was admitted under): its piers are carried down to the floor, and the rule breaks the
    /// deck and pier tops with iron walked and every ornament left out. The viaduct is refused, whole and ruined: no piece
    /// laid, and what falls said.
    /// </summary>
    [Fact]
    public void AViaductWhoseDeckTheRuleBreaksWithEveryRemedyTakenIsRefused()
    {
        var world = new DvergrViaductTests.MistValley();
        _scope.WithWorld(world);
        RoadCrossing c = DvergrViaduct.ValleyCrossing(new Vector2(-24f, 0f), new Vector2(24f, 0f), world, out string why, TestRecord.Current)!;
        Assert.True(c != null, why);
        Assert.NotEmpty(DvergrViaduct.Solve(c!, world, 1, false, out DvergrViaduct.HoldReport known, TestRecord.Current));
        Assert.Empty(known.Falling);

        world.Depth = 50f;
        world.Face = 4f;
        foreach (bool ruin in new[] { false, true })
        {
            List<StructurePiece> laid = DvergrViaduct.Solve(c!, world, 1, ruin, out DvergrViaduct.HoldReport report, TestRecord.Current);
            Assert.Empty(laid);
            Assert.NotEmpty(report.Falling);
            Assert.All(report.Falling, p => Assert.False(DvergrViaduct.IsOrnament(p)));
        }
    }

    /// <summary>
    /// Ground not known under a viaduct has one reader (docs/OWNERS.md, ground readers): the viaduct's own solve reads the
    /// finished ground's vertices exactly (StructureGround.Vertices) and asks StructureGround.FirstOnUnknownGround of them,
    /// as BridgeStructures.Solve does. The viaduct the rule refuses (its valley 50 m deep under the deck), with a location's
    /// ground not read yet one vertex past the vertices its pieces stand on: every vertex its pieces stand on is known, so
    /// it is read, refused, and nothing is laid, nor does it wait. The viaduct reads its vertices exactly, as the bridge's
    /// solve does, not through the mesh between them (where a known vertex beside the unknown one would read as not known
    /// and the viaduct would return its pieces unread while the bridge's solve laid it).
    /// </summary>
    [Fact]
    public void AViaductTheRuleRefusesBesideGroundNotKnownIsRefusedNotLaid()
    {
        var world = new DvergrViaductTests.MistValley();
        _scope.WithWorld(world);
        RoadCrossing c = DvergrViaduct.ValleyCrossing(new Vector2(-24f, 0f), new Vector2(24f, 0f), world, out string why, TestRecord.Current)!;
        Assert.True(c != null, why);
        // The last row of vertices along +z that its pieces stand on (its deck's edge, as wide however deep the valley):
        // the vertex one further, over the middle of that row, is in a location whose ground is not read yet.
        List<StructurePiece> laid = DvergrViaduct.SolveComplete(c!, world, 1, TestRecord.Current);
        int z = laid.Max(p => Mathf.CeilToInt(p.Position.z + StructureGround.HeldReach)) + 1;
        int x = Mathf.RoundToInt(laid.Where(p => Mathf.CeilToInt(p.Position.z + StructureGround.HeldReach) + 1 == z)
            .OrderBy(p => Mathf.Abs(p.Position.x)).First().Position.x);
        // Stored as a viaduct (its kind saved with the network), then the valley under it 50 m deep.
        c!.Kit = BridgeStructures.Kit.DvergrViaduct;
        world.Depth = 50f;
        world.Face = 4f;
        Assert.Equal(BridgeStructures.Kit.DvergrViaduct, BridgeStructures.KitFor(c, world, TestRecord.Current));
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(x, z), 0.4f) });
        Func<int, int, float> vertices = StructureGround.Vertices(world, TestRecord.Current);
        Assert.True(float.IsNaN(vertices(x, z)));
        Assert.False(float.IsNaN(vertices(x, z - 1)));

        Assert.Empty(BridgeStructures.Solve(c, world, 1, TestRecord.Current));
        foreach (bool ruin in new[] { false, true })
        {
            Assert.Empty(DvergrViaduct.Solve(c, world, 1, ruin, out DvergrViaduct.HoldReport report, TestRecord.Current));
            Assert.NotEmpty(report.Falling);
        }
    }

    /// <summary>
    /// A viaduct the support rule refuses is a deck built in no kit (BridgeStructures.BuiltInNoKit asks the viaduct's own
    /// verdict, DvergrViaduct.Refuses), so no road is stored up to it: the one list of a road's refusals
    /// (RoadNetworkGenerator.BuiltRoadRefusal, through WithNoKit) refuses a road over it for it, as for a bridge no kit
    /// stands in. The same viaduct over its 14 m valley stands and refuses nothing. The viaduct kit is not its kit
    /// unconditionally (BridgeStructures.KitAmong), so no road is stored to the rim with nothing laid.
    /// </summary>
    [Fact]
    public void AViaductTheRuleRefusesRefusesItsRoadAsADeckWithNoKit()
    {
        var world = new DvergrViaductTests.MistValley();
        _scope.WithWorld(world);
        RoadCrossing c = DvergrViaduct.ValleyCrossing(new Vector2(-24f, 0f), new Vector2(24f, 0f), world, out string why, TestRecord.Current)!;
        Assert.True(c != null, why);
        c!.Kit = BridgeStructures.Kit.DvergrViaduct;
        var plans = new List<RoadSpatialGrid.PlannedPath>();
        Assert.False(BridgeStructures.BuiltInNoKit(c, world, TestRecord.Current));
        Assert.Null(RoadNetworkGenerator.BuiltRoadRefusal(plans, new List<RoadCrossing> { c }, out _, TestRecord.Current));

        world.Depth = 50f;
        world.Face = 4f;
        Assert.Empty(BridgeStructures.Solve(c, world, world.GetSeed(), TestRecord.Current));
        string? refused = RoadNetworkGenerator.BuiltRoadRefusal(plans, new List<RoadCrossing> { c }, out Vector2 at, TestRecord.Current);
        Assert.True(refused != null && refused.StartsWith(RoadNetworkGenerator.DeckWithNoKit), refused ?? "not refused");
        Assert.Equal(c.Center, at);
        Assert.True(BridgeStructures.BuiltInNoKit(c, world, TestRecord.Current));
    }

    /// <summary>The stone kit's reference crossing (StoneBridgeTests): 20 m along +x over a bed 28 m down at its middle, the
    /// walking surface at 34.83 m.</summary>
    private (RoadCrossing c, StoneBridgeTests.ReferenceWorld w) StoneReference()
    {
        var w = new StoneBridgeTests.ReferenceWorld();
        _scope.WithWorld(w);
        var c = RoadCrossing.Between(new Vector2(-10f, 0f), new Vector2(10f, 0f), 28f, new Vector2(0f, 0f), 0f, CrossingKind.Bridge);
        c.WaterLevel = 34.83f - BridgeLayout.DeckFreeboard;
        return (c, w);
    }

    /// <summary>The seeds, of the first <paramref name="seeds"/>, whose draw among the kits that fit is the stone kit
    /// (BridgeLayout.PickKit, the one draw).</summary>
    private static List<int> StoneDraws(RoadCrossing c, StoneBridgeTests.ReferenceWorld w, int seeds)
    {
        var drawn = new List<int>();
        for (int seed = 1; seed <= seeds; seed++)
        {
            w.Seed = seed;
            if (BridgeLayout.PickKit(c, seed, BridgeStructures.KitsThatFit(c, w, TestRecord.Current)) == BridgeStructures.Kit.Stone) drawn.Add(seed);
        }
        return drawn;
    }

    /// <summary>
    /// Ground not known is never a verdict (docs/OWNERS.md, ground readers): a stone bridge whose inner piers stand on a location's
    /// ground not read yet (a location placed after its roads under the middle of the crossing) is not read by the support rule,
    /// so the stone kit's estimate stands and the seeded draw keeps it, on every path that asks the kit (the kit, the solve's
    /// pieces, the kit saved at the first build), and its record says why it was not read. Once that ground is read, the
    /// same crossing is read by the rule and its record said again.
    /// </summary>
    [Fact]
    public void AStoneBridgeOnGroundNotKnownKeepsItsDrawnKitAndSaysItWasNotRead()
    {
        var (c, w) = StoneReference();
        List<int> drawn = StoneDraws(c, w, 30);
        Assert.NotEmpty(drawn);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 0f), 6f) });
        Assert.True(float.IsNaN(StructureGround.At(w, TestRecord.Current)(new Vector2(3f, 0f))));
        Assert.True(BridgeLayout.StoneFits(c, w, TestRecord.Current));
        Assert.Equal(drawn, StoneDraws(c, w, 30));
        var lines = new List<string>();
        BepInEx.Logging.ManualLogSource.Captured = lines;
        try
        {
            w.Seed = drawn[0];
            BridgeStructures.Kit? kit = BridgeStructures.KitFor(c, w, TestRecord.Current);
            Assert.True(kit == BridgeStructures.Kit.Stone, $"{kit}: {string.Join(" | ", lines)}");
            Assert.All(BridgeStructures.Solve(c, w, w.Seed, TestRecord.Current), p => Assert.Equal(BridgeStructures.Kit.Stone, p.Kit));
            string record = Assert.Single(lines, l => l.Contains("[SUPPORT] Stone"));
            Assert.Contains("estimate fits", record);
            Assert.Contains("full not read (ground not known under its piece at", record);
            Assert.Contains("response built", record);

            RoadLocationProtection.Reset();
            Assert.False(float.IsNaN(StructureGround.At(w, TestRecord.Current)(new Vector2(3f, 0f))));
            Assert.Equal(BridgeStructures.Kit.Stone, BridgeStructures.KitFor(c, w, TestRecord.Current));
            Assert.Contains(lines, l => l.Contains("[SUPPORT] Stone") && l.Contains("full holds 0 of"));

            // The kit is saved once the bridge is built on ground known: the drawn stone kit.
            Assert.NotEmpty(BridgeStructures.Solve(c, w, w.Seed, TestRecord.Current));
            Assert.True(BridgeStructures.ChooseKit(c, w, new[] { c }, TestRecord.Current));
            Assert.Equal(BridgeStructures.Kit.Stone, c.Kit);
        }
        finally { BepInEx.Logging.ManualLogSource.Captured = null; }
    }

    /// <summary>The reference crossing's bed under its deck cut down to <paramref name="floor"/> by a road along it (a road cut
    /// under its piers, laid after the bridge's kit was saved): road points levelled at that height down the crossing's middle,
    /// which the terrain writer and every finished-ground reader take the ground to.</summary>
    private static void CutUnderThePiers(float floor)
    {
        var points = new List<Vector2>();
        var heights = new List<float>();
        for (float x = -6f; x <= 6f + 1e-3f; x += 1f) { points.Add(new Vector2(x, 0f)); heights.Add(floor); }
        RoadSpatialGrid.CommitLevelled(points, heights, 8f);
    }

    /// <summary>
    /// A saved stone bridge whose ground is lowered after its kit was saved (a road cut under its piers) and that no record
    /// holds (none saved yet, or forgotten for a respawn) is solved again on the ground as it stands: its piers' courses
    /// stop at the kit's limit short of the cut, and the support rule reads it as at kit choice. The rule breaks it, so it is
    /// built in another kit that fits, read the same way, on every path that asks the kit (the kit, the solve's pieces, the
    /// record saved at its first build), and its record says it was refused in stone: never a stone bridge with its piers stopped
    /// short.
    /// </summary>
    [Fact]
    public void ASavedStoneBridgeOnGroundLoweredSinceIsReadAgainAndBuiltInAnotherKit()
    {
        var (c, w) = StoneReference();
        w.Seed = StoneDraws(c, w, 30)[0];
        Assert.True(BridgeStructures.ChooseKit(c, w, new[] { c }, TestRecord.Current));
        Assert.Equal(BridgeStructures.Kit.Stone, c.Kit);

        CutUnderThePiers(24f);
        Assert.InRange(StructureGround.At(w, TestRecord.Current)(new Vector2(0f, 0f)), 23.9f, 24.1f);
        Assert.False(BridgeLayout.StoneFits(c, w, TestRecord.Current));
        BridgeStructures.SupportCheck stone = BridgeStructures.CheckSupport(c, w, BridgeStructures.Kit.Stone, TestRecord.Current);
        Assert.True(stone.Breaks, BridgeStructures.SupportLine(c, stone, "read"));
        var lines = new List<string>();
        BepInEx.Logging.ManualLogSource.Captured = lines;
        try
        {
            BridgeStructures.Kit? kit = BridgeStructures.KitFor(c, w, TestRecord.Current);
            Assert.True(kit is BridgeStructures.Kit k && k != BridgeStructures.Kit.Stone, $"{kit}: {string.Join(" | ", lines)}");
            Assert.False(BridgeStructures.CheckSupport(c, w, kit!.Value, TestRecord.Current).Breaks);
            string record = Assert.Single(lines, l => l.Contains("[SUPPORT] Stone"));
            Assert.Contains("estimate refuses", record);
            Assert.Contains("full breaks", record);
            Assert.Contains($"response refused, built in {kit}{BridgeStructures.SavedReadAgain}", record);
            List<StructurePiece> pieces = BridgeStructures.Build(c, w, w.Seed, TestRecord.Current);
            Assert.NotEmpty(pieces);
            Assert.All(pieces, p => Assert.Equal(kit, p.Kit));
            // The kit it was built in saved as its pieces go out (BridgeStructures.ChooseKits), and its record laid as saved
            // from now on, read again by nothing.
            Assert.Equal(kit, BuiltBridges.Of(c)!.Kit);
            Assert.True(BridgeStructures.ChooseKits(pieces, w, new[] { c }, TestRecord.Current));
            Assert.Equal(kit, c.Kit);
            Assert.Equal(kit, BridgeStructures.KitFor(c, w, TestRecord.Current));
        }
        finally { BepInEx.Logging.ManualLogSource.Captured = null; BuiltBridges.Reset(); }
    }

    /// <summary>
    /// The known-ground break (the switch-kit remedy driven by a real break, not a fixture on ground not known): the stone
    /// kit's reference crossing, its stone kit saved on the ground it was chosen on (where the rule holds it), then its bed
    /// cut down under its piers by a road (CutUnderThePiers), every vertex under its pieces known. The rule breaks the stone
    /// bridge its saved kit lays (piers stopped at the kit's limit, short of the cut) on every floor, and the builder's one
    /// response (BridgeStructures.Respond) takes its remedies in turn: at 24 m the braced kit drawn next holds, and the
    /// bridge is built in it; at 22 m the braced kit breaks too and the railed one holds; at 20 m every kit that fits breaks
    /// and none is built: no kit, nothing laid, its record says so.
    /// </summary>
    [Theory]
    [InlineData(24f, BridgeStructures.Kit.WoodBraced)]
    [InlineData(22f, BridgeStructures.Kit.WoodRail)]
    [InlineData(20f, null)]
    public void AStoneBridgeBrokenOnKnownGroundTakesTheRemediesInTurn(float floor, BridgeStructures.Kit? expected)
    {
        var (c, w) = StoneReference();
        w.Seed = StoneDraws(c, w, 30)[0];
        Assert.True(BridgeStructures.ChooseKit(c, w, new[] { c }, TestRecord.Current));
        CutUnderThePiers(floor);
        BridgeStructures.SupportCheck stone = BridgeStructures.CheckSupport(c, w, BridgeStructures.Kit.Stone, TestRecord.Current);
        Assert.True(stone.FullRead && !stone.GroundNotKnown && stone.Breaks, BridgeStructures.SupportLine(c, stone, "read"));
        foreach (BridgeStructures.Kit wooden in new[] { BridgeStructures.Kit.WoodBraced, BridgeStructures.Kit.WoodRail })
        {
            BridgeStructures.SupportCheck read = BridgeStructures.CheckSupport(c, w, wooden, TestRecord.Current);
            Assert.True(read.FullRead, BridgeStructures.SupportLine(c, read, "read"));
            // Each kit the response passes over breaks; the one it builds in holds.
            if (wooden == expected) Assert.True(read.Holds, BridgeStructures.SupportLine(c, read, "read"));
            else if (expected == null || wooden == BridgeStructures.Kit.WoodBraced) Assert.True(read.Breaks, BridgeStructures.SupportLine(c, read, "read"));
        }
        var lines = new List<string>();
        BepInEx.Logging.ManualLogSource.Captured = lines;
        try
        {
            Assert.Equal(expected, BridgeStructures.KitFor(c, w, TestRecord.Current));
            string record = Assert.Single(lines, l => l.Contains("[SUPPORT] Stone"));
            Assert.Contains(expected is BridgeStructures.Kit k ? $"response refused, built in {k}" : "response refused, no kit", record);
            // A server's owner is told that it is not built once it is planned in the published network, once; a search that only
            // asks its kit tells nothing.
            int Told() => lines.FindAll(l => l.Contains("[BRIDGES] bridge (") && l.Contains("not built: ")).Count;
            BridgeStructures.ForgetTold();
            // Told though pieces of the same bridge were told missing before.
            ((HashSet<(Vector2, Vector2, bool)>)typeof(BridgeStructures).GetField("s_told", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .GetValue(null)!).Add((c.FromBank, c.ToBank, false));
            BridgeStructures.TellLacks(new[] { c });
            Assert.Equal(0, Told());
            BridgeStructures.PlannedPieces(c, w, w.Seed, TestRecord.Current);
            Assert.Equal(0, Told());
            // Nor while roads join the network that may yet be taken back.
            BridgeStructures.HoldTelling = true;
            try { BridgeStructures.TellLacks(new[] { c }); }
            finally { BridgeStructures.HoldTelling = false; }
            Assert.Equal(0, Told());
            BridgeStructures.TellLacks(new[] { c });
            Assert.Equal(expected == null ? 1 : 0, Told());
            BridgeStructures.PlannedPieces(c, w, w.Seed, TestRecord.Current);
            BridgeStructures.TellLacks(new[] { c });
            Assert.Equal(expected == null ? 1 : 0, Told());
            List<StructurePiece> pieces = BridgeStructures.Solve(c, w, w.Seed, TestRecord.Current);
            if (expected == null) Assert.Empty(pieces);
            else Assert.All(pieces, p => Assert.Equal(expected, p.Kit));
        }
        finally { BepInEx.Logging.ManualLogSource.Captured = null; }
    }

    /// <summary>
    /// A saved bridge laid as saved: where its record holds the ground it was solved on, its saved kit is the
    /// kit it is laid in and its pieces are the saved ones, whatever a road cut since would make of the ground; where no
    /// record holds it and the ground is the one its kit was chosen on, the rule reads it again and holds it, so it keeps
    /// its kit.
    /// </summary>
    [Fact]
    public void ASavedBridgeOnTheGroundItWasSolvedOnKeepsItsKit()
    {
        var (c, w) = StoneReference();
        w.Seed = StoneDraws(c, w, 30)[0];
        Assert.True(BridgeStructures.ChooseKit(c, w, new[] { c }, TestRecord.Current));
        Assert.Equal(BridgeStructures.Kit.Stone, BridgeStructures.KitFor(c, w, TestRecord.Current));
        try
        {
            List<StructurePiece> pieces = BridgeStructures.Build(c, w, w.Seed, TestRecord.Current);
            Assert.All(pieces, p => Assert.Equal(BridgeStructures.Kit.Stone, p.Kit));
            Assert.Equal(BridgeStructures.Kit.Stone, BuiltBridges.Of(c)!.Kit);
            // A road cut under it since: the ground its record holds is the ground it was solved on, so it is laid as saved.
            CutUnderThePiers(24f);
            Assert.Equal(BridgeStructures.Kit.Stone, BridgeStructures.KitFor(c, w, TestRecord.Current));
            Assert.Equal(pieces.ConvertAll(p => p.Position), BridgeStructures.PiecesOf(c, w, w.Seed, TestRecord.Current).ConvertAll(p => p.Position));
        }
        finally { BuiltBridges.Reset(); }
    }

    /// <summary>
    /// The calibration record: a selected candidate's cheap estimate and the support rule's reading of the same
    /// pieces, said once to the log for the offline maps tool. A stone draw on the reference crossing: its estimate fits with
    /// none to spare in its tallest footing or pier, the rule holds every piece; a wooden draw: its measured ceiling's margin
    /// beside the rule's reading of its pieces.
    /// </summary>
    [Fact]
    public void ASelectedCandidatesEstimateAndFullReadingAreRecorded()
    {
        var (c, w) = StoneReference();
        int stone = StoneDraws(c, w, 30)[0];
        var lines = new List<string>();
        BepInEx.Logging.ManualLogSource.Captured = lines;
        try
        {
            w.Seed = stone;
            Assert.Equal(BridgeStructures.Kit.Stone, BridgeStructures.KitFor(c, w, TestRecord.Current));
            string record = Assert.Single(lines, l => l.Contains("[SUPPORT] Stone"));
            Assert.Contains("estimate fits", record);
            Assert.Contains("full holds 0 of", record);
            Assert.Contains("response built", record);

            var (wooden, ww) = StoneReference();
            for (ww.Seed = 1; BridgeLayout.PickKit(wooden, ww.Seed, BridgeStructures.KitsThatFit(wooden, ww, TestRecord.Current)) == BridgeStructures.Kit.Stone; ww.Seed++)
                Assert.True(ww.Seed < 200, "no seed in 200 draws a wooden kit");
            BridgeStructures.Kit? kit = BridgeStructures.KitFor(wooden, ww, TestRecord.Current);
            Assert.Contains(lines, l => l.Contains($"[SUPPORT] {kit}") && l.Contains("m under the measured ceiling") && l.Contains("full holds 0 of"));
        }
        finally { BepInEx.Logging.ManualLogSource.Captured = null; }
    }

    /// <summary>
    /// A bounded replay of candidates the stone kit's estimate refuses (its pessimistic errors): the reference
    /// crossing over a bed 3, 4 and 6 m lower (ten, eleven and thirteen pier courses, past the estimate's nine), each laid with
    /// no course stopped at the estimate (BridgeLayout.SolveStoneCandidate) and read by the support rule. Recorded as found:
    /// the rule holds every piece of all three (the weakest the railing's top course over an arch, then an arch, at 1.02 of
    /// its least at 6 m), so the estimate is pessimistic here. Evidence for calibrating it, not a change to it.
    /// </summary>
    [Fact]
    public void RefusedStoneCandidatesReplayedThroughTheRuleAreRecordedAsTheyRead()
    {
        foreach (float drop in new[] { 3f, 4f, 6f })
        {
            var (c, w) = StoneReference();
            w.Drop = drop;
            Assert.False(BridgeLayout.StoneFits(c, w, TestRecord.Current));
            int margin = BridgeLayout.StoneFitMargin(c, w, TestRecord.Current)!.Value;
            List<StructurePiece> candidate = BridgeLayout.SolveStoneCandidate(c, w, 1, ruin: false, TestRecord.Current);
            BridgeStructures.SupportCheck read = BridgeStructures.Read(BridgeStructures.Kit.Stone, false, margin, "course(s) or pillar(s) to spare",
                ViaductSupport.Of(w, candidate, TestRecord.Current));
            Assert.True(read.Holds, $"drop {drop}: {BridgeStructures.SupportLine(c, read, "replayed")}");
            Assert.Contains("estimate pessimistic", BridgeStructures.SupportLine(c, read, "replayed"));
        }
    }

    /// <summary>
    /// Planning-time location protection for dressed staircase pieces: when a staircase's walking
    /// pieces stand clear of a location's footprint, a dressed parapet piece (outside the walking edge) reaching into it,
    /// unpreloaded (its ground never published) or a bystander, is let clip it and recorded (NetworkGround.ClipsOf into the clips asked for, a
    /// [DRESSCLIP] line once built); a dressed cornice support stepping into an unpreloaded location is still refused by
    /// <see cref="StairStructures.Refusal"/> as in a location its road does not go to (<see cref="NetworkGround.StructureRefusal"/>,
    /// asked before ground not known).
    /// </summary>
    [Fact]
    public void StaircaseRefusalLetsAParapetClipALocationButRefusesASupportThere()
    {
        NetworkGround.ForgetClips();
        // 1) Parapet piece extending outside the walking edge into an unpreloaded location:
        //    Single 2 m black marble stair at (0, 10, 1) climbing +z (x in [-1, 1], z in [0, 2]).
        //    Its walking piece's VerticesUnder covers x in [-1, 1], z in [0, 2].
        //    Its east parapet blackmarble_base_1 sits at (1.5, 11, 1), whose VerticesUnder reaches x = 3.
        var flat = new LevelWorld { Height = 10f };
        _scope.WithWorld(flat);
        var bmRun = new StairRun { From = new Vector2(0f, 0f), To = new Vector2(0f, 2f), Width = StairLayout.PieceRun, Kit = StairKit.BlackMarble };
        bmRun.Pieces.Add(new StructurePiece
        {
            Kind = StructurePieceKind.StairStep, Prefab = StairKit.BlackMarble.Stair,
            Position = new Vector3(0f, 10f, 1f), YawDegrees = 180f,
        });
        // Unpreloaded location centred at (4.5, 1.0) radius 1.6: vertex (3, 1) is inside (dist 1.5 <= 1.6),
        // while every walking vertex x in [-1, 1] is at distance >= 3.5 (outside).
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(4.5f, 1f), 1.6f) });
        Assert.Null(StairStructures.UnknownGround(bmRun, StructureGround.Vertices(flat, TestRecord.Current)));
        var clips = new List<NetworkGround.Clip>();
        Assert.Null(StairStructures.Refusal(bmRun, flat, out _, TestRecord.Current, clips: clips));
        Assert.NotEmpty(clips);
        Assert.All(clips, c => Assert.True(c.Piece.Railing && StairRailing.IsParapet(c.Piece.Prefab), c.Piece.Prefab));
        NetworkGround.Keep(new[] { new NetworkGround.Clipped(NetworkGround.ClipName(bmRun), clips) });
        List<string> lines = NetworkGround.ClipLines(new[] { NetworkGround.ClipName(bmRun) }, _ => null);
        Assert.Equal(clips.Count + 1, lines.Count);
        Assert.All(lines.Take(clips.Count), l => Assert.Contains("in location ? at (4.5, 1.0) r=1.6", l));
        Assert.StartsWith(NetworkGround.ClipTag, lines[lines.Count - 1]);
        NetworkGround.ForgetClips();

        // 2) Bystander preloaded location (ground published, NOT in ownRoads targets): refused via NetworkGround.StructureRefusal.
        var locCentre = new Vector2(4.5f, 1f);
        PlacedLocations.Remember(new PlacedLocationRecord
        {
            Prefab = "Mistlands_DvergrTownEntrance1", Centre = locCentre, Root = 10f,
            X0 = 2, Z0 = -2, W = 6, H = 6,
        });
        PlacedLocations.Prepare((x, z) => flat.GetHeight(x, z), TestRecord.Current);
        try
        {
            clips.Clear();
            Assert.Null(StairStructures.Refusal(bmRun, flat, out _, TestRecord.Current, clips: clips));
            Assert.NotEmpty(clips);

            // Same preloaded location listed as the road's own target: accepted, nothing clipped.
            var targetPath = new RoadSpatialGrid.PlannedPath(
                new List<Vector2> { new(0f, 0f), new(0f, 2f) }, new List<float> { 10f, 11f },
                RoadConstants.RoadWidth, 0f, false)
            {
                Locations = new RoadLocationProtection.Targets(null, locCentre),
            };
            clips.Clear();
            Assert.Null(StairStructures.Refusal(bmRun, flat, out _, TestRecord.Current, ownRoads: new[] { targetPath }, clips: clips));
            Assert.Empty(clips);
        }
        finally
        {
            PlacedLocations.Reset();
        }

        // 3) Cornice support stepping into a steep cliff into an unpreloaded location beyond the walking pieces:
        var cliff = new SlopeWorld { Base = 40f, SlopeX = 2f, SlopeZ = 0.5f };
        _scope.WithWorld(cliff);
        StairPlan cliffPlan = StairLayout.LayFlight(new Vector2(0f, 0f), 46f, new[] { 0f, 0f }, StairKit.BlackMarble,
            (x, z) => cliff.GetHeight(x, z), new[] { StairPieceKind.Stair, StairPieceKind.Stair }, StairLayout.PieceRun);
        StairRun cliffRun = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 4f), cliffPlan.Width, cliffPlan, StairKit.BlackMarble);
        // First confirm the cliff stair dresses with cornices stepping east (+x) past the walking piece and passes with no location.
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        Assert.Null(StairStructures.Refusal(cliffRun, cliff, out _, TestRecord.Current));
        List<StructurePiece> dressedCliff = StairKit.BlackMarble.Dress(cliffRun, (x, z) => cliff.GetHeight(x, z),
            StructureGround.Vertices(cliff, TestRecord.Current), weathered: false);
        StructurePiece farCornice = dressedCliff.Where(p => p.Kind == StructurePieceKind.StairSupport && p.Prefab == "blackmarble_out_1")
            .OrderByDescending(p => p.Position.x).First();
        Assert.True(farCornice.Position.x >= 1.9f, $"expected cornice stepping east into cliff, got {farCornice.Position}");

        // Put an unpreloaded location catching the far cornice's footprint (VerticesUnder reaches farCornice.x + 1)
        // while staying clear of walking pieces (x in [-1, 1]) and parapet (x = 1.5, VerticesUnder reaches 3).
        Vector2 statueCentre = new(farCornice.Position.x + 2.5f, farCornice.Position.z);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(statueCentre, 1.6f) });
        Assert.Null(StairStructures.UnknownGround(cliffRun, StructureGround.Vertices(cliff, TestRecord.Current)));
        string? corniceRefused = StairStructures.Refusal(cliffRun, cliff, out Vector2 corniceAt, TestRecord.Current);
        Assert.True(corniceRefused != null && corniceRefused.StartsWith(NetworkGround.InALocation, StringComparison.Ordinal),
            corniceRefused ?? "cornice in unpreloaded location was not refused");
        Assert.True(corniceAt.x >= 1.5f, $"expected cornice position x >= 1.5, got {corniceAt}");
    }

    /// <summary>
    /// The lay reads a staircase it hands on as its road's final check does (StairStructures.LocationRefusal, the one owner of
    /// the pieces a staircase lays read against locations): the black marble stair of the fixture above, as a plan, its walk
    /// clear of the location at (4.5, 1) and its parapet in it, passes the lay (RoadStairRuns.OnKeptGround of its span) as
    /// StairStructures.Refusal passes it (a parapet may clip a location); with the location over its
    /// walk, both refuse it. One reader, so the lay never passes what the final check refuses (a road is never lost at the
    /// final check on an island's regeneration).
    /// </summary>
    [Fact]
    public void TheLayReadsAStaircasesParapetInALocationAsItsRoadsFinalCheckDoes()
    {
        var flat = new LevelWorld { Height = 10f };
        _scope.WithWorld(flat);
        var plan = new StairPlan { Kit = StairKit.BlackMarble.Name, Reached = true, Width = StairLayout.PieceRun };
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = StairKit.BlackMarble.Stair, Position = new Vector3(0f, 10f, 1f), YawDegrees = 180f });
        var path = new List<Vector2> { new(0f, 0f), new(0f, 2f) };
        var span = new RoadStairSpan { FromIndex = 0, ToIndex = 1, FromPoint = path[0], FromHeight = 10f, ToPoint = path[1], ToHeight = 11f, Kit = StairKit.BlackMarble, Plan = plan };
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(4.5f, 1f), 1.6f) });
        StairRun run = StairRun.FromPlan(path[0], path[1], plan.Width, plan, StairKit.BlackMarble);
        Assert.Null(StairStructures.Refusal(run, flat, out _, TestRecord.Current));
        Assert.False(RoadStairRuns.OnKeptGround(plan));
        Assert.False(RoadStairRuns.OnKeptGround(span, path, flat, TestRecord.Current));
        // A location over its walk: both refuse it.
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(new Vector2(0f, 1f), 0.4f) });
        string? refused = StairStructures.Refusal(run, flat, out _, TestRecord.Current);
        Assert.True(refused != null && refused.StartsWith(NetworkGround.InALocation, StringComparison.Ordinal), refused ?? "not refused");
        Assert.True(RoadStairRuns.OnKeptGround(span, path, flat, TestRecord.Current));
        // The lay's refusal said (log only): which reading, the piece, where, and the footprint.
        Assert.Equal("its walk or cuts: " + NetworkGround.InALocation + ": its " + StairKit.BlackMarble.Stair + " at (0.0, 1.0), the location at (0, 1) r=0.4",
            RoadStairRuns.KeptGroundRefusal(span, path, flat, TestRecord.Current));
        // With no location there, both pass.
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        Assert.Null(StairStructures.Refusal(run, flat, out _, TestRecord.Current));
        Assert.False(RoadStairRuns.OnKeptGround(span, path, flat, TestRecord.Current));
    }

    /// <summary>
    /// A layout is chosen only where its pieces, as its kit lays them, keep out of every location its road does not go to
    /// (RoadStairRuns.Usable, by the reading the lay hands a staircase on by and its road's final check makes): a staircase
    /// whose first layout, its walk clear, puts a black marble cornice into a small location beside a bank is not laid so, and
    /// its next layout, its walk off the bank and its kit laying nothing there, is taken (the lay does not refuse the
    /// whole staircase). The last mile: the two layouts handed to the layout choice directly, no road searched.
    /// With that location one its road goes to and may enter, the first is chosen.
    /// </summary>
    [Fact]
    public void AStaircaseWhoseFirstLayoutPutsASupportInALocationTakesTheNextLayout()
    {
        var bank = new SlopeWorld { Base = 40f, SlopeX = 2f, SlopeZ = 0.5f };
        _scope.WithWorld(bank);
        Func<float, float, float> ground = (x, z) => bank.GetHeight(x, z);
        StairPlan Flight(float x) => StairLayout.LayFlight(new Vector2(x, 0f), ground(x, 0f) + 6f, new[] { 0f, 0f }, StairKit.BlackMarble,
            ground, new[] { StairPieceKind.Stair, StairPieceKind.Stair }, StairLayout.PieceRun);
        StairPlan first = Flight(0f), next = Flight(-3f);
        first.Reached = next.Reached = true;
        StairRun firstRun = StairRun.FromPlan(new Vector2(0f, 0f), new Vector2(0f, 4f), first.Width, first, StairKit.BlackMarble);
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        StructurePiece cornice = StairKit.BlackMarble.Dress(firstRun, ground, StructureGround.Vertices(bank, TestRecord.Current), weathered: false)
            .Where(p => p.Kind == StructurePieceKind.StairSupport).OrderByDescending(p => p.Position.x).First();
        // A small location past the cornice, clear of the first layout's walk (x in [-1, 1]).
        Vector2 at = new(cornice.Position.x + 2.5f, cornice.Position.z);
        RoadLocationProtection.Set(new[] { new RoadLocationProtection.Footprint(at, 1.6f) });
        Assert.Equal("", RoadStairRuns.Blocked(first, bank, TestRecord.Current));

        var path = new List<Vector2> { new(-1.5f, -2f), new(-1.5f, 6f) };
        var targetsField = typeof(RoadStairRuns).GetField("t_layTargets", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        bool Usable(StairPlan plan, RoadStairRuns.LayRefusal said) => (bool)typeof(RoadStairRuns)
            .GetMethod("Usable", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(null, new object?[] { plan, path, 0, 1, bank, new List<RoadStairSpan>(), null, TestRecord.Current, said, null, null, null })!;
        try
        {
            var said = new RoadStairRuns.LayRefusal();
            Assert.False(Usable(first, said));
            Assert.Equal(RoadStairRuns.Refusal.ExcludedZone, said.Why);
            // The next layout is asked for, and taken.
            Assert.True(RoadStairRuns.FreeLayoutsAsked(first, p => Usable(p, said)));
            Assert.True(Usable(next, said), RoadStairRuns.Said(said.Why));
            // A location its road goes to and may enter (on the preload list, RoadLocationProtection.Enterable): the first is chosen.
            PlacedLocations.Preload(at);
            targetsField.SetValue(null, new RoadLocationProtection.Targets(null, at));
            Assert.True(Usable(first, said), RoadStairRuns.Said(said.Why));
        }
        finally { targetsField.SetValue(null, default(RoadLocationProtection.Targets)); PlacedLocations.Reset(); }
    }

    private sealed class SlopeWorld : WorldGenerator
    {
        public float Base, SlopeX, SlopeZ;
        public override float GetHeight(float wx, float wy) => Base + SlopeX * wx + SlopeZ * wy;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Mistlands;
        public override int GetSeed() => 1;
    }
}
