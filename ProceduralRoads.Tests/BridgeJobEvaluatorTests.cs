using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The player-bridge evaluator's geometry (what is in the way over a deck, which pieces are deck, stairs as ramps, the deck
/// meeting the banks, holes between cross-sections) and the bridge-job monitor's and placement's live paths (the server's
/// object hooks, settled jobs, grace timers, the guard under completed bridges, one crossing match).
/// </summary>
[Collection("RoadStatics")]
public sealed class BridgeJobEvaluatorTests : IDisposable
{
    private const float BankY = 31f;
    private const float Water = 30f;
    private const float Span = 12f;
    private static readonly BridgeJobConfig On = BridgeJobConfig.Default with { Enabled = true };

    private readonly RoadRules? _previousAmbient = RoadRules.AmbientForTests;

    public BridgeJobEvaluatorTests()
    {
        BridgeJobRegistry.Reset();
        BridgeJobRegistry.WorldTimeOverride = null;
        RoadTopologyService.ResetForTests();
    }

    public void Dispose()
    {
        RoadRules.AmbientForTests = _previousAmbient;
        BridgeJobRegistry.Reset();
        BridgeJobRegistry.WorldTimeOverride = null;
        RoadTopologyService.ResetForTests();
#if ROADS_TESTS
        BridgeJobEvaluator.PrefabShapeForTests = null;
        BridgeJobEvaluator.LiveGroundForTests = null;
#endif
    }

    /// <summary>A 12 m job along +x from (0, 0) with both banks' road at <paramref name="fromY"/> / <paramref name="toY"/>.</summary>
    private static BridgeJobRecord Job(float fromY = BankY, float toY = BankY, string id = "bridge_eval_test") =>
        new(id, new Vector3(Span / 2f, BankY, 0f), new Vector3(0f, fromY, 0f), new Vector3(Span, toY, 0f),
            Span, BankY, Water, 1, BridgeJobSelector.TypeRiverBridge, "WoodRail", 1000, 1,
            true, BridgeJobStatus.Open, "", "", 0.0);

    /// <summary>A 2 m wide deck of 2 m floors bank to bank, its top at <paramref name="top"/>.</summary>
    private static List<PlayerBridgePiece> Deck(float top = BankY)
    {
        var deck = new List<PlayerBridgePiece>();
        for (float x = 0f; x < Span; x += 2f)
            deck.Add(new PlayerBridgePiece(new Vector3(x, top - 0.2f, -1f), new Vector3(x + 2f, top, 1f), isWalkable: true, "wood_floor"));
        return deck;
    }

    private static float WoodFloorTop
    {
        get
        {
            Assert.True(BuriedPieces.BoundsOf("wood_floor", out _, out Vector3 max));
            return max.y;
        }
    }

    // ------------------------------------------------------------------ geometry

    [Fact]
    public void AnythingStandingOnTheDeckIsInTheWayButTheDeckItselfNeverIs()
    {
        BridgeJobRecord job = Job();
        Assert.True(BridgeJobEvaluator.Evaluate(job, Deck(), BridgeGround.None).MeetsDefaultSpec);

        // A chest-sized block standing on the deck, its bottom on the deck's top: only 0.5 m clear either side of it.
        var withChest = Deck();
        withChest.Add(new PlayerBridgePiece(new Vector3(5f, BankY, -0.5f), new Vector3(6f, BankY + 0.8f, 0.5f), isWalkable: false, "piece_chest_wood"));
        BridgeEvaluationResult chest = BridgeJobEvaluator.Evaluate(job, withChest, BridgeGround.None);
        Assert.False(chest.MeetsDefaultSpec, chest.Summary);
        Assert.True((chest.FailedRules & BridgeJobEvaluator.RuleHeadroom) != 0);

        // A second floor layered a few centimetres over the deck is part of its level, never in its way.
        var layered = Deck();
        layered.Add(new PlayerBridgePiece(new Vector3(4f, BankY - 0.05f, -1f), new Vector3(6f, BankY + 0.05f, 1f), isWalkable: true, "wood_floor"));
        Assert.True(BridgeJobEvaluator.Evaluate(job, layered, BridgeGround.None).MeetsDefaultSpec);
    }

    [Fact]
    public void ADeckMustMeetBothBanksRoadsWithinAStep()
    {
        // The same deck half a metre over both banks' roads (within the job's heights) floats: no way on or off it.
        BridgeEvaluationResult floating = BridgeJobEvaluator.Evaluate(Job(), Deck(BankY + 0.5f), BridgeGround.None);
        Assert.False(floating.MeetsDefaultSpec, floating.Summary);
        Assert.True((floating.FailedRules & BridgeJobEvaluator.RuleGap) != 0);
        Assert.Contains("does not reach", floating.Summary);
        Assert.NotEmpty(floating.MissingEndpoints);

        // 3 m over them it is out of the job's heights as well: refused along its whole length.
        BridgeEvaluationResult high = BridgeJobEvaluator.Evaluate(Job(), Deck(BankY + 3f), BridgeGround.None);
        Assert.False(high.MeetsDefaultSpec, high.Summary);
        Assert.True((high.FailedRules & BridgeJobEvaluator.RuleOffLine) != 0);
        Assert.NotEmpty(high.MissingEndpoints);

        // Within a step of the road at each bank: met.
        Assert.True(BridgeJobEvaluator.Evaluate(Job(), Deck(BankY + StairLayout.StepUp * 0.5f), BridgeGround.None).MeetsDefaultSpec);

        // A 0.5 m step up off one bank's road: refused at that bank only.
        BridgeEvaluationResult stepUp = BridgeJobEvaluator.Evaluate(Job(toY: BankY - 0.5f), Deck(), BridgeGround.None);
        Assert.False(stepUp.MeetsDefaultSpec);
        Assert.Contains("to bank", stepUp.Summary);
    }

    [Fact]
    public void AHoleThePlayerFitsInAlongTheSpanIsNeverMissedBetweenCrossSections()
    {
        float hole = RoadRockPolicy.PlayerWidth / 2f + 0.1f;
        for (float start = 0.3f; start + hole < Span - 0.3f; start += 0.13f)
        {
            var deck = new List<PlayerBridgePiece>
            {
                new(new Vector3(0f, BankY - 0.2f, -1f), new Vector3(start, BankY, 1f), isWalkable: true, "wood_floor"),
                new(new Vector3(start + hole, BankY - 0.2f, -1f), new Vector3(Span, BankY, 1f), isWalkable: true, "wood_floor"),
            };
            BridgeEvaluationResult r = BridgeJobEvaluator.Evaluate(Job(), deck, BridgeGround.None);
            Assert.False(r.MeetsDefaultSpec, $"a {hole:F2} m hole at {start:F2} m passed: {r.Summary}");
            Assert.True((r.FailedRules & BridgeJobEvaluator.RuleGap) != 0);
        }
    }

    [Fact]
    public void MeasuredPrefabsGiveTheirWalkingSurfaceAndUnknownOnesNone()
    {
        PieceShape floor = Assert.NotNull(BridgeJobEvaluator.MeasuredShape("wood_floor"));
        Assert.True(floor.Walkable);
        Assert.Equal(WoodFloorTop, floor.SurfaceY, 4);
        Assert.Equal(0f, floor.SurfaceSlope.x);
        Assert.Equal(0f, floor.SurfaceSlope.y);

        // A kit stair is its ramp: its foot at its origin's height at local +z, climbing a rise over its run toward local -z.
        PieceShape stair = Assert.NotNull(BridgeJobEvaluator.MeasuredShape(BridgeLayout.StairPrefab));
        Assert.True(stair.Walkable);
        Assert.Equal(StairLayout.PieceRise / 2f, stair.SurfaceY, 4);
        Assert.Equal(-StairLayout.PieceRise / StairLayout.PieceRun, stair.SurfaceSlope.y, 4);
        PieceShape stoneStair = Assert.NotNull(BridgeJobEvaluator.MeasuredShape(StairKit.Stone.Stair));
        Assert.True(stoneStair.Walkable);

        // A pitched beam is walked along its slope; a convex mesh's top is not known, so it is only in the way.
        PieceShape beam = Assert.NotNull(BridgeJobEvaluator.MeasuredShape("wood_beam_26"));
        Assert.True(beam.Walkable);
        Assert.InRange(beam.SurfaceSlope.x, 0.45f, 0.55f);
        PieceShape mesh = Assert.NotNull(BridgeJobEvaluator.MeasuredShape("blackmarble_out_1"));
        Assert.False(mesh.Walkable);

        // A prefab the mod has not measured has no shape here (in game it is read off its own colliders).
        Assert.Null(BridgeJobEvaluator.MeasuredShape("wood_wall"));
        Assert.Null(BridgeJobEvaluator.MeasuredShape("wood_roof"));
    }

    // ------------------------------------------------------------------ live pieces

    private static ValheimWorldScope LiveScope() => new ValheimWorldScope().WithZdos().WithZoneSystem().WithScene().AsServer();

    private static void Generate(BridgeJobRecord job)
    {
        foreach (Vector2s z in BridgeJobEvaluator.CorridorZones(job.FromBank2D, job.ToBank2D))
            ZoneSystem.instance!.Generated.Add(z);
    }

    private static ZDO Place(string prefab, Vector3 position, float yaw = 0f)
    {
        if (ZNetScene.instance!.GetPrefab(prefab) == null) ZNetScene.instance.AddPrefab(prefab);
        ZDO zdo = ZDOMan.instance!.CreateNewZDO(position, prefab.GetStableHashCode());
        zdo.SetRotation(Quaternion.Euler(0f, yaw, 0f));
        zdo.Set(ZDOVars.s_creator, 777L);
        return zdo;
    }

    [Fact]
    public void APieceOfUnknownShapeIsNeverCountedAsDeck()
    {
        using var scope = LiveScope();
        BridgeJobRecord job = Job();
        BridgeJobRegistry.SetAll(new[] { job }, On);
        Generate(job);

        // Chests end to end bank to bank, their tops at the road's height: not a deck.
        for (float x = 1f; x < Span; x += 2f)
            Place("piece_chest_wood", new Vector3(x, BankY - 0.25f, 0f));
        Assert.True(BridgeJobEvaluator.TryEvaluateLive(job, out BridgeEvaluationResult chests, _ => true));
        Assert.False(chests.MeetsDefaultSpec, chests.Summary);

        // The same row of measured floors is.
        foreach (ZDO zdo in ZDOMan.instance!.Zdos.ToList()) ZDOMan.instance.DestroyZDO(zdo);
        ZDOMan.instance.ProcessDestroyed();
        for (float x = 1f; x < Span; x += 2f)
            Place("wood_floor", new Vector3(x, BankY - WoodFloorTop, 0f));
        Assert.True(BridgeJobEvaluator.TryEvaluateLive(job, out BridgeEvaluationResult floors, _ => true));
        Assert.True(floors.MeetsDefaultSpec, floors.Summary);
    }

    [Fact]
    public void AStairInTheSpanIsWalkedAsItsRampBetweenItsFloors()
    {
        using var scope = LiveScope();
        // The far bank's road a stair's rise above the near one's.
        BridgeJobRecord job = Job(toY: BankY + StairLayout.PieceRise);
        BridgeJobRegistry.SetAll(new[] { job }, On);
        Generate(job);

        float top = WoodFloorTop;
        Place("wood_floor", new Vector3(1f, BankY - top, 0f));
        Place("wood_floor", new Vector3(3f, BankY - top, 0f));
        // Its foot at x 4 on the lower floor, climbing toward +x (its local -z turned to +x) to the upper floors at x 6.
        Place(BridgeLayout.StairPrefab, new Vector3(5f, BankY, 0f), yaw: 270f);
        for (float x = 7f; x < Span; x += 2f)
            Place("wood_floor", new Vector3(x, BankY + StairLayout.PieceRise - top, 0f));

        Assert.True(BridgeJobEvaluator.TryEvaluateLive(job, out BridgeEvaluationResult r, _ => true));
        Assert.True(r.MeetsDefaultSpec, r.Summary + "\n" + string.Join("\n", r.SliceLines));
    }

    [Fact]
    public void ServerHearsOfAPieceRemovedInACorridorAndOfNothingElse()
    {
        using var scope = LiveScope();
        BridgeJobRecord job = Job();
        BridgeJobRegistry.SetAll(new[] { job }, On);
        Generate(job);

        var planks = new List<ZDO>();
        for (float x = 1f; x < Span; x += 2f)
            planks.Add(Place("wood_floor", new Vector3(x, BankY - WoodFloorTop, 0f)));
        Assert.True(BridgeJobMonitor.TryAutoCompleteJob(job, autoCompleteEnabled: true, out string why, isZoneLoaded: _ => true, requireServer: false), why);

        // Settled: sweeps leave the completed bridge alone while nothing changes.
        BridgeJobMonitor.Tick(10f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        int settled = BridgeJobMonitor.CompletedEvaluationsForTests;
        BridgeJobMonitor.Tick(20f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(settled, BridgeJobMonitor.CompletedEvaluationsForTests);

        // An object that is no piece (no creator, no marker) in the corridor, and a piece outside every corridor: nothing.
        ZDO item = ZDOMan.instance!.CreateNewZDO(new Vector3(5f, BankY, 0f), "Wood".GetStableHashCode());
        Assert.False(BridgeJobMonitor.NotifyZdoDestroyed(item, currentTime: 30f));
        ZDO far = Place("wood_floor", new Vector3(900f, BankY, 900f));
        Assert.False(BridgeJobMonitor.NotifyZdoDestroyed(far, currentTime: 30f));

        // Demolishing most of the bridge, wherever it happens, is heard and reopens the job.
        for (int i = 0; i < 4; i++)
        {
            Assert.True(BridgeJobMonitor.NotifyZdoDestroyed(planks[i], currentTime: 30f));
            ZDOMan.instance.DestroyZDO(planks[i]);
        }
        ZDOMan.instance.ProcessDestroyed();
        BridgeJobMonitor.Tick(30f + BridgeJobMonitor.DirtyDebounceSeconds, RoadRules.Default, autoCompleteEnabled: true,
            isZoneLoaded: _ => true, requireServer: false);
        Assert.True(BridgeJobMonitor.CompletedEvaluationsForTests > settled);
        Assert.Equal(BridgeJobStatus.Open, BridgeJobRegistry.Snapshot()[0].Status);
    }

    [Fact]
    public void AnOpenJobIsEvaluatedAgainOnlyAfterItsCorridorChanged()
    {
        using var scope = LiveScope();
        BridgeJobRecord job = Job();
        BridgeJobRegistry.SetAll(new[] { job }, On);
        Generate(job);
        Place("wood_floor", new Vector3(1f, BankY - WoodFloorTop, 0f));

        BridgeJobMonitor.Tick(1f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(1, BridgeJobMonitor.UncompletedEvaluationsForTests);
        for (float t = 1f + BridgeJobMonitor.PeriodicSweepInterval; t < 20f; t += BridgeJobMonitor.PeriodicSweepInterval)
            BridgeJobMonitor.Tick(t, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(1, BridgeJobMonitor.UncompletedEvaluationsForTests);

        Place("wood_floor", new Vector3(3f, BankY - WoodFloorTop, 0f));
        Assert.True(BridgeJobMonitor.NotifyPieceChange(new Vector3(3f, BankY, 0f), currentTime: 20f));
        BridgeJobMonitor.Tick(21f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(2, BridgeJobMonitor.UncompletedEvaluationsForTests);
    }

    [Fact]
    public void AnOverdueReopenTimerWhoseCorridorIsNotLoadedIsRetiredNotRetriedEveryFrame()
    {
        using var scope = LiveScope();
        BridgeJobRecord job = Job();
        BridgeJobRegistry.SetAll(new[] { job }, On);
        Generate(job);
        var planks = new List<ZDO>();
        for (float x = 1f; x < Span; x += 2f)
            planks.Add(Place("wood_floor", new Vector3(x, BankY - WoodFloorTop, 0f)));
        Assert.True(BridgeJobMonitor.TryAutoCompleteJob(job, autoCompleteEnabled: true, out _, isZoneLoaded: _ => true, requireServer: false));

        // One plank gone: the bridge mostly stands, so its reopen waits out the grace window.
        ZDOMan.instance!.DestroyZDO(planks[2]);
        ZDOMan.instance.ProcessDestroyed();
        Assert.True(BridgeJobMonitor.NotifyPieceChange(new Vector3(5f, BankY, 0f), currentTime: 1f));
        BridgeJobMonitor.Tick(2f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(1, BridgeJobMonitor.PendingReopenCountForTests);

        // Due while the corridor is not loaded: retired, the job still completed.
        float due = 2f + BridgeJobMonitor.CompletedReopenGraceSeconds + 1f;
        BridgeJobMonitor.Tick(due, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => false, requireServer: false);
        Assert.Equal(0, BridgeJobMonitor.PendingReopenCountForTests);
        Assert.Equal(BridgeJobStatus.Completed, BridgeJobRegistry.Snapshot()[0].Status);

        // Loaded again, the unsettled job is checked again and its grace starts over.
        BridgeJobMonitor.Tick(due + BridgeJobMonitor.PeriodicSweepInterval, RoadRules.Default, autoCompleteEnabled: true,
            isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(1, BridgeJobMonitor.PendingReopenCountForTests);
    }

    // ------------------------------------------------------------------ a network crossing

    private sealed class RiverWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy)
        {
            if (Mathf.Abs(wx) > 220f || Mathf.Abs(wy) > 120f) return 20f;
            float ax = Mathf.Abs(wx);
            if (ax <= 10f) return 26f;
            if (ax >= 14f) return 32f;
            return Mathf.Lerp(26f, 32f, (ax - 10f) / 4f);
        }
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            GetHeight(wx, wy) < RoadConstants.SeaLevel - 2f ? Heightmap.Biome.Ocean : Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width)
        {
            weight = Mathf.Clamp01(1f - Mathf.Abs(wx) / 24f);
            width = weight > 0f ? 48f : 0f;
        }
    }

    /// <summary>A road over one river crossing in the network, and that crossing's job set in the registry.</summary>
    private static (RoadCrossing site, BridgeJobRecord job, RoadRules rules) NetworkJob()
    {
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        RoadNetworkGenerator.MarkLocationsReady();
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        RoadRules rules = RoadRules.Plain with { GradeCap = RoadConstants.DefaultMaxRoadGrade };
        RoadRules.AmbientForTests = rules;
        var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-216, -120), Max = new Vector2(216, 120) };
        for (int x = -27; x <= 27; x++)
            for (int z = -15; z <= 15; z++)
                island.Cells.Add(new Vector2Int(x, z));
        ManualRoads.Commit(ManualRoads.Prepare(rules, new[] { new Vector2(-160, 0), new Vector2(160, 0) }, false, new[] { island }), rules);
        BuiltBridges.Reset();
        StructureAppendQueue.Reset();
        RoadCrossing site = Assert.Single(BridgeLayout.DistinctSites(RoadNetworkGenerator.GetRoadCrossings()), BridgeStructures.HasDeck);
        var cfg = BridgeJobConfig.Default with { MinSpanMeters = 8f, Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        BridgeJobRecord job = Assert.Single(BridgeJobSelector.Select(new[] { site }, WorldGenerator.instance!.GetSeed(), cfg, WorldGenerator.instance, rules));
        BridgeJobRegistry.SetAll(new[] { job }, On);
        return (site, job, rules);
    }

    [Fact]
    public void ARestoredJobsExpectedDeckIsSolvedOnceAndAJobMatchesItsCrossingByTheRegistrysRule()
    {
        using var scope = new ValheimWorldScope().WithWorld(new RiverWorld()).WithZdos().WithZoneSystem().WithScene().AsServer();
        try
        {
            (_, BridgeJobRecord job, _) = NetworkJob();
            Assert.False(BridgeJobEvaluator.HasLiveModBridgePiecesInSpan(job));
            int solves = BridgeJobEvaluator.SiteSolvesForTests;
            for (int i = 0; i < 5; i++) Assert.False(BridgeJobEvaluator.HasLiveModBridgePiecesInSpan(job));
            Assert.Equal(solves, BridgeJobEvaluator.SiteSolvesForTests);

            // A job whose banks are 2 m off the network crossing's is not that crossing's job (BridgeJobRegistry.FindForCrossing).
            Vector3 shift = new(0f, 0f, 2f);
            var shifted = new BridgeJobRecord("bridge_shifted", job.Center + shift, job.FromBank + shift, job.ToBank + shift,
                job.SpanMeters, job.DeckHeight, job.WaterLevel, job.Biome, job.CrossingType, job.Kit, job.Priority, job.IslandId,
                job.LeaveAbutments, BridgeJobStatus.Open, "", "", 0.0);
            BridgeJobRegistry.SetAll(new[] { shifted }, On);
            Assert.False(RoadBridgeJobsApi.TryRestoreBridge(shifted.JobId, "test.mod", forceClear: true, out string reason));
            Assert.Contains("no crossing found", reason);
        }
        finally
        {
            RoadNetworkGenerator.Reset();
        }
    }

    [Fact]
    public void ClearingSpawnedPiecesKeepsOnlyTheCrossingsOwnPiecesUnderACompletedPlayerBridge()
    {
        using var scope = new ValheimWorldScope().WithWorld(new RiverWorld()).WithZdos().WithZoneSystem().WithScene().WithNetwork(server: true);
        try
        {
            (RoadCrossing site, BridgeJobRecord job, RoadRules rules) = NetworkJob();
            Assert.True(RoadBridgeJobsApi.TryCompleteJob(job.JobId, "test.mod", "player1", out string err), err);

            List<StructurePiece> owned = BridgeStructures.JobOwnedPieces(site, WorldGenerator.instance!, WorldGenerator.instance!.GetSeed(), rules);
            StructurePiece post = owned.First(p => p.Kind == StructurePieceKind.Post && !p.Railing);
            ZDO ownPost = ZDOMan.instance!.CreateNewZDO(post.Position, post.Prefab.GetStableHashCode());
            ownPost.Set(StructurePlans.MarkerHash, 1);
            // Another structure's piece standing in the same corridor, and one far outside it.
            Vector2 mid = (job.FromBank2D + job.ToBank2D) * 0.5f;
            ZDO otherInCorridor = ZDOMan.instance.CreateNewZDO(new Vector3(mid.x, job.DeckHeight + 3f, mid.y + 1f), StairKit.Stone.Stair.GetStableHashCode());
            otherInCorridor.Set(StructurePlans.MarkerHash, 1);
            ZDO far = ZDOMan.instance.CreateNewZDO(new Vector3(500f, 31.5f, 500f), "wood_floor".GetStableHashCode());
            far.Set(StructurePlans.MarkerHash, 1);

            Assert.Equal(2, StructurePlacement.ClearSpawnedPieces());
            Assert.DoesNotContain(ownPost, ZDOMan.instance.DestroyQueue);
            Assert.Contains(otherInCorridor, ZDOMan.instance.DestroyQueue);
            Assert.Contains(far, ZDOMan.instance.DestroyQueue);
        }
        finally
        {
            RoadNetworkGenerator.Reset();
        }
    }

    [Fact]
    public void AnOpenJobsClearAreasAreEmittedOnceEachForEveryZoneTheyReach()
    {
        using var scope = LiveScope();
        // A span across a zone border: its areas centred in one zone reach into the other.
        float border = RoadConstants.HalfZoneSize;
        var job = new BridgeJobRecord("bridge_border", new Vector3(border, BankY, 0f), new Vector3(border - 6f, BankY, 0f),
            new Vector3(border + 6f, BankY, 0f), Span, BankY, Water, 1, BridgeJobSelector.TypeRiverBridge, "WoodRail", 1000, 1,
            false, BridgeJobStatus.Open, "", "", 0.0);
        BridgeJobRegistry.SetAll(new[] { job }, On);

        Vector2s left = ZoneSystem.GetZone(new Vector3(border - 1f, 0f, 0f));
        Vector2s right = ZoneSystem.GetZone(new Vector3(border + 1f, 0f, 0f));
        Assert.NotEqual(left, right);
        foreach (Vector2s zone in new[] { left, right })
        {
            var areas = new List<(Vector3 centre, float radius)>();
            BridgeStructures.AddJobClearAreas(zone, areas);
            Assert.NotEmpty(areas);
            Assert.Equal(areas.Count, areas.Select(a => a.centre).Distinct().Count());
            Assert.Contains(areas, a => ZoneSystem.GetZone(a.centre) != zone);
        }
        // The bridge source adds none of its own: the job's areas have one emitter.
        var fromSource = new List<(Vector3 centre, float radius)>();
        new BridgeStructures().AddClearAreas(new List<StructurePiece> { new() { Position = new Vector3(border, BankY, 0f) } }, fromSource);
        Assert.Empty(fromSource);
    }

    // ------------------------------------------------------------------ where the job expects its deck, and its holes

    /// <summary>The evaluation with no ground standing in the corridor (the geometry tests' water under the whole span).</summary>
    private static BridgeEvaluationResult Eval(BridgeJobRecord job, IReadOnlyList<PlayerBridgePiece> pieces) =>
        BridgeJobEvaluator.Evaluate(job, pieces, BridgeGround.None);

    /// <summary>A deck of 2 m floors bank to bank, <paramref name="width"/> wide across, its middle <paramref name="across"/>
    /// off the job's line, each floor turned by <paramref name="turn"/>.</summary>
    private static List<PlayerBridgePiece> DeckAt(float across, float width, Quaternion turn)
    {
        var deck = new List<PlayerBridgePiece>();
        for (float x = 1f; x < Span; x += 2f)
            deck.Add(new PlayerBridgePiece(new Vector3(x, BankY - 0.1f, across), turn,
                new Vector3(-1f, -0.1f, -width / 2f), new Vector3(1f, 0.1f, width / 2f), isWalkable: true, "wood_floor"));
        return deck;
    }

    [Fact]
    public void ADeckShiftedOffTheJobsLineOrTurnedOffItsHeadingFails()
    {
        BridgeJobRecord job = Job();
        Assert.True(Eval(job, DeckAt(0f, 2f, Quaternion.identity)).MeetsDefaultSpec);

        // Shifted 1 m to the side: a 2 m deck, and a deck as wide as the job's own, both fail.
        foreach (float width in new[] { 2f, 2f * BridgeLayout.DeckHalfWidth })
        {
            BridgeEvaluationResult shifted = Eval(job, DeckAt(1f, width, Quaternion.identity));
            Assert.False(shifted.MeetsDefaultSpec, $"a {width} m deck 1 m off the line passed: {shifted.Summary}");
        }
        // Within the tolerance to the side, and a wide deck covering the job's width: both pass.
        Assert.True(Eval(job, DeckAt(BridgeJobEvaluator.DeckSideTolerance * 0.8f, 2f, Quaternion.identity)).MeetsDefaultSpec);
        Assert.True(Eval(job, DeckAt(0f, 8f, Quaternion.identity)).MeetsDefaultSpec);

        // Tilted 30 degrees either way: fails. Turned a quarter turn (the same square floor) or a snapped piece's rounding off:
        // passes.
        foreach (Quaternion turn in new[] { Quaternion.Euler(30f, 0f, 0f), Quaternion.Euler(0f, 0f, 30f) })
        {
            BridgeEvaluationResult tilted = Eval(job, DeckAt(0f, 2f, turn));
            Assert.False(tilted.MeetsDefaultSpec, $"a deck turned {turn.eulerAngles} passed: {tilted.Summary}");
        }
        Assert.True(Eval(job, DeckAt(0f, 2f, Quaternion.Euler(0f, 90f, 0f))).MeetsDefaultSpec);
        Assert.True(Eval(job, DeckAt(0f, 2f, Quaternion.Euler(0.5f, 0.5f, 0.5f))).MeetsDefaultSpec);

        // Level floors on the world grid across a crossing laid 22.5 degrees off it, laid a floor past each bank: a deck, read
        // from the floors' footprints.
        Quaternion grid = Quaternion.Euler(0f, 22.5f, 0f);
        List<PlayerBridgePiece> gridDeck = DeckAt(0f, 4f, grid);
        foreach (float x in new[] { -1f, Span + 1f })
            gridDeck.Add(new PlayerBridgePiece(new Vector3(x, BankY - 0.1f, 0f), grid,
                new Vector3(-1f, -0.1f, -2f), new Vector3(1f, 0.1f, 2f), isWalkable: true, "wood_floor"));
        BridgeEvaluationResult gridFloors = Eval(job, gridDeck);
        Assert.True(gridFloors.MeetsDefaultSpec, gridFloors.Summary);
        Assert.Equal(0, gridFloors.FailedRules & BridgeJobEvaluator.RuleOffLine);
    }

    [Fact]
    public void ADeckHumpedFarOverTheJobsHeightsFails()
    {
        // Ramps up from each bank's road to a level middle: a walkable deck all the way.
        List<PlayerBridgePiece> Humped(float rise)
        {
            float slope = rise / 4f;
            var up = new PieceShape(new Vector3(-2f, -rise / 2f - 0.2f, -1f), new Vector3(2f, rise / 2f, 1f), true, 0f, new Vector2(slope, 0f));
            var down = new PieceShape(up.LocalMin, up.LocalMax, true, 0f, new Vector2(-slope, 0f));
            return new List<PlayerBridgePiece>
            {
                new(new Vector3(2f, BankY + rise / 2f, 0f), Quaternion.identity, up, "ramp"),
                new(new Vector3(6f, BankY + rise - 0.1f, 0f), Quaternion.identity,
                    PieceShape.Flat(new Vector3(-2f, -0.1f, -1f), new Vector3(2f, 0.1f, 1f)), "wood_floor"),
                new(new Vector3(10f, BankY + rise / 2f, 0f), Quaternion.identity, down, "ramp"),
            };
        }
        BridgeEvaluationResult low = Eval(Job(), Humped(0.8f));
        Assert.True(low.MeetsDefaultSpec, low.Summary + "\n" + string.Join("\n", low.SliceLines));
        BridgeEvaluationResult high = Eval(Job(), Humped(2f));
        Assert.False(high.MeetsDefaultSpec, high.Summary);
    }

    [Fact]
    public void AHoleIsReportedAtItsExactLengthBetweenThePiecesThatStand()
    {
        const float tolerance = 2f * BridgeJobEvaluator.HoleEdgePrecision;
        foreach (float start in new[] { 4f, 3.3f, 5.05f })
        {
            foreach (float length in new[] { 2f, 4f })
            {
                var deck = new List<PlayerBridgePiece>
                {
                    new(new Vector3(0f, BankY - 0.2f, -1f), new Vector3(start, BankY, 1f), isWalkable: true, "wood_floor"),
                    new(new Vector3(start + length, BankY - 0.2f, -1f), new Vector3(Span, BankY, 1f), isWalkable: true, "wood_floor"),
                };
                BridgeEvaluationResult r = Eval(Job(), deck);
                Assert.False(r.MeetsDefaultSpec);
                Assert.Equal(2, r.MissingEndpoints.Length);
                Assert.InRange(r.MissingEndpoints[0].x, start - tolerance, start + tolerance);
                Assert.InRange(r.MissingEndpoints[1].x, start + length - tolerance, start + length + tolerance);
                float reported = Vector3.Distance(r.MissingEndpoints[0], r.MissingEndpoints[1]);
                Assert.True(Mathf.Abs(reported - length) <= tolerance, $"a {length} m hole at {start} m reported as {reported:F3} m");
            }
        }

        // A deck stopping 2 m short of the far bank: the hole runs on to the bank.
        var shortDeck = new List<PlayerBridgePiece>
        {
            new(new Vector3(0f, BankY - 0.2f, -1f), new Vector3(Span - 2f, BankY, 1f), isWalkable: true, "wood_floor"),
        };
        BridgeEvaluationResult end = Eval(Job(), shortDeck);
        Assert.Equal(2, end.MissingEndpoints.Length);
        Assert.InRange(end.MissingEndpoints[0].x, Span - 2f - tolerance, Span - 2f + tolerance);
        Assert.InRange(end.MissingEndpoints[1].x, Span - tolerance, Span + tolerance);
    }

    [Fact]
    public void AClaimedJobWaitsForItsClaimerAndCompletesItselfOnlyOnceTheClaimIsReleased()
    {
        using var scope = LiveScope();
        BridgeJobRecord job = Job();
        BridgeJobRegistry.SetAll(new[] { job }, On);
        Generate(job);
        Assert.True(BridgeJobRegistry.TryClaim(job.JobId, "quest.pays", "hero_1", out _, requireServer: false));
        for (float x = 1f; x < Span; x += 2f)
            Place("wood_floor", new Vector3(x, BankY - WoodFloorTop, 0f));

        // A finished bridge under a claim: Roads never completes it, by a piece change, by a sweep or when asked.
        Assert.True(BridgeJobMonitor.NotifyPieceChange(new Vector3(5f, BankY, 0f), currentTime: 1f));
        for (float t = 2f; t < 20f; t += BridgeJobMonitor.PeriodicSweepInterval)
            BridgeJobMonitor.Tick(t, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.False(BridgeJobMonitor.TryAutoCompleteJob(BridgeJobRegistry.Snapshot()[0], autoCompleteEnabled: true, out string why,
            isZoneLoaded: _ => true, requireServer: false));
        Assert.Contains("quest.pays", why);
        Assert.Equal(BridgeJobStatus.Claimed, BridgeJobRegistry.Snapshot()[0].Status);

        // The claim released: the next sweep completes it.
        Assert.True(BridgeJobRegistry.TryAbandon(job.JobId, "quest.pays", out _, requireServer: false));
        BridgeJobMonitor.Tick(20f + BridgeJobMonitor.PeriodicSweepInterval, RoadRules.Default, autoCompleteEnabled: true,
            isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(BridgeJobStatus.Completed, BridgeJobRegistry.Snapshot()[0].Status);

        // Claimed again after a reopen, the claimer completes it itself.
        Assert.True(BridgeJobRegistry.TryReopen(job.JobId, "test", out _, requireServer: false));
        Assert.True(BridgeJobRegistry.TryClaim(job.JobId, "quest.pays", "hero_1", out _, requireServer: false));
        Assert.True(BridgeJobRegistry.TryComplete(job.JobId, "quest.pays", "hero_1", out string err, requireServer: false), err);
        BridgeJobRecord done = BridgeJobRegistry.Snapshot()[0];
        Assert.Equal(BridgeJobStatus.Completed, done.Status);
        Assert.Equal("quest.pays", done.OwnerModGuid);
        Assert.Equal("hero_1", done.AssigneeId);
    }
    // ------------------------------------------------------------------ the ground over the deck

    [Fact]
    public void ADeckBuriedInRaisedGroundFailsAndGroundNotReadGivesNoVerdict()
    {
        BridgeJobRecord job = Job();
        Assert.True(BridgeJobEvaluator.Evaluate(job, Deck(), BridgeGround.Flat(Water - 2f)).MeetsDefaultSpec);

        // Ground raised over the deck's middle buries it there, however high it stands.
        foreach (float over in new[] { 0.5f, RoadRockPolicy.DeckHeadroom + 1f })
        {
            BridgeEvaluationResult buried = BridgeJobEvaluator.Evaluate(job, Deck(), BridgeGround.RaisedBetween(4f, 8f, BankY + over, Water - 2f));
            Assert.False(buried.MeetsDefaultSpec, buried.Summary);
            Assert.True(buried.Decided);
            Assert.True((buried.FailedRules & BridgeJobEvaluator.RuleBuried) != 0);
        }
        // Ground up to the deck's top, within the deck's own clip, is no burial.
        Assert.True(BridgeJobEvaluator.Evaluate(job, Deck(),
            BridgeGround.RaisedBetween(4f, 8f, BankY + RoadCrossingDetector.DeckClip * 0.5f, Water - 2f)).MeetsDefaultSpec);

        // Ground not read over part of the span: a deck that passes everywhere else has no verdict; a deck with a hole fails.
        BridgeEvaluationResult unread = BridgeJobEvaluator.Evaluate(job, Deck(), BridgeGround.ReadBefore(6f, Water - 2f));
        Assert.False(unread.MeetsDefaultSpec);
        Assert.False(unread.Decided);
        BridgeEvaluationResult holed = BridgeJobEvaluator.Evaluate(job, Deck().GetRange(0, 3), BridgeGround.ReadBefore(6f, Water - 2f));
        Assert.False(holed.MeetsDefaultSpec);
        Assert.True(holed.Decided);
    }

    [Fact]
    public void TheBanksLipIsNoBurialAndGroundPastTheBanksLeavesThePassDecided()
    {
        BridgeJobRecord job = Job();

        // A deck a step under the bank's road, with the bank's lip standing over its first metre: no burial. The same ground
        // over the middle of the span buries it.
        float lip = BankY + 0.1f, lowDeck = BankY - StairLayout.StepUp;
        BridgeEvaluationResult underLip = BridgeJobEvaluator.Evaluate(job, Deck(lowDeck), BridgeGround.RaisedBetween(-1f, 1f, lip, Water - 2f));
        Assert.True(underLip.MeetsDefaultSpec, underLip.Summary);
        BridgeEvaluationResult underMound = BridgeJobEvaluator.Evaluate(job, Deck(lowDeck), BridgeGround.RaisedBetween(5f, 7f, lip, Water - 2f));
        Assert.True((underMound.FailedRules & BridgeJobEvaluator.RuleBuried) != 0, underMound.Summary);

        // Ground not read past the far bank, where the player's steps climb from the deck to a higher bank road: it stands under
        // no deck of the span, so the pass is decided.
        BridgeJobRecord highBank = Job(toY: BankY + 3f * StairLayout.StepUp);
        List<PlayerBridgePiece> climbing = Deck();
        for (int step = 1; step <= 3; step++)
        {
            float from = Span + (step - 1) * 0.5f, top = BankY + step * StairLayout.StepUp;
            climbing.Add(new PlayerBridgePiece(new Vector3(from, top - 0.2f, -1f), new Vector3(from + 0.5f, top, 1f), isWalkable: true, "wood_floor"));
        }
        BridgeEvaluationResult pastBank = BridgeJobEvaluator.Evaluate(highBank, climbing, BridgeGround.ReadBefore(Span + 0.01f, Water - 2f));
        Assert.True(pastBank.Decided, pastBank.Summary);
        Assert.True(pastBank.MeetsDefaultSpec, pastBank.Summary);
    }

    [Fact]
    public void AHolesEdgesAreFoundWithoutReadingTheGroundAgain()
    {
        BridgeJobRecord job = Job();
        int reads = 0;
        BridgeJobEvaluator.GroundReader counting = (Vector2 _, out float height) => { reads++; height = Water - 2f; return true; };

        BridgeJobEvaluator.Evaluate(job, Deck(), counting);
        int wholeDeckReads = reads;
        reads = 0;
        List<PlayerBridgePiece> holed = Deck();
        holed.RemoveAt(3);
        BridgeEvaluationResult result = BridgeJobEvaluator.Evaluate(job, holed, counting);

        Assert.False(result.MeetsDefaultSpec);
        Assert.Equal(2, result.MissingEndpoints.Length);
        Assert.True(reads < wholeDeckReads, $"{reads} ground reads for the holed deck, {wholeDeckReads} for the whole deck");
    }

    [Fact]
    public void AJobIsLeftForLaterWhileItsGroundCannotBeReadAndHearsTheGroundChange()
    {
        using var scope = LiveScope();
        BridgeJobRecord job = Job();
        BridgeJobRegistry.SetAll(new[] { job }, On);
        Generate(job);
        for (float x = 1f; x < Span; x += 2f)
            Place("wood_floor", new Vector3(x, BankY - WoodFloorTop, 0f));

        // Ground not read: no verdict, the job stays open and unsettled, and every sweep asks again.
        BridgeJobEvaluator.LiveGroundForTests = BridgeGround.ReadBefore(float.NegativeInfinity, Water - 2f);
        Assert.False(BridgeJobEvaluator.TryEvaluateLive(job, out BridgeEvaluationResult notRead, _ => true));
        Assert.False(notRead.Decided);
        float t = 1f;
        for (int i = 0; i < 3; i++, t += BridgeJobMonitor.PeriodicSweepInterval)
            BridgeJobMonitor.Tick(t, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(3, BridgeJobMonitor.UncompletedEvaluationsForTests);
        Assert.Equal(BridgeJobStatus.Open, BridgeJobRegistry.Snapshot()[0].Status);

        // Read, and raised over the deck: refused, and settled until the ground changes.
        BridgeJobEvaluator.LiveGroundForTests = BridgeGround.RaisedBetween(4f, 8f, BankY + 1f, Water - 2f);
        Assert.True(BridgeJobMonitor.NotifyGroundChange(new Vector3(6f, BankY, 0f), currentTime: t));
        t += BridgeJobMonitor.PeriodicSweepInterval;
        BridgeJobMonitor.Tick(t, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(BridgeJobStatus.Open, BridgeJobRegistry.Snapshot()[0].Status);
        int settled = BridgeJobMonitor.UncompletedEvaluationsForTests;
        t += BridgeJobMonitor.PeriodicSweepInterval;
        BridgeJobMonitor.Tick(t, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(settled, BridgeJobMonitor.UncompletedEvaluationsForTests);

        // Dug out again: heard, and completed.
        BridgeJobEvaluator.LiveGroundForTests = BridgeGround.Flat(Water - 2f);
        Assert.True(BridgeJobMonitor.NotifyGroundChange(new Vector3(6f, BankY, 0f), currentTime: t));
        t += BridgeJobMonitor.PeriodicSweepInterval;
        BridgeJobMonitor.Tick(t, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(BridgeJobStatus.Completed, BridgeJobRegistry.Snapshot()[0].Status);

        // Buried after it was completed: the re-check reopens it.
        BridgeJobEvaluator.LiveGroundForTests = BridgeGround.RaisedBetween(-5f, Span + 5f, BankY + 1f, Water - 2f);
        Assert.True(BridgeJobMonitor.NotifyGroundChange(new Vector3(6f, BankY, 0f), currentTime: t));
        t += BridgeJobMonitor.PeriodicSweepInterval;
        BridgeJobMonitor.Tick(t, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(BridgeJobStatus.Open, BridgeJobRegistry.Snapshot()[0].Status);

        // Ground changed in a zone no corridor reaches: nothing.
        Assert.False(BridgeJobMonitor.NotifyGroundChange(new Vector3(900f, BankY, 900f), currentTime: t));
    }
}

/// <summary>The ground a bridge evaluation stands on in the tests (<see cref="BridgeJobEvaluator.GroundReader"/>).</summary>
internal static class BridgeGround
{
    /// <summary>No ground standing anywhere (water under the whole corridor), read everywhere.</summary>
    internal static readonly BridgeJobEvaluator.GroundReader None = (Vector2 _, out float height) =>
    {
        height = float.NegativeInfinity;
        return true;
    };

    /// <summary>Level ground at <paramref name="y"/>, read everywhere.</summary>
    internal static BridgeJobEvaluator.GroundReader Flat(float y) => (Vector2 _, out float height) =>
    {
        height = y;
        return true;
    };

    /// <summary>Ground at <paramref name="raised"/> between world x <paramref name="fromX"/> and <paramref name="toX"/>, at
    /// <paramref name="elsewhere"/> outside, read everywhere.</summary>
    internal static BridgeJobEvaluator.GroundReader RaisedBetween(float fromX, float toX, float raised, float elsewhere) =>
        (Vector2 xz, out float height) =>
        {
            height = xz.x > fromX && xz.x < toX ? raised : elsewhere;
            return true;
        };

    /// <summary>Ground at <paramref name="y"/> read only where world x is under <paramref name="x"/>.</summary>
    internal static BridgeJobEvaluator.GroundReader ReadBefore(float x, float y) => (Vector2 xz, out float height) =>
    {
        height = y;
        return xz.x < x;
    };
}
