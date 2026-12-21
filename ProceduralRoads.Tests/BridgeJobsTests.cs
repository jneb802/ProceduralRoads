using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Tests for Bridge Jobs and RoadLocationsApi: planner invariance, deterministic per-island and staged selection,
/// Option A cut-edge importance, binary ZDO persistence, topology omission &amp; supernode link deltas,
/// DeckGone ruin tier &amp; clear areas, player-bridge evaluation, conservative restoration &amp; reopen hysteresis,
/// RoadLocationsApi semantics, and reflection-binding contracts.
/// </summary>
[Collection("RoadStatics")]
public sealed class BridgeJobsTests : IDisposable
{
    private readonly RoadRules? _previousAmbient = RoadRules.AmbientForTests;

    public BridgeJobsTests()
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
    }

    private static RoadCrossing RiverBridge(float cx, float cz, float span = 20f, float fairway = 12f, int island = 1)
    {
        Vector2 from = new(cx - span * 0.5f, cz);
        Vector2 to = new(cx + span * 0.5f, cz);
        RoadCrossing c = RoadCrossing.Between(from, to, riverbedHeight: RoadWater.Surface - 3f,
            fairwayCenter: new Vector2(cx, cz), fairwayWidth: fairway, kind: CrossingKind.Bridge, style: FordStyle.None);
        c.Island = island;
        c.Kit = BridgeStructures.Kit.WoodRail;
        return c;
    }

    private static RoadCrossing FordSpan(float cx, float cz, float span = 12f, bool shallow = false, int island = 1)
    {
        Vector2 from = new(cx - span * 0.5f, cz);
        Vector2 to = new(cx + span * 0.5f, cz);
        RoadCrossing c = RoadCrossing.Between(from, to, riverbedHeight: RoadWater.Surface - 0.8f,
            fairwayCenter: new Vector2(cx, cz), fairwayWidth: 0f, kind: CrossingKind.Ford, style: FordStyle.Span);
        c.Shallow = shallow;
        c.Island = island;
        c.Kit = BridgeStructures.Kit.WoodRail;
        return c;
    }

    private static List<RoadTopology.SourcePoint> RoadLine(Vector2 from, Vector2 to, float height = 34f, float width = 4f)
    {
        var pts = new List<RoadTopology.SourcePoint>();
        int steps = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(from, to)));
        for (int i = 0; i <= steps; i++)
            pts.Add(new RoadTopology.SourcePoint(Vector2.Lerp(from, to, i / (float)steps), height, width, walked: true));
        return pts;
    }

    /// <summary>A clean 24 m wide river with level banks at 32 m and a 4 m deep channel (within default 8-48 m job span).</summary>
    private sealed class JobRiverWorld : WorldGenerator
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

    // --------------------------------------------------------- 1. Planner Invariance

    [Fact]
    public void EnablingBridgeJobsProducesBitIdenticalPlannedRoadsStairsAndCrossings()
    {
        byte[] RunAndCapture(bool enableBridgeJobs, out byte[] stairsBytes, out List<(Vector2 from, Vector2 to, CrossingKind kind, FordStyle style, float width, float fairway)> crossings, out int jobCount)
        {
            using var world = new ValheimWorldScope()
                .WithWorld(new JobRiverWorld())
                .WithZdos()
                .WithZoneSystem()
                .WithScene()
                .AsServer();
            RoadNetworkGenerator.Reset();
            RoadTerrainModifier.ResetForWorld();
            RoadNetworkGenerator.MarkLocationsReady();
            RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());

            RoadRules rules = RoadRules.Plain with
            {
                GradeCap = RoadConstants.DefaultMaxRoadGrade,
                BridgeJobs = BridgeJobConfig.Default with
                {
                    Enabled = enableBridgeJobs,
                    TargetShare = 1f,
                    MaxPerIsland = 4,
                    StarterIslandCap = 4,
                },
            };
            RoadRules.AmbientForTests = rules;

            var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-216, -120), Max = new Vector2(216, 120) };
            for (int x = -27; x <= 27; x++)
                for (int z = -15; z <= 15; z++)
                    island.Cells.Add(new Vector2Int(x, z));

            ManualRoads.Commit(ManualRoads.Prepare(rules, new[] { new Vector2(-160, 0), new Vector2(160, 0) }, false, new[] { island }), rules);
            // As generated: bridge has not had its first zone built yet.
            BuiltBridges.Reset();

            // Post-finalization bridge job selection (same point CompleteGeneration runs).
            if (enableBridgeJobs)
            {
                var selected = BridgeJobSelector.Select(RoadNetworkGenerator.GetRoadCrossings(),
                    WorldGenerator.instance!.GetSeed(), rules.BridgeJobs, WorldGenerator.instance, rules);
                BridgeJobRegistry.SetAll(selected, enabled: true);
            }

            byte[] roadBytes = RoadSpatialGrid.SerializeAllRoadPoints()!;
            stairsBytes = StairStructures.Serialize();
            crossings = RoadNetworkGenerator.GetRoadCrossings()
                .Select(c => (c.FromBank, c.ToBank, c.Kind, c.Style, c.Width, c.FairwayWidth))
                .ToList();
            jobCount = BridgeJobRegistry.Count;
            RoadNetworkGenerator.Reset();
            return roadBytes;
        }

        byte[] offRoads = RunAndCapture(false, out byte[] offStairs, out var offCrossings, out int offJobs);
        byte[] onRoads = RunAndCapture(true, out byte[] onStairs, out var onCrossings, out int onJobs);

        Assert.Equal(0, offJobs);
        Assert.True(onJobs >= 1, "expected at least one bridge job selected on the river crossing");
        Assert.Equal(offRoads, onRoads);
        Assert.Equal(offStairs, onStairs);
        Assert.Equal(offCrossings, onCrossings);
    }

    // --------------------------------------------------------- 2. Selection Determinism, Priority, Exclusions & Caps

    [Fact]
    public void SelectionIsDeterministicAcrossInputOrdersEndpointSwapsAndStagedPublishOrders()
    {
        var config = BridgeJobConfig.Default with
        {
            Enabled = true,
            TargetShare = 0.5f,
            MaxPerIsland = 2,
            StarterIslandCap = 1,
            MinSpacingMeters = 100f,
        };

        var island1 = new[]
        {
            RiverBridge(0f, 0f, span: 20f, fairway: 10f, island: 1),
            RiverBridge(300f, 0f, span: 18f, fairway: 8f, island: 1),
            FordSpan(600f, 0f, span: 12f, shallow: false, island: 1),
        };
        var island2 = new[]
        {
            RiverBridge(1000f, 0f, span: 24f, fairway: 12f, island: 2),
            RiverBridge(1300f, 0f, span: 22f, fairway: 0f, island: 2),
            RiverBridge(1600f, 0f, span: 26f, fairway: 10f, island: 2),
            FordSpan(1900f, 0f, span: 10f, shallow: false, island: 2),
        };

        var allForward = island1.Concat(island2).ToList();
        var allReversed = island2.Reverse().Concat(island1.Reverse()).ToList();

        // Also flip FromBank <-> ToBank on every crossing.
        var allFlipped = allReversed.Select(c =>
        {
            RoadCrossing flipped = RoadCrossing.Between(c.ToBank, c.FromBank, c.RiverbedHeight, c.FairwayCenter, c.FairwayWidth, c.Kind, c.Style);
            flipped.Island = c.Island;
            flipped.Kit = c.Kit;
            return flipped;
        }).ToList();

        const int seed = 133742;
        var a = BridgeJobSelector.Select(allForward, seed, config, null, RoadRules.Default, starterIslandId: 1);
        var b = BridgeJobSelector.Select(allReversed, seed, config, null, RoadRules.Default, starterIslandId: 1);
        var c = BridgeJobSelector.Select(allFlipped, seed, config, null, RoadRules.Default, starterIslandId: 1);

        Assert.Equal(a.Select(r => r.JobId), b.Select(r => r.JobId));
        Assert.Equal(a.Select(r => r.JobId), c.Select(r => r.JobId));
        Assert.Equal(a.Select(r => r.Priority), c.Select(r => r.Priority));

        // Starter island cap = 1, Island 2 cap = 2.
        Assert.True(a.Count(r => r.IslandId == 1) <= 1);
        Assert.Equal(2, a.Count(r => r.IslandId == 2));

        // Staged island publication in reverse order produces the EXACT same registry.
        BridgeJobRegistry.Reset();
        BridgeJobRegistry.PublishIslandJobs(2, isStarterIsland: false, island2, seed, config, null, RoadRules.Default);
        BridgeJobRegistry.PublishIslandJobs(1, isStarterIsland: true, island1, seed, config, null, RoadRules.Default);
        Assert.Equal(a.Select(r => r.JobId), BridgeJobRegistry.GetJobIds());
    }

    [Fact]
    public void SelectionEnforcesHardExclusionsRiverPrioritySpacingAndStarterIslandZeroCap()
    {
        var wade = RoadCrossing.Between(new Vector2(0, 0), new Vector2(14, 0), 29.8f, new Vector2(7, 0), 0f, CrossingKind.Ford, FordStyle.Wade);
        var raise = RoadCrossing.Between(new Vector2(500, 0), new Vector2(514, 0), 29.8f, new Vector2(507, 0), 0f, CrossingKind.Ford, FordStyle.Raise);
        var viaduct = RiverBridge(1000, 0, span: 24f); viaduct.ValleyJump = true; viaduct.Kit = BridgeStructures.Kit.DvergrViaduct;
        var tooShort = RiverBridge(1500, 0, span: 6f);
        var tooLong = RiverBridge(2000, 0, span: 60f);
        var shallowPool = FordSpan(2500, 0, span: 12f, shallow: true);
        var withStairs = RiverBridge(3000, 0, span: 20f);
        withStairs.FromEnd = new StructureEnds.End(withStairs.FromBank, new Vector2(1f, 0f), 33f, steps: 2);
        var alreadyBuilt = RiverBridge(3500, 0, span: 20f);
        var inCutoff = RiverBridge(4000, 0, span: 20f);
        var river1 = RiverBridge(5000, 0, span: 22f, fairway: 10f);
        var riverTooClose = RiverBridge(5150, 0, span: 22f, fairway: 10f); // 150 m < 400 m spacing
        var creek = FordSpan(6000, 0, span: 12f, shallow: false);

        Vector2s cutoffZone = ZoneSystem.GetZone(new Vector3(inCutoff.Center.x, 0f, inCutoff.Center.y));
        var config = BridgeJobConfig.Default with
        {
            Enabled = true,
            TargetShare = 1f,
            MaxPerIsland = 10,
            MinSpacingMeters = 400f,
            StarterIslandCap = 2,
        };

        var all = new[] { wade, raise, viaduct, tooShort, tooLong, shallowPool, withStairs, alreadyBuilt, inCutoff, river1, riverTooClose, creek };
        var selected = BridgeJobSelector.Select(
            all,
            worldSeed: 99,
            config: config,
            world: null,
            rules: RoadRules.Default,
            isZoneExcluded: z => z == cutoffZone,
            isAlreadyBuilt: c => ReferenceEquals(c, alreadyBuilt));

        // Only river1 and creek should survive hard exclusions + 400 m spacing!
        Assert.Equal(2, selected.Count);
        Assert.Contains(selected, r => r.CrossingType == BridgeJobSelector.TypeRiverBridge && Mathf.Abs(r.Center.x - 5000f) < 1f);
        Assert.Contains(selected, r => r.CrossingType == BridgeJobSelector.TypeFordSpan && Mathf.Abs(r.Center.x - 6000f) < 1f);

        // River bridge outranks spanned creek when capped at 1!
        var capOne = BridgeJobSelector.Select(
            new[] { creek, river1 },
            worldSeed: 99,
            config: config with { MaxPerIsland = 1 },
            world: null,
            rules: RoadRules.Default);
        Assert.Single(capOne);
        Assert.Equal(BridgeJobSelector.TypeRiverBridge, capOne[0].CrossingType);

        // StarterIslandCap = 0 keeps starter island fully bridged!
        var starterZero = BridgeJobSelector.Select(
            new[] { river1, creek },
            worldSeed: 99,
            config: config with { StarterIslandCap = 0 },
            world: null,
            rules: RoadRules.Default,
            starterIslandId: 1);
        Assert.Empty(starterZero);
    }

    // --------------------------------------------------------- 3. Persistence Round-Trip & Reconciliation

    [Fact]
    public void PersistenceRoundTripsRecordsAndClientSyncAndRejectsCorruptData()
    {
        BridgeJobRegistry.WorldTimeOverride = () => 1234.5;
        var config = BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        var c1 = RiverBridge(100, 200, span: 20f, fairway: 10f, island: 1);
        var c2 = FordSpan(700, 200, span: 12f, shallow: false, island: 1);

        var selected = BridgeJobSelector.Select(new[] { c1, c2 }, 4242, config, null, RoadRules.Default);
        BridgeJobRegistry.SetAll(selected, enabled: true);
        Assert.True(BridgeJobRegistry.Ready);
        Assert.Equal(2, BridgeJobRegistry.Count);

        string id1 = selected[0].JobId;
        string id2 = selected[1].JobId;
        Assert.True(BridgeJobRegistry.TryClaim(id1, "test.quest", "player_1", out _, requireServer: false));
        // Claiming again with same owner + assignee is idempotent.
        Assert.True(BridgeJobRegistry.TryClaim(id1, "test.quest", "player_1", out _, requireServer: false));
        // Claiming with different assignee fails.
        Assert.False(BridgeJobRegistry.TryClaim(id1, "test.quest", "player_2", out string why, requireServer: false));
        Assert.Contains("already claimed", why);
        Assert.True(BridgeJobRegistry.TryComplete(id2, "test.quest", "player_1", out _, requireServer: false));

        byte[] bytes = BridgeJobRegistry.Serialize();
        BridgeJobRegistry.Reset();
        Assert.False(BridgeJobRegistry.Ready);
        Assert.Equal(0, BridgeJobRegistry.Count);

        BridgeJobRegistry.Load(bytes);
        Assert.True(BridgeJobRegistry.Ready);
        Assert.Equal(2, BridgeJobRegistry.Count);
        Assert.True(BridgeJobRegistry.TryGet(id1, out var loaded1));
        Assert.True(BridgeJobRegistry.TryGet(id2, out var loaded2));
        Assert.Equal(BridgeJobStatus.Claimed, loaded1!.Status);
        Assert.Equal("test.quest", loaded1.OwnerModGuid);
        Assert.Equal("player_1", loaded1.AssigneeId);
        Assert.Equal(1234.5, loaded1.ChangedWorldTime);
        Assert.Equal(BridgeJobStatus.Completed, loaded2!.Status);

        // Single-record client update works without resending the whole registry.
        BridgeJobRegistry.WorldTimeOverride = () => 2000.0;
        Assert.True(BridgeJobRegistry.TryAbandon(id1, "test.quest", out _, requireServer: false));
        Assert.True(BridgeJobRegistry.TryGet(id1, out var abandoned));
        byte[] delta = BridgeJobRegistry.SerializeSingle(abandoned!);
        BridgeJobRegistry.Load(bytes); // Restore Claimed state as client copy
        Assert.True(BridgeJobRegistry.ApplyClientUpdate(delta));
        Assert.True(BridgeJobRegistry.TryGet(id1, out var afterDelta));
        Assert.Equal(BridgeJobStatus.Open, afterDelta!.Status);
        Assert.Equal("", afterDelta.AssigneeId);

        // Null/empty payload loads cleanly as off with zero jobs.
        BridgeJobRegistry.Load(null);
        Assert.False(BridgeJobRegistry.Ready);
        Assert.Equal(0, BridgeJobRegistry.Count);

        // Corrupt magic / truncated payload throws InvalidDataException.
        byte[] bad = (byte[])bytes.Clone();
        bad[0] ^= 0xff;
        Assert.Throws<InvalidDataException>(() => BridgeJobRegistry.Deserialize(bad));
        Assert.ThrowsAny<Exception>(() => BridgeJobRegistry.Deserialize(bytes.Take(bytes.Length - 2).ToArray()));
    }

    [Fact]
    public void ReconcileKeepsCompletedAndRestoredSitesEvenWhenJobsAreTurnedOffAndRetiresGoneCrossings()
    {
        var cCompleted = RiverBridge(100, 0, span: 20f);
        var cRestored = RiverBridge(700, 0, span: 22f);
        var cGone = RiverBridge(1400, 0, span: 24f);
        var config = BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f, MaxPerIsland = 5, StarterIslandCap = 5 };

        var initial = BridgeJobSelector.Select(new[] { cCompleted, cRestored, cGone }, 77, config, null, RoadRules.Default);
        BridgeJobRegistry.SetAll(initial, enabled: true);

        string completedId = BridgeJobRegistry.FindForCrossing(cCompleted)!.JobId;
        string restoredId = BridgeJobRegistry.FindForCrossing(cRestored)!.JobId;
        Assert.True(BridgeJobRegistry.TryComplete(completedId, "mod", "p1", out _, requireServer: false));
        Assert.True(BridgeJobRegistry.TryMarkRestored(restoredId, "mod", out _, requireServer: false));
        var previous = BridgeJobRegistry.Snapshot();

        // Regenerate with BridgeJobs OFF, cCompleted shifted slightly by 1 m, cRestored unchanged, cGone removed, plus a new crossing.
        var cCompletedShifted = RiverBridge(101, 0, span: 20f);
        var cNew = RiverBridge(2100, 0, span: 20f);
        var reconciled = BridgeJobRegistry.Reconcile(
            previous,
            Array.Empty<BridgeJobRecord>(),
            new[] { cCompletedShifted, cRestored, cNew },
            world: null,
            rules: RoadRules.Default,
            enabled: false);

        Assert.Equal(2, reconciled.Count);
        Assert.Contains(reconciled, r => r.JobId == completedId && r.Status == BridgeJobStatus.Completed);
        Assert.Contains(reconciled, r => r.JobId == restoredId && r.Status == BridgeJobStatus.Restored);
    }

    // --------------------------------------------------------- 4. Topology Omission, Blocking BFS & LinkRevision

    [Fact]
    public void OpenJobOmitsTopologyLinkAndTryGetBlockingJobsBfsFindsSingleAndMultiHopChains()
    {
        // 3 road segments separated by 2 river bridges:
        // Comp A [0..40] --(Job1 @ 40..60)--> Comp B [60..120] --(Job2 @ 120..140)--> Comp C [140..180]
        // Plus isolated Comp D [0..40, z=500] on another island.
        var pts = RoadLine(new Vector2(0, 0), new Vector2(40, 0))
            .Concat(RoadLine(new Vector2(60, 0), new Vector2(120, 0)))
            .Concat(RoadLine(new Vector2(140, 0), new Vector2(180, 0)))
            .Concat(RoadLine(new Vector2(0, 500), new Vector2(40, 500)))
            .ToList();

        var bridge1 = RiverBridge(50, 0, span: 20f); // banks 40..60
        var bridge2 = RiverBridge(130, 0, span: 20f); // banks 120..140
        var config = BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4, MinSpacingMeters = 10f };
        var jobs = BridgeJobSelector.Select(new[] { bridge1, bridge2 }, 555, config, null, RoadRules.Default);
        Assert.Equal(2, jobs.Count);
        BridgeJobRegistry.SetAll(jobs, enabled: true);

        Assert.True(BridgeJobRegistry.BlocksTopologyLink(bridge1));
        Assert.True(BridgeJobRegistry.BlocksTopologyLink(bridge2));

        RoadTopology BuildWithActiveFilter(int netVer)
        {
            var links = new List<RoadTopology.SourceLink>();
            foreach (RoadCrossing c in new[] { bridge1, bridge2 })
                if (!BridgeJobRegistry.BlocksTopologyLink(c))
                    links.Add((c.FromBank, c.ToBank));
            return RoadTopology.Build(netVer, 4f, pts, links, Array.Empty<RoadTopology.SourceLocation>());
        }

        int linkRev0 = BridgeJobRegistry.LinkRevision;
        RoadTopology topoBefore = BuildWithActiveFilter(1);
        RoadTopologyService.PublishForTests(topoBefore, linkRev0);
        int apiRev0 = RoadTravelApi.Revision;

        Assert.Equal(4, topoBefore.Components);
        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(10, 0, 0), 10f, out string routeA, out _, out _, out _));
        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(90, 0, 0), 10f, out string routeB, out _, out _, out _));
        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(170, 0, 0), 10f, out string routeC, out _, out _, out _));
        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(10, 0, 500), 10f, out string routeD, out _, out _, out _));

        // Disconnected while jobs are open.
        Assert.False(RoadTravelApi.Connected(routeA, routeB));
        Assert.False(RoadTravelApi.Connected(routeA, routeC));

        // Single hop A -> B blocked by job1.
        string job1Id = BridgeJobRegistry.FindForCrossing(bridge1)!.JobId;
        string job2Id = BridgeJobRegistry.FindForCrossing(bridge2)!.JobId;
        Assert.True(RoadBridgeJobsApi.TryGetBlockingJobs(routeA, routeB, out IList<string> blockingAB));
        Assert.Equal(new[] { job1Id }, blockingAB);

        // Two-hop chain A -> C blocked by [job1, job2] via BFS!
        Assert.True(RoadBridgeJobsApi.TryGetBlockingJobs(routeA, routeC, out IList<string> blockingAC));
        Assert.Equal(new[] { job1Id, job2Id }, blockingAC);

        // Same route -> connected, 0 blocking jobs.
        Assert.True(RoadBridgeJobsApi.TryGetBlockingJobs(routeA, routeA, out IList<string> blockingAA));
        Assert.Empty(blockingAA);

        // Ocean-separated island D -> no bridge jobs connect A and D.
        Assert.False(RoadBridgeJobsApi.TryGetBlockingJobs(routeA, routeD, out IList<string> blockingAD));
        Assert.Empty(blockingAD);

        // Claiming job1 does NOT bump LinkRevision (bridge still unbuilt -> no topology rebuild needed).
        Assert.True(BridgeJobRegistry.TryClaim(job1Id, "quest.mod", "viking", out _, requireServer: false));
        Assert.Equal(linkRev0, BridgeJobRegistry.LinkRevision);
        Assert.False(RoadTopologyService.NeedsRebuild(1, BridgeJobRegistry.LinkRevision));

        // Completing job1 bumps LinkRevision -> RoadTopologyService needs rebuild!
        Assert.True(BridgeJobRegistry.TryComplete(job1Id, "quest.mod", "viking", out _, requireServer: false));
        Assert.True(BridgeJobRegistry.LinkRevision > linkRev0);
        Assert.False(BridgeJobRegistry.BlocksTopologyLink(bridge1));
        Assert.True(RoadTopologyService.NeedsRebuild(1, BridgeJobRegistry.LinkRevision));

        // Rebuild topology and publish: A <-> B now connected, Revision bumped, A -> C blocked ONLY by job2!
        RoadTopology topoAfter = BuildWithActiveFilter(1);
        RoadTopologyService.PublishForTests(topoAfter, BridgeJobRegistry.LinkRevision);
        Assert.True(RoadTravelApi.Revision > apiRev0);
        Assert.False(RoadTopologyService.NeedsRebuild(1, BridgeJobRegistry.LinkRevision));

        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(10, 0, 0), 10f, out string routeA2, out _, out _, out _));
        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(90, 0, 0), 10f, out string routeB2, out _, out _, out _));
        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(170, 0, 0), 10f, out string routeC2, out _, out _, out _));
        Assert.True(RoadTravelApi.Connected(routeA2, routeB2));
        Assert.False(RoadTravelApi.Connected(routeA2, routeC2));
        Assert.True(RoadBridgeJobsApi.TryGetBlockingJobs(routeA2, routeC2, out IList<string> blockingAC2));
        Assert.Equal(new[] { job2Id }, blockingAC2);
    }

    // --------------------------------------------------------- 5. Ruin Tier, Clear Areas & Player-Piece Restore Guard

    [Fact]
    public void DeckGoneRuinOmitsDeckAndRailingsKeepsAbutmentsAndPreservesClearAreas()
    {
        using var worldScope = new ValheimWorldScope()
            .WithWorld(new BridgeTests.WideRiverWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .AsServer();

        RoadCrossing crossing = RiverBridge(0, 0, span: 20f, fairway: 8f);
        var fakeSolved = new List<StructurePiece>
        {
            new() { Kind = StructurePieceKind.Post, Prefab = BridgeLayout.PostPrefab, Position = new Vector3(-10, 31, -2), HealthFraction = 0.9f, Crossing = crossing },
            new() { Kind = StructurePieceKind.Post, Prefab = BridgeLayout.PostPrefab, Position = new Vector3(10, 31, 2), HealthFraction = 0.5f, Crossing = crossing },
            new() { Kind = StructurePieceKind.Post, Prefab = BridgeLayout.RailPostPrefab, Position = new Vector3(-8, 33, -2), Railing = true, Crossing = crossing },
            new() { Kind = StructurePieceKind.Beam, Prefab = BridgeLayout.BeamPrefab, Position = new Vector3(0, 32, -2), Crossing = crossing },
            new() { Kind = StructurePieceKind.Beam, Prefab = BridgeLayout.BeamPrefab, Position = new Vector3(0, 33, -2), Railing = true, Crossing = crossing },
            new() { Kind = StructurePieceKind.Deck, Prefab = BridgeLayout.DeckPrefab, Position = new Vector3(0, 32, 0), Crossing = crossing },
            new() { Kind = StructurePieceKind.Debris, Prefab = BridgeLayout.DebrisPrefab, Position = new Vector3(2, 26, 0), Crossing = crossing },
            new() { Kind = StructurePieceKind.Flair, Prefab = DvergrWoodBridge.Light, Position = new Vector3(-10, 34, -2), Crossing = crossing },
        };

        var configAbutments = BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f, LeaveAbutments = true, RuinTier = BridgeJobRuinTier.DeckGone };
        var openJob = BridgeJobSelector.Select(new[] { crossing }, 123, configAbutments, null, RoadRules.Default)[0];
        List<StructurePiece> ruin = BridgeStructures.ApplyJobRuin(fakeSolved, openJob);

        Assert.DoesNotContain(ruin, p => p.Kind == StructurePieceKind.Deck);
        Assert.DoesNotContain(ruin, p => p.Kind == StructurePieceKind.Beam);
        Assert.DoesNotContain(ruin, p => p.Kind == StructurePieceKind.Flair);
        Assert.DoesNotContain(ruin, p => p.Railing);
        Assert.Equal(2, ruin.Count(p => p.Kind == StructurePieceKind.Post && !p.Railing));
        Assert.Equal(1, ruin.Count(p => p.Kind == StructurePieceKind.Debris));
        Assert.All(ruin, p => Assert.True(p.HealthFraction <= BridgeLayout.RuinHealthMax + 1e-4f));

        // LeaveAbutments = false produces zero pieces, yet clear areas still protect the build span!
        var configNoAbut = configAbutments with { LeaveAbutments = false };
        var noAbutJob = BridgeJobSelector.Select(new[] { crossing }, 123, configNoAbut, null, RoadRules.Default)[0];
        Assert.Empty(BridgeStructures.ApplyJobRuin(fakeSolved, noAbutJob));

        BridgeJobRegistry.SetAll(new[] { noAbutJob }, enabled: true);
        Vector2s zone = ZoneSystem.GetZone(new Vector3(0, 0, 0));
        var areas = new List<(Vector3 centre, float radius)>();
        BridgeStructures.AddJobClearAreas(zone, areas);
        Assert.True(areas.Count >= 5, "open bridge job span must keep vegetation clear even without abutment pieces");
        Assert.All(areas, a => Assert.True(a.radius >= BridgeLayout.DeckHalfWidth));

        // BridgeStructures.AddClearAreas with ruin pieces also emits clear areas.
        var fromPieces = new List<(Vector3 centre, float radius)>();
        new BridgeStructures().AddClearAreas(ruin, fromPieces);
        Assert.True(fromPieces.Count >= 5);

        // Once Completed, ApplyJobRuin returns empty and no job clear areas are emitted.
        Assert.True(BridgeJobRegistry.TryComplete(noAbutJob.JobId, "mod", "player", out _, requireServer: false));
        Assert.True(BridgeJobRegistry.TryGet(noAbutJob.JobId, out var completedJob));
        Assert.Empty(BridgeStructures.ApplyJobRuin(fakeSolved, completedJob!));
        var areasAfter = new List<(Vector3 centre, float radius)>();
        BridgeStructures.AddJobClearAreas(zone, areasAfter);
        Assert.Empty(areasAfter);
    }

    [Fact]
    public void TryRestoreBridgeRefusesWithPlayerPiecesUnlessForceClearAndNeverDeletesPlayerPieces()
    {
        using var worldScope = new ValheimWorldScope()
            .WithWorld(new JobRiverWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .AsServer();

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
        // Register prefabs used by complete bridge so restoration can spawn them cleanly.
        foreach (StructurePiece p in BridgeStructures.SolveComplete(site, WorldGenerator.instance!, WorldGenerator.instance!.GetSeed(), rules))
            if (ZNetScene.instance!.GetPrefab(p.Prefab) == null)
                ZNetScene.instance.AddPrefab(p.Prefab);

        var jobConfig = BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        var jobs = BridgeJobSelector.Select(new[] { site }, WorldGenerator.instance!.GetSeed(), jobConfig, WorldGenerator.instance, rules);
        BridgeJobRecord job = Assert.Single(jobs);
        BridgeJobRegistry.SetAll(jobs, enabled: true);

        // Save to metadata ZDO and reload to verify ProceduralRoads_BridgeJobs persistence end-to-end!
        RoadLifecycleManager.OnPrepareSave();
        byte[]? savedJobBytes = RoadNetworkPersistence.SavedRecord("ProceduralRoads_BridgeJobs");
        Assert.NotNull(savedJobBytes);
        Assert.NotEmpty(savedJobBytes!);
        RoadNetworkGenerator.Reset();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        Assert.True(RoadBridgeJobsApi.Ready);
        Assert.Single(RoadBridgeJobsApi.GetJobIds());

        // Place a player-built piece ZDO in the crossing span (ZDOVars.s_creator != 0).
        ZDO playerZdo = ZDOMan.instance!.CreateNewZDO(new Vector3(site.Center.x, job.DeckHeight, site.Center.y), "wood_floor".GetStableHashCode());
        playerZdo.Set(ZDOVars.s_creator, 987654321L);

        Assert.True(BridgeJobEvaluator.HasPlayerPiecesInSpan(job));

        // forceClear: false MUST refuse!
        Assert.False(RoadBridgeJobsApi.TryRestoreBridge(job.JobId, "test.mod", forceClear: false, out string refusedReason));
        Assert.Contains("player pieces", refusedReason);
        Assert.True(RoadBridgeJobsApi.TryGetJobStatus(job.JobId, out string statusStillOpen, out _, out _, out _));
        Assert.Equal("open", statusStillOpen);

        // forceClear: true succeeds, restores bridge pieces, and NEVER deletes the player piece!
        int linkRevBefore = BridgeJobRegistry.LinkRevision;
        Assert.True(RoadBridgeJobsApi.TryRestoreBridge(job.JobId, "test.mod", forceClear: true, out string okReason), okReason);
        Assert.True(BridgeJobRegistry.LinkRevision > linkRevBefore);
        Assert.True(RoadBridgeJobsApi.TryGetJobStatus(job.JobId, out string statusRestored, out _, out _, out _));
        Assert.Equal("restored", statusRestored);
        Assert.DoesNotContain(playerZdo, ZDOMan.instance.DestroyQueue);
        Assert.Contains(ZDOMan.instance.Zdos, z => z.GetInt(StructurePlans.MarkerHash) == 1 && !ZDOMan.instance.DestroyQueue.Contains(z));

        RoadNetworkGenerator.Reset();
    }

    // --------------------------------------------------------- 6. TryEvaluatePlayerBridge Geometry & Continuity

    [Fact]
    public void EvaluatePlayerBridgeChecksCoverageWidthWaterClearanceHeadroomAndStepContinuity()
    {
        var crossing = RiverBridge(0, 0, span: 12f); // FromBank (-6,0) -> ToBank (+6,0), water = 30.0
        var config = BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f };
        BridgeJobRecord job = BridgeJobSelector.Select(new[] { crossing }, 7, config, null, RoadRules.Default)[0];

        // 1. Solid continuous 2 m wide deck at y=31.0 (+1.0 m above water) -> PASS!
        var fullDeck = new List<PlayerBridgePiece>();
        for (float x = -6f; x < 6f; x += 2f)
            fullDeck.Add(new PlayerBridgePiece(new Vector3(x, 30.8f, -1.0f), new Vector3(x + 2f, 31.0f, 1.0f), isWalkable: true, "wood_floor"));
        BridgeEvaluationResult pass = BridgeJobEvaluator.Evaluate(job, fullDeck);
        Assert.True(pass.MeetsDefaultSpec, pass.Summary);
        Assert.Equal(1f, pass.SpanCoverage, 3);
        Assert.True(pass.ContinuousBankToBank);
        Assert.Equal(6, pass.PlayerPieceCount);
        Assert.True(pass.MinDeckAboveWater >= 0.99f);

        // 2. Side railings along z = +-1.15 m do NOT false-fail headroom (central 2.0 m lane stays >= 1.8 m wide)!
        var withRailings = new List<PlayerBridgePiece>(fullDeck)
        {
            new(new Vector3(-6f, 31.3f, 1.05f), new Vector3(6f, 32.0f, 1.25f), isWalkable: false, "wood_beam"),
            new(new Vector3(-6f, 31.3f, -1.25f), new Vector3(6f, 32.0f, -1.05f), isWalkable: false, "wood_beam"),
        };
        Assert.True(BridgeJobEvaluator.Evaluate(job, withRailings).MeetsDefaultSpec);

        // 3. Low overhead roof across the deck at y = 32.5 (1.5 m headroom < 2.2 m) -> FAIL!
        var lowRoof = new List<PlayerBridgePiece>(fullDeck)
        {
            new(new Vector3(-2f, 32.5f, -1.5f), new Vector3(2f, 33.0f, 1.5f), isWalkable: false, "wood_roof"),
        };
        BridgeEvaluationResult roofFail = BridgeJobEvaluator.Evaluate(job, lowRoof);
        Assert.False(roofFail.MeetsDefaultSpec);
        Assert.Contains("headroom", string.Join("\n", roofFail.SliceLines));

        // 4. Mid-span gap -> FAIL!
        var withGap = fullDeck.Where(p => !(p.Min.x >= -0.1f && p.Min.x < 1.9f)).ToList();
        BridgeEvaluationResult gapFail = BridgeJobEvaluator.Evaluate(job, withGap);
        Assert.False(gapFail.MeetsDefaultSpec);
        Assert.False(gapFail.ContinuousBankToBank);
        Assert.True(gapFail.SpanCoverage < 0.95f);

        // 5. Too narrow (1.0 m wide < 1.8 m) -> FAIL!
        var narrow = fullDeck.Select(p => new PlayerBridgePiece(new Vector3(p.Min.x, p.Min.y, -0.5f), new Vector3(p.Max.x, p.Max.y, 0.5f), true, "wood_floor_1x1")).ToList();
        BridgeEvaluationResult narrowFail = BridgeJobEvaluator.Evaluate(job, narrow);
        Assert.False(narrowFail.MeetsDefaultSpec);
        Assert.Equal(0f, narrowFail.SpanCoverage);

        // 6. Submerged / too close to water (y = 30.1 < 30.0 + 0.3) -> FAIL!
        var submerged = fullDeck.Select(p => new PlayerBridgePiece(new Vector3(p.Min.x, 29.9f, p.Min.z), new Vector3(p.Max.x, 30.1f, p.Max.z), true, "wood_floor")).ToList();
        BridgeEvaluationResult waterFail = BridgeJobEvaluator.Evaluate(job, submerged);
        Assert.False(waterFail.MeetsDefaultSpec);

        // 7. Unwalkable vertical cliff step (+0.8 m > StairLayout.StepUp) between halves -> FAIL continuity!
        var cliffStep = fullDeck.Select(p => p.Min.x >= 0f
            ? new PlayerBridgePiece(new Vector3(p.Min.x, p.Min.y + 0.8f, p.Min.z), new Vector3(p.Max.x, p.Max.y + 0.8f, p.Max.z), true, "wood_floor")
            : p).ToList();
        BridgeEvaluationResult stepFail = BridgeJobEvaluator.Evaluate(job, cliffStep);
        Assert.False(stepFail.MeetsDefaultSpec);
        Assert.False(stepFail.ContinuousBankToBank);
        Assert.Contains("unwalkable step", stepFail.Summary);

        // 8. Live evaluation returns false ("crossing zone not loaded") when any corridor zone is not loaded.
        Assert.False(BridgeJobEvaluator.TryEvaluateLive(job, out BridgeEvaluationResult notLoaded, isZoneLoaded: _ => false));
        Assert.Equal("crossing zone not loaded", notLoaded.Summary);
    }

    // --------------------------------------------------------- 7. RoadLocationsApi

    [Fact]
    public void RoadLocationsApiRegistersQueriesAndRespectsNeverADestinationAndForwarder()
    {
        const string customLoc = "TestMod_BridgeOutpost";
        const string reqLoc = "TestMod_RequiredHarbour";
        try
        {
            int rev0 = RoadLocationsApi.Revision;
            Assert.False(RoadLocationsApi.IsCustomLocation(customLoc));
            Assert.False(RoadLocationsApi.IsRequiredLocation(reqLoc));

            // Obsolete RoadNetworkGenerator.RegisterLocation forwarder updates the same backing set.
#pragma warning disable CS0618
            RoadNetworkGenerator.RegisterLocation(customLoc);
#pragma warning restore CS0618
            Assert.True(RoadLocationsApi.Revision > rev0);
            Assert.True(RoadLocationsApi.IsCustomLocation(customLoc));
            Assert.True(RoadLocationsApi.IsRoadLocation(customLoc));
            Assert.Contains(customLoc, RoadLocationsApi.GetRegisteredLocations());

            // RegisterRequiredLocation marks both custom and required.
            Assert.True(RoadLocationsApi.RegisterRequiredLocation(reqLoc));
            Assert.True(RoadLocationsApi.IsRequiredLocation(reqLoc));
            Assert.True(RoadLocationsApi.IsCustomLocation(reqLoc));
            Assert.True(RoadLocationsApi.IsRoadLocation(reqLoc));

            // NeverADestination (Hildir's quest locations) cannot be overridden even if registered!
            const string hildir = "Hildir_crypt";
            RoadLocationsApi.RegisterRequiredLocation(hildir);
            Assert.False(RoadLocationsApi.IsRoadLocation(hildir));
            RoadLocationsApi.UnregisterRequiredLocation(hildir);
            RoadLocationsApi.UnregisterLocation(hildir);

            // Unregister removes cleanly.
            Assert.True(RoadLocationsApi.UnregisterLocation(customLoc));
            Assert.False(RoadLocationsApi.IsCustomLocation(customLoc));
            Assert.True(RoadLocationsApi.UnregisterRequiredLocation(reqLoc));
            Assert.True(RoadLocationsApi.UnregisterLocation(reqLoc));
            Assert.False(RoadLocationsApi.IsRequiredLocation(reqLoc));
        }
        finally
        {
            RoadLocationsApi.UnregisterLocation(customLoc);
            RoadLocationsApi.UnregisterRequiredLocation(reqLoc);
            RoadLocationsApi.UnregisterLocation(reqLoc);
        }
    }

    // --------------------------------------------------------- 8. Zero-Reference Reflection Binding Signature Tests

    private delegate bool TryGetJobDel(string jobId, out Vector3 center, out Vector3 fromBank, out Vector3 toBank,
        out float spanMeters, out float deckHeight, out int biome, out string crossingType, out string kit, out int priority);
    private delegate bool TryGetJobDetailsDel(string jobId, out float cx, out float cy, out float cz,
        out float fx, out float fy, out float fz, out float tx, out float ty, out float tz,
        out float spanMeters, out float deckHeight, out int biome, out string crossingType, out string kit, out int priority);
    private delegate bool TryGetJobStatusDel(string jobId, out string status, out string ownerModGuid, out string assigneeId, out double changedWorldTime);
    private delegate bool TryFindNearestJobDel(Vector3 position, float radiusMeters, string statusFilter, out string jobId, out Vector3 center, out float distanceMeters);
    private delegate bool TryGetBlockingJobsDel(string firstRouteId, string secondRouteId, out IList<string> blockingJobIds);
    private delegate bool TryClaimDel(string jobId, string ownerModGuid, string assigneeId, out string reason);
    private delegate bool TryAbandonDel(string jobId, string ownerModGuid, out string reason);
    private delegate bool TryCompleteDel(string jobId, string ownerModGuid, string completedById, out string reason);
    private delegate bool TryRestoreDel(string jobId, string ownerModGuid, bool forceClear, out string reason);
    private delegate bool TryEvalDel(string jobId, out bool meetsDefaultSpec, out float spanCoverage, out int playerPieceCount, out float minDeckAboveWater, out string summary);

    private delegate bool IsPointInUncompletedJobCorridorDel(Vector3 position, float extraPadding);

    [Fact]
    public void PublicApisExposeOnlyReflectionSafeTypesWithUniqueMethodNamesAndBindViaCreateDelegate()
    {
        var allowed = new HashSet<Type>
        {
            typeof(void), typeof(bool), typeof(int), typeof(long), typeof(float), typeof(double),
            typeof(string), typeof(Vector3), typeof(IList<string>), typeof(Action),
        };

        void VerifyReflectionSafeApi(Type apiType, int expectedVersion)
        {
            FieldInfo? versionField = apiType.GetField("ApiVersion", BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(versionField);
            Assert.Equal(expectedVersion, (int)versionField!.GetRawConstantValue()!);

            MethodInfo[] methods = apiType.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
            // Zero overloaded public method names: Type.GetMethod(name) must always be unambiguous.
            var dupNames = methods.GroupBy(m => m.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            Assert.Empty(dupNames);

            foreach (MethodInfo m in methods)
            {
                Assert.True(allowed.Contains(m.ReturnType), $"{apiType.Name}.{m.Name} returns non-reflection-safe type {m.ReturnType}");
                foreach (ParameterInfo p in m.GetParameters())
                {
                    Type elem = p.ParameterType.IsByRef ? p.ParameterType.GetElementType()! : p.ParameterType;
                    Assert.True(allowed.Contains(elem), $"{apiType.Name}.{m.Name} param '{p.Name}' uses non-reflection-safe type {elem}");
                }
            }
        }

        VerifyReflectionSafeApi(typeof(RoadBridgeJobsApi), expectedVersion: 1);
        VerifyReflectionSafeApi(typeof(RoadLocationsApi), expectedVersion: 1);

        // Bind every RoadBridgeJobsApi v1 member using the exact RoadTravelBridge reflection idiom.
        static T Bind<T>(Type type, string name) where T : Delegate =>
            (T)Delegate.CreateDelegate(typeof(T), type.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!);

        Type jobs = typeof(RoadBridgeJobsApi);
        var getReady = Bind<Func<bool>>(jobs, "get_Ready");
        var getRevision = Bind<Func<int>>(jobs, "get_Revision");
        var getNetVer = Bind<Func<int>>(jobs, "get_NetworkVersion");
        var getIds = Bind<Func<IList<string>>>(jobs, "GetJobIds");
        var tryGet = Bind<TryGetJobDel>(jobs, "TryGetJob");
        var tryGetDetails = Bind<TryGetJobDetailsDel>(jobs, "TryGetJobDetails");
        var tryStatus = Bind<TryGetJobStatusDel>(jobs, "TryGetJobStatus");
        var tryNearest = Bind<TryFindNearestJobDel>(jobs, "TryFindNearestJob");
        var tryBlocking = Bind<TryGetBlockingJobsDel>(jobs, "TryGetBlockingJobs");
        var tryClaim = Bind<TryClaimDel>(jobs, "TryClaimJob");
        var tryAbandon = Bind<TryAbandonDel>(jobs, "TryAbandonJob");
        var tryComplete = Bind<TryCompleteDel>(jobs, "TryCompleteJob");
        var tryRestore = Bind<TryRestoreDel>(jobs, "TryRestoreBridge");
        var tryEval = Bind<TryEvalDel>(jobs, "TryEvaluatePlayerBridge");
        var inCorridor = Bind<IsPointInUncompletedJobCorridorDel>(jobs, "IsPointInUncompletedJobCorridor");

        // Public reflection-safe JobsChanged event binds cleanly via EventInfo.AddEventHandler without throwing.
        EventInfo? jobsChangedEvent = jobs.GetEvent("JobsChanged", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(jobsChangedEvent);
        int changedCount = 0;
        Action onChanged = () => changedCount++;
        jobsChangedEvent!.AddEventHandler(null, onChanged);
        try
        {
            // Smoke-invoke through bound delegates.
            var crossing = RiverBridge(42, 84, span: 18f);
            var selected = BridgeJobSelector.Select(new[] { crossing }, 101,
                BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f }, null, RoadRules.Default);
            BridgeJobRegistry.SetAll(selected, enabled: true);

            Assert.True(changedCount >= 1);
            Assert.True(getReady());
            Assert.True(getRevision() > 0);
            _ = getNetVer();
            IList<string> ids = getIds();
            string id = Assert.Single(ids);
            Assert.True(inCorridor(new Vector3(42, 0, 84), 0f));
            Assert.True(inCorridor(new Vector3(42, 0, 84 + BridgeJobEvaluator.CorridorHalfWidth + 1.5f), 2f));
            Assert.False(inCorridor(new Vector3(42, 0, 84 + BridgeJobEvaluator.CorridorHalfWidth + 1.5f), 0f));
            Assert.True(tryGet(id, out Vector3 c, out _, out _, out float span, out _, out _, out string ctype, out _, out _));
            Assert.Equal(18f, span, 2);
            Assert.Equal("river_bridge", ctype);
            Assert.True(tryGetDetails(id, out float cx, out _, out float cz, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _));
            Assert.Equal(c.x, cx, 3);
            Assert.Equal(c.z, cz, 3);
            Assert.True(tryStatus(id, out string st, out _, out _, out _));
            Assert.Equal("open", st);
            Assert.True(tryNearest(new Vector3(45, 0, 84), 20f, "open", out string nearId, out _, out float dist));
            Assert.Equal(id, nearId);
            Assert.True(dist < 5f);
            Assert.False(tryBlocking("bad", "bad", out _));
            // Completing fires JobsChanged and clears uncompleted corridor predicate.
            int beforeComplete = changedCount;
            Assert.True(BridgeJobRegistry.TryComplete(id, "m", "p", out _, requireServer: false));
            Assert.True(changedCount > beforeComplete);
            Assert.False(inCorridor(new Vector3(42, 0, 84), 0f));
            // Without a server ZNet instance, mutations safely refuse with actionable reasons!
            Assert.False(tryClaim(id, "m", "p", out string r1)); Assert.NotEmpty(r1);
            Assert.False(tryAbandon(id, "m", out string r2)); Assert.NotEmpty(r2);
            Assert.False(tryComplete(id, "m", "p", out string r3)); Assert.NotEmpty(r3);
            Assert.False(tryRestore(id, "m", false, out string r4)); Assert.NotEmpty(r4);
            Assert.False(tryEval(id, out _, out _, out _, out _, out string r5)); Assert.NotEmpty(r5);
        }
        finally
        {
            jobsChangedEvent.RemoveEventHandler(null, onChanged);
        }

        // Bind RoadLocationsApi v1 members via reflection too.
        Type locs = typeof(RoadLocationsApi);
        _ = Bind<Func<bool>>(locs, "get_Ready");
        _ = Bind<Func<int>>(locs, "get_Revision");
        _ = Bind<Func<int>>(locs, "get_NetworkVersion");
        _ = Bind<Func<string, bool>>(locs, "RegisterLocation");
        _ = Bind<Func<string, bool>>(locs, "UnregisterLocation");
        _ = Bind<Func<string, bool>>(locs, "RegisterRequiredLocation");
        _ = Bind<Func<string, bool>>(locs, "UnregisterRequiredLocation");
        _ = Bind<Func<IList<string>>>(locs, "GetRegisteredLocations");
        _ = Bind<Func<string, bool>>(locs, "IsRoadLocation");
        _ = Bind<Func<string, bool>>(locs, "IsCustomLocation");
        _ = Bind<Func<string, bool>>(locs, "IsRequiredLocation");
        _ = Bind<Func<string, Vector3, float, bool>>(locs, "IsLocationReached");
    }

    // --------------------------------------------------------- 9. BridgeJobsCutPortLinks (Prefer / Allow / Never)

    [Fact]
    public void CutPortLinksPolicyControlsPortOnlyExclusionNeutralityAndBoostAndPreservesRequiredLocationBonus()
    {
        // Port location classification lives in LocationRules.IsPortLocation (delegated by BridgeJobSelector.IsPortLocationName).
        Assert.True(LocationRules.IsPortLocation("MWL_Port1"));
        Assert.True(LocationRules.IsPortLocation("MWL_PortLocation"));
        Assert.True(LocationRules.IsPortLocation("MWL_DragonPort1"));
        Assert.True(LocationRules.IsPortLocation("MWL_PortStone1"));
        Assert.True(LocationRules.IsPortLocation("CustomHarbour", "MWL_Ports"));
        Assert.True(BridgeJobSelector.IsPortLocationName("MWL_Port1"));
        Assert.True(BridgeJobSelector.IsPortLocationName("MWL_Port2"));
        Assert.True(BridgeJobSelector.IsPortLocationName("Port"));
        Assert.True(BridgeJobSelector.IsPortLocationName("MeadowsPort"));
        Assert.True(BridgeJobSelector.IsPortLocationName("Custom_Port_South"));
        Assert.False(LocationRules.IsPortLocation("Portal"));
        Assert.False(BridgeJobSelector.IsPortLocationName("Portal"));
        Assert.False(BridgeJobSelector.IsPortLocationName("StonePortal"));
        Assert.False(BridgeJobSelector.IsPortLocationName("Teleport"));
        Assert.False(BridgeJobSelector.IsPortLocationName("SupportTower"));
        Assert.False(BridgeJobSelector.IsPortLocationName("Eikthyrnir"));

        // Graph topology:
        // - portBridge (40..60, z=0) is the ONLY link to MWL_Port1 at (95, 0)
        // - reqBridge  (40..60, z=500) is the ONLY link to Eikthyrnir (required boss altar) at (95, 500)
        // - loopBridgeA (40..60, z=1000) & loopBridgeB (40..60, z=1040) BOTH link to MWL_Port2 at (95, 1020) -> neither is a cut-edge!
        // - regularBridge (40..60, z=1500) leads only to a regular camp at (95, 1500)
        var pts = new List<RoadTopology.SourcePoint>();
        pts.AddRange(RoadLine(new Vector2(0, 0), new Vector2(40, 0)));
        pts.AddRange(RoadLine(new Vector2(60, 0), new Vector2(100, 0)));

        pts.AddRange(RoadLine(new Vector2(0, 500), new Vector2(40, 500)));
        pts.AddRange(RoadLine(new Vector2(60, 500), new Vector2(100, 500)));

        pts.AddRange(RoadLine(new Vector2(0, 1000), new Vector2(40, 1000)));
        pts.AddRange(RoadLine(new Vector2(0, 1000), new Vector2(0, 1040)));
        pts.AddRange(RoadLine(new Vector2(0, 1040), new Vector2(40, 1040)));
        pts.AddRange(RoadLine(new Vector2(60, 1000), new Vector2(100, 1000)));
        pts.AddRange(RoadLine(new Vector2(100, 1000), new Vector2(100, 1040)));
        pts.AddRange(RoadLine(new Vector2(60, 1040), new Vector2(100, 1040)));

        pts.AddRange(RoadLine(new Vector2(0, 1500), new Vector2(40, 1500)));
        pts.AddRange(RoadLine(new Vector2(60, 1500), new Vector2(100, 1500)));

        var portBridge = RiverBridge(50, 0, span: 20f, fairway: 10f, island: 1);
        var reqBridge = RiverBridge(50, 500, span: 20f, fairway: 10f, island: 1);
        var loopBridgeA = RiverBridge(50, 1000, span: 20f, fairway: 10f, island: 1);
        var loopBridgeB = RiverBridge(50, 1040, span: 20f, fairway: 10f, island: 1);
        var regularBridge = RiverBridge(50, 1500, span: 20f, fairway: 10f, island: 1);

        var rulesWithReqPort = RoadRules.Default with { RequiredLocations = LocationNames.Parse("MWL_Port1,MWL_Port2") };
        var locations = new[]
        {
            ("WoodHouse_PortWest", new Vector2(5, 0), 10f),
            ("MWL_Port1", new Vector2(95, 0), 10f),
            ("WoodHouse_ReqWest", new Vector2(5, 500), 10f),
            ("Eikthyrnir", new Vector2(95, 500), 10f),
            ("WoodHouse_LoopWest", new Vector2(5, 1020), 10f),
            ("MWL_Port2", new Vector2(95, 1020), 10f),
            ("WoodHouse_RegWest", new Vector2(5, 1500), 10f),
            ("WoodHouse1", new Vector2(95, 1500), 10f),
        };

        var (portOnly, reqOnly) = BridgeJobSelector.AnalyzeLinkImportance(
            pts,
            new[] { portBridge, reqBridge, loopBridgeA, loopBridgeB, regularBridge },
            Array.Empty<RoadTopology.SourceLink>(),
            locations,
            rulesWithReqPort);

        Assert.Contains(portBridge, portOnly);
        Assert.DoesNotContain(portBridge, reqOnly); // Port policy governs MWL_Port1 even when listed in RequiredLocations
        Assert.Contains(reqBridge, reqOnly);
        Assert.DoesNotContain(reqBridge, portOnly);
        Assert.DoesNotContain(loopBridgeA, portOnly); // Alternate loop bridge exists -> NOT the only link
        Assert.DoesNotContain(loopBridgeB, portOnly);
        Assert.DoesNotContain(regularBridge, portOnly);
        Assert.DoesNotContain(regularBridge, reqOnly);

        // Policy = Never: excludes port-only crossing completely; non-port crossings remain eligible.
        var baseCfg = BridgeJobConfig.Default with
        {
            Enabled = true,
            TargetShare = 1f,
            MaxPerIsland = 10,
            StarterIslandCap = 10,
            MinSpacingMeters = 100f,
        };
        var neverJobs = BridgeJobSelector.Select(
            new[] { portBridge, regularBridge },
            worldSeed: 777,
            config: baseCfg with { CutPortLinks = BridgeJobPortLinkPolicy.Never },
            world: null,
            rules: rulesWithReqPort,
            isImportantLink: reqOnly.Contains,
            isPortOnlyLink: portOnly.Contains);
        Assert.Single(neverJobs);
        Assert.True(Mathf.Abs(neverJobs[0].Center.z - 1500f) < 1f, "Never must skip the port-only bridge");

        // Policy = Allow (default): port-only link gets neither bonus nor exclusion; required-Location bonus is unchanged!
        int scoreRegular = BridgeJobSelector.Score(regularBridge, Heightmap.Biome.Meadows, importantLink: false, isPortOnlyLink: false, BridgeJobPortLinkPolicy.Allow);
        int scorePortAllow = BridgeJobSelector.Score(portBridge, Heightmap.Biome.Meadows, importantLink: false, isPortOnlyLink: true, BridgeJobPortLinkPolicy.Allow);
        int scoreReqAllow = BridgeJobSelector.Score(reqBridge, Heightmap.Biome.Meadows, importantLink: true, isPortOnlyLink: false, BridgeJobPortLinkPolicy.Allow);
        Assert.Equal(scoreRegular, scorePortAllow);
        Assert.Equal(scoreRegular + BridgeJobSelector.BonusImportantLink, scoreReqAllow);

        var allowAll = BridgeJobSelector.Select(
            new[] { portBridge, regularBridge, reqBridge },
            worldSeed: 777,
            config: baseCfg with { CutPortLinks = BridgeJobPortLinkPolicy.Allow },
            world: null,
            rules: rulesWithReqPort,
            isImportantLink: reqOnly.Contains,
            isPortOnlyLink: portOnly.Contains);
        Assert.Equal(3, allowAll.Count);

        // Policy = Prefer: boosts port-only link by BonusPortLink so it wins a MaxPerIsland=1 race over a regular river bridge!
        int scorePortPrefer = BridgeJobSelector.Score(portBridge, Heightmap.Biome.Meadows, importantLink: false, isPortOnlyLink: true, BridgeJobPortLinkPolicy.Prefer);
        Assert.Equal(scoreRegular + BridgeJobSelector.BonusPortLink, scorePortPrefer);

        var preferOne = BridgeJobSelector.Select(
            new[] { regularBridge, portBridge },
            worldSeed: 777,
            config: baseCfg with { MaxPerIsland = 1, CutPortLinks = BridgeJobPortLinkPolicy.Prefer },
            world: null,
            rules: rulesWithReqPort,
            isImportantLink: reqOnly.Contains,
            isPortOnlyLink: portOnly.Contains);
        Assert.Single(preferOne);
        Assert.True(Mathf.Abs(preferOne[0].Center.z - 0f) < 1f, "Prefer must prioritize the port-only bridge");
    }

    // --------------------------------------------------------- 10. BridgeJobsAutoComplete (true vs false)

    [Fact]
    public void AutoCompleteCompletesOpenAndClaimedJobsWhenEnabledAndLeavesThemAloneWhenDisabled()
    {
        using var worldScope = new ValheimWorldScope()
            .WithWorld(new JobRiverWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .AsServer();

        ZNetScene.instance!.AddPrefab("wood_floor");
        RoadCrossing crossing = RiverBridge(0f, 0f, span: 12f, fairway: 8f); // FromBank (-6,0) -> ToBank (+6,0)
        var config = BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        BridgeJobRecord job = Assert.Single(BridgeJobSelector.Select(new[] { crossing }, 505, config, null, RoadRules.Default));
        BridgeJobRegistry.SetAll(new[] { job }, enabled: true);

        // Mark corridor zones generated.
        foreach (Vector2s z in BridgeJobEvaluator.CorridorZones(job.FromBank2D, job.ToBank2D))
            ZoneSystem.instance!.m_generatedZones.Add(z);

        // Build a complete, walkable player bridge (2x2 wood_floor pieces across -6..+6 at y=31.0).
        int floorHash = "wood_floor".GetStableHashCode();
        var playerZdos = new List<ZDO>();
        for (float x = -5f; x <= 5f; x += 2f)
        {
            ZDO zdo = ZDOMan.instance!.CreateNewZDO(new Vector3(x, 31.0f, 0f), floorHash);
            zdo.Set(ZDOVars.s_creator, 424242L);
            playerZdos.Add(zdo);
        }

        // Verify BridgeJobsAutoComplete = false leaves the open job uncompleted for quest mods!
        int linkRev0 = BridgeJobRegistry.LinkRevision;
        Assert.True(BridgeJobMonitor.NotifyPieceChange(new Vector3(0f, 31f, 0f), currentTime: 10f));
        BridgeJobMonitor.Tick(11f, RoadRules.Default, autoCompleteEnabled: false, isZoneLoaded: _ => true, requireServer: false);
        Assert.True(BridgeJobRegistry.TryGet(job.JobId, out var stillOpen));
        Assert.Equal(BridgeJobStatus.Open, stillOpen!.Status);
        Assert.Equal(linkRev0, BridgeJobRegistry.LinkRevision);

        // Also stays Claimed when autoCompleteEnabled = false.
        Assert.True(BridgeJobRegistry.TryClaim(job.JobId, "external.quests", "hero_1", out _, requireServer: false));
        Assert.False(BridgeJobMonitor.TryAutoCompleteJob(BridgeJobRegistry.Snapshot()[0], autoCompleteEnabled: false, out _, isZoneLoaded: _ => true, requireServer: false));
        Assert.True(BridgeJobRegistry.TryGet(job.JobId, out var stillClaimed));
        Assert.Equal(BridgeJobStatus.Claimed, stillClaimed!.Status);

        // With autoCompleteEnabled = true, a Claimed job auto-completes AND preserves claiming mod & assignee metadata!
        Assert.True(BridgeJobMonitor.NotifyPieceChange(new Vector3(0f, 31f, 0f), currentTime: 20f));
        BridgeJobMonitor.Tick(20.5f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.True(BridgeJobRegistry.TryGet(job.JobId, out var completedClaimed));
        Assert.Equal(BridgeJobStatus.Completed, completedClaimed!.Status);
        Assert.Equal("external.quests", completedClaimed.OwnerModGuid);
        Assert.Equal("hero_1", completedClaimed.AssigneeId);
        Assert.True(BridgeJobRegistry.LinkRevision > linkRev0);
        Assert.False(BridgeJobRegistry.BlocksTopologyLink(crossing));

        // Open job with an incomplete bridge (4 m mid-span gap) stays Open even with autoCompleteEnabled = true.
        BridgeJobRegistry.SetAll(new[] { job }, enabled: true);
        ZDOMan.instance!.DestroyZDO(playerZdos[2]);
        ZDOMan.instance.DestroyZDO(playerZdos[3]);
        ZDOMan.instance.ProcessDestroyed();
        Assert.False(BridgeJobMonitor.TryAutoCompleteJob(job, autoCompleteEnabled: true, out _, isZoneLoaded: _ => true, requireServer: false));
        Assert.Equal(BridgeJobStatus.Open, BridgeJobRegistry.Snapshot()[0].Status);

        // Fill the gap -> Open job auto-completes via NotifyPieceChange + Tick and records creator ID!
        ZDO replacement1 = ZDOMan.instance.CreateNewZDO(new Vector3(-1f, 31.0f, 0f), floorHash);
        replacement1.Set(ZDOVars.s_creator, 424242L);
        ZDO replacement2 = ZDOMan.instance.CreateNewZDO(new Vector3(1f, 31.0f, 0f), floorHash);
        replacement2.Set(ZDOVars.s_creator, 424242L);
        Assert.True(BridgeJobMonitor.NotifyPieceChange(new Vector3(1f, 31f, 0f), currentTime: 30f));
        BridgeJobMonitor.Tick(30.5f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.True(BridgeJobRegistry.TryGet(job.JobId, out var completedOpen));
        Assert.Equal(BridgeJobStatus.Completed, completedOpen!.Status);
        Assert.Equal(ProceduralRoadsPlugin.ModGUID, completedOpen.OwnerModGuid);
        Assert.Equal("424242", completedOpen.AssigneeId);
    }

    // --------------------------------------------------------- 11. Completed-site re-check, TryReopen & zones_reset recovery

    [Fact]
    public void CompletedSiteRecheckReopensOnFailureAndZoneResetWhileGuardingUnloadedZonesAndPlayerPieces()
    {
        using var worldScope = new ValheimWorldScope()
            .WithWorld(new JobRiverWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .AsServer();

        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        RoadNetworkGenerator.MarkLocationsReady();
        RoadLocationProtection.Set(Array.Empty<RoadLocationProtection.Footprint>());
        RoadRules rules = RoadRules.Plain with { GradeCap = RoadConstants.DefaultMaxRoadGrade };
        RoadRules.AmbientForTests = rules;

        // 1) Multi-zone unloaded guard: crossing centred at x=32 spans zone (0,0) and zone (1,0)!
        RoadCrossing borderCrossing = RiverBridge(32f, 0f, span: 16f, fairway: 8f); // FromBank (24,0) -> ToBank (40,0)
        var jobCfg = BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        BridgeJobRecord borderJob = Assert.Single(BridgeJobSelector.Select(new[] { borderCrossing }, 888, jobCfg, null, rules));
        HashSet<Vector2s> borderZones = BridgeJobEvaluator.CorridorZones(borderJob.FromBank2D, borderJob.ToBank2D);
        Assert.True(borderZones.Count >= 2, "expected crossing over x=32 to span at least 2 zones");
        Vector2s loadedOnlyZone = borderZones.First();

        BridgeJobRegistry.SetAll(new[] { borderJob }, enabled: true);
        Assert.True(BridgeJobRegistry.TryComplete(borderJob.JobId, "test.mod", "builder", out _, requireServer: false));
        int revBeforeUnloadedCheck = BridgeJobRegistry.LinkRevision;

        // CRITICAL GUARD: Even with 0 player pieces visible, if ANY corridor zone is unloaded, MUST NOT reopen!
        Assert.False(BridgeJobMonitor.TryRecheckCompletedJob(
            BridgeJobRegistry.Snapshot()[0],
            rules,
            out string unloadedReason,
            zoneJustReset: false,
            isZoneLoaded: z => z == loadedOnlyZone,
            requireServer: false));
        Assert.Equal("crossing zone not loaded", unloadedReason);
        Assert.Equal(BridgeJobStatus.Completed, BridgeJobRegistry.Snapshot()[0].Status);
        Assert.Equal(revBeforeUnloadedCheck, BridgeJobRegistry.LinkRevision);
        Assert.False(BridgeJobRegistry.BlocksTopologyLink(borderCrossing));

        // 2) Full live river crossing for player-demolition reopen, surviving player piece protection, and zones_reset recovery!
        var island = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-216, -120), Max = new Vector2(216, 120) };
        for (int x = -27; x <= 27; x++)
            for (int z = -15; z <= 15; z++)
                island.Cells.Add(new Vector2Int(x, z));
        ManualRoads.Commit(ManualRoads.Prepare(rules, new[] { new Vector2(-160, 0), new Vector2(160, 0) }, false, new[] { island }), rules);
        BuiltBridges.Reset();
        StructureAppendQueue.Reset();

        RoadCrossing site = Assert.Single(BridgeLayout.DistinctSites(RoadNetworkGenerator.GetRoadCrossings()), BridgeStructures.HasDeck);
        ZNetScene.instance!.AddPrefab("wood_floor");
        foreach (StructurePiece p in BridgeStructures.SolveComplete(site, WorldGenerator.instance!, WorldGenerator.instance!.GetSeed(), rules))
            if (ZNetScene.instance.GetPrefab(p.Prefab) == null)
                ZNetScene.instance.AddPrefab(p.Prefab);

        BridgeJobRecord siteJob = Assert.Single(BridgeJobSelector.Select(new[] { site }, WorldGenerator.instance!.GetSeed(), jobCfg, WorldGenerator.instance, rules));
        BridgeJobRegistry.SetAll(new[] { siteJob }, enabled: true);
        HashSet<Vector2s> siteZones = BridgeJobEvaluator.CorridorZones(siteJob.FromBank2D, siteJob.ToBank2D);
        foreach (Vector2s z in siteZones)
            ZoneSystem.instance!.m_generatedZones.Add(z);

        // Place a passing player bridge across the river span.
        int floorHash = "wood_floor".GetStableHashCode();
        var placedPlanks = new List<ZDO>();
        float spanLen = Vector2.Distance(siteJob.FromBank2D, siteJob.ToBank2D);
        Vector2 dir = (siteJob.ToBank2D - siteJob.FromBank2D).normalized;
        for (float d = 0f; d <= spanLen; d += 1.5f)
        {
            Vector2 p = siteJob.FromBank2D + dir * d;
            ZDO zdo = ZDOMan.instance!.CreateNewZDO(new Vector3(p.x, siteJob.DeckHeight, p.y), floorHash);
            zdo.Set(ZDOVars.s_creator, 777L);
            placedPlanks.Add(zdo);
        }

        // Auto-complete the job.
        Assert.True(BridgeJobMonitor.TryAutoCompleteJob(siteJob, autoCompleteEnabled: true, out _, isZoneLoaded: _ => true));
        Assert.Equal(BridgeJobStatus.Completed, BridgeJobRegistry.Snapshot()[0].Status);
        Assert.False(BridgeJobRegistry.BlocksTopologyLink(site));

        // While all planks stand and zones are loaded, re-check keeps it Completed!
        Assert.False(BridgeJobMonitor.TryRecheckCompletedJob(BridgeJobRegistry.Snapshot()[0], rules, out _, zoneJustReset: false, isZoneLoaded: _ => true));
        Assert.Equal(BridgeJobStatus.Completed, BridgeJobRegistry.Snapshot()[0].Status);

        // Demolish the middle planks, leaving the first bank plank standing -> re-check reopens to Open, drops topology link,
        // re-lays ruin pieces, and NEVER deletes the surviving player plank!
        ZDO survivingPlayerPlank = placedPlanks[0];
        for (int i = 1; i < placedPlanks.Count; i++)
            ZDOMan.instance!.DestroyZDO(placedPlanks[i]);
        ZDOMan.instance!.ProcessDestroyed();

        int linkRevBeforeReopen = BridgeJobRegistry.LinkRevision;
        Assert.True(BridgeJobMonitor.NotifyPieceChange(siteJob.Center, currentTime: 50f));
        BridgeJobMonitor.Tick(50.5f, rules, autoCompleteEnabled: true, isZoneLoaded: _ => true);

        Assert.True(BridgeJobRegistry.TryGet(siteJob.JobId, out var reopenedAfterDemo));
        Assert.Equal(BridgeJobStatus.Open, reopenedAfterDemo!.Status);
        Assert.True(BridgeJobRegistry.LinkRevision > linkRevBeforeReopen);
        Assert.True(BridgeJobRegistry.BlocksTopologyLink(site));
        Assert.Contains(survivingPlayerPlank, ZDOMan.instance.Zdos);
        Assert.DoesNotContain(survivingPlayerPlank, ZDOMan.instance.DestroyQueue);
        // Ruin pieces are eligible to lay again, non-deck ruin pieces were spawned, and NONE sit within clearance of survivingPlayerPlank!
        Assert.NotEmpty(BridgeStructures.PiecesOf(site, WorldGenerator.instance!, WorldGenerator.instance!.GetSeed(), rules));
        var spawnedRuins = ZDOMan.instance.Zdos
            .Where(z => z.GetInt(StructurePlans.MarkerHash) == 1 && !ZDOMan.instance.DestroyQueue.Contains(z))
            .ToList();
        Assert.NotEmpty(spawnedRuins);
        Assert.All(spawnedRuins, z =>
            Assert.True(Vector3.Distance(z.GetPosition(), survivingPlayerPlank.GetPosition()) >= BridgeJobEvaluator.RuinPlayerClearance - 1e-3f,
                "ruin piece must not spawn within player-piece clearance"));

        // 3) zones_reset recovery for a Restored job (TryRestoreBridge):
        ZDOMan.instance.DestroyZDO(survivingPlayerPlank);
        ZDOMan.instance.ProcessDestroyed();
        Assert.True(RoadBridgeJobsApi.TryRestoreBridge(siteJob.JobId, "test.mod", forceClear: true, out string restReason), restReason);
        Assert.Equal(BridgeJobStatus.Restored, BridgeJobRegistry.Snapshot()[0].Status);
        Assert.False(BridgeJobRegistry.BlocksTopologyLink(site));

        // While procedural bridge ZDOs stand, re-check keeps it Restored!
        Assert.False(BridgeJobMonitor.TryRecheckCompletedJob(BridgeJobRegistry.Snapshot()[0], rules, out _, zoneJustReset: false, isZoneLoaded: _ => true));
        Assert.Equal(BridgeJobStatus.Restored, BridgeJobRegistry.Snapshot()[0].Status);

        // Simulate Upgrade World zones_reset: wipe all procedural bridge ZDOs in the zone and invoke OnZoneSpawned(Full)!
        Vector2s centerZone = ZoneSystem.GetZone(siteJob.Center);
        StructurePlans.MarkSpawned(centerZone);
        foreach (ZDO zdo in ZDOMan.instance.Zdos.Where(z => z.GetInt(StructurePlans.MarkerHash) == 1).ToList())
            ZDOMan.instance.DestroyZDO(zdo);
        ZDOMan.instance.ProcessDestroyed();

        // SpawnMode.Client (normal reload) must NOT reopen!
        StructurePlacement.OnZoneSpawned(centerZone, ZoneSystem.SpawnMode.Client, rules);
        Assert.Equal(BridgeJobStatus.Restored, BridgeJobRegistry.Snapshot()[0].Status);

        // SpawnMode.Full (fresh zone reset) reopens Restored -> Open, removes topology link, and re-lays ruin pieces!
        int linkRevBeforeReset = BridgeJobRegistry.LinkRevision;
        int spawnedRuin = StructurePlacement.OnZoneSpawned(centerZone, ZoneSystem.SpawnMode.Full, rules);
        Assert.True(BridgeJobRegistry.TryGet(siteJob.JobId, out var reopenedAfterReset));
        Assert.Equal(BridgeJobStatus.Open, reopenedAfterReset!.Status);
        Assert.True(BridgeJobRegistry.LinkRevision > linkRevBeforeReset);
        Assert.True(BridgeJobRegistry.BlocksTopologyLink(site));
        Assert.True(spawnedRuin > 0, "expected DeckGone ruin pieces (abutments/debris) to be re-laid after zones_reset");

        // 4) zones_reset (SpawnMode.Ghost) also recovers a Completed player-bridge job whose ZDOs were wiped!
        Assert.True(BridgeJobRegistry.TryComplete(siteJob.JobId, "test.mod", "builder", out _));
        foreach (ZDO zdo in ZDOMan.instance.Zdos.Where(z => z.GetInt(StructurePlans.MarkerHash) == 1).ToList())
            ZDOMan.instance.DestroyZDO(zdo);
        ZDOMan.instance.ProcessDestroyed();
        StructurePlans.MarkSpawned(centerZone);

        StructurePlacement.OnZoneSpawned(centerZone, ZoneSystem.SpawnMode.Ghost, rules);
        Assert.Equal(BridgeJobStatus.Open, BridgeJobRegistry.Snapshot()[0].Status);
        Assert.True(BridgeJobRegistry.BlocksTopologyLink(site));

        RoadNetworkGenerator.Reset();
    }

    // --------------------------------------------------------- 12. Supernode Overlay & KindLinkDelta Integration

    [Fact]
    public void BridgeJobCompleteAndReopenUseSupernodeOverlayAndCompactLinkDelta()
    {
        // Four road segments on one island:
        // Comp A [0..40] --(permBridge @ 40..60)--> Comp B [60..100] --(job1 @ 100..120)--> Comp C [120..160] --(job2 @ 160..180)--> Comp D [180..220]
        var pts = RoadLine(new Vector2(0, 0), new Vector2(40, 0))
            .Concat(RoadLine(new Vector2(60, 0), new Vector2(100, 0)))
            .Concat(RoadLine(new Vector2(120, 0), new Vector2(160, 0)))
            .Concat(RoadLine(new Vector2(180, 0), new Vector2(220, 0)))
            .ToList();

        RoadCrossing permBridge = RiverBridge(50, 0, span: 20f);
        RoadCrossing jobBridge1 = RiverBridge(110, 0, span: 20f);
        RoadCrossing jobBridge2 = RiverBridge(170, 0, span: 20f);
        RoadCrossing[] allCrossings = { permBridge, jobBridge1, jobBridge2 };

        var cfg = BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4, MinSpacingMeters = 10f };
        var selected = BridgeJobSelector.Select(new[] { jobBridge1, jobBridge2 }, 707, cfg, null, RoadRules.Default);
        Assert.Equal(2, selected.Count);
        BridgeJobRegistry.SetAll(selected, enabled: true);

        string job1Id = BridgeJobRegistry.FindForCrossing(jobBridge1)!.JobId;
        string job2Id = BridgeJobRegistry.FindForCrossing(jobBridge2)!.JobId;

        // CollectCrossingLinks keeps permanent crossings as SourceLinks and bridge-job crossings as ToggleableLinks.
        var permLinks = new List<RoadTopology.SourceLink>();
        var toggleable = new List<RoadTopology.ToggleableLink>();
        RoadTopologyService.CollectCrossingLinks(allCrossings, permLinks, toggleable);
        Assert.Single(permLinks);
        Assert.Equal(2, toggleable.Count);
        Assert.All(toggleable, t => Assert.False(t.Active));

        const int netVer = 42;
        int linkRev0 = BridgeJobRegistry.LinkRevision;
        RoadTopology initialOverlay = RoadTopology.Build(netVer, 4f, pts, permLinks, Array.Empty<RoadTopology.SourceLocation>(), toggleable);
        Assert.True(initialOverlay.HasOverlay);
        Assert.Equal(3, initialOverlay.Components); // {A+B}, {C}, {D}
        Assert.Equal(2, RoadTravelApi.ApiVersion);

        RoadTopology clientTopo = RoadTopology.Deserialize(initialOverlay.Bytes)!.WithOverlay(initialOverlay.SerializeOverlay()!)!;
        Assert.True(clientTopo.HasOverlay);

        RoadTopologyService.PublishForTests(initialOverlay, linkRev0);
        int fullBuildsBefore = RoadTopologyService.FullBuildsStarted;
        int deltasBefore = RoadTopologyService.LinkDeltasApplied;

        // 1) Complete job1 -> TrySyncBridgeJobLinkStates updates via ApplyLinkStates without triggering a full Build.
        Assert.True(BridgeJobRegistry.TryComplete(job1Id, "quest.mod", "builder", out _, requireServer: false));
        Assert.True(RoadTopologyService.NeedsRebuild(netVer, BridgeJobRegistry.LinkRevision));
        long hashBeforeComplete = RoadTopologyService.Current!.Hash;
        Assert.True(RoadTopologyService.TrySyncBridgeJobLinkStates(netVer, BridgeJobRegistry.LinkRevision, requireServer: false));

        Assert.Equal(fullBuildsBefore, RoadTopologyService.FullBuildsStarted);
        Assert.Equal(deltasBefore + 1, RoadTopologyService.LinkDeltasApplied);
        Assert.False(RoadTopologyService.NeedsRebuild(netVer, BridgeJobRegistry.LinkRevision));

        RoadTopology afterComplete = RoadTopologyService.Current!;
        Assert.Equal(2, afterComplete.Components); // {A+B+C}, {D}
        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(10, 0, 0), 10f, out string rA1, out _, out _, out _));
        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(140, 0, 0), 10f, out string rC1, out _, out _, out _));
        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(200, 0, 0), 10f, out string rD1, out _, out _, out _));
        Assert.True(RoadTravelApi.Connected(rA1, rC1));
        Assert.False(RoadTravelApi.Connected(rA1, rD1));
        Assert.True(RoadBridgeJobsApi.TryGetBlockingJobs(rA1, rD1, out IList<string> blockingAD1));
        Assert.Equal(new[] { job2Id }, blockingAD1);

        // Compact KindLinkDelta packet updates client supernode overlay to matching hash.
        var deltaComplete = new Dictionary<string, bool>(StringComparer.Ordinal) { [job1Id] = true };
        ZPackage linkDeltaPkg = RoadTopologyService.EncodeLinkDeltaPackage(hashBeforeComplete, afterComplete.Hash, netVer, deltaComplete);
        Assert.True(linkDeltaPkg.GetArray().Length < 128, $"Expected compact KindLinkDelta packet, got {linkDeltaPkg.GetArray().Length} bytes");
        clientTopo = clientTopo.WithLinkStates(deltaComplete, netVer);
        Assert.Equal(afterComplete.Hash, clientTopo.Hash);

        // 2) Mark job2 restored -> merges into 1 component via overlay with zero full build.
        Assert.True(BridgeJobRegistry.TryMarkRestored(job2Id, "quest.mod", out _, requireServer: false));
        Assert.True(RoadTopologyService.TrySyncBridgeJobLinkStates(netVer, BridgeJobRegistry.LinkRevision, requireServer: false));
        Assert.Equal(fullBuildsBefore, RoadTopologyService.FullBuildsStarted);
        Assert.Equal(deltasBefore + 2, RoadTopologyService.LinkDeltasApplied);
        Assert.Equal(1, RoadTopologyService.Current!.Components);

        // 3) Reopen job1 -> splits component back apart via overlay with zero full build.
        Assert.True(BridgeJobRegistry.TryReopen(job1Id, "zones_reset", out _, requireServer: false));
        Assert.True(RoadTopologyService.TrySyncBridgeJobLinkStates(netVer, BridgeJobRegistry.LinkRevision, requireServer: false));
        Assert.Equal(fullBuildsBefore, RoadTopologyService.FullBuildsStarted);
        Assert.Equal(deltasBefore + 3, RoadTopologyService.LinkDeltasApplied);
        Assert.Equal(2, RoadTopologyService.Current!.Components);

        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(10, 0, 0), 10f, out string rA2, out _, out _, out _));
        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(140, 0, 0), 10f, out string rC2, out _, out _, out _));
        Assert.True(RoadTravelApi.TryFindRoad(new Vector3(200, 0, 0), 10f, out string rD2, out _, out _, out _));
        Assert.False(RoadTravelApi.Connected(rA2, rC2));
        Assert.True(RoadTravelApi.Connected(rC2, rD2));
        Assert.True(RoadBridgeJobsApi.TryGetBlockingJobs(rA2, rD2, out IList<string> blockingAD2));
        Assert.Equal(new[] { job1Id }, blockingAD2);
    }

    [Fact]
    public void CommitRevertPreservesBridgeJobRegistryAndAllowsCleanSupernodeRebuild()
    {
        using var scope = new ValheimWorldScope()
            .WithWorld(new BridgeTests.WideRiverWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .WithNetwork(server: true);

        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        RoadNetworkCommitLog.Reset();
        NetworkCutoff.Forget();
        NetworkCutoff.SnapshotWorld(Array.Empty<Vector2s>());
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing);
        NetworkCutoff.UseNewNetwork();
        RoadNetworkGenerator.MarkLocationsReady();

        static RoadSpatialGrid.PlannedPath MakeSegment(Vector2 from, Vector2 to, float height = 40f)
        {
            var pts = new List<Vector2>();
            var hs = new List<float>();
            var dbg = new List<RoadPointDebugInfo>();
            float len = Vector2.Distance(from, to);
            int steps = Math.Max(1, Mathf.CeilToInt(len));
            for (int i = 0; i <= steps; i++)
            {
                pts.Add(Vector2.Lerp(from, to, i / (float)steps));
                hs.Add(height);
                dbg.Add(default);
            }
            return new RoadSpatialGrid.PlannedPath(pts, hs, dbg, RoadConstants.RoadWidth, len, false);
        }

        RoadSpatialGrid.Commit(MakeSegment(new Vector2(0, 0), new Vector2(40, 0)));
        RoadSpatialGrid.Commit(MakeSegment(new Vector2(60, 0), new Vector2(100, 0)));
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadCrossing jobCrossing = RiverBridge(50, 0, span: 20f);
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadNetworkPersistence.SaveGlobalRoadData(
            new List<(Vector2, string)> { (new Vector2(0, 0), "Base road") },
            new List<RoadCrossing> { jobCrossing },
            new HashSet<Vector2s>());
        RoadSpatialGrid.Clear();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();

        var cfg = BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        BridgeJobRecord job = Assert.Single(BridgeJobSelector.Select(new[] { jobCrossing }, 909, cfg, null, RoadRules.Default));
        BridgeJobRegistry.SetAll(new[] { job }, enabled: true);

        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadTopology BuildCurrentOverlay()
        {
            var pts = RoadSpatialGrid.SnapshotAllRoadPoints().Where(p => !p.cutOnly)
                .Select(p => new RoadTopology.SourcePoint(p.p, p.h, p.w, p.IsRoad)).ToList();
            var perm = new List<RoadTopology.SourceLink>();
            var tog = new List<RoadTopology.ToggleableLink>();
            RoadTopologyService.CollectCrossingLinks(RoadNetworkGenerator.CopyRoadCrossings(), perm, tog);
            return RoadTopology.Build(RoadSpatialGrid.RoadNetworkVersion, RoadRide.Reach, pts, perm, Array.Empty<RoadTopology.SourceLocation>(), tog);
        }

        RoadTopologyService.PublishForTests(BuildCurrentOverlay(), BridgeJobRegistry.LinkRevision);

        RoadSpatialGrid.PlannedPath manualBranch = MakeSegment(new Vector2(20, 2), new Vector2(20, 22));
        RoadNetworkGenerator.AppendManualRoad(new[] { manualBranch }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            manualBranch.Points[0], v0, RoadRules.Plain);
        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());

        Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit.CommitId, RoadRules.Plain, out _, out string err), err);
        int vAfterRevert = RoadSpatialGrid.RoadNetworkVersion;

        // BridgeJobRegistry stays intact; NetworkVersion mismatch rejects overlay patch until rebuilt.
        Assert.True(BridgeJobRegistry.TryGet(job.JobId, out BridgeJobRecord? kept));
        Assert.Equal(BridgeJobStatus.Open, kept!.Status);
        Assert.False(RoadTopologyService.TrySyncBridgeJobLinkStates(vAfterRevert, BridgeJobRegistry.LinkRevision, requireServer: false));

        // After rebuild at vAfterRevert, completing the job uses the fast supernode overlay path.
        RoadTopologyService.PublishForTests(BuildCurrentOverlay(), BridgeJobRegistry.LinkRevision);
        int fullBuilds = RoadTopologyService.FullBuildsStarted;
        int deltas = RoadTopologyService.LinkDeltasApplied;
        Assert.True(BridgeJobRegistry.TryComplete(job.JobId, "quest.mod", "builder", out _));
        Assert.True(RoadTopologyService.TrySyncBridgeJobLinkStates(vAfterRevert, BridgeJobRegistry.LinkRevision, requireServer: false));
        Assert.Equal(fullBuilds, RoadTopologyService.FullBuildsStarted);
        Assert.Equal(deltas + 1, RoadTopologyService.LinkDeltasApplied);
        Assert.Equal(1, RoadTopologyService.Current!.Components);

        RoadNetworkCommitLog.Reset();
        RoadNetworkGenerator.Reset();
    }

    // --------------------------------------------------------- 13. Option A Cut-Edge Importance (Branched Components)

    [Fact]
    public void AnalyzeLinkImportanceOptionAClassifiesAllFiveBranchedCasesAndExcludesDeadEndSpurs()
    {
        var pts = new List<RoadTopology.SourcePoint>();
        var crossings = new List<RoadCrossing>();
        var locations = new List<(string name, Vector2 pos, float radius)>();

        // Case 1 (z = 0): Port --bridge1--> Crypt => TRUE
        pts.AddRange(RoadLine(new Vector2(0, 0), new Vector2(40, 0)));
        pts.AddRange(RoadLine(new Vector2(60, 0), new Vector2(100, 0)));
        RoadCrossing c1PortToCrypt = RiverBridge(50, 0, span: 20f);
        crossings.Add(c1PortToCrypt);
        locations.Add(("MWL_Port1", new Vector2(5, 0), 10f));
        locations.Add(("Crypt2", new Vector2(95, 0), 10f));

        // Case 2 (z = 500): Hub(Port + 10 crypts) --bridge2--> DeadEndCrypt => FALSE (unrelated dead-end spur!)
        pts.AddRange(RoadLine(new Vector2(0, 500), new Vector2(40, 500)));
        pts.AddRange(RoadLine(new Vector2(60, 500), new Vector2(100, 500)));
        RoadCrossing c2HubWithPortToSpur = RiverBridge(50, 500, span: 20f);
        crossings.Add(c2HubWithPortToSpur);
        locations.Add(("MWL_Port2", new Vector2(5, 500), 10f));
        for (int i = 0; i < 10; i++)
            locations.Add(($"Crypt_Hub_{i}", new Vector2(10 + i * 2.5f, 500), 8f));
        locations.Add(("Crypt_DeadEnd", new Vector2(95, 500), 10f));

        // Case 3 (z = 1000): Hub(10 crypts) --bridge3--> PortPeninsula(Port + 2 crypts) => TRUE
        pts.AddRange(RoadLine(new Vector2(0, 1000), new Vector2(40, 1000)));
        pts.AddRange(RoadLine(new Vector2(60, 1000), new Vector2(100, 1000)));
        RoadCrossing c3HubToPortPeninsula = RiverBridge(50, 1000, span: 20f);
        crossings.Add(c3HubToPortPeninsula);
        for (int i = 0; i < 10; i++)
            locations.Add(($"Crypt_Inland_{i}", new Vector2(5 + i * 3f, 1000), 8f));
        locations.Add(("MWL_Port3", new Vector2(95, 1000), 10f));
        locations.Add(("Crypt_Pen_1", new Vector2(75, 1000), 8f));
        locations.Add(("Crypt_Pen_2", new Vector2(85, 1000), 8f));

        // Case 4 (z = 1500): PortA --bridge4--> PortB => TRUE
        pts.AddRange(RoadLine(new Vector2(0, 1500), new Vector2(40, 1500)));
        pts.AddRange(RoadLine(new Vector2(60, 1500), new Vector2(100, 1500)));
        RoadCrossing c4PortToPort = RiverBridge(50, 1500, span: 20f);
        crossings.Add(c4PortToPort);
        locations.Add(("MWL_Port4", new Vector2(5, 1500), 10f));
        locations.Add(("MWL_Port5", new Vector2(95, 1500), 10f));

        // Case 5 (z = 2000): Parallel loop bridges between Hub and Port => FALSE
        pts.AddRange(RoadLine(new Vector2(0, 2000), new Vector2(40, 2000)));
        pts.AddRange(RoadLine(new Vector2(0, 2000), new Vector2(0, 2040)));
        pts.AddRange(RoadLine(new Vector2(0, 2040), new Vector2(40, 2040)));
        pts.AddRange(RoadLine(new Vector2(60, 2000), new Vector2(100, 2000)));
        pts.AddRange(RoadLine(new Vector2(100, 2000), new Vector2(100, 2040)));
        pts.AddRange(RoadLine(new Vector2(60, 2040), new Vector2(100, 2040)));
        RoadCrossing c5LoopA = RiverBridge(50, 2000, span: 20f);
        RoadCrossing c5LoopB = RiverBridge(50, 2040, span: 20f);
        crossings.Add(c5LoopA);
        crossings.Add(c5LoopB);
        locations.Add(("Crypt_LoopHub", new Vector2(5, 2020), 10f));
        locations.Add(("MWL_Port6", new Vector2(95, 2020), 10f));

        // Bonus Case 6 (z = 2500): SpawnHub(StartTemple) --bridge6--> PortPeninsula(Port + 3 crypts) => TRUE (spawn side O wins)
        pts.AddRange(RoadLine(new Vector2(0, 2500), new Vector2(40, 2500)));
        pts.AddRange(RoadLine(new Vector2(60, 2500), new Vector2(100, 2500)));
        RoadCrossing c6SpawnToPortPeninsula = RiverBridge(50, 2500, span: 20f);
        crossings.Add(c6SpawnToPortPeninsula);
        locations.Add(("StartTemple", new Vector2(5, 2500), 10f));
        locations.Add(("MWL_PortLocation", new Vector2(95, 2500), 10f));
        locations.Add(("Crypt_S1", new Vector2(70, 2500), 8f));
        locations.Add(("Crypt_S2", new Vector2(78, 2500), 8f));
        locations.Add(("Crypt_S3", new Vector2(86, 2500), 8f));

        var (portOnly, _) = BridgeJobSelector.AnalyzeLinkImportance(
            pts, crossings, Array.Empty<RoadTopology.SourceLink>(), locations, RoadRules.Default);

        Assert.Contains(c1PortToCrypt, portOnly);
        Assert.DoesNotContain(c2HubWithPortToSpur, portOnly);
        Assert.Contains(c3HubToPortPeninsula, portOnly);
        Assert.Contains(c4PortToPort, portOnly);
        Assert.DoesNotContain(c5LoopA, portOnly);
        Assert.DoesNotContain(c5LoopB, portOnly);
        Assert.Contains(c6SpawnToPortPeninsula, portOnly);
    }

    // --------------------------------------------------------- 14. Staged Island Publish Parity & CutPortLinks=Never

    [Fact]
    public void PublishStagedIslandAppliesUnifiedSelectionAndCutPortLinksNeverParity()
    {
        using var scope = new ValheimWorldScope()
            .WithWorld(new JobRiverWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .WithNetwork(server: true);

        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        NetworkCutoff.Forget();
        NetworkCutoff.SnapshotWorld(Array.Empty<Vector2s>());
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing);
        NetworkCutoff.UseNewNetwork();
        RoadNetworkGenerator.MarkLocationsReady();

        RoadRules rules = RoadRules.Plain with
        {
            BridgeJobs = BridgeJobConfig.Default with
            {
                Enabled = true,
                TargetShare = 1f,
                MaxPerIsland = 4,
                StarterIslandCap = 4,
                MinSpacingMeters = 100f,
                CutPortLinks = BridgeJobPortLinkPolicy.Never,
            },
        };

        static RoadSpatialGrid.PlannedPath LinePath(Vector2 a, Vector2 b)
        {
            var pts = new List<Vector2>();
            var hs = new List<float>();
            var dbg = new List<RoadPointDebugInfo>();
            int steps = Math.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b)));
            for (int i = 0; i <= steps; i++)
            {
                pts.Add(Vector2.Lerp(a, b, i / (float)steps));
                hs.Add(34f);
                dbg.Add(default);
            }
            return new RoadSpatialGrid.PlannedPath(pts, hs, dbg, RoadConstants.RoadWidth, Vector2.Distance(a, b), false);
        }

        // Island 2 has two crossings: portBridge (only link to MWL_Port1) and regularBridge (leads to WoodHouse).
        var island2 = new Island { Id = 2, CellSize = 8, WorldOffset = 0, Min = new Vector2(-100, -100), Max = new Vector2(1000, 600) };
        for (int x = -12; x <= 125; x++)
            for (int z = -12; z <= 75; z++)
                island2.Cells.Add(new Vector2Int(x, z));

        var locations2 = new List<(string name, Vector3 position, float radius)>
        {
            ("WoodHouse_West", new Vector3(5, 34, 0), 10f),
            ("MWL_Port1", new Vector3(95, 34, 0), 10f),
            ("WoodHouse_RegW", new Vector3(5, 34, 500), 10f),
            ("WoodHouse_RegE", new Vector3(95, 34, 500), 10f),
        };
        var islandWork2 = new RoadNetworkGenerator.IslandWork(island2, locations2, spawn: null, radius: 500f);
        var portBridge = RiverBridge(50, 0, span: 20f, fairway: 10f, island: 2);
        var regularBridge = RiverBridge(50, 500, span: 20f, fairway: 10f, island: 2);

        // Full-world SelectAndReconcile baseline.
        RoadSpatialGrid.Commit(LinePath(new Vector2(0, 0), new Vector2(40, 0)));
        RoadSpatialGrid.Commit(LinePath(new Vector2(60, 0), new Vector2(100, 0)));
        RoadSpatialGrid.Commit(LinePath(new Vector2(0, 500), new Vector2(40, 500)));
        RoadSpatialGrid.Commit(LinePath(new Vector2(60, 500), new Vector2(100, 500)));
        RoadSpatialGrid.FinalizeRoadNetwork();
        BridgeJobRegistry.SelectAndReconcile(WorldGenerator.instance!, rules, new[] { portBridge, regularBridge }, new[] { islandWork2 }, null);
        IList<string> fullIds = RoadBridgeJobsApi.GetJobIds();
        string expectedId = Assert.Single(fullIds);
        Assert.True(BridgeJobRegistry.TryGet(expectedId, out var fullRec));
        Assert.True(Mathf.Abs(fullRec!.Center.z - 500f) < 1f, "CutPortLinks=Never must exclude the port-only bridge");

        // Now exercise RoadNetworkGenerator.PublishStagedIsland with island 2 staged behind CrossIslandReads.Hide(2)!
        BridgeJobRegistry.Reset();
        RoadSpatialGrid.Clear();
        RoadNetworkGenerator.CrossingRegistry.Clear();
        RoadSpatialGrid.Commit(LinePath(new Vector2(-500, -500), new Vector2(-460, -500)));
        RoadSpatialGrid.FinalizeRoadNetwork();
        BridgeJobRegistry.SetAll(Array.Empty<BridgeJobRecord>(), enabled: true);

        var island1 = new Island { Id = 1, CellSize = 8, WorldOffset = 0, Min = new Vector2(-600, -600), Max = new Vector2(-400, -400) };
        var work = new RoadNetworkGenerator.GenerationWork(DateTime.UtcNow, WorldGenerator.instance!, rules);
        work.Islands.Add(new RoadNetworkGenerator.IslandWork(island1, new List<(string, Vector3, float)>(), spawn: new Vector3(-480, 34, -500), radius: 100f));
        work.Islands.Add(islandWork2);

        const int tag = 2;
        CrossIslandReads.Hide(tag);
        CrossIslandReads.On(tag, () =>
        {
            RoadSpatialGrid.Commit(LinePath(new Vector2(0, 0), new Vector2(40, 0)));
            RoadSpatialGrid.Commit(LinePath(new Vector2(60, 0), new Vector2(100, 0)));
            RoadSpatialGrid.Commit(LinePath(new Vector2(0, 500), new Vector2(40, 500)));
            RoadSpatialGrid.Commit(LinePath(new Vector2(60, 500), new Vector2(100, 500)));
            RoadNetworkGenerator.CrossingRegistry.Add(portBridge);
            RoadNetworkGenerator.CrossingRegistry.Add(regularBridge);
            return true;
        });

        Exception? publishErr = RoadNetworkGenerator.PublishStagedIsland(work, tag, _ => true);
        Assert.Null(publishErr);
        Assert.Equal(fullIds, RoadBridgeJobsApi.GetJobIds());

        RoadNetworkGenerator.Reset();
    }

    // --------------------------------------------------------- 15. Owned Toggle Keys Only & Stale-Job Fast Path Resilience

    [Fact]
    public void TrySyncBridgeJobLinkStatesPreservesNonJobKeysAndSkipsStaleJobsWithoutCrossings()
    {
        var pts = RoadLine(new Vector2(0, 0), new Vector2(40, 0))
            .Concat(RoadLine(new Vector2(60, 0), new Vector2(100, 0)))
            .Concat(RoadLine(new Vector2(120, 0), new Vector2(160, 0)))
            .ToList();

        RoadCrossing jobCrossing = RiverBridge(50, 0, span: 20f);
        RoadCrossing staleCrossing = RiverBridge(900, 900, span: 20f); // Not present in RoadNetworkGenerator!
        var cfg = BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4, MinSpacingMeters = 10f };
        var selected = BridgeJobSelector.Select(new[] { jobCrossing, staleCrossing }, 313, cfg, null, RoadRules.Default);
        Assert.Equal(2, selected.Count);
        BridgeJobRegistry.SetAll(selected, enabled: true);

        string activeJobId = BridgeJobRegistry.FindForCrossing(jobCrossing)!.JobId;

        // Build overlay containing activeJobId AND an unrelated non-job toggle key (initially inactive).
        var toggleable = new List<RoadTopology.ToggleableLink>
        {
            new(activeJobId, (jobCrossing.FromBank, jobCrossing.ToBank), active: false),
            new("sibling_gate_1", (new Vector2(100, 0), new Vector2(120, 0)), active: false),
        };
        const int netVer = 77;
        RoadTopology initial = RoadTopology.Build(netVer, 4f, pts, Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>(), toggleable);
        RoadTopologyService.PublishForTests(initial, BridgeJobRegistry.LinkRevision);
        Assert.Equal(3, initial.Components);

        // Complete activeJobId: TrySyncBridgeJobLinkStates MUST succeed via fast path despite staleCrossing having no link,
        // and MUST leave "sibling_gate_1" untouched (false)!
        int deltasBefore = RoadTopologyService.LinkDeltasApplied;
        Assert.True(BridgeJobRegistry.TryComplete(activeJobId, "test.mod", "p1", out _, requireServer: false));
        Assert.True(RoadTopologyService.TrySyncBridgeJobLinkStates(netVer, BridgeJobRegistry.LinkRevision, requireServer: false));
        Assert.Equal(deltasBefore + 1, RoadTopologyService.LinkDeltasApplied);

        RoadTopology updated = RoadTopologyService.Current!;
        Assert.Equal(2, updated.Components); // {A+B}, {C} — sibling_gate_1 stayed false!
        Assert.Contains(updated.ToggleableLinks, l => l.Key == activeJobId && l.Active);
        Assert.Contains(updated.ToggleableLinks, l => l.Key == "sibling_gate_1" && !l.Active);
    }

    // --------------------------------------------------------- 16. Reopen Grace Hysteresis, Performance Cache, Scoped Pieces, Sync Validation & Pre-Gen API Completion

    [Fact]
    public void CompletedBridgeMinorEditHonorsGraceDelayAndAvoidsRepeatedPeriodicReevaluations()
    {
        using var worldScope = new ValheimWorldScope()
            .WithWorld(new JobRiverWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .AsServer();

        ZNetScene.instance!.AddPrefab("wood_floor");
        RoadCrossing crossing = RiverBridge(0f, 0f, span: 12f, fairway: 8f);
        var cfg = BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        BridgeJobRecord job = Assert.Single(BridgeJobSelector.Select(new[] { crossing }, 606, cfg, null, RoadRules.Default));
        BridgeJobRegistry.SetAll(new[] { job }, enabled: true);
        Assert.True(BridgeJobRegistry.HasActiveJobs);
        Assert.NotNull(BridgeJobRegistry.CorridorZonesSnapshot);

        // Lock-free fast-reject outside corridor zones.
        Assert.False(BridgeJobMonitor.NotifyPieceChange(new Vector3(5000f, 31f, 5000f), currentTime: 1f));

        foreach (Vector2s z in BridgeJobEvaluator.CorridorZones(job.FromBank2D, job.ToBank2D))
            ZoneSystem.instance!.m_generatedZones.Add(z);

        int floorHash = "wood_floor".GetStableHashCode();
        var planks = new List<ZDO>();
        for (float x = -5f; x <= 5f; x += 2f)
        {
            ZDO zdo = ZDOMan.instance!.CreateNewZDO(new Vector3(x, 31.0f, 0f), floorHash);
            zdo.Set(ZDOVars.s_creator, 12345L);
            planks.Add(zdo);
        }

        Assert.True(BridgeJobMonitor.TryAutoCompleteJob(job, autoCompleteEnabled: true, out _, isZoneLoaded: _ => true, requireServer: false));
        Assert.True(BridgeJobRegistry.TryGet(job.JobId, out var completed));
        Assert.True(completed!.CompletedByPlayerPieces);

        // Repeated periodic sweeps do NOT re-evaluate an already-verified completed job when nothing changed!
        int evalsAfterComplete = BridgeJobMonitor.CompletedEvaluationsForTests;
        BridgeJobMonitor.Tick(10f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        BridgeJobMonitor.Tick(15f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        BridgeJobMonitor.Tick(20f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(evalsAfterComplete, BridgeJobMonitor.CompletedEvaluationsForTests);

        // Remove ONE single plank at x=+1 (leaves 7/8 = 87.5% coverage: fails <95% while >=50%) -> grace window keeps job Completed at 0.5 s and spawns zero ruins!
        ZDOMan.instance!.DestroyZDO(planks[3]);
        ZDOMan.instance.ProcessDestroyed();
        Assert.True(BridgeJobMonitor.NotifyPieceChange(new Vector3(1f, 31f, 0f), currentTime: 30f));
        BridgeJobMonitor.Tick(30.5f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.True(BridgeJobMonitor.CompletedEvaluationsForTests > evalsAfterComplete);
        Assert.Equal(BridgeJobStatus.Completed, BridgeJobRegistry.Snapshot()[0].Status);
        Assert.DoesNotContain(ZDOMan.instance.Zdos, z => z.GetInt(StructurePlans.MarkerHash) == 1);

        // Replacing the plank within the grace window cancels reopen cleanly.
        ZDO replaced = ZDOMan.instance.CreateNewZDO(new Vector3(1f, 31.0f, 0f), floorHash);
        replaced.Set(ZDOVars.s_creator, 12345L);
        Assert.True(BridgeJobMonitor.NotifyPieceChange(new Vector3(1f, 31f, 0f), currentTime: 34f));
        BridgeJobMonitor.Tick(34.5f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        BridgeJobMonitor.Tick(45f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(BridgeJobStatus.Completed, BridgeJobRegistry.Snapshot()[0].Status);

        // Removing a plank and letting the grace delay expire reopens cleanly WITHOUT spawning ruins into the standing player bridge.
        ZDOMan.instance.DestroyZDO(replaced);
        ZDOMan.instance.ProcessDestroyed();
        Assert.True(BridgeJobMonitor.NotifyPieceChange(new Vector3(1f, 31f, 0f), currentTime: 50f));
        BridgeJobMonitor.Tick(50.5f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(BridgeJobStatus.Completed, BridgeJobRegistry.Snapshot()[0].Status);
        BridgeJobMonitor.Tick(50.5f + BridgeJobMonitor.CompletedReopenGraceSeconds + 1f, RoadRules.Default,
            autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(BridgeJobStatus.Open, BridgeJobRegistry.Snapshot()[0].Status);
        Assert.DoesNotContain(ZDOMan.instance.Zdos, z => z.GetInt(StructurePlans.MarkerHash) == 1);
    }

    [Fact]
    public void ScopedJobPiecesExcludeNeighboringStaircasesAndLoneAbutments()
    {
        using var worldScope = new ValheimWorldScope()
            .WithWorld(new JobRiverWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .AsServer();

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
        List<StructurePiece> complete = BridgeStructures.SolveComplete(site, WorldGenerator.instance!, WorldGenerator.instance!.GetSeed(), rules);
        foreach (StructurePiece p in complete)
            if (ZNetScene.instance!.GetPrefab(p.Prefab) == null)
                ZNetScene.instance.AddPrefab(p.Prefab);

        var jobCfg = BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        BridgeJobRecord job = Assert.Single(BridgeJobSelector.Select(new[] { site }, WorldGenerator.instance!.GetSeed(), jobCfg, WorldGenerator.instance, rules));
        BridgeJobRegistry.SetAll(new[] { job }, enabled: true);

        // Register a neighboring staircase run whose step sits inside the padded corridor rectangle at the bank!
        Vector3 stairPos = new(job.FromBank.x - 1f, job.DeckHeight, job.FromBank.z + 2f);
        var stairRun = new StairRun { From = new Vector2(stairPos.x, stairPos.z), To = new Vector2(stairPos.x - 2f, stairPos.z), Width = 2f, Kit = StairKit.Stone };
        stairRun.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = StairKit.Stone.Stair, Position = stairPos });
        StairStructures.Add(stairRun);
        ZDO stairZdo = ZDOMan.instance!.CreateNewZDO(stairPos, StairKit.Stone.Stair.GetStableHashCode());
        stairZdo.Set(StructurePlans.MarkerHash, 1);

        // Also place a lone bridge post abutment (no deck!) at one bank.
        StructurePiece postPiece = complete.First(p => p.Kind == StructurePieceKind.Post && !p.Railing);
        ZDO lonePostZdo = ZDOMan.instance.CreateNewZDO(postPiece.Position, postPiece.Prefab.GetStableHashCode());
        lonePostZdo.Set(StructurePlans.MarkerHash, 1);

        // Neither the neighboring staircase nor a lone abutment post counts as a standing restored bridge!
        Assert.False(BridgeJobEvaluator.HasLiveModBridgePiecesInSpan(job));

        // forceClear restoration destroys the lone bridge post and spawns complete bridge, while NEVER destroying the staircase ZDO!
        Assert.True(RoadBridgeJobsApi.TryRestoreBridge(job.JobId, "test.mod", forceClear: true, out string ok), ok);
        Assert.DoesNotContain(stairZdo, ZDOMan.instance.DestroyQueue);
        Assert.Contains(lonePostZdo, ZDOMan.instance.DestroyQueue);
        Assert.True(BridgeJobEvaluator.HasLiveModBridgePiecesInSpan(job));

        RoadNetworkGenerator.Reset();
    }

    [Fact]
    public void ApiCompletedJobBeforeFirstZoneGenerationStaysCompletedAndSyncValidatesPeers()
    {
        using var scope = new ValheimWorldScope()
            .WithWorld(new JobRiverWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .WithNetwork(server: true);

        RoadNetworkGenerator.Reset();
        RoadTopologyService.ResetForTests();
        RoadTopologyService.Tick();

        RoadCrossing crossing = RiverBridge(0f, 0f, span: 16f, fairway: 8f);
        var cfg = BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        BridgeJobRecord job = Assert.Single(BridgeJobSelector.Select(new[] { crossing }, 707, cfg, null, RoadRules.Default));
        BridgeJobRegistry.SetAll(new[] { job }, enabled: true);

        // 1) Complete via API before any corridor zone has ever been generated/spawned -> first-ever SpawnMode.Full & Tick MUST NOT reopen!
        Assert.True(RoadBridgeJobsApi.TryCompleteJob(job.JobId, "quest.mod", "admin", out string err), err);
        Assert.True(BridgeJobRegistry.TryGet(job.JobId, out var completed));
        Assert.False(completed!.CompletedByPlayerPieces);

        Vector2s centerZone = ZoneSystem.GetZone(job.Center);
        Assert.False(StructurePlans.IsSpawned(centerZone));
        StructurePlacement.OnZoneSpawned(centerZone, ZoneSystem.SpawnMode.Full, RoadRules.Default);
        BridgeJobMonitor.Tick(10f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true);
        Assert.Equal(BridgeJobStatus.Completed, BridgeJobRegistry.Snapshot()[0].Status);

        // 2) Bridge-job sync RPC ignores unvalidated peers and serves validated peers only.
        var unvalidatedPeer = new ZNetPeer { m_uid = 2001L };
        var validatedPeer = new ZNetPeer { m_uid = 2002L };
        ZNet.instance!.Peers[unvalidatedPeer.m_uid] = unvalidatedPeer;
        ZNet.instance.Peers[validatedPeer.m_uid] = validatedPeer;
        RoadNetworkSync.Register(p => p.m_uid == validatedPeer.m_uid);
        try
        {
            var sentTargets = new List<long>();
            RoadTopologyService.OnJobsDataSentForTests = (target, _) => sentTargets.Add(target);

            ZPackage req1 = new(); req1.Write(BridgeJobRegistry.FormatVersion); req1.SetPos(0);
            RoadTopologyService.OnJobsRequest(unvalidatedPeer.m_uid, req1);
            Assert.Empty(sentTargets);

            ZPackage req2 = new(); req2.Write(BridgeJobRegistry.FormatVersion); req2.SetPos(0);
            RoadTopologyService.OnJobsRequest(validatedPeer.m_uid, req2);
            Assert.Equal(new[] { validatedPeer.m_uid }, sentTargets);
        }
        finally
        {
            RoadTopologyService.OnJobsDataSentForTests = null;
            RoadNetworkSync.Register(_ => false);
        }

        // 3) RoadLocationsApi.Revision is monotonic and never collides across registration/network changes.
        const string revLoc = "TestMod_RevisionCheck";
        try
        {
            int r0 = RoadLocationsApi.Revision;
            Assert.True(RoadLocationsApi.RegisterLocation(revLoc));
            int r1 = RoadLocationsApi.Revision;
            Assert.True(r1 > r0);
            Assert.True(RoadLocationsApi.UnregisterLocation(revLoc));
            int r2 = RoadLocationsApi.Revision;
            Assert.True(r2 > r1);
            Assert.Equal(r2, RoadLocationsApi.Revision); // Stable when unchanged.
        }
        finally
        {
            RoadLocationsApi.UnregisterLocation(revLoc);
        }
    }
}
