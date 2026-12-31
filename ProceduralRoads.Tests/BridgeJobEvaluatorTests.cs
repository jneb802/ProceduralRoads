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
        Assert.True(BridgeJobEvaluator.Evaluate(job, Deck()).MeetsDefaultSpec);

        // A chest-sized block standing on the deck, its bottom on the deck's top: only 0.5 m clear either side of it.
        var withChest = Deck();
        withChest.Add(new PlayerBridgePiece(new Vector3(5f, BankY, -0.5f), new Vector3(6f, BankY + 0.8f, 0.5f), isWalkable: false, "piece_chest_wood"));
        BridgeEvaluationResult chest = BridgeJobEvaluator.Evaluate(job, withChest);
        Assert.False(chest.MeetsDefaultSpec, chest.Summary);
        Assert.True((chest.FailedRules & BridgeJobEvaluator.RuleHeadroom) != 0);

        // A second floor layered a few centimetres over the deck is part of its level, never in its way.
        var layered = Deck();
        layered.Add(new PlayerBridgePiece(new Vector3(4f, BankY - 0.05f, -1f), new Vector3(6f, BankY + 0.05f, 1f), isWalkable: true, "wood_floor"));
        Assert.True(BridgeJobEvaluator.Evaluate(job, layered).MeetsDefaultSpec);
    }

    [Fact]
    public void ADeckMustMeetBothBanksRoadsWithinAStep()
    {
        // The same deck 3 m over both banks' roads floats: no way on or off it.
        BridgeEvaluationResult floating = BridgeJobEvaluator.Evaluate(Job(), Deck(BankY + 3f));
        Assert.False(floating.MeetsDefaultSpec, floating.Summary);
        Assert.True((floating.FailedRules & BridgeJobEvaluator.RuleGap) != 0);
        Assert.Contains("does not reach", floating.Summary);
        Assert.NotEmpty(floating.MissingEndpoints);

        // Within a step of the road at each bank: met.
        Assert.True(BridgeJobEvaluator.Evaluate(Job(), Deck(BankY + StairLayout.StepUp * 0.5f)).MeetsDefaultSpec);

        // A 0.5 m step up off one bank's road: refused at that bank only.
        BridgeEvaluationResult stepUp = BridgeJobEvaluator.Evaluate(Job(toY: BankY - 0.5f), Deck());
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
            BridgeEvaluationResult r = BridgeJobEvaluator.Evaluate(Job(), deck);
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
}
