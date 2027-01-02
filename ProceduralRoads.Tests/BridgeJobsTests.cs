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
/// cut-edge link importance, binary ZDO persistence, topology omission &amp; supernode link deltas,
/// a job's ruin (the deck gone) &amp; clear areas, player-bridge evaluation, conservative restoration &amp; reopen hysteresis,
/// RoadLocationsApi semantics, and reflection-binding contracts.
/// </summary>
[Collection("RoadStatics")]
public sealed class BridgeJobsTests : IDisposable
{
    /// <summary>Lower MinSpanMeters for synthetic 10–22 m test fixtures; default span bounds (24 m / unlimited) are tested directly.</summary>
    private static readonly BridgeJobConfig TestDefault = BridgeJobConfig.Default with { MinSpanMeters = 8f };

    /// <summary>The network's bridge-job settings with selection on (<see cref="BridgeJobRegistry.SetAll"/>).</summary>
    private static readonly BridgeJobConfig On = BridgeJobConfig.Default with { Enabled = true };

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

    /// <summary>A wood_floor's height with its top level with the job's near-bank road.</summary>
    private static float FloorY(BridgeJobRecord job)
    {
        Assert.True(BuriedPieces.BoundsOf("wood_floor", out _, out Vector3 max));
        return job.FromBank.y - max.y;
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

    /// <summary>A run's islands with no land of their own (each crossing found by its worker's tag, <see cref="RoadCrossing.Island"/>):
    /// island number <c>n</c> (1-based) has id <c>n</c>; <paramref name="starterTag"/>'s holds the spawn.</summary>
    private static List<RoadNetworkGenerator.IslandWork> TaggedIslands(int count, int starterTag = 0)
    {
        var islands = new List<RoadNetworkGenerator.IslandWork>(count);
        for (int n = 1; n <= count; n++)
            islands.Add(new RoadNetworkGenerator.IslandWork(new Island { Id = n }, new List<(string, Vector3, float)>(),
                n == starterTag ? new Vector3(0f, 34f, 0f) : null, 0f));
        return islands;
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

    /// <summary>A clean 24 m wide river with level banks at 32 m and a 4 m deep channel (at the default 24 m minimum job span, no maximum).</summary>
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
                BridgeJobs = TestDefault with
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
                BridgeJobRegistry.SetAll(selected, On);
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
        var config = TestDefault with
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
        var islands = TaggedIslands(count: 2, starterTag: 1);
        var rules = RoadRules.Default with { BridgeJobs = config };
        BridgeJobRegistry.PublishStagedIslandJobs(null, seed, rules, islands, 1, allForward);
        BridgeJobRegistry.PublishStagedIslandJobs(null, seed, rules, islands, 0, allForward);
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
        var config = TestDefault with
        {
            Enabled = true,
            TargetShare = 1f,
            MaxPerIsland = 10,
            MinSpacingMeters = 400f,
            MaxSpanMeters = 48f,
            StarterIslandCap = 2,
        };

        // Default span bounds: MinSpanMeters = 24 m, MaxSpanMeters = 0 (unlimited).
        Assert.Equal(24f, BridgeJobConfig.Default.MinSpanMeters);
        Assert.Equal(0f, BridgeJobConfig.Default.MaxSpanMeters);
        var defaultBoundSelected = BridgeJobSelector.Select(
            new[] { RiverBridge(100, 0, span: 20f), RiverBridge(1000, 0, span: 24f), RiverBridge(2000, 0, span: 72f) },
            worldSeed: 99,
            config: BridgeJobConfig.Default with { Enabled = true, TargetShare = 1f, MaxPerIsland = 10, StarterIslandCap = 10 },
            world: null,
            rules: RoadRules.Default);
        Assert.Equal(2, defaultBoundSelected.Count);
        Assert.DoesNotContain(defaultBoundSelected, r => Mathf.Abs(r.Center.x - 100f) < 1f);
        Assert.Contains(defaultBoundSelected, r => Mathf.Abs(r.Center.x - 1000f) < 1f);
        Assert.Contains(defaultBoundSelected, r => Mathf.Abs(r.Center.x - 2000f) < 1f);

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
        var config = TestDefault with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        var c1 = RiverBridge(100, 200, span: 20f, fairway: 10f, island: 1);
        var c2 = FordSpan(700, 200, span: 12f, shallow: false, island: 1);

        var selected = BridgeJobSelector.Select(new[] { c1, c2 }, 4242, config, null, RoadRules.Default);
        BridgeJobRegistry.SetAll(selected, On);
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

        // A client's copy is the whole registry as the server serializes it after a change.
        BridgeJobRegistry.WorldTimeOverride = () => 2000.0;
        Assert.True(BridgeJobRegistry.TryAbandon(id1, "test.quest", out _, requireServer: false));
        byte[] changed = BridgeJobRegistry.Serialize();
        BridgeJobRegistry.Load(bytes); // Restore Claimed state as client copy
        Assert.True(BridgeJobRegistry.ApplyClientSnapshot(changed));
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
        var config = TestDefault with { Enabled = true, TargetShare = 1f, MaxPerIsland = 5, StarterIslandCap = 5 };

        var initial = BridgeJobSelector.Select(new[] { cCompleted, cRestored, cGone }, 77, config, null, RoadRules.Default);
        BridgeJobRegistry.SetAll(initial, On);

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
        var config = TestDefault with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4, MinSpacingMeters = 10f };
        var jobs = BridgeJobSelector.Select(new[] { bridge1, bridge2 }, 555, config, null, RoadRules.Default);
        Assert.Equal(2, jobs.Count);
        BridgeJobRegistry.SetAll(jobs, On);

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

    // --------------------------------------------------------- 5. A Job's Ruin, Clear Areas & Player-Piece Restore Guard

    [Fact]
    public void AJobsRuinOmitsDeckAndRailingsKeepsAbutmentsAndPreservesClearAreas()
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

        var configAbutments = TestDefault with { Enabled = true, TargetShare = 1f, LeaveAbutments = true };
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

        BridgeJobRegistry.SetAll(new[] { noAbutJob }, On);
        Vector2s zone = ZoneSystem.GetZone(new Vector3(0, 0, 0));
        var areas = new List<(Vector3 centre, float radius)>();
        BridgeStructures.AddJobClearAreas(zone, areas);
        Assert.True(areas.Count >= 5, "open bridge job span must keep vegetation clear even without abutment pieces");
        Assert.All(areas, a => Assert.True(a.radius >= BridgeLayout.DeckHalfWidth));

        // The job's areas come from AddJobClearAreas alone: the bridge source adds none for its ruin pieces.
        var fromPieces = new List<(Vector3 centre, float radius)>();
        new BridgeStructures().AddClearAreas(ruin, fromPieces);
        Assert.Empty(fromPieces);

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

        var jobConfig = TestDefault with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        var jobs = BridgeJobSelector.Select(new[] { site }, WorldGenerator.instance!.GetSeed(), jobConfig, WorldGenerator.instance, rules);
        BridgeJobRecord job = Assert.Single(jobs);
        BridgeJobRegistry.SetAll(jobs, On);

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
        var config = TestDefault with { Enabled = true, TargetShare = 1f };
        BridgeJobRecord job = BridgeJobSelector.Select(new[] { crossing }, 7, config, null, RoadRules.Default)[0];

        // 1. Solid continuous 2 m wide deck level with both banks' road -> PASS!
        float top = job.FromBank.y;
        var fullDeck = new List<PlayerBridgePiece>();
        for (float x = -6f; x < 6f; x += 2f)
            fullDeck.Add(new PlayerBridgePiece(new Vector3(x, top - 0.2f, -1.0f), new Vector3(x + 2f, top, 1.0f), isWalkable: true, "wood_floor"));
        BridgeEvaluationResult pass = BridgeJobEvaluator.Evaluate(job, fullDeck, BridgeGround.None);
        Assert.True(pass.MeetsDefaultSpec, pass.Summary);
        Assert.Equal(1f, pass.SpanCoverage, 3);
        Assert.True(pass.ContinuousBankToBank);
        Assert.Equal(6, pass.PlayerPieceCount);
        Assert.Equal(top - job.WaterLevel, pass.MinDeckAboveWater, 3);

        // 2. Side railings along z = +-1.15 m do NOT false-fail headroom (central 2.0 m lane stays >= 1.8 m wide)!
        var withRailings = new List<PlayerBridgePiece>(fullDeck)
        {
            new(new Vector3(-6f, top + 0.3f, 1.05f), new Vector3(6f, top + 1.0f, 1.25f), isWalkable: false, "wood_beam"),
            new(new Vector3(-6f, top + 0.3f, -1.25f), new Vector3(6f, top + 1.0f, -1.05f), isWalkable: false, "wood_beam"),
        };
        Assert.True(BridgeJobEvaluator.Evaluate(job, withRailings, BridgeGround.None).MeetsDefaultSpec);

        // 3. Low overhead roof across the deck 1.5 m over it (< RoadRockPolicy.DeckHeadroom) -> FAIL!
        var lowRoof = new List<PlayerBridgePiece>(fullDeck)
        {
            new(new Vector3(-2f, top + 1.5f, -1.5f), new Vector3(2f, top + 2.0f, 1.5f), isWalkable: false, "wood_roof"),
        };
        BridgeEvaluationResult roofFail = BridgeJobEvaluator.Evaluate(job, lowRoof, BridgeGround.None);
        Assert.False(roofFail.MeetsDefaultSpec);
        Assert.Contains("headroom", string.Join("\n", roofFail.SliceLines));

        // 4. Mid-span gap -> FAIL!
        var withGap = fullDeck.Where(p => !(p.Min.x >= -0.1f && p.Min.x < 1.9f)).ToList();
        BridgeEvaluationResult gapFail = BridgeJobEvaluator.Evaluate(job, withGap, BridgeGround.None);
        Assert.False(gapFail.MeetsDefaultSpec);
        Assert.False(gapFail.ContinuousBankToBank);
        Assert.True(gapFail.SpanCoverage < 0.95f);

        // 5. Too narrow (1.0 m wide < 1.8 m) -> FAIL!
        var narrow = fullDeck.Select(p => new PlayerBridgePiece(new Vector3(p.Min.x, p.Min.y, -0.5f), new Vector3(p.Max.x, p.Max.y, 0.5f), true, "wood_floor_1x1")).ToList();
        BridgeEvaluationResult narrowFail = BridgeJobEvaluator.Evaluate(job, narrow, BridgeGround.None);
        Assert.False(narrowFail.MeetsDefaultSpec);
        Assert.Equal(0f, narrowFail.SpanCoverage);

        // 6. Submerged / too close to water (y = 30.1 < 30.0 + 0.3) -> FAIL!
        var submerged = fullDeck.Select(p => new PlayerBridgePiece(new Vector3(p.Min.x, 29.9f, p.Min.z), new Vector3(p.Max.x, 30.1f, p.Max.z), true, "wood_floor")).ToList();
        BridgeEvaluationResult waterFail = BridgeJobEvaluator.Evaluate(job, submerged, BridgeGround.None);
        Assert.False(waterFail.MeetsDefaultSpec);

        // 7. Unwalkable vertical cliff step (+0.8 m > StairLayout.StepUp) between halves -> FAIL continuity!
        var cliffStep = fullDeck.Select(p => p.Min.x >= 0f
            ? new PlayerBridgePiece(new Vector3(p.Min.x, p.Min.y + 0.8f, p.Min.z), new Vector3(p.Max.x, p.Max.y + 0.8f, p.Max.z), true, "wood_floor")
            : p).ToList();
        BridgeEvaluationResult stepFail = BridgeJobEvaluator.Evaluate(job, cliffStep, BridgeGround.None);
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

            // Unregister removes cleanly: unregistering a required name undoes exactly its registration and leaves
            // no custom entry behind, while a name registered as custom too keeps that registration.
            Assert.True(RoadLocationsApi.UnregisterLocation(customLoc));
            Assert.False(RoadLocationsApi.IsCustomLocation(customLoc));
            Assert.True(RoadLocationsApi.UnregisterRequiredLocation(reqLoc));
            Assert.False(RoadLocationsApi.IsRequiredLocation(reqLoc));
            Assert.False(RoadLocationsApi.IsCustomLocation(reqLoc));
            Assert.False(RoadLocationsApi.UnregisterLocation(reqLoc));
            Assert.True(RoadLocationsApi.RegisterLocation(customLoc));
            Assert.True(RoadLocationsApi.RegisterRequiredLocation(customLoc));
            Assert.True(RoadLocationsApi.UnregisterRequiredLocation(customLoc));
            Assert.True(RoadLocationsApi.IsCustomLocation(customLoc));
            Assert.False(RoadLocationsApi.IsRequiredLocation(customLoc));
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
            typeof(string), typeof(Vector3), typeof(Vector3[]), typeof(IList<string>), typeof(Action),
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
                TestDefault with { Enabled = true, TargetShare = 1f }, null, RoadRules.Default);
            BridgeJobRegistry.SetAll(selected, On);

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
        // Port location classification lives in LocationRules.IsPortLocation, the one classifier.
        Assert.True(LocationRules.IsPortLocation("MWL_Port1"));
        Assert.True(LocationRules.IsPortLocation("MWL_PortLocation"));
        Assert.True(LocationRules.IsPortLocation("MWL_DragonPort1"));
        Assert.True(LocationRules.IsPortLocation("MWL_PortStone1"));
        Assert.True(LocationRules.IsPortLocation("CustomHarbour", "MWL_Ports"));
        Assert.True(LocationRules.IsPortLocation("MWL_Port1"));
        Assert.True(LocationRules.IsPortLocation("MWL_Port2"));
        Assert.True(LocationRules.IsPortLocation("Port"));
        Assert.True(LocationRules.IsPortLocation("MeadowsPort"));
        Assert.True(LocationRules.IsPortLocation("Custom_Port_South"));
        Assert.False(LocationRules.IsPortLocation("Portal"));
        Assert.False(LocationRules.IsPortLocation("Portal"));
        Assert.False(LocationRules.IsPortLocation("StonePortal"));
        Assert.False(LocationRules.IsPortLocation("Teleport"));
        Assert.False(LocationRules.IsPortLocation("SupportTower"));
        Assert.False(LocationRules.IsPortLocation("Eikthyrnir"));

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
        var baseCfg = TestDefault with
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
    public void AutoCompleteCompletesOpenJobsWhenEnabledLeavesClaimedJobsToTheirClaimerAndLeavesThemAloneWhenDisabled()
    {
        using var worldScope = new ValheimWorldScope()
            .WithWorld(new JobRiverWorld())
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .AsServer();

        ZNetScene.instance!.AddPrefab("wood_floor");
        RoadCrossing crossing = RiverBridge(0f, 0f, span: 12f, fairway: 8f); // FromBank (-6,0) -> ToBank (+6,0)
        var config = TestDefault with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        BridgeJobRecord job = Assert.Single(BridgeJobSelector.Select(new[] { crossing }, 505, config, null, RoadRules.Default));
        BridgeJobRegistry.SetAll(new[] { job }, On);

        // Mark corridor zones generated.
        foreach (Vector2s z in BridgeJobEvaluator.CorridorZones(job.FromBank2D, job.ToBank2D))
            ZoneSystem.instance!.m_generatedZones.Add(z);

        // Build a complete, walkable player bridge (2x2 wood_floor pieces across -6..+6, level with the banks' road).
        int floorHash = "wood_floor".GetStableHashCode();
        var playerZdos = new List<ZDO>();
        for (float x = -5f; x <= 5f; x += 2f)
        {
            ZDO zdo = ZDOMan.instance!.CreateNewZDO(new Vector3(x, FloorY(job), 0f), floorHash);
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

        // With autoCompleteEnabled = true, a Claimed job waits for its claimer (the mod that pays its player).
        Assert.True(BridgeJobMonitor.NotifyPieceChange(new Vector3(0f, 31f, 0f), currentTime: 20f));
        BridgeJobMonitor.Tick(20.5f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.Equal(BridgeJobStatus.Claimed, BridgeJobRegistry.Snapshot()[0].Status);
        Assert.Equal(linkRev0, BridgeJobRegistry.LinkRevision);

        // Its claimer completes it, keeping its claim's owner and assignee.
        Assert.True(BridgeJobRegistry.TryComplete(job.JobId, "external.quests", "", out string completeWhy, requireServer: false), completeWhy);
        Assert.True(BridgeJobRegistry.TryGet(job.JobId, out var completedClaimed));
        Assert.Equal(BridgeJobStatus.Completed, completedClaimed!.Status);
        Assert.Equal("external.quests", completedClaimed.OwnerModGuid);
        Assert.Equal("hero_1", completedClaimed.AssigneeId);
        Assert.True(BridgeJobRegistry.LinkRevision > linkRev0);
        Assert.False(BridgeJobRegistry.BlocksTopologyLink(crossing));

        // Open job with an incomplete bridge (4 m mid-span gap) stays Open even with autoCompleteEnabled = true.
        BridgeJobRegistry.SetAll(new[] { job }, On);
        ZDOMan.instance!.DestroyZDO(playerZdos[2]);
        ZDOMan.instance.DestroyZDO(playerZdos[3]);
        ZDOMan.instance.ProcessDestroyed();
        Assert.False(BridgeJobMonitor.TryAutoCompleteJob(job, autoCompleteEnabled: true, out _, isZoneLoaded: _ => true, requireServer: false));
        Assert.Equal(BridgeJobStatus.Open, BridgeJobRegistry.Snapshot()[0].Status);

        // Fill the gap -> Open job auto-completes via NotifyPieceChange + Tick and records creator ID!
        ZDO replacement1 = ZDOMan.instance.CreateNewZDO(new Vector3(-1f, FloorY(job), 0f), floorHash);
        replacement1.Set(ZDOVars.s_creator, 424242L);
        ZDO replacement2 = ZDOMan.instance.CreateNewZDO(new Vector3(1f, FloorY(job), 0f), floorHash);
        replacement2.Set(ZDOVars.s_creator, 424242L);
        Assert.True(BridgeJobMonitor.NotifyPieceChange(new Vector3(1f, 31f, 0f), currentTime: 30f));
        BridgeJobMonitor.Tick(30.5f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true, requireServer: false);
        Assert.True(BridgeJobRegistry.TryGet(job.JobId, out var completedOpen));
        Assert.Equal(BridgeJobStatus.Completed, completedOpen!.Status);
        Assert.Equal(ProceduralRoadsPlugin.ModGUID, completedOpen.OwnerModGuid);
        Assert.Equal("424242", completedOpen.AssigneeId);

        // Claimed by a mod no longer loaded: no claimer will complete it, so the finished bridge completes it as an open job's does.
        BridgeJobRegistry.SetAll(new[] { job }, On);
        Assert.True(BridgeJobRegistry.TryClaim(job.JobId, "removed.quests", "hero_2", out _, requireServer: false));
        BridgeJobRegistry.IsModLoadedForTests = guid => guid != "removed.quests";
        try
        {
            Assert.True(BridgeJobMonitor.TryAutoCompleteJob(BridgeJobRegistry.Snapshot()[0], autoCompleteEnabled: true,
                out string orphanWhy, isZoneLoaded: _ => true, requireServer: false), orphanWhy);
            Assert.Equal(BridgeJobStatus.Completed, BridgeJobRegistry.Snapshot()[0].Status);
        }
        finally
        {
            BridgeJobRegistry.IsModLoadedForTests = null;
        }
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
        var jobCfg = TestDefault with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        BridgeJobRecord borderJob = Assert.Single(BridgeJobSelector.Select(new[] { borderCrossing }, 888, jobCfg, null, rules));
        HashSet<Vector2s> borderZones = BridgeJobEvaluator.CorridorZones(borderJob.FromBank2D, borderJob.ToBank2D);
        Assert.True(borderZones.Count >= 2, "expected crossing over x=32 to span at least 2 zones");
        Vector2s loadedOnlyZone = borderZones.First();

        BridgeJobRegistry.SetAll(new[] { borderJob }, On);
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
        BridgeJobRegistry.SetAll(new[] { siteJob }, On);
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

        // SpawnMode.Full (fresh zone reset, e.g. Upgrade World zones_reset) keeps Restored status active and
        // regenerates the full procedural bridge cleanly (never reverting an admin/quest-restored bridge to a ruin).
        int linkRevBeforeReset = BridgeJobRegistry.LinkRevision;
        int spawnedRestored = StructurePlacement.OnZoneSpawned(centerZone, ZoneSystem.SpawnMode.Full, rules);
        Assert.True(BridgeJobRegistry.TryGet(siteJob.JobId, out var afterRestoredReset));
        Assert.Equal(BridgeJobStatus.Restored, afterRestoredReset!.Status);
        Assert.Equal(linkRevBeforeReset, BridgeJobRegistry.LinkRevision);
        Assert.False(BridgeJobRegistry.BlocksTopologyLink(site));
        Assert.True(spawnedRestored > 0, "expected full restored procedural bridge pieces to regenerate after zones_reset");

        // Live in-world demolition of a Restored bridge (zoneJustReset: false while loaded) still reopens Restored -> Open!
        foreach (ZDO zdo in ZDOMan.instance.Zdos.Where(z => z.GetInt(StructurePlans.MarkerHash) == 1).ToList())
            ZDOMan.instance.DestroyZDO(zdo);
        ZDOMan.instance.ProcessDestroyed();
        Assert.True(BridgeJobMonitor.TryRecheckCompletedJob(afterRestoredReset, rules, out _, zoneJustReset: false, isZoneLoaded: _ => true));
        Assert.Equal(BridgeJobStatus.Open, BridgeJobRegistry.Snapshot()[0].Status);
        Assert.True(BridgeJobRegistry.LinkRevision > linkRevBeforeReset);
        Assert.True(BridgeJobRegistry.BlocksTopologyLink(site));

        // 4) zones_reset (SpawnMode.Ghost) also recovers a Completed player-bridge job whose ZDOs were wiped!
        Assert.True(BridgeJobRegistry.TryComplete(siteJob.JobId, "test.mod", "builder", out _, completedByPlayerPieces: true));
        foreach (ZDO zdo in ZDOMan.instance.Zdos.Where(z => z.GetInt(StructurePlans.MarkerHash) == 1).ToList())
            ZDOMan.instance.DestroyZDO(zdo);
        ZDOMan.instance.ProcessDestroyed();
        StructurePlans.MarkSpawned(centerZone);

        StructurePlacement.OnZoneSpawned(centerZone, ZoneSystem.SpawnMode.Ghost, rules);
        Assert.Equal(BridgeJobStatus.Open, BridgeJobRegistry.Snapshot()[0].Status);
        Assert.True(BridgeJobRegistry.BlocksTopologyLink(site));

        RoadNetworkGenerator.Reset();
    }

    // --------------------------------------------------------- 13. Cut-Edge Link Importance (Branched Components)

    [Fact]
    public void AnalyzeLinkImportanceClassifiesAllFiveBranchedCasesAndExcludesDeadEndSpurs()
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
            BridgeJobs = TestDefault with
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
            int steps = Math.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b)));
            for (int i = 0; i <= steps; i++)
            {
                pts.Add(Vector2.Lerp(a, b, i / (float)steps));
                hs.Add(34f);
            }
            return new RoadSpatialGrid.PlannedPath(pts, hs, RoadConstants.RoadWidth, Vector2.Distance(a, b), false);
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
        BridgeJobRegistry.SetAll(Array.Empty<BridgeJobRecord>(), On);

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
        var cfg = TestDefault with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        BridgeJobRecord job = Assert.Single(BridgeJobSelector.Select(new[] { crossing }, 606, cfg, null, RoadRules.Default));
        BridgeJobRegistry.SetAll(new[] { job }, On);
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
            ZDO zdo = ZDOMan.instance!.CreateNewZDO(new Vector3(x, FloorY(job), 0f), floorHash);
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
        ZDO replaced = ZDOMan.instance.CreateNewZDO(new Vector3(1f, FloorY(job), 0f), floorHash);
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

        var jobCfg = TestDefault with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        BridgeJobRecord job = Assert.Single(BridgeJobSelector.Select(new[] { site }, WorldGenerator.instance!.GetSeed(), jobCfg, WorldGenerator.instance, rules));
        BridgeJobRegistry.SetAll(new[] { job }, On);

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
    public void ApiCompletedJobBeforeFirstZoneGenerationStaysCompletedAndLocationsRevisionNeverRepeats()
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
        var cfg = TestDefault with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        BridgeJobRecord job = Assert.Single(BridgeJobSelector.Select(new[] { crossing }, 707, cfg, null, RoadRules.Default));
        BridgeJobRegistry.SetAll(new[] { job }, On);

        // 1) Complete via API before any corridor zone has ever been generated/spawned -> first-ever SpawnMode.Full & Tick MUST NOT reopen!
        Assert.True(RoadBridgeJobsApi.TryCompleteJob(job.JobId, "quest.mod", "admin", out string err), err);
        Assert.True(BridgeJobRegistry.TryGet(job.JobId, out var completed));
        Assert.False(completed!.CompletedByPlayerPieces);

        Vector2s centerZone = ZoneSystem.GetZone(job.Center);
        Assert.False(StructurePlans.IsSpawned(centerZone));
        StructurePlacement.OnZoneSpawned(centerZone, ZoneSystem.SpawnMode.Full, RoadRules.Default);
        BridgeJobMonitor.Tick(10f, RoadRules.Default, autoCompleteEnabled: true, isZoneLoaded: _ => true);
        Assert.Equal(BridgeJobStatus.Completed, BridgeJobRegistry.Snapshot()[0].Status);

        // 2) RoadLocationsApi.Revision is monotonic and never collides across registration/network changes.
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

    [Fact]
    public void PlanCrossingKeptPlanAndBuildHonorBridgeJobRuinAndStatusTransitions()
    {
        var world = new JobRiverWorld();
        using var scope = new ValheimWorldScope()
            .WithWorld(world)
            .WithZdos()
            .WithZoneSystem()
            .WithScene()
            .WithNetwork(server: true);

        RoadNetworkGenerator.Reset();
        BuiltBridges.Reset();
        StructurePlans.Reset();

        RoadCrossing crossing = RiverBridge(0f, 0f, span: 20f, fairway: 8f);
        var cfg = TestDefault with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4, LeaveAbutments = true };
        RoadRules rules = RoadRules.Default with { BridgeJobs = cfg };

        // 1) Before job selection (e.g., staged island pre-plan), PlanCrossing returns the full bridge with deck pieces.
        List<StructurePiece> fullPlanned = BridgeStructures.PlanCrossing(crossing, world, world.GetSeed(), rules);
        Assert.Contains(fullPlanned, p => p.Kind == StructurePieceKind.Deck);
        Assert.Contains(fullPlanned, p => p.Railing);

        // 2) Once selected as an open job, PlanCrossing AND Build must omit all deck, railing, beam, and stair pieces,
        //    keep only grounded non-railing abutment posts / debris, and NOT freeze the ruin into BuiltBridges.
        BridgeJobRecord job = Assert.Single(BridgeJobSelector.Select(new[] { crossing }, world.GetSeed(), cfg, null, rules));
        BridgeJobRegistry.SetAll(new[] { job }, On);

        List<StructurePiece> ruinPlanned = BridgeStructures.PlanCrossing(crossing, world, world.GetSeed(), rules);
        Assert.NotEmpty(ruinPlanned);
        Assert.True(ruinPlanned.Count < fullPlanned.Count, $"Expected the job's ruin ({ruinPlanned.Count}) < full bridge ({fullPlanned.Count}).");
        Assert.All(ruinPlanned, p => Assert.True((p.Kind == StructurePieceKind.Post && !p.Railing) || p.Kind == StructurePieceKind.Debris,
            $"Unexpected non-abutment piece in the job's ruin plan: {p.Prefab} kind={p.Kind} rail={p.Railing}"));

        List<StructurePiece> builtRuin = BridgeStructures.Build(crossing, world, world.GetSeed(), rules, ruinPlanned);
        Assert.Equal(ruinPlanned.Count, builtRuin.Count);
        Assert.Null(BuiltBridges.Of(crossing));

        // 3) Completed job -> PlanCrossing and Build emit 0 pieces (never overwrite player bridge).
        Assert.True(RoadBridgeJobsApi.TryCompleteJob(job.JobId, "test.mod", "player1", out string completeErr), completeErr);
        Assert.Empty(BridgeStructures.PlanCrossing(crossing, world, world.GetSeed(), rules));
        Assert.Empty(BridgeStructures.Build(crossing, world, world.GetSeed(), rules));

        // 4) Reopen -> PlanCrossing returns the job's ruin again.
        Assert.True(BridgeJobRegistry.TryReopen(job.JobId, "test.reopen", out string reopenErr), reopenErr);
        List<StructurePiece> reopenedRuin = BridgeStructures.PlanCrossing(crossing, world, world.GetSeed(), rules);
        Assert.Equal(ruinPlanned.Count, reopenedRuin.Count);

        // 5) Restored -> PlanCrossing returns complete full-health bridge (including deck & railings), not the old ruin!
        Assert.True(BridgeJobRegistry.TryMarkRestored(job.JobId, "test.mod", out string restoreErr), restoreErr);
        List<StructurePiece> restoredPlanned = BridgeStructures.PlanCrossing(crossing, world, world.GetSeed(), rules);
        Assert.Contains(restoredPlanned, p => p.Kind == StructurePieceKind.Deck);
        Assert.All(restoredPlanned, p => Assert.Equal(1f, p.HealthFraction));
    }

    [Fact]
    public void BuildCutoffReportCountsCutOffPortsAndRequiredLocationsPerIsland()
    {
        // Build an island road network split by one open bridge job:
        // - Main component (west, x = 0..60, larger): holds one port and one boss altar (not cut off).
        // - Spur component (east, x = 80..95, smaller): holds one port and one boss altar (cut off by the open job!).
        var points = new List<RoadTopology.SourcePoint>();
        for (float x = 0f; x <= 60f; x += 2f)
            points.Add(new RoadTopology.SourcePoint(new Vector2(x, 0f), 32f, 4f, true));
        for (float x = 80f; x <= 96f; x += 2f)
            points.Add(new RoadTopology.SourcePoint(new Vector2(x, 0f), 32f, 4f, true));

        var crossing = RiverBridge(70f, 0f, span: 20f, fairway: 8f);
        var cfg = TestDefault with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        RoadRules rules = RoadRules.Default with { BridgeJobs = cfg };
        BridgeJobRecord job = Assert.Single(BridgeJobSelector.Select(new[] { crossing }, 555, cfg, null, rules));

        var toggleLink = new RoadTopology.ToggleableLink(
            job.JobId,
            new RoadTopology.SourceLink(new Vector2(60f, 0f), new Vector2(80f, 0f)),
            active: false);

        RoadTopology topo = RoadTopology.Build(1, 4f, points, Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>(), new[] { toggleLink });
        Assert.Equal(2, topo.Components);

        var locations = new (string name, Vector3 pos, float radius)[]
        {
            ("MWL_PortLocation", new Vector3(10f, 32f, 0f), 12f),      // on main component -> NOT cut off
            ("Eikthyrnir", new Vector3(20f, 32f, 0f), 12f),            // on main component -> NOT cut off
            ("MWL_PortStone1", new Vector3(92f, 32f, 0f), 12f),        // on east spur -> CUT OFF by job!
            ("GDKing", new Vector3(88f, 32f, 0f), 12f),                // on east spur -> CUT OFF by job!
        };

        BridgeJobRegistry.CutoffReport report = BridgeJobRegistry.BuildCutoffReport(topo, new[] { job }, locations, rules);
        Assert.Single(report.Islands);
        Assert.Equal(2, report.TotalPortsReached);
        Assert.Equal(1, report.TotalPortsCutOff);
        Assert.Equal(2, report.TotalRequiredReached);
        Assert.Equal(1, report.TotalRequiredCutOff);
        Assert.Equal(1, report.OpenJobs);
        Assert.Equal(2, report.Islands[0].CutOffDetails.Count);
        Assert.All(report.Islands[0].CutOffDetails, d => Assert.Contains(job.JobId, d.BlockingJobIds));

        // Once the job link becomes active (completed/restored), 0 ports and 0 required locations are cut off.
        var healedLink = new RoadTopology.ToggleableLink(job.JobId, toggleLink.Link, active: true);
        RoadTopology healedTopo = RoadTopology.Build(1, 4f, points, Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>(), new[] { healedLink });
        var completedJob = job.WithStatus(BridgeJobStatus.Completed, "test", "p1", 10.0, completedByPlayerPieces: true);
        BridgeJobRegistry.CutoffReport healed = BridgeJobRegistry.BuildCutoffReport(healedTopo, new[] { completedJob }, locations, rules);
        Assert.Equal(0, healed.TotalPortsCutOff);
        Assert.Equal(0, healed.TotalRequiredCutOff);
        Assert.Equal(0, healed.OpenJobs);
    }

    [Fact]
    public void TheBridgeJobsRideTheNetworksPackageAndEachChangeGoesOnceToPeersThatReadIt()
    {
        using var scope = new ValheimWorldScope().WithZdos().WithZoneSystem().WithNetwork(server: true);
        RoadNetworkGenerator.Reset();
        RoadNetworkSync.Reset();
        var formats = new Dictionary<long, PeerFormat> { [2] = PeerFormat.Ours, [3] = new PeerFormat(2, "2.0.2") };
        RoadNetworkSync.Register(peer => formats.TryGetValue(peer.m_uid, out PeerFormat said) ? said : default);
        BridgeJobRegistry.SendWithTheNetwork();
        try
        {
            RoadSpatialGrid.CommitLevelled(
                new List<Vector2> { new(-16f, 0f), new(0f, 0f), new(16f, 0f) },
                new List<float> { 40f, 40f, 40f },
                RoadConstants.RoadWidth);
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadNetworkPersistence.EnsureMetadataInstance();
            RoadNetworkPersistence.SaveGlobalRoadData(
                new List<(Vector2, string)> { (new Vector2(-16f, 0f), "Road to test") },
                new List<RoadCrossing>(),
                new HashSet<Vector2s>());
            RoadSpatialGrid.Clear();
            Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
            RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
            var crossing = RiverBridge(4884f, 992f, span: 12.5f, fairway: 6f);
            var cfg = TestDefault with { Enabled = true, TargetShare = 1f, MaxPerIsland = 2, StarterIslandCap = 2 };
            BridgeJobRecord job = Assert.Single(BridgeJobSelector.Select(new[] { crossing }, 99, cfg, null, RoadRules.Default with { BridgeJobs = cfg }));
            BridgeJobRegistry.SetAll(new[] { job }, On);

            ZNet.instance!.Peers[2] = new ZNetPeer();
            ZNet.instance.Peers[3] = new ZNetPeer();
            var rpc = Jotunn.Managers.NetworkManager.Instance.Rpcs[RoadNetworkSync.RpcName];
            RoadNetworkSync.Publish();
            // The join: one package per peer, the jobs in it only for the build that reads them (an older one would refuse it).
            byte[] joined = rpc.Sent.Single(s => s.Peer == 2).Package.GetArray();
            var expected = RoadNetworkGenerator.SentRecords();
            Assert.Equal(RoadNetworkSync.Package(RoadSpatialGrid.RoadNetworkVersion, expected, new PeerFormat(2, "2.0.2")),
                rpc.Sent.Single(s => s.Peer == 3).Package.GetArray());
            expected.Add((BridgeJobRegistry.RecordName, BridgeJobRegistry.Serialize()));
            Assert.Equal(RoadNetworkSync.Package(RoadSpatialGrid.RoadNetworkVersion, expected, PeerFormat.Ours), joined);

            // A job completed with the network unchanged: the jobs alone, once, to the peer that reads them; nothing to the older one.
            Assert.True(BridgeJobRegistry.TryComplete(job.JobId, "test", "p1", out _, requireServer: false));
            Assert.Equal(3, rpc.Sent.Count);
            byte[] update = rpc.Sent[2].Package.GetArray();
            Assert.Equal(2, rpc.Sent[2].Peer);
            Assert.True(update.Length < joined.Length);
            RoadNetworkSync.Publish();
            Assert.Equal(3, rpc.Sent.Count);

            // The client: the jobs with the network, then the change; "gone" leaves it none, the next network brings them back.
            ZNet.instance.Server = false;
            RoadNetworkGenerator.ResetData();
            RoadNetworkPersistence.Reset();
            BridgeJobRegistry.Reset();
            Assert.True(RoadNetworkSync.Receive(new ZPackage(joined)));
            Assert.True(RoadBridgeJobsApi.Ready);
            Assert.Equal(BridgeJobStatus.Open, BridgeJobRegistry.Snapshot()[0].Status);
            Assert.False(RoadNetworkSync.Receive(new ZPackage(update)));
            Assert.True(RoadLifecycleManager.HasNetwork);
            Assert.Equal(BridgeJobStatus.Completed, BridgeJobRegistry.Snapshot()[0].Status);
            Assert.False(RoadNetworkSync.Receive(new ZPackage(RoadNetworkSync.Package(0, null, PeerFormat.Ours, order: PlaceOf(joined).order + 1))));
            Assert.False(RoadBridgeJobsApi.Ready);
            Assert.True(RoadNetworkSync.Receive(new ZPackage(RoadNetworkSync.Package(PlaceOf(joined).version, expected, PeerFormat.Ours, order: PlaceOf(joined).order + 2))));
            Assert.True(RoadBridgeJobsApi.Ready);
        }
        finally
        {
            RoadNetworkSync.Register(_ => default);
            RoadNetworkSync.ForgetRecords();
            RoadNetworkSync.Reset();
            RoadNetworkGenerator.Reset();
        }
    }

    /// <summary>The place among the server's networks and the network version a package says, after its format and mod version.</summary>
    private static (long order, int version) PlaceOf(byte[] package)
    {
        var p = new ZPackage(package);
        p.ReadInt(); p.ReadString();
        return (p.ReadLong(), p.ReadInt());
    }

    [Fact]
    public void DiagonalBridgesRejectNarrowPathsAndHolesAtAllAngles()
    {
        float[] angles = { 0f, 15f, 22.5f, 30f, 45f };
        const float span = 12f;
        const float deckY = 32f;

        foreach (float deg in angles)
        {
            float rad = deg * Mathf.Deg2Rad;
            Vector2 dir = new(Mathf.Cos(rad), Mathf.Sin(rad));
            Vector2 from2 = new(100f, 100f);
            Vector2 to2 = from2 + dir * span;
            float yawDeg = Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg;
            Quaternion rot = Quaternion.Euler(0f, yawDeg, 0f);

            var job = new BridgeJobRecord(
                $"bridge_diag_{deg}",
                new Vector3((from2.x + to2.x) * 0.5f, deckY, (from2.y + to2.y) * 0.5f),
                new Vector3(from2.x, deckY, from2.y),
                new Vector3(to2.x, deckY, to2.y),
                span, deckY, 30f, 1, BridgeJobSelector.TypeRiverBridge, "WoodRail", 1000, 1,
                true, BridgeJobStatus.Open, "", "", 0.0);

            // 1) 1.0 m narrow path aligned with the diagonal bridge MUST fail width check at every angle (incl. 15..45 deg).
            var narrow = new List<PlayerBridgePiece>();
            for (float s = 0.5f; s < span; s += 1f)
            {
                Vector2 p = from2 + dir * s;
                narrow.Add(new PlayerBridgePiece(
                    new Vector3(p.x, deckY, p.y), rot,
                    new Vector3(-0.5f, -0.1f, -0.5f), new Vector3(0.5f, 0.1f, 0.5f),
                    isWalkable: true, prefab: "wood_floor_1x1"));
            }
            BridgeEvaluationResult narrowRes = BridgeJobEvaluator.Evaluate(job, narrow, BridgeGround.None);
            Assert.False(narrowRes.MeetsDefaultSpec, $"1m narrow path must fail at {deg} deg");
            Assert.True((narrowRes.FailedRules & BridgeJobEvaluator.RuleWidth) != 0, $"RuleWidth must be set at {deg} deg");
            Assert.NotEmpty(narrowRes.FailedPoints);
            Assert.Equal(2, narrowRes.MissingEndpoints.Length);

            // 2) 2.0 m wide continuous bridge MUST pass at every angle with zero failed rules/endpoints.
            var full = new List<PlayerBridgePiece>();
            for (float s = 1f; s < span; s += 2f)
            {
                Vector2 p = from2 + dir * s;
                full.Add(new PlayerBridgePiece(
                    new Vector3(p.x, deckY, p.y), rot,
                    new Vector3(-1f, -0.1f, -1f), new Vector3(1f, 0.1f, 1f),
                    isWalkable: true, prefab: "wood_floor"));
            }
            BridgeEvaluationResult fullRes = BridgeJobEvaluator.Evaluate(job, full, BridgeGround.None);
            Assert.True(fullRes.MeetsDefaultSpec, $"2m wide bridge must pass at {deg} deg: {fullRes.Summary}");
            Assert.Equal(0, fullRes.FailedRules);
            Assert.Empty(fullRes.FailedPoints);
            Assert.Empty(fullRes.MissingEndpoints);

            // 3) Removing a 2 m piece (2 m hole) OR two 2 m pieces (4 m hole) MUST fail at every angle (incl. 30 & 45 deg).
            foreach (int removeCount in new[] { 1, 2 })
            {
                var withHole = new List<PlayerBridgePiece>(full);
                withHole.RemoveRange(2, removeCount); // hole in [4..6 m] or [4..8 m]
                BridgeEvaluationResult holeRes = BridgeJobEvaluator.Evaluate(job, withHole, BridgeGround.None);
                Assert.False(holeRes.MeetsDefaultSpec, $"{removeCount * 2}m hole must fail at {deg} deg");
                Assert.True((holeRes.FailedRules & BridgeJobEvaluator.RuleGap) != 0, $"RuleGap must be set at {deg} deg");
                Assert.Equal(2, holeRes.MissingEndpoints.Length);
                float reportedGap = Vector3.Distance(holeRes.MissingEndpoints[0], holeRes.MissingEndpoints[1]);
                Assert.True(Mathf.Abs(reportedGap - removeCount * 2f) <= 2f * BridgeJobEvaluator.HoleEdgePrecision,
                    $"Expected reported gap {removeCount * 2f}m at {deg} deg, got {reportedGap:F4}m");
            }
        }

    }

    [Fact]
    public void TryInspectBridgeAndWithPointsExposeRuleBitmaskAndGapEndpoints()
    {
        var job = new BridgeJobRecord(
            "bridge_inspect_test",
            new Vector3(6f, 32f, 0f),
            new Vector3(0f, 32f, 0f),
            new Vector3(12f, 32f, 0f),
            12f, 32f, 30f, 1, BridgeJobSelector.TypeRiverBridge, "WoodRail", 1000, 1,
            true, BridgeJobStatus.Open, "", "", 0.0);

        // Submerged deck (< WaterLevel + 0.3m) sets RuleAboveWater (bit 2).
        var submerged = new List<PlayerBridgePiece>
        {
            new(new Vector3(0f, 29.5f, -1f), new Vector3(12f, 30.1f, 1f), isWalkable: true, prefab: "wood_floor")
        };
        BridgeEvaluationResult subRes = BridgeJobEvaluator.Evaluate(job, submerged, BridgeGround.None);
        Assert.False(subRes.MeetsDefaultSpec);
        Assert.True((subRes.FailedRules & BridgeJobEvaluator.RuleAboveWater) != 0);
        Assert.Equal(2, subRes.MissingEndpoints.Length);

        // Low headroom (< 2.2m) sets RuleHeadroom (bit 3).
        var lowHeadroom = new List<PlayerBridgePiece>
        {
            new(new Vector3(0f, 31.8f, -1f), new Vector3(12f, 32.0f, 1f), isWalkable: true, prefab: "wood_floor"),
            new(new Vector3(4f, 33.2f, -1.5f), new Vector3(8f, 33.6f, 1.5f), isWalkable: false, prefab: "wood_roof")
        };
        BridgeEvaluationResult headRes = BridgeJobEvaluator.Evaluate(job, lowHeadroom, BridgeGround.None);
        Assert.False(headRes.MeetsDefaultSpec);
        Assert.True((headRes.FailedRules & BridgeJobEvaluator.RuleHeadroom) != 0);
        Assert.Equal(2, headRes.MissingEndpoints.Length);

        // Verify exact reflection signatures probed by companion mods (e.g. MWL feature/bridge-jobs).
        var api = typeof(RoadBridgeJobsApi);
        var inspect = api.GetMethod("TryInspectBridge");
        var withPoints = api.GetMethod("TryEvaluatePlayerBridgeWithPoints");
        Assert.NotNull(inspect);
        Assert.NotNull(withPoints);
        Assert.Equal(9, inspect!.GetParameters().Length);
        Assert.Equal(7, withPoints!.GetParameters().Length);

        using var scope = new ValheimWorldScope().WithZdos().WithZoneSystem().WithScene().AsServer();
        RoadNetworkGenerator.Reset();
        try
        {
            BridgeJobRegistry.SetAll(new[] { job }, On);
            foreach (Vector2s z in BridgeJobEvaluator.CorridorZones(job.FromBank2D, job.ToBank2D))
            {
                ZoneSystem.instance!.Generated.Add(z);
                scope.RegisterHeightmap(z);
            }

            object?[] args9 = new object?[9];
            args9[0] = job.JobId;
            Assert.True((bool)inspect.Invoke(null, args9)!);
            Assert.Equal(false, args9[1]);
            Assert.IsType<Vector3[]>(args9[6]);
            var missing = Assert.IsType<Vector3[]>(args9[7]);
            Assert.Equal(2, missing.Length);
            Assert.InRange(Vector3.Distance(missing[0], missing[1]), 11.9f, 12.1f);
            Assert.NotEqual(0, (int)args9[8]!);

            object?[] args7 = new object?[7];
            args7[0] = job.JobId;
            Assert.True((bool)withPoints.Invoke(null, args7)!);
            Assert.Equal(false, args7[1]);
            Assert.NotEmpty(Assert.IsType<Vector3[]>(args7[6]));
        }
        finally
        {
            RoadNetworkGenerator.Reset();
        }
    }

    // --------------------------------------------------------- 17. Scoped Reconciliation, Ownership, Main Thread & Saved Settings

    /// <summary>Flat meadow at 34 m with no river, seed 133742: job records read their deck heights off it.</summary>
    private sealed class SeedWorld : WorldGenerator
    {
        public override int GetSeed() => 133742;
        public override float GetHeight(float wx, float wy) => 34f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) =>
            Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width) { weight = 0f; width = 0f; }
    }

    /// <summary>A run's island <paramref name="id"/> whose land is the 100 m cells from x = <paramref name="minX"/> to
    /// <paramref name="maxX"/>, z from -100 to 100 (each cell's centre).</summary>
    private static RoadNetworkGenerator.IslandWork BoxIsland(int id, int minX, int maxX)
    {
        var island = new Island { Id = id, CellSize = 100f, WorldOffset = 0f, Min = new Vector2(minX, -100f), Max = new Vector2(maxX, 100f) };
        for (int x = minX / 100; x <= maxX / 100; x++)
            for (int z = -1; z <= 1; z++)
                island.Cells.Add(new Vector2Int(x, z));
        return new RoadNetworkGenerator.IslandWork(island, new List<(string, Vector3, float)>(), null, 0f);
    }

    [Fact]
    public void EachIslandIsSelectedOnceWithItsOwnCrossingsAndARegenLeavesOtherIslandsJobsAlone()
    {
        var config = TestDefault with { Enabled = true, TargetShare = 1f, MaxPerIsland = 1, StarterIslandCap = 1, MinSpacingMeters = 100f };
        var rules = RoadRules.Default with { BridgeJobs = config };
        var islands = new List<RoadNetworkGenerator.IslandWork> { BoxIsland(1, 0, 800), BoxIsland(2, 1000, 1900) };
        var crossings = new List<RoadCrossing>
        {
            RiverBridge(0f, 0f, island: 1), RiverBridge(300f, 0f, island: 1),
            RiverBridge(1000f, 0f, island: 2), RiverBridge(1300f, 0f, island: 2),
        };
        var world = new SeedWorld();
        int OnIsland(int id) => BridgeJobRegistry.Snapshot().Count(r => r.IslandId == id);

        // A staged first load ends with island 2 still hidden: only island 1 is selected, within its cap of one.
        BridgeJobRegistry.SelectAndReconcile(world, rules, crossings, islands, null, isIslandPending: i => i == 1);
        Assert.Equal(1, OnIsland(1));
        Assert.Equal(0, OnIsland(2));

        // Island 2 is selected as it is published, once: publishing it again changes nothing.
        Assert.Equal(1, BridgeJobRegistry.PublishStagedIslandJobs(world, world.GetSeed(), rules, islands, 1, crossings));
        var published = BridgeJobRegistry.GetJobIds().ToArray();
        Assert.Equal(1, BridgeJobRegistry.PublishStagedIslandJobs(world, world.GetSeed(), rules, islands, 1, crossings));
        Assert.Equal(published, BridgeJobRegistry.GetJobIds());
        Assert.Equal(1, OnIsland(1));
        Assert.Equal(1, OnIsland(2));

        // A regen of island 2 alone, under rules allowing two jobs an island: island 1's claimed job is kept as it is and
        // island 1 gets no second job; island 2 is selected again within the larger cap. The regen's one island is its island
        // number 1; the crossings it keeps carry CrossIslandReads.Kept.
        string westId = BridgeJobRegistry.Snapshot().Single(r => r.IslandId == 1).JobId;
        Assert.True(BridgeJobRegistry.TryClaim(westId, "quest.a", "player_1", out _, requireServer: false));
        BridgeJobRecord claimed = BridgeJobRegistry.Snapshot().Single(r => r.JobId == westId);
        var wider = rules with { BridgeJobs = config with { MaxPerIsland = 2 } };
        var regenCrossings = new List<RoadCrossing>
        {
            RiverBridge(0f, 0f, island: CrossIslandReads.Kept), RiverBridge(300f, 0f, island: CrossIslandReads.Kept),
            RiverBridge(1000f, 0f, island: 1), RiverBridge(1300f, 0f, island: 1),
        };
        BridgeJobRegistry.SelectAndReconcile(world, wider, regenCrossings, new[] { islands[1] }, BridgeJobRegistry.Snapshot());
        Assert.Equal(1, OnIsland(1));
        Assert.Equal(2, OnIsland(2));
        Assert.Equal(claimed, BridgeJobRegistry.Snapshot().Single(r => r.JobId == westId));
    }

    [Fact]
    public void ARunThatAddsToTheNetworkSelectsWithTheNetworksSavedBridgeJobSettings()
    {
        var saved = TestDefault with { Enabled = true, TargetShare = 0.25f, MaxPerIsland = 3, MinSpacingMeters = 77f, MinSpanMeters = 9f,
            MaxSpanMeters = 41f, StarterIslandCap = 2, LeaveAbutments = false, AllowViaducts = true, IncludeShallowPools = true };
        BridgeJobRegistry.SetAll(Array.Empty<BridgeJobRecord>(), saved);
        var (config, records) = BridgeJobRegistry.Deserialize(BridgeJobRegistry.Serialize());
        Assert.Equal(saved, config);
        Assert.Empty(records);

        try
        {
            RoadNetworkPersistence.NetworkGenerated(RoadRules.Default with { BridgeJobs = saved });
            Assert.Equal(saved, (RoadRules.Default with { BridgeJobs = BridgeJobConfig.Default }).WithTheNetworksWear().BridgeJobs);
        }
        finally { RoadNetworkPersistence.Reset(); }
    }

    [Fact]
    public void KeptJobsStayProtectedWithSelectionOffAndOnlyTheirOwnerOrTheServerChangesThem()
    {
        var config = TestDefault with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 };
        var selected = BridgeJobSelector.Select(new[] { RiverBridge(100f, 0f), RiverBridge(900f, 0f) }, 4242, config, null, RoadRules.Default);
        BridgeJobRegistry.SetAll(selected, On);
        string done = selected[0].JobId, open = selected[1].JobId;
        Assert.True(BridgeJobRegistry.TryComplete(done, "quest.a", "player_1", out _, requireServer: false));

        // The network saved with selection off still holds its kept records: they are read, and their corridors protected.
        BridgeJobRegistry.SetAll(BridgeJobRegistry.CompletedOrRestoredSnapshot(), BridgeJobConfig.Default);
        Assert.True(BridgeJobRegistry.Ready);
        Assert.Equal(new[] { done }, BridgeJobRegistry.GetJobIds());
        Assert.NotNull(BridgeJobRegistry.CorridorZonesSnapshot);
        Assert.NotEmpty(BridgeJobRegistry.JobsInZone(BridgeJobRegistry.GetCorridorZones(selected[0])[0]) ?? Array.Empty<BridgeJobRecord>());

        BridgeJobRegistry.SetAll(selected, On);
        // Every caller names its mod, within the saved length.
        Assert.False(BridgeJobRegistry.TryClaim(open, "", "player_1", out string why, requireServer: false));
        Assert.Equal("ownerModGuid is required", why);
        Assert.False(BridgeJobRegistry.TryClaim(open, new string('q', RoadBridgeJobsApi.MaxTextLength + 1), "player_1", out why, requireServer: false));
        Assert.Contains("longer than", why);
        Assert.False(BridgeJobRegistry.TryComplete(open, "", "player_1", out why, requireServer: false));
        Assert.Equal("ownerModGuid is required", why);

        // A job one mod claimed is changed by that mod or by the server (console, automatic completion) alone.
        Assert.True(BridgeJobRegistry.TryClaim(open, "quest.a", "player_1", out _, requireServer: false));
        Assert.False(BridgeJobRegistry.TryAbandon(open, "quest.b", out why, requireServer: false));
        Assert.Contains("claimed by 'quest.a'", why);
        Assert.False(BridgeJobRegistry.TryComplete(open, "quest.b", "player_2", out _, requireServer: false));
        Assert.False(BridgeJobEvaluator.TryRestoreBridgeLive(open, "quest.b", forceClear: true, out why, requireServer: false));
        Assert.Contains("claimed by 'quest.a'", why);
        Assert.True(BridgeJobRegistry.TryComplete(open, "", "admin", out _, requireServer: false, admin: true));
        Assert.True(BridgeJobRegistry.TryGet(open, out BridgeJobRecord? completed));
        Assert.Equal(BridgeJobStatus.Completed, completed!.Status);
    }

    [Fact]
    public void ThePublicApisRefuseCallsOffTheMainThread()
    {
        var selected = BridgeJobSelector.Select(new[] { RiverBridge(100f, 0f) }, 4242,
            TestDefault with { Enabled = true, TargetShare = 1f, MaxPerIsland = 4, StarterIslandCap = 4 }, null, RoadRules.Default);
        BridgeJobRegistry.SetAll(selected, On);
        var other = new System.Threading.Thread(AnyThreadLog.MainThreadIsThis);
        other.Start();
        other.Join();
        try
        {
            Assert.False(RoadBridgeJobsApi.TryClaimJob(selected[0].JobId, "quest.a", "player_1", out string why));
            Assert.Equal("RoadBridgeJobsApi.TryClaimJob is main thread only", why);
            Assert.Equal(BridgeJobStatus.Open, selected[0].Status);
            Assert.Throws<InvalidOperationException>(() => RoadLocationsApi.IsCustomLocation("TestMod_Anything"));
            Assert.Throws<InvalidOperationException>(() => RoadLocationsApi.RegisterLocation("TestMod_Anything"));
        }
        finally { AnyThreadLog.ResetForTests(); }
        Assert.True(BridgeJobRegistry.TryGet(selected[0].JobId, out BridgeJobRecord? after));
        Assert.Equal(BridgeJobStatus.Open, after!.Status);
        Assert.False(RoadLocationsApi.IsCustomLocation("TestMod_Anything"));
    }
}
