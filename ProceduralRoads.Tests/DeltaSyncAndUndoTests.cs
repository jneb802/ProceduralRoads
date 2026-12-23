using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using Valheim.Testing;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// Covers supernode topology overlay &amp; geometry deltas, the road commit log with explicit
/// <see cref="RaisedPointEntry"/> mutations, live delta sync &amp; hash-mismatch fallback, additive
/// <c>ProceduralRoads_CommitLog</c> persistence (including pending unloaded-zone terrain reverts), and safe
/// commit-based road + metadata + procedural ZDO + terrain + vegetation/rock undo respecting
/// <see cref="PlayerChanges.IsPlayers"/> and dependency guards.
/// </summary>
[Collection("RoadStatics")]
public sealed class DeltaSyncAndUndoTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new ValheimWorldScope()
        .WithWorld(new FlatWorld()).WithZdos().WithZoneSystem().WithScene().WithNetwork(server: true);
    private readonly HashSet<long> _modded = new();

    private sealed class FlatWorld : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => Mathf.Abs(wx) > 500f || Mathf.Abs(wy) > 500f ? 0f : 40f;
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 4242;
    }

    public DeltaSyncAndUndoTests()
    {
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        RoadNetworkSync.Reset();
        RoadNetworkCommitLog.Reset();
        NetworkCutoff.Forget();
        NetworkCutoff.SnapshotWorld(Array.Empty<Vector2s>());
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing);
        NetworkCutoff.UseNewNetwork();
        RoadNetworkSync.Register(peer => _modded.Contains(peer.m_uid));
    }

    public void Dispose()
    {
        RoadNetworkCommitLog.PacedUndoEnabled = false;
        RoadTopologyService.ResetForTests();
        RoadNetworkSync.Register(_ => false);
        RoadNetworkSync.ForgetRecords();
        RoadNetworkSync.Reset();
        RoadNetworkCommitLog.Reset();
        RoadTerrainModifier.ResetForWorld();
        RoadNetworkGenerator.Reset();
        NetworkCutoff.Forget();
        _scope.Dispose();
    }

    private static Jotunn.Entities.CustomRPC SyncRpc => Jotunn.Managers.NetworkManager.Instance.Rpcs[RoadNetworkSync.RpcName];

    private void JoinPeer(long uid)
    {
        ZNet.instance.Peers[uid] = new ZNetPeer();
        _modded.Add(uid);
    }

    private static List<RoadTopology.SourcePoint> MakeRoadPoints(Vector2 from, Vector2 to, float height = 40f, float width = 4f)
    {
        var points = new List<RoadTopology.SourcePoint>();
        int steps = Mathf.CeilToInt(Vector2.Distance(from, to));
        for (int i = 0; i <= steps; i++)
            points.Add(new RoadTopology.SourcePoint(Vector2.Lerp(from, to, i / (float)steps), height, width, walked: true));
        return points;
    }

    private static RoadSpatialGrid.PlannedPath MakePlan(Vector2 from, Vector2 to, float height = 40f, float width = 4f)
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
        return new RoadSpatialGrid.PlannedPath(pts, hs, dbg, width, len, false);
    }

    private static void SeedBaseNetwork()
    {
        RoadNetworkGenerator.MarkLocationsReady();
        // Base road of 80 m along z = 0 so delta packets are strictly smaller than 50% of the snapshot.
        RoadSpatialGrid.Commit(MakePlan(new Vector2(-40f, 0f), new Vector2(40f, 0f), height: 40f));
        RoadSpatialGrid.Commit(MakePlan(new Vector2(-40f, 40f), new Vector2(40f, 40f), height: 40f));
        RoadSpatialGrid.Commit(MakePlan(new Vector2(-40f, -40f), new Vector2(40f, -40f), height: 40f));
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadNetworkPersistence.SaveGlobalRoadData(
            new List<(Vector2, string)> { (new Vector2(-40f, 0f), "Base road") },
            new List<RoadCrossing>(), new HashSet<Vector2s>());
        RoadSpatialGrid.Clear();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
    }

    // ---- Supernode Topology Overlay & Geometry Delta ----

    [Fact]
    public void SupernodeOverlayTogglesMatchFullBuildBitForBitIncludingComponentSplits()
    {
        const float reach = 4f;
        // Three separate road islands joined by two toggleable bridge links (A-B and B-C) and one permanent stair link.
        var islandA = MakeRoadPoints(new Vector2(0f, 0f), new Vector2(40f, 0f));
        var islandB1 = MakeRoadPoints(new Vector2(70f, 0f), new Vector2(100f, 0f));
        var islandB2 = MakeRoadPoints(new Vector2(115f, 0f), new Vector2(140f, 0f), height: 50f);
        var islandC = MakeRoadPoints(new Vector2(170f, 0f), new Vector2(210f, 0f));
        var allPoints = islandA.Concat(islandB1).Concat(islandB2).Concat(islandC).ToList();

        var permLinks = new[] { new RoadTopology.SourceLink(new Vector2(101f, 0f), new Vector2(114f, 0f)) };
        var locations = new[] { new RoadTopology.SourceLocation(new Vector2(20f, 8f), 16f, offered: true) };

        var bridgeAB = new RoadTopology.SourceLink(new Vector2(41f, 0f), new Vector2(69f, 0f));
        var bridgeBC = new RoadTopology.SourceLink(new Vector2(141f, 0f), new Vector2(169f, 0f));
        var toggleable = new[]
        {
            new RoadTopology.ToggleableLink("bridge_ab", bridgeAB, active: true),
            new RoadTopology.ToggleableLink("bridge_bc", bridgeBC, active: true),
        };

        RoadTopology overlayAllOn = RoadTopology.Build(10, reach, allPoints, permLinks, locations, toggleable);
        RoadTopology fullAllOn = RoadTopology.Build(10, reach, allPoints, permLinks.Concat(new[] { bridgeAB, bridgeBC }), locations);
        Assert.Equal(1, overlayAllOn.Components);
        Assert.Equal(3, overlayAllOn.ClusterCount);
        Assert.Equal(fullAllOn.Hash, overlayAllOn.Hash);
        Assert.Equal(fullAllOn.RawComponents, overlayAllOn.RawComponents);
        Assert.Equal(fullAllOn.Bytes, overlayAllOn.Bytes);

        // Turn OFF bridge_ab -> splits component into 2: {A} and {B1+B2+C}.
        RoadTopology overlaySplit1 = overlayAllOn.WithLinkStates(new Dictionary<string, bool> { ["bridge_ab"] = false });
        RoadTopology fullSplit1 = RoadTopology.Build(10, reach, allPoints, permLinks.Concat(new[] { bridgeBC }), locations);
        Assert.Equal(2, overlaySplit1.Components);
        Assert.Equal(fullSplit1.Hash, overlaySplit1.Hash);
        Assert.Equal(fullSplit1.RawComponents, overlaySplit1.RawComponents);

        // Turn OFF bridge_bc too -> splits into 3 components: {A}, {B1+B2}, {C}.
        RoadTopology overlaySplitAll = overlaySplit1.WithLinkStates(new Dictionary<string, bool> { ["bridge_bc"] = false });
        RoadTopology fullSplitAll = RoadTopology.Build(10, reach, allPoints, permLinks, locations);
        Assert.Equal(3, overlaySplitAll.Components);
        Assert.Equal(fullSplitAll.Hash, overlaySplitAll.Hash);
        Assert.Equal(fullSplitAll.RawComponents, overlaySplitAll.RawComponents);

        // Re-enable bridge_ab -> merges {A, B1+B2} leaving {C} separate.
        RoadTopology overlayRejoined = overlaySplitAll.WithLinkStates(new Dictionary<string, bool> { ["bridge_ab"] = true });
        RoadTopology fullRejoined = RoadTopology.Build(10, reach, allPoints, permLinks.Concat(new[] { bridgeAB }), locations);
        Assert.Equal(2, overlayRejoined.Components);
        Assert.Equal(fullRejoined.Hash, overlayRejoined.Hash);
        Assert.Equal(fullRejoined.RawComponents, overlayRejoined.RawComponents);

        // Client overlay round-trip: Deserialize + WithOverlay + WithLinkStates matches server bit-for-bit.
        RoadTopology? clientBase = RoadTopology.Deserialize(overlayAllOn.Bytes);
        Assert.NotNull(clientBase);
        byte[]? overlayBytes = overlayAllOn.SerializeOverlay();
        Assert.NotNull(overlayBytes);
        RoadTopology? clientWithOverlay = clientBase!.WithOverlay(overlayBytes!);
        Assert.NotNull(clientWithOverlay);
        RoadTopology clientSplit = clientWithOverlay!.WithLinkStates(new Dictionary<string, bool> { ["bridge_ab"] = false });
        Assert.Equal(fullSplit1.Hash, clientSplit.Hash);
        Assert.Equal(fullSplit1.RawComponents, clientSplit.RawComponents);
    }

    [Fact]
    public void SupernodeOverlayToggleMatchesFullBuildAcrossMultiSegmentChain()
    {
        const float reach = 4f;
        var points = new List<RoadTopology.SourcePoint>(5200);
        var toggles = new List<RoadTopology.ToggleableLink>();
        // 50 separate 100 m road segments (~5,050 points) connected by 49 toggleable bridges.
        for (int s = 0; s < 50; s++)
        {
            float startX = s * 120f;
            for (int i = 0; i <= 100; i++)
                points.Add(new RoadTopology.SourcePoint(new Vector2(startX + i, 0f), 40f, 4f, walked: true));
            if (s > 0)
                toggles.Add(new RoadTopology.ToggleableLink($"bridge_{s}",
                    new RoadTopology.SourceLink(new Vector2(startX - 19f, 0f), new Vector2(startX - 1f, 0f)), active: true));
        }
        RoadTopology baseTopo = RoadTopology.Build(1, reach, points, Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>(), toggles);
        Assert.Equal(1, baseTopo.Components);
        Assert.Equal(50, baseTopo.ClusterCount);

        // No-op toggle returns the exact same topology reference without rebuilding.
        RoadTopology unchanged = baseTopo.WithLinkStates(new Dictionary<string, bool> { ["bridge_25"] = true });
        Assert.Same(baseTopo, unchanged);

        // Disabling one middle link splits into 2 components matching full Build bit-for-bit.
        RoadTopology split = baseTopo.WithLinkStates(new Dictionary<string, bool> { ["bridge_25"] = false });
        var activeLinks = toggles.Where(t => t.Key != "bridge_25").Select(t => t.Link).ToList();
        RoadTopology fullSplit = RoadTopology.Build(1, reach, points, activeLinks, Array.Empty<RoadTopology.SourceLocation>());
        Assert.Equal(2, split.Components);
        Assert.Equal(fullSplit.Hash, split.Hash);
        Assert.Equal(fullSplit.RawComponents, split.RawComponents);

        // Re-enabling restores the exact original hash and component count.
        RoadTopology merged = split.WithLinkStates(new Dictionary<string, bool> { ["bridge_25"] = true });
        Assert.Equal(1, merged.Components);
        Assert.Equal(baseTopo.Hash, merged.Hash);
    }

    [Fact]
    public void TopologyGeometryDeltaAppliesAndRejectsCorruptedExpectedHash()
    {
        const float reach = 4f;
        var basePoints = MakeRoadPoints(new Vector2(0f, 0f), new Vector2(80f, 0f), height: 40f);
        var loc = new[] { new RoadTopology.SourceLocation(new Vector2(40f, 10f), 20f, offered: true) };
        RoadTopology v1 = RoadTopology.Build(1, reach, basePoints, Array.Empty<RoadTopology.SourceLink>(), loc);

        var branchPoints = MakeRoadPoints(new Vector2(40f, 1f), new Vector2(40f, 30f), height: 40f);
        var combined = basePoints.Concat(branchPoints).ToList();
        RoadTopology v2Server = RoadTopology.Build(2, reach, combined, Array.Empty<RoadTopology.SourceLink>(), loc);

        var delta = new RoadTopology.GeometryDelta
        {
            ParentHash = v1.Hash,
            ExpectedHash = v2Server.Hash,
            NewNetworkVersion = 2,
            AddedPoints = branchPoints,
            ReplaceAccesses = true,
            Accesses = v2Server.ExportAccessDeltas(),
        };
        byte[] wire = delta.Serialize();
        RoadTopology.GeometryDelta? decoded = RoadTopology.GeometryDelta.Deserialize(wire);
        Assert.NotNull(decoded);

        RoadTopology? clientV1 = RoadTopology.Deserialize(v1.Bytes);
        Assert.NotNull(clientV1);
        RoadTopology? clientV2 = clientV1!.TryApplyGeometryDelta(decoded!);
        Assert.NotNull(clientV2);
        Assert.Equal(v2Server.Hash, clientV2!.Hash);
        Assert.Equal(v2Server.Components, clientV2.Components);

        // Corrupted expected hash is cleanly rejected (caller falls back to full snapshot).
        var badDelta = new RoadTopology.GeometryDelta
        {
            ParentHash = v1.Hash,
            ExpectedHash = v2Server.Hash ^ 1L,
            NewNetworkVersion = 2,
            AddedPoints = branchPoints,
            ReplaceAccesses = true,
            Accesses = v2Server.ExportAccessDeltas(),
        };
        Assert.Null(clientV1.TryApplyGeometryDelta(badDelta));
    }

    // ---- Commit Chain with Raise() + Live Delta Sync + Mismatch Fallback ----

    [Fact]
    public void DeltaCommitWithRaiseMutationsSyncsIdenticalVersionAndZeroDuplicateHeights()
    {
        SeedBaseNetwork();
        JoinPeer(2);
        RoadNetworkSync.Publish();
        Assert.Single(SyncRpc.Sent);
        byte[] initialFullPkg = SyncRpc.Sent[0].Package.GetArray();

        // Pick an existing road point from the base network to raise in place during the append!
        RoadSpatialGrid.RoadPoint targetPt = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(0f, 0f, 0f), 2f)
            .First(p => p.IsRoad && Mathf.Abs(p.p.x) < 1f && Mathf.Abs(p.p.y) < 1f);
        float oldHeight = targetPt.h;
        float raisedHeight = oldHeight + 0.75f;

        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.PlannedPath branch = MakePlan(new Vector2(0f, 2f), new Vector2(0f, 16f), height: raisedHeight);
        var append = new RoadNetworkGenerator.ManualAppend();
        append.WithFills.Add(branch);
        append.Ground.Raised.Add((targetPt, raisedHeight));

        RoadNetworkGenerator.AppendManualRoad(new[] { branch }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            branch.Points[0], v0, RoadRules.Plain, append);
        int v1Server = RoadSpatialGrid.RoadNetworkVersion;
        int serverRecords = RoadSpatialGrid.StoredPointRecords;
        int serverCells = RoadSpatialGrid.GridCellsWithRoads;
        Assert.NotEqual(v0, v1Server);

        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());
        Assert.Equal(CommitKind.ManualRoad, commit.Kind);
        Assert.Equal(v0, commit.ParentVersion);
        Assert.Equal(v1Server, commit.PostVersion);
        Assert.NotEmpty(commit.RaisedPoints);
        Assert.All(commit.RaisedPoints, r =>
        {
            Assert.Equal(oldHeight, r.OldHeight);
            Assert.Equal(raisedHeight, r.NewHeight);
        });

        // Publish to live peer -> must send compact DeltaKind packet (< full snapshot size)!
        RoadNetworkSync.Publish();
        Assert.Equal(2, SyncRpc.Sent.Count);
        Assert.Equal(1, RoadNetworkSync.DeltasSent);
        byte[] deltaPkg = SyncRpc.Sent[1].Package.GetArray();
        Assert.True(deltaPkg.Length < initialFullPkg.Length,
            $"Delta ({deltaPkg.Length} B) should be smaller than initial full snapshot ({initialFullPkg.Length} B)");

        // Replay full + delta on a simulated client and verify bit-for-bit identical grid & zero duplicate heights.
        ZNet.instance.Server = false;
        RoadNetworkGenerator.ResetData();
        RoadNetworkPersistence.Reset();
        Assert.True(RoadNetworkSync.Receive(new ZPackage(initialFullPkg)));
        Assert.Equal(v0, RoadSpatialGrid.RoadNetworkVersion);

        Assert.True(RoadNetworkSync.Receive(new ZPackage(deltaPkg)));
        Assert.Equal(v1Server, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(serverRecords, RoadSpatialGrid.StoredPointRecords);
        Assert.Equal(serverCells, RoadSpatialGrid.GridCellsWithRoads);

        // Verify the raised point has ONLY the new height (no duplicate old height entry).
        var clientAtTarget = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(targetPt.p.x, 0f, targetPt.p.y), 0.1f)
            .Where(p => p.IsRoad && p.p.x == targetPt.p.x && p.p.y == targetPt.p.y).ToList();
        Assert.NotEmpty(clientAtTarget);
        Assert.All(clientAtTarget, p => Assert.Equal(raisedHeight, p.h));
        Assert.Equal(2, RoadNetworkGenerator.GetRoadStartPoints().Count);
    }

    [Fact]
    public void CorruptedOrOutOfOrderDeltaTriggersAutomaticFullSnapshotFallback()
    {
        SeedBaseNetwork();
        JoinPeer(2);
        RoadNetworkSync.Publish();
        byte[] fullV0 = SyncRpc.Sent[0].Package.GetArray();

        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.CommitAppend(new[] { MakePlan(new Vector2(10f, 2f), new Vector2(10f, 12f)) }, v0);
        int v1 = RoadSpatialGrid.RoadNetworkVersion;
        NetworkDeltaCommit c1 = Assert.Single(RoadNetworkCommitLog.GetCommits());
        RoadNetworkSync.Publish();
        byte[] deltaV0ToV1 = SyncRpc.Sent[1].Package.GetArray();
        byte[] serverV1Grid = RoadSpatialGrid.SerializeAllRoadPoints()!;

        // Client receives V0, then receives a corrupted/wrong-parent delta -> must request full snapshot & stay intact!
        ZNet.instance.Server = false;
        RoadNetworkGenerator.ResetData();
        RoadNetworkPersistence.Reset();
        Assert.True(RoadNetworkSync.Receive(new ZPackage(fullV0)));
        Assert.Equal(v0, RoadSpatialGrid.RoadNetworkVersion);

        // Build an out-of-order delta expecting parentVersion = v0 + 999.
        byte[] wrongParentDelta = RoadNetworkSync.DeltaPackage(v0 + 999, v1, new[] { c1 });
        int beforeResyncs = RoadNetworkSync.ResyncRequestsSent;
        Assert.False(RoadNetworkSync.Receive(new ZPackage(wrongParentDelta)));
        Assert.Equal(beforeResyncs + 1, RoadNetworkSync.ResyncRequestsSent);
        // Existing client network stays readable while waiting for resync.
        Assert.Equal(v0, RoadSpatialGrid.RoadNetworkVersion);

        // Corrupt bytes inside delta payload -> also triggers resync request.
        byte[] badDelta = (byte[])deltaV0ToV1.Clone();
        badDelta[badDelta.Length - 2] ^= 0xFF;
        Assert.False(RoadNetworkSync.Receive(new ZPackage(badDelta)));
        Assert.Equal(beforeResyncs + 2, RoadNetworkSync.ResyncRequestsSent);

        // Server (holding v1) honours ResyncRequestPackage and sends full v1 snapshot back -> client converges to v1.
        ZNet.instance.Server = true;
        Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(serverV1Grid));
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        Assert.Equal(v1, RoadSpatialGrid.RoadNetworkVersion);
        int sentBefore = SyncRpc.Sent.Count;
        Assert.True(RoadNetworkSync.HandleServerRequest(2, new ZPackage(RoadNetworkSync.ResyncRequestPackage(v0))));
        Assert.Equal(sentBefore + 1, SyncRpc.Sent.Count);

        ZNet.instance.Server = false;
        Assert.True(RoadNetworkSync.Receive(new ZPackage(SyncRpc.Sent[sentBefore].Package.GetArray())));
        Assert.Equal(v1, RoadSpatialGrid.RoadNetworkVersion);
    }

    // ---- Persistence, Commit Undo, Dependency Guard & ZDO Undo ----

    [Fact]
    public void CommitLogPersistsRoundTripAndEmptyLoadsCleanly()
    {
        SeedBaseNetwork();
        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.PlannedPath road = MakePlan(new Vector2(20f, 2f), new Vector2(20f, 18f), height: 40f);
        RoadNetworkGenerator.AppendManualRoad(new[] { road }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            road.Points[0], v0, RoadRules.Plain);
        int v1 = RoadSpatialGrid.RoadNetworkVersion;
        Assert.Equal(1, RoadNetworkCommitLog.Count);

        RoadNetworkGenerator.SaveGlobalRoadData();
        byte[]? savedLog = RoadNetworkPersistence.SavedRecord("ProceduralRoads_CommitLog");
        Assert.NotNull(savedLog);
        Assert.NotEmpty(savedLog!);

        // Reload from ZDO -> commit log round-trips intact.
        RoadNetworkCommitLog.Reset();
        Assert.Equal(0, RoadNetworkCommitLog.Count);
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        Assert.Equal(v1, RoadSpatialGrid.RoadNetworkVersion);
        NetworkDeltaCommit restored = Assert.Single(RoadNetworkCommitLog.GetCommits());
        Assert.Equal(CommitKind.ManualRoad, restored.Kind);
        Assert.Equal(v0, restored.ParentVersion);
        Assert.Equal(v1, restored.PostVersion);
        Assert.NotEmpty(restored.AddedCellPoints);

        // A save with NO ProceduralRoads_CommitLog loads empty cleanly.
        RoadNetworkPersistence.SetSavedRecord("ProceduralRoads_CommitLog", Array.Empty<byte>());
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        Assert.Equal(0, RoadNetworkCommitLog.Count);
        Assert.Equal(v1, RoadSpatialGrid.RoadNetworkVersion);
    }

    [Fact]
    public void TryRevertCommitRestoresRaisedPointsEmitsMonotonicVersionAndSyncsRevertDelta()
    {
        SeedBaseNetwork();
        JoinPeer(2);
        RoadNetworkSync.Publish();
        byte[] fullV0 = SyncRpc.Sent[0].Package.GetArray();

        RoadSpatialGrid.RoadPoint targetPt = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(0f, 0f, 0f), 2f)
            .First(p => p.IsRoad && Mathf.Abs(p.p.x) < 1f && Mathf.Abs(p.p.y) < 1f);
        float origHeight = targetPt.h;
        int origAddition = targetPt.addition;
        float raisedHeight = origHeight + 0.6f;

        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        int recordsV0 = RoadSpatialGrid.StoredPointRecords;
        int cellsV0 = RoadSpatialGrid.GridCellsWithRoads;

        RoadSpatialGrid.PlannedPath branch = MakePlan(new Vector2(0f, 2f), new Vector2(0f, 22f), height: raisedHeight);
        var append = new RoadNetworkGenerator.ManualAppend();
        append.WithFills.Add(branch);
        append.Ground.Raised.Add((targetPt, raisedHeight));
        RoadNetworkGenerator.AppendManualRoad(new[] { branch }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            branch.Points[0], v0, RoadRules.Plain, append);
        int v1 = RoadSpatialGrid.RoadNetworkVersion;
        RoadNetworkSync.Publish();
        byte[] deltaV0ToV1 = SyncRpc.Sent[1].Package.GetArray();

        // Build topology before revert (2 branches connected -> 1 component at z=0..22).
        RoadTopology topoBefore = RoadTopology.Build(v1, RoadRide.Reach,
            RoadSpatialGrid.SnapshotAllRoadPoints().Where(p => !p.cutOnly).Select(p => new RoadTopology.SourcePoint(p.p, p.h, p.w, p.IsRoad)),
            Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>());
        Assert.True(topoBefore.TryFindRoad(new Vector3(0f, 0f, 18f), 4f, out _, out _, out _, out _));

        NetworkDeltaCommit commit1 = Assert.Single(RoadNetworkCommitLog.GetCommits());
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit1.CommitId, RoadRules.Plain, out RevertResult rev, out string err), err);
        int v2 = RoadSpatialGrid.RoadNetworkVersion;

        // Monotonic forward version: NEVER recycles v0 or v1!
        Assert.NotEqual(v0, v2);
        Assert.NotEqual(v1, v2);
        Assert.Equal(v2, rev.PostVersion);
        Assert.Equal(recordsV0, RoadSpatialGrid.StoredPointRecords);
        Assert.Equal(cellsV0, RoadSpatialGrid.GridCellsWithRoads);
        Assert.True(commit1.IsReverted);
        Assert.Single(RoadNetworkGenerator.GetRoadStartPoints()); // back to only "Base road"

        // Raised point restored to EXACT oldHeight and oldAddition!
        var restoredPts = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(targetPt.p.x, 0f, targetPt.p.y), 0.1f)
            .Where(p => p.IsRoad && p.p.x == targetPt.p.x && p.p.y == targetPt.p.y).ToList();
        Assert.NotEmpty(restoredPts);
        Assert.All(restoredPts, p =>
        {
            Assert.Equal(origHeight, p.h);
            Assert.Equal(origAddition, p.addition);
        });

        // RoadTopology updated cleanly: reverted branch no longer exists.
        RoadTopology topoAfter = RoadTopology.Build(v2, RoadRide.Reach,
            RoadSpatialGrid.SnapshotAllRoadPoints().Where(p => !p.cutOnly).Select(p => new RoadTopology.SourcePoint(p.p, p.h, p.w, p.IsRoad)),
            Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>());
        Assert.False(topoAfter.TryFindRoad(new Vector3(0f, 0f, 18f), 4f, out _, out _, out _, out _));

        // Save + reload produces the exact same monotonic v2 (SavedFormat = 4 round-trip!).
        byte[] serialized = RoadSpatialGrid.SerializeAllRoadPoints()!;
        Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(serialized));
        Assert.Equal(v2, RoadSpatialGrid.RoadNetworkVersion);

        // Live client receives Revert delta over RoadNetworkSync and converges to exact v2!
        RoadNetworkSync.Publish();
        Assert.Equal(3, SyncRpc.Sent.Count);
        byte[] deltaV1ToV2 = SyncRpc.Sent[2].Package.GetArray();

        ZNet.instance.Server = false;
        RoadNetworkGenerator.ResetData();
        RoadNetworkPersistence.Reset();
        Assert.True(RoadNetworkSync.Receive(new ZPackage(fullV0)));
        Assert.True(RoadNetworkSync.Receive(new ZPackage(deltaV0ToV1)));
        Assert.Equal(v1, RoadSpatialGrid.RoadNetworkVersion);
        Assert.True(RoadNetworkSync.Receive(new ZPackage(deltaV1ToV2)));
        Assert.Equal(v2, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(recordsV0, RoadSpatialGrid.StoredPointRecords);
        Assert.Single(RoadNetworkGenerator.GetRoadStartPoints());
    }

    [Fact]
    public void DependencyGuardRefusesOutOfOrderRevertAndSucceedsLifo()
    {
        SeedBaseNetwork();
        int v0 = RoadSpatialGrid.RoadNetworkVersion;

        // Commit 1: branch from (0, 2) to (0, 20).
        RoadSpatialGrid.PlannedPath road1 = MakePlan(new Vector2(0f, 2f), new Vector2(0f, 20f));
        RoadNetworkGenerator.AppendManualRoad(new[] { road1 }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            road1.Points[0], v0, RoadRules.Plain);
        int v1 = RoadSpatialGrid.RoadNetworkVersion;

        // Commit 2: overlaps Commit 1's end at (0, 20) and extends to (15, 20).
        RoadSpatialGrid.PlannedPath road2 = MakePlan(new Vector2(0f, 20f), new Vector2(15f, 20f));
        RoadNetworkGenerator.AppendManualRoad(new[] { road2 }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            road2.Points[0], v1, RoadRules.Plain);

        var commits = RoadNetworkCommitLog.GetCommits();
        Assert.Equal(2, commits.Count);
        NetworkDeltaCommit c1 = commits[0], c2 = commits[1];

        // Attempting to revert c1 while c2 depends on it MUST be refused cleanly naming c2.
        Assert.False(RoadNetworkCommitLog.TryRevertCommit(c1.CommitId, RoadRules.Plain, out _, out string refusal));
        Assert.Contains($"#{c2.CommitId}", refusal);
        Assert.False(c1.IsReverted);

        // Reverting c2 first succeeds; then reverting c1 succeeds!
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(c2.CommitId, RoadRules.Plain, out _, out string err2), err2);
        Assert.True(c2.IsReverted);
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(c1.CommitId, RoadRules.Plain, out _, out string err1), err1);
        Assert.True(c1.IsReverted);
    }

    [Fact]
    public void DependencyGuardAllowsIndependentParallelRoadsInSameCellAndBlocksCrossSeamJoin()
    {
        SeedBaseNetwork();
        int v0 = RoadSpatialGrid.RoadNetworkVersion;

        // Commit 1: flat road at z = 0 ending at x = 31 (just inside cell boundary x = 32).
        RoadSpatialGrid.PlannedPath road1 = MakePlan(new Vector2(-20f, 0f), new Vector2(31f, 0f));
        RoadNetworkGenerator.AppendManualRoad(new[] { road1 }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            road1.Points[0], v0, RoadRules.Plain);
        int v1 = RoadSpatialGrid.RoadNetworkVersion;

        // Commit 2: independent parallel road 26 m away at z = 26, sharing the same 64 m grid cell.
        RoadSpatialGrid.PlannedPath road2 = MakePlan(new Vector2(-20f, 26f), new Vector2(31f, 26f));
        RoadNetworkGenerator.AppendManualRoad(new[] { road2 }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            road2.Points[0], v1, RoadRules.Plain);
        int v2 = RoadSpatialGrid.RoadNetworkVersion;

        List<NetworkDeltaCommit> commits = RoadNetworkCommitLog.GetCommits();
        Assert.Equal(2, commits.Count);
        NetworkDeltaCommit c1 = commits[0], c2 = commits[1];

        // Parallel road 26 m away does NOT depend on c1, so c1 can revert while c2 stays intact.
        Assert.Null(RoadNetworkCommitLog.FindDependentCommit(c1, commits));
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(c1.CommitId, RoadRules.Plain, out _, out string err1), err1);
        Assert.True(c1.IsReverted);
        Assert.False(c2.IsReverted);
        Assert.True(RoadSpatialGrid.TryGetRoadWithin(new Vector2(10f, 26f), 1.5f, out _));

        // Commit 3: starts at x = 33, z = 26 (2 m across the x = 32 cell boundary from c2's end at x = 31).
        int v3 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.PlannedPath road3 = MakePlan(new Vector2(33f, 26f), new Vector2(55f, 26f));
        RoadNetworkGenerator.AppendManualRoad(new[] { road3 }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            road3.Points[0], v3, RoadRules.Plain);

        List<NetworkDeltaCommit> commitsAfterJoin = RoadNetworkCommitLog.GetCommits();
        NetworkDeltaCommit c3 = commitsAfterJoin[commitsAfterJoin.Count - 1];
        NetworkDeltaCommit? dep = RoadNetworkCommitLog.FindDependentCommit(c2, commitsAfterJoin);
        Assert.NotNull(dep);
        Assert.Equal(c3.CommitId, dep!.CommitId);
        Assert.False(RoadNetworkCommitLog.TryRevertCommit(c2.CommitId, RoadRules.Plain, out _, out string refusal));
        Assert.Contains($"#{c3.CommitId}", refusal);
    }

    [Fact]
    public void ZdoUndoDeletesOnlyMatchingProceduralStructuresAndNeverPlayerBuiltPieces()
    {
        SeedBaseNetwork();
        Vector3 bridgePos = new(10f, 40f, 10f);
        Vector3 otherBridgePos = new(24f, 40f, 10f);
        int floorPrefabHash = "wood_floor".GetStableHashCode();

        // 1. Procedural piece owned by the reverted commit (MarkerHash = 1, creator = 0).
        ZDO revertedProcedural = ZDOMan.instance.CreateNewZDO(bridgePos, floorPrefabHash);
        revertedProcedural.Set(StructurePlans.MarkerHash, 1);
        revertedProcedural.Set(ZDOVars.s_creator, 0L);

        // 2. Procedural piece belonging to a DIFFERENT road in the same zone (different position).
        ZDO otherProcedural = ZDOMan.instance.CreateNewZDO(otherBridgePos, floorPrefabHash);
        otherProcedural.Set(StructurePlans.MarkerHash, 1);
        otherProcedural.Set(ZDOVars.s_creator, 0L);

        // 3. Player-built piece at the EXACT same prefab & position (creator != 0, even if marker were set!).
        ZDO playerBuilt = ZDOMan.instance.CreateNewZDO(bridgePos, floorPrefabHash);
        playerBuilt.Set(ZDOVars.s_creator, 987654321L);
        playerBuilt.Set(StructurePlans.MarkerHash, 1);

        var targets = new List<StructurePieceRef> { new("wood_floor", bridgePos) };

        Assert.True(StructurePlacement.ShouldUndoStructureZdo(revertedProcedural, targets));
        Assert.False(StructurePlacement.ShouldUndoStructureZdo(otherProcedural, targets));
        Assert.False(StructurePlacement.ShouldUndoStructureZdo(playerBuilt, targets));

        Vector2s zone = ZoneSystem.GetZone(bridgePos);
        int destroyed = StructurePlacement.UndoStructureZdos(targets, new[] { zone });
        Assert.Equal(1, destroyed);
        Assert.Equal(1, ZDOMan.instance.ProcessDestroyed());
        Assert.Null(ZDOMan.instance.GetZDO(revertedProcedural.m_uid));
        Assert.NotNull(ZDOMan.instance.GetZDO(otherProcedural.m_uid));
        Assert.NotNull(ZDOMan.instance.GetZDO(playerBuilt.m_uid));
    }

    [Fact]
    public void TerrainRevertClearsOnlyRevertedRoadFootprintAndPreservesPlayerEditsElsewhere()
    {
        SeedBaseNetwork();
        Vector2s zone = new(2, 0); // Zone centred at (128, 0), no base road points here.
        Heightmap hm = _scope.RegisterHeightmap(zone, 64);
        TerrainComp tc = hm.m_terrainComp!;

        // Simulate a player terrain edit far from the manual road in the same zone (x = 128 + 20, z = 20).
        int playerIdx = (20 + 32) * 65 + (20 + 32);
        tc.m_modifiedHeight[playerIdx] = true;
        tc.m_levelDelta[playerIdx] = 2.5f;

        // Add a manual road through (128, -10) -> (128, -2) inside zone (2, 0), and mark terrain deltas under it.
        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.PlannedPath road = MakePlan(new Vector2(128f, -10f), new Vector2(128f, -2f), height: 41.5f);
        RoadNetworkGenerator.AppendManualRoad(new[] { road }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            road.Points[0], v0, RoadRules.Plain);
        int roadIdx = (-6 + 32) * 65 + (0 + 32);
        tc.m_modifiedHeight[roadIdx] = true;
        tc.m_levelDelta[roadIdx] = 1.5f;
        tc.m_modifiedPaint[roadIdx] = true;
        tc.m_paintMask[roadIdx] = new Color(1f, 0f, 0f, 1f);

        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit.CommitId, RoadRules.Plain, out RevertResult rev, out string err), err);
        Assert.Equal(1, rev.ZonesUpdated);

        // Reverted road footprint is cleanly cleared, while player edit elsewhere in the zone is untouched!
        Assert.False(tc.m_modifiedHeight[roadIdx]);
        Assert.Equal(0f, tc.m_levelDelta[roadIdx]);
        Assert.False(tc.m_modifiedPaint[roadIdx]);
        Assert.True(tc.m_modifiedHeight[playerIdx]);
        Assert.Equal(2.5f, tc.m_levelDelta[playerIdx]);
    }

    [Fact]
    public async System.Threading.Tasks.Task PublishAsyncPacesFullSnapshotsToAtMostOnePeerPerTick()
    {
        SeedBaseNetwork();
        JoinPeer(10); JoinPeer(11); JoinPeer(12);
        RoadNetworkSync.PublishAsync();
        // Must NOT block and send synchronously on the commit frame.
        Assert.Empty(SyncRpc.Sent);

        // Wait deterministically for the background serialization task to finish (zero polling/sleep).
        if (RoadNetworkSync.PendingBackgroundSnapshotForTests is { } pending)
            await pending;

        // Each tick delivers to at most 1 peer.
        RoadNetworkSync.Tick();
        Assert.Single(SyncRpc.Sent);
        Assert.True(RoadNetworkSync.HasPreparedFullBytesForTests);
        RoadNetworkSync.Tick();
        Assert.Equal(2, SyncRpc.Sent.Count);
        RoadNetworkSync.Tick();
        Assert.Equal(3, SyncRpc.Sent.Count);
        Assert.Contains(SyncRpc.Sent, s => s.Peer == 10L);
        Assert.Contains(SyncRpc.Sent, s => s.Peer == 11L);
        Assert.Contains(SyncRpc.Sent, s => s.Peer == 12L);
        // Once the paced queue drains, the prepared full snapshot buffer is released.
        Assert.False(RoadNetworkSync.HasPreparedFullBytesForTests);
        // Fourth tick sends nothing more.
        RoadNetworkSync.Tick();
        Assert.Equal(3, SyncRpc.Sent.Count);
    }

    // ---- Vegetation & Rock-Carving Snapshot-Before-Mutate Undo ----

    [Fact]
    public void CommitLogRoundTripsVegetationRockAndUndoSnapshots()
    {
        SeedBaseNetwork();
        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.PlannedPath road = MakePlan(new Vector2(20f, 6f), new Vector2(20f, 26f), height: 40f);
        RoadNetworkGenerator.AppendManualRoad(new[] { road }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            road.Points[0], v0, RoadRules.Plain);

        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());
        int beechHash = "Beech1".GetStableHashCode();
        int logHash = "SwampTree2_log".GetStableHashCode();
        int boulderHash = "rock4_coast".GetStableHashCode();
        int oreHash = "MineRock_Copper".GetStableHashCode();

        Quaternion rotTree = Quaternion.Euler(0f, 45f, 0f);
        Quaternion rotLogBefore = Quaternion.Euler(5f, 15f, -3f);
        Quaternion rotLogAfter = Quaternion.Euler(5f, 105f, -3f);
        Quaternion rotRock = Quaternion.Euler(10f, 120f, 4f);

        Assert.True(RoadNetworkCommitLog.RecordClearedVegetation(
            beechHash, new Vector3(20f, 40f, 10f), rotTree, new Vector3(1.25f, 1.35f, 1.25f),
            wasTurnedLog: false, previousRotation: rotTree, originalZdoId: new ZDOID(11L, 101u), searchRadius: 8f));
        Assert.True(RoadNetworkCommitLog.RecordClearedVegetation(
            logHash, new Vector3(22f, 40f, 14f), rotLogAfter, new Vector3(1.8f, 1.8f, 1.8f),
            wasTurnedLog: true, previousRotation: rotLogBefore, originalZdoId: new ZDOID(11L, 102u), searchRadius: 8f));

        Assert.True(RoadNetworkCommitLog.RecordCarvedRock(
            RockUndoKind.RemovedWhole, boulderHash, new Vector3(20f, 40f, 16f), rotRock, new Vector3(1.4f, 1.1f, 1.4f),
            new ZDOID(11L, 201u), previousHealthData: "", searchRadius: 8f));
        Assert.True(RoadNetworkCommitLog.RecordCarvedRock(
            RockUndoKind.SwappedToFractured, boulderHash, new Vector3(20f, 40f, 20f), rotRock, new Vector3(2.0f, 2.0f, 2.0f),
            new ZDOID(11L, 202u), previousHealthData: "", searchRadius: 8f));
        Assert.True(RoadNetworkCommitLog.RecordCarvedRock(
            RockUndoKind.CarvedMineRock5, oreHash, new Vector3(20f, 40f, 24f), rotRock, Vector3.one,
            new ZDOID(11L, 203u), previousHealthData: "BASE64_PRE_CARVE_HEALTH==", searchRadius: 8f));

        Assert.True(RoadNetworkCommitLog.CommitLogDirty);
        Assert.Equal(2, commit.ClearedVegetation.Count);
        Assert.Equal(3, commit.CarvedRocks.Count);

        // Save via persistence (clears CommitLogDirty) and round-trip through binary codec.
        RoadNetworkGenerator.SaveGlobalRoadData();
        Assert.False(RoadNetworkCommitLog.CommitLogDirty);
        byte[]? savedBytes = RoadNetworkPersistence.SavedRecord("ProceduralRoads_CommitLog");
        Assert.NotNull(savedBytes);
        Assert.Equal(RoadNetworkCommitLog.PersistFormat, BitConverter.ToInt32(savedBytes!, 0));

        RoadNetworkCommitLog.Reset();
        Assert.False(RoadNetworkCommitLog.HasActiveCommits);
        RoadNetworkCommitLog.Load(savedBytes);
        Assert.True(RoadNetworkCommitLog.HasActiveCommits);
        Assert.False(RoadNetworkCommitLog.CommitLogDirty);

        NetworkDeltaCommit restored = Assert.Single(RoadNetworkCommitLog.GetCommits());
        Assert.Equal(2, restored.ClearedVegetation.Count);
        Assert.Equal(3, restored.CarvedRocks.Count);

        ClearedVegetationEntry veg0 = restored.ClearedVegetation[0];
        Assert.Equal(beechHash, veg0.PrefabHash);
        Assert.False(veg0.WasTurnedLog);
        Assert.Equal(new Vector3(1.25f, 1.35f, 1.25f), veg0.Scale);
        Assert.Equal(new ZDOID(11L, 101u), veg0.OriginalZdo);

        ClearedVegetationEntry veg1 = restored.ClearedVegetation[1];
        Assert.Equal(logHash, veg1.PrefabHash);
        Assert.True(veg1.WasTurnedLog);
        Assert.Equal(new ZDOID(11L, 102u), veg1.OriginalZdo);
        Assert.True(Mathf.Abs(Quaternion.Dot(rotLogBefore, veg1.PreviousRotation)) > 0.9999f);

        CarvedRockEntry rock0 = restored.CarvedRocks[0];
        Assert.Equal(RockUndoKind.RemovedWhole, rock0.Kind);
        Assert.Equal(boulderHash, rock0.OriginalPrefabHash);
        Assert.Equal(new Vector3(1.4f, 1.1f, 1.4f), rock0.Scale);

        CarvedRockEntry rock1 = restored.CarvedRocks[1];
        Assert.Equal(RockUndoKind.SwappedToFractured, rock1.Kind);
        Assert.Equal(new ZDOID(11L, 202u), rock1.TargetZdo);

        CarvedRockEntry rock2 = restored.CarvedRocks[2];
        Assert.Equal(RockUndoKind.CarvedMineRock5, rock2.Kind);
        Assert.Equal(oreHash, rock2.OriginalPrefabHash);
        Assert.Equal(new ZDOID(11L, 203u), rock2.TargetZdo);
        Assert.Equal("BASE64_PRE_CARVE_HEALTH==", rock2.PreviousHealthData);
    }

    [Fact]
    public void LazyAttachmentTracksOnlyManualRoadCommitsNeverBaseWorldgenAndDeduplicates()
    {
        SeedBaseNetwork();

        // Base worldgen only (addition == 0): HasActiveCommits is false and nothing is ever recorded.
        Assert.False(RoadNetworkCommitLog.HasActiveCommits);
        Assert.False(RoadNetworkCommitLog.TryFindCommitAdditionAt(new Vector2(0f, 0f), 10f, out _));
        Assert.False(RoadNetworkCommitLog.RecordClearedVegetation(
            "Beech1".GetStableHashCode(), new Vector3(0f, 40f, 0f), Quaternion.identity, Vector3.one,
            false, Quaternion.identity, new ZDOID(1L, 1u), searchRadius: 10f));
        Assert.False(RoadNetworkCommitLog.RecordCarvedRock(
            RockUndoKind.RemovedWhole, "rock4_coast".GetStableHashCode(), new Vector3(0f, 40f, 0f), Quaternion.identity, Vector3.one,
            new ZDOID(1L, 2u), searchRadius: 10f));

        // Append a manual road (addition == 1) extending north from (0, 6) to (0, 28).
        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.PlannedPath manual = MakePlan(new Vector2(0f, 6f), new Vector2(0f, 28f), height: 40f);
        RoadNetworkGenerator.AppendManualRoad(new[] { manual }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            manual.Points[0], v0, RoadRules.Plain);
        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());
        Assert.True(RoadNetworkCommitLog.HasActiveCommits);
        RoadNetworkGenerator.SaveGlobalRoadData();
        Assert.False(RoadNetworkCommitLog.CommitLogDirty);

        // Spot on base road (addition == 0) is NEVER attached to the manual commit — even with a large search radius.
        Assert.False(RoadNetworkCommitLog.TryFindCommitAdditionAt(new Vector2(20f, 0f), 15f, out _));
        Assert.False(RoadNetworkCommitLog.TryFindCommitAdditionAt(new Vector2(0f, 1f), 15f, out _));
        Assert.False(RoadNetworkCommitLog.RecordClearedVegetation(
            "Beech1".GetStableHashCode(), new Vector3(0f, 40f, 1f), Quaternion.identity, Vector3.one,
            false, Quaternion.identity, new ZDOID(1L, 10u), searchRadius: 15f));

        // Spot exclusively covered by manual commit attaches to commit.AdditionIndex and marks CommitLogDirty.
        Assert.True(RoadNetworkCommitLog.TryFindCommitAdditionAt(new Vector2(0f, 18f), 15f, out int foundAddition));
        Assert.Equal(commit.AdditionIndex, foundAddition);

        int oreHash = "MineRock_Tin".GetStableHashCode();
        ZDOID rockUid = new(5L, 77u);
        Assert.True(RoadNetworkCommitLog.RecordCarvedRock(
            RockUndoKind.CarvedMineRock5, oreHash, new Vector3(1f, 40f, 18f), Quaternion.identity, Vector3.one,
            rockUid, previousHealthData: "FIRST_PRE_CARVE", searchRadius: 12f));
        Assert.True(RoadNetworkCommitLog.CommitLogDirty);

        // Deduplication: second carve of same ZDOID does NOT overwrite the original pre-carve health snapshot.
        Assert.False(RoadNetworkCommitLog.RecordCarvedRock(
            RockUndoKind.CarvedMineRock5, oreHash, new Vector3(1f, 40f, 18f), Quaternion.identity, Vector3.one,
            rockUid, previousHealthData: "SECOND_MUTATED", searchRadius: 12f));
        CarvedRockEntry keptRock = Assert.Single(commit.CarvedRocks);
        Assert.Equal("FIRST_PRE_CARVE", keptRock.PreviousHealthData);

        // Deduplication by tight position + prefab even with a different/none ZDOID.
        int pineHash = "Pinetree_01".GetStableHashCode();
        Assert.True(RoadNetworkCommitLog.RecordClearedVegetation(
            pineHash, new Vector3(0.5f, 40f, 22f), Quaternion.identity, Vector3.one,
            false, Quaternion.identity, ZDOID.None, searchRadius: 10f));
        Assert.False(RoadNetworkCommitLog.RecordClearedVegetation(
            pineHash, new Vector3(0.55f, 40f, 22.05f), Quaternion.identity, Vector3.one,
            false, Quaternion.identity, ZDOID.None, searchRadius: 10f));
        Assert.Single(commit.ClearedVegetation);

        // Lazy attachment persists on next save even when road grid itself is not dirty (loaded world scenario).
        RoadNetworkGenerator.SaveGlobalRoadData();
        Assert.False(RoadNetworkCommitLog.CommitLogDirty);
        byte[]? savedAfterLazy = RoadNetworkPersistence.SavedRecord("ProceduralRoads_CommitLog");
        RoadNetworkCommitLog.Reset();
        RoadNetworkCommitLog.Load(savedAfterLazy);
        NetworkDeltaCommit reloaded = Assert.Single(RoadNetworkCommitLog.GetCommits());
        Assert.Single(reloaded.CarvedRocks);
        Assert.Single(reloaded.ClearedVegetation);
    }

    [Fact]
    public void RestoreGuardsAndTryRevertCommitRestoreVegetationAndRocksSafely()
    {
        SeedBaseNetwork();

        // 1. Pure guard tests (ShouldRestoreVegetation & ShouldRestoreRock).
        Vector3 spot = new(100f, 40f, 100f);
        var noPlayers = Array.Empty<Vector3>();
        Assert.True(RoadNetworkCommitLog.ShouldRestoreVegetation(spot, noPlayers, survivingRoadAtPosition: false, survivingStructureAtPosition: false));
        Assert.True(RoadNetworkCommitLog.ShouldRestoreRock(spot, noPlayers, survivingRoadAtPosition: false, survivingStructureAtPosition: false));
        Assert.False(RoadNetworkCommitLog.ShouldRestoreVegetation(spot, noPlayers, survivingRoadAtPosition: true, survivingStructureAtPosition: false));
        Assert.False(RoadNetworkCommitLog.ShouldRestoreRock(spot, noPlayers, survivingRoadAtPosition: false, survivingStructureAtPosition: true));

        // Player piece at 2.0 m blocks both vegetation (2.5 m) and rock (3.5 m).
        var playerAt2m = new[] { new Vector3(102f, 40f, 100f) };
        Assert.False(RoadNetworkCommitLog.ShouldRestoreVegetation(spot, playerAt2m, false, false));
        Assert.False(RoadNetworkCommitLog.ShouldRestoreRock(spot, playerAt2m, false, false));

        // Player piece at 3.0 m allows vegetation (2.5 m) but still blocks rock (3.5 m).
        var playerAt3m = new[] { new Vector3(103f, 40f, 100f) };
        Assert.True(RoadNetworkCommitLog.ShouldRestoreVegetation(spot, playerAt3m, false, false));
        Assert.False(RoadNetworkCommitLog.ShouldRestoreRock(spot, playerAt3m, false, false));

        // Player piece at 4.0 m allows both.
        var playerAt4m = new[] { new Vector3(104f, 40f, 100f) };
        Assert.True(RoadNetworkCommitLog.ShouldRestoreVegetation(spot, playerAt4m, false, false));
        Assert.True(RoadNetworkCommitLog.ShouldRestoreRock(spot, playerAt4m, false, false));

        // 2. Register prefabs in ZNetScene for live/ghost restore.
        GameObject RegisterPrefab(string name, bool withMineRock5 = false)
        {
            GameObject go = ZNetScene.instance.AddPrefab(name);
            if (withMineRock5) go.AddComponent<MineRock5>();
            return go;
        }

        RegisterPrefab("Beech1");
        RegisterPrefab("SwampTree2_log");
        RegisterPrefab("rock4_coast");
        RegisterPrefab("rock4_coast_frac", withMineRock5: true);
        RegisterPrefab("MineRock_Tin", withMineRock5: true);

        // Register a loaded heightmap in zone (2, 0) (centred at (128, 0)) so live MineRock5 refresh is exercised.
        Vector2s loadedZone = new(2, 0);
        _scope.RegisterHeightmap(loadedZone, 64);

        // Append a manual road in zone (2, 0) from (128, -20) to (128, 20) (far from base roads at x in [-40, 40]).
        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.PlannedPath manual = MakePlan(new Vector2(128f, -20f), new Vector2(128f, 20f), height: 40f);
        RoadNetworkGenerator.AppendManualRoad(new[] { manual }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            manual.Points[0], v0, RoadRules.Plain);
        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());

        // Place a player-built piece at (128, 40, -10) to guard nearby restoration.
        ZDO playerWall = ZDOMan.instance.CreateNewZDO(new Vector3(128f, 40f, -10f), "wood_wall".GetStableHashCode());
        playerWall.Set(ZDOVars.s_creator, 424242L);

        // A. Cleared vegetation on clear ground -> MUST restore with exact non-unit scale.
        int beechHash = "Beech1".GetStableHashCode();
        Vector3 clearTreePos = new(128f, 40f, 16f);
        Vector3 clearTreeScale = new(1.3f, 1.3f, 1.3f);
        Assert.True(RoadNetworkCommitLog.RecordClearedVegetation(
            beechHash, clearTreePos, Quaternion.Euler(0f, 30f, 0f), clearTreeScale,
            wasTurnedLog: false, previousRotation: Quaternion.Euler(0f, 30f, 0f), originalZdoId: new ZDOID(1L, 500u)));

        // B. Cleared vegetation within 1.5 m of player wall -> MUST NOT restore.
        Assert.True(RoadNetworkCommitLog.RecordClearedVegetation(
            beechHash, new Vector3(128f, 40f, -11.5f), Quaternion.identity, Vector3.one,
            wasTurnedLog: false, previousRotation: Quaternion.identity, originalZdoId: new ZDOID(1L, 501u)));

        // C. Cleared vegetation sitting on surviving base road (0, 0) attached directly -> MUST NOT restore.
        Assert.True(RoadNetworkCommitLog.AttachClearedVegetation(commit.AdditionIndex, new ClearedVegetationEntry(
            beechHash, new Vector3(0f, 40f, 0f), Quaternion.identity, Vector3.one,
            wasTurnedLog: false, previousRotation: Quaternion.identity, originalZdoId: new ZDOID(1L, 502u))));

        // D. Turned log still present in ZDOMan -> MUST restore PreviousRotation.
        int logHash = "SwampTree2_log".GetStableHashCode();
        Quaternion logOrigRot = Quaternion.Euler(0f, 20f, 0f);
        Quaternion logTurnedRot = Quaternion.Euler(0f, 110f, 0f);
        ZDO turnedLogZdo = ZDOMan.instance.CreateNewZDO(new Vector3(128f, 40f, 12f), logHash);
        turnedLogZdo.SetRotation(logTurnedRot);
        Assert.True(RoadNetworkCommitLog.RecordClearedVegetation(
            logHash, turnedLogZdo.GetPosition(), logTurnedRot, Vector3.one,
            wasTurnedLog: true, previousRotation: logOrigRot, originalZdoId: turnedLogZdo.m_uid));

        // E. Turned log already chopped by players (ZDO no longer exists) -> MUST skip cleanly.
        Assert.True(RoadNetworkCommitLog.RecordClearedVegetation(
            logHash, new Vector3(128f, 40f, 8f), logTurnedRot, Vector3.one,
            wasTurnedLog: true, previousRotation: logOrigRot, originalZdoId: new ZDOID(99L, 9999u)));

        // F. RemovedWhole rock on clear ground -> MUST respawn with exact scale.
        int boulderHash = "rock4_coast".GetStableHashCode();
        Vector3 clearRockPos = new(128f, 40f, 4f);
        Vector3 clearRockScale = new(1.2f, 1.2f, 1.2f);
        Assert.True(RoadNetworkCommitLog.RecordCarvedRock(
            RockUndoKind.RemovedWhole, boulderHash, clearRockPos, Quaternion.identity, clearRockScale, new ZDOID(1L, 600u)));

        // G. RemovedWhole rock within 3.0 m of player wall -> MUST NOT restore (rock guard is 3.5 m).
        Assert.True(RoadNetworkCommitLog.RecordCarvedRock(
            RockUndoKind.RemovedWhole, boulderHash, new Vector3(128f, 40f, -7f), Quaternion.identity, Vector3.one, new ZDOID(1L, 601u)));

        // H. SwappedToFractured boulder: fractured ZDO exists -> MUST destroy fractured & respawn intact boulder.
        int fracHash = "rock4_coast_frac".GetStableHashCode();
        Vector3 swappedPos = new(128f, 40f, 0f);
        ZDO fracturedZdo = ZDOMan.instance.CreateNewZDO(swappedPos, fracHash);
        Assert.True(RoadNetworkCommitLog.RecordCarvedRock(
            RockUndoKind.SwappedToFractured, boulderHash, swappedPos, Quaternion.identity, new Vector3(1.5f, 1.5f, 1.5f), fracturedZdo.m_uid));

        // I. CarvedMineRock5 with live ZNetView + MineRock5 component -> MUST restore ZDOVars.s_health & call LoadHealth()/UpdateMesh().
        int oreHash = "MineRock_Tin".GetStableHashCode();
        Vector3 carvedLivePos = new(128f, 40f, -2f);
        var liveRockGo = new GameObject("MineRock_Tin");
        liveRockGo.transform.position = carvedLivePos;
        ZDO liveRockZdo = ZDOMan.instance.CreateNewZDO(carvedLivePos, oreHash);
        liveRockZdo.Set(ZDOVars.s_health, "CARVED_ZERO_CHUNKS");
        ZNetView.m_useInitZDO = true;
        ZNetView.m_initZDO = liveRockZdo;
        ZNetView liveRockView = liveRockGo.AddComponent<ZNetView>();
        ZNetView.m_useInitZDO = false;
        MineRock5 liveMineRock = liveRockGo.AddComponent<MineRock5>();
        liveMineRock.m_nview = liveRockView;
        liveMineRock.m_hitAreas.Add(new MineRock5.HitArea { m_health = 0f });
        Assert.True(RoadNetworkCommitLog.RecordCarvedRock(
            RockUndoKind.CarvedMineRock5, oreHash, carvedLivePos, Quaternion.identity, Vector3.one,
            liveRockZdo.m_uid, previousHealthData: "PRE_CARVE_HEALTH_DATA"));

        // J. CarvedMineRock5 (unloaded ZDO) whose pre-carve health was empty -> MUST clear ZDOVars.s_health.
        ZDO untouchedBeforeCarveZdo = ZDOMan.instance.CreateNewZDO(new Vector3(128f, 40f, -18f), oreHash);
        untouchedBeforeCarveZdo.Set(ZDOVars.s_health, "CARVED_HEALTH");
        Assert.True(RoadNetworkCommitLog.RecordCarvedRock(
            RockUndoKind.CarvedMineRock5, oreHash, untouchedBeforeCarveZdo.GetPosition(), Quaternion.identity, Vector3.one,
            untouchedBeforeCarveZdo.m_uid, previousHealthData: ""));

        // Execute commit undo.
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit.CommitId, RoadRules.Plain, out RevertResult rev, out string err), err);
        Assert.False(RoadNetworkCommitLog.HasActiveCommits);
        Assert.Equal(2, rev.RestoredVegetation); // clearTree + turnedLog (player-guarded, surviving-road, and chopped log skipped)
        Assert.Equal(4, rev.RestoredRocks);      // clearRock + swapped boulder + 2 carved MineRock5 (player-guarded rock skipped)

        // Verify turned log rotation was restored.
        Assert.True(Mathf.Abs(Quaternion.Dot(logOrigRot, turnedLogZdo.GetRotation())) > 0.9999f);

        // Verify fractured rock ZDO was destroyed and intact rock4_coast was respawned at swappedPos.
        ZDOMan.instance.ProcessDestroyed();
        Assert.Null(ZDOMan.instance.GetZDO(fracturedZdo.m_uid));

        var allZdos = new List<ZDO>();
        ZDOMan.instance.FindObjects(loadedZone, allZdos, new HashSet<ZoneSystem.SectorIndex>());

        // Clear tree restored with scale (1.3, 1.3, 1.3), and player-guarded tree NOT restored.
        var restoredTrees = allZdos.Where(z => z.GetPrefab() == beechHash).ToList();
        ZDO restoredTree = Assert.Single(restoredTrees);
        Assert.True(Vector3.Distance(clearTreePos, restoredTree.GetPosition()) < 0.01f);
        Assert.Equal(clearTreeScale, restoredTree.GetVec3(ZDOVars.s_scaleHash, Vector3.zero));

        // Both clearRock and swapped-back intact boulder exist, while player-guarded rock does NOT.
        var restoredBoulders = allZdos.Where(z => z.GetPrefab() == boulderHash).ToList();
        Assert.Equal(2, restoredBoulders.Count);
        Assert.Contains(restoredBoulders, z => Vector3.Distance(clearRockPos, z.GetPosition()) < 0.01f && z.GetVec3(ZDOVars.s_scaleHash, Vector3.zero) == clearRockScale);
        Assert.Contains(restoredBoulders, z => Vector3.Distance(swappedPos, z.GetPosition()) < 0.01f && z.GetVec3(ZDOVars.s_scaleHash, Vector3.zero) == new Vector3(1.5f, 1.5f, 1.5f));

        // Live CarvedMineRock5 restored pre-carve health AND refreshed visuals via LoadHealth() + UpdateMesh().
        Assert.Equal("PRE_CARVE_HEALTH_DATA", liveRockZdo.GetString(ZDOVars.s_health));
        Assert.Equal(1, liveMineRock.LoadHealthCalls);
        Assert.Equal(1, liveMineRock.UpdateMeshCalls);

        // Unloaded CarvedMineRock5 restored from empty pre-carve health removed ZDOVars.s_health cleanly.
        Assert.Equal("", untouchedBeforeCarveZdo.GetString(ZDOVars.s_health));
    }

    // ---- Persisted Unloaded-Zone Terrain Revert & Frame-Paced Undo Rollout ----

    [Fact]
    public void UnloadedZoneTerrainRevertPersistsAcrossReloadAndAppliesOnCompilerReady()
    {
        SeedBaseNetwork();
        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        // Zone (2, 0) centred at (128, 0) is NOT loaded when the manual road is appended and reverted.
        Vector2s unloadedZone = new(2, 0);
        RoadSpatialGrid.PlannedPath road = MakePlan(new Vector2(128f, -10f), new Vector2(128f, 10f), height: 41.5f);
        RoadNetworkGenerator.AppendManualRoad(new[] { road }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            road.Points[0], v0, RoadRules.Plain);

        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit.CommitId, RoadRules.Plain, out RevertResult rev, out string err), err);
        Assert.Equal(0, rev.ZonesUpdated);
        Assert.True(RoadTerrainModifier.HasPendingTerrainRevert(unloadedZone));
        Assert.False(RoadTerrainModifier.CarriesCurrentRoads(unloadedZone, rev.PostVersion));

        // Save, completely reset in-memory state (simulating server restart), and reload!
        RoadNetworkGenerator.SaveGlobalRoadData();
        RoadTerrainModifier.ResetForWorld();
        RoadNetworkCommitLog.Reset();
        Assert.False(RoadTerrainModifier.HasPendingTerrainRevert(unloadedZone));

        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        Assert.True(RoadTerrainModifier.HasPendingTerrainRevert(unloadedZone));
        Assert.False(RoadTerrainModifier.CarriesCurrentRoads(unloadedZone, rev.PostVersion));

        // Later, the zone loads and its compiler comes alive with road deltas + a player edit elsewhere.
        Heightmap hm = _scope.RegisterHeightmap(unloadedZone, 64);
        TerrainComp tc = hm.m_terrainComp!;
        int roadIdx = (0 + 32) * 65 + (0 + 32); // at (128, 0) directly on reverted road
        // Half-cell grass-clear padding check: point at x = 128 + ZoneReach(4) + 0.5 -> inside +1.0 m padding.
        int padOffset = Mathf.FloorToInt(RoadSpatialGrid.ZoneReach(4f) + 0.5f);
        int padIdx = (0 + 32) * 65 + (padOffset + 32);
        int playerIdx = (24 + 32) * 65 + (24 + 32);
        tc.m_modifiedHeight[roadIdx] = true; tc.m_levelDelta[roadIdx] = 1.5f;
        tc.m_modifiedPaint[padIdx] = true; tc.m_paintMask[padIdx] = new Color(1f, 0f, 0f, 1f);
        tc.m_modifiedHeight[playerIdx] = true; tc.m_levelDelta[playerIdx] = 2.25f;

        RoadTerrainModifier.OnTerrainCompilerReady(tc);
        Assert.False(RoadTerrainModifier.HasPendingTerrainRevert(unloadedZone));
        Assert.False(tc.m_modifiedHeight[roadIdx]);
        Assert.Equal(0f, tc.m_levelDelta[roadIdx]);
        Assert.False(tc.m_modifiedPaint[padIdx]);
        Assert.True(tc.m_modifiedHeight[playerIdx]);
        Assert.Equal(2.25f, tc.m_levelDelta[playerIdx]);
        Assert.True(RoadNetworkCommitLog.CommitLogDirty);
    }

    [Fact]
    public void PacedUndoRolloutRespectsPerFrameBudgetsForZdosTerrainAndRestores()
    {
        SeedBaseNetwork();
        ZNetScene.instance.AddPrefab("Beech1");
        ZNetScene.instance.AddPrefab("wood_floor");

        // Load two zones touched by the manual road: (2, 0) at x=128 and (3, 0) at x=192.
        Vector2s z2 = new(2, 0), z3 = new(3, 0);
        Heightmap hm2 = _scope.RegisterHeightmap(z2, 64);
        Heightmap hm3 = _scope.RegisterHeightmap(z3, 64);
        int centerIdx = 32 * 65 + 32;
        hm2.m_terrainComp!.m_modifiedHeight[centerIdx] = true; hm2.m_terrainComp.m_levelDelta[centerIdx] = 1f;
        hm3.m_terrainComp!.m_modifiedHeight[centerIdx] = true; hm3.m_terrainComp.m_levelDelta[centerIdx] = 1f;

        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.PlannedPath manual = MakePlan(new Vector2(110f, 0f), new Vector2(210f, 0f), height: 40f);
        RoadNetworkGenerator.AppendManualRoad(new[] { manual }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            manual.Points[0], v0, RoadRules.Plain);
        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());

        // Attach 20 structure pieces + ZDOs and 15 cleared trees to exceed single-frame caps (16 ZDOs, 1 terrain zone, 12 restores).
        int floorHash = "wood_floor".GetStableHashCode();
        int beechHash = "Beech1".GetStableHashCode();
        for (int i = 0; i < 20; i++)
        {
            var pos = new Vector3(115f + i * 2f, 40f, 0f);
            ZDO zdo = ZDOMan.instance.CreateNewZDO(pos, floorHash);
            zdo.Set(StructurePlans.MarkerHash, 1);
            commit.BuiltPieces.Add(new StructurePieceRef("wood_floor", pos));
        }
        for (int i = 0; i < 15; i++)
        {
            Assert.True(RoadNetworkCommitLog.RecordClearedVegetation(
                beechHash, new Vector3(120f + i * 4f, 40f, 2f), Quaternion.identity, Vector3.one,
                false, Quaternion.identity, new ZDOID(7L, (uint)(100 + i))));
        }

        RoadNetworkCommitLog.PacedUndoEnabled = true;
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit.CommitId, RoadRules.Plain, out RevertResult rev, out string err), err);
        Assert.Equal(20, rev.DestroyedZdos);
        Assert.Equal(0, rev.ZonesUpdated);
        Assert.Equal(20, StructurePlacement.PendingUndoZdoCount);
        Assert.True(RoadNetworkCommitLog.HasPendingUndoRollout);

        // Tick 1: at most 16 ZDOs destroyed (leaving 4), at most 1 loaded terrain zone reverted (leaving 1).
        RoadNetworkCommitLog.TickUndoRollout();
        Assert.Equal(4, StructurePlacement.PendingUndoZdoCount);
        Assert.Single(RoadTerrainModifier.PendingTerrainRevertZones());

        // Subsequent ticks drain the remaining 4 ZDOs, 1 terrain zone, and 15 veg restores within per-frame caps.
        int ticks = 1;
        while ((RoadNetworkCommitLog.HasPendingUndoRollout || RoadTerrainModifier.PendingTerrainRevertZones().Count > 0) && ticks < 10)
        {
            RoadNetworkCommitLog.TickUndoRollout();
            ticks++;
        }
        Assert.True(ticks >= 2 && ticks < 10, $"Expected multi-frame paced drain, got {ticks} tick(s)");
        Assert.Equal(0, StructurePlacement.PendingUndoZdoCount);
        Assert.Empty(RoadTerrainModifier.PendingTerrainRevertZones());
        Assert.False(RoadNetworkCommitLog.HasPendingUndoRollout);
        Assert.False(hm2.m_terrainComp.m_modifiedHeight[centerIdx]);
        Assert.False(hm3.m_terrainComp.m_modifiedHeight[centerIdx]);
    }

    // ---- ManualUndo Unified Metadata PutBack & Incremental StructurePlans ----

    [Fact]
    public void ManualUndoPutsBackBridgeStairsLandedLocationWalkOnAndRemovesPlansIncrementally()
    {
        SeedBaseNetwork();
        // Warm StructurePlans before the manual road so we can prove revert updates it incrementally without full rebuild.
        _ = StructurePlans.TotalPlannedPieces;
        int buildsBefore = StructurePlans.Builds;

        // Seed a placed Location with an entrance + fallback so AppendManualRoad lands it and records a WalkOn corridor.
        const string towerPrefab = "Mistlands_GuardTower1_ruined_new";
        Vector2 locCentre = new(120f, 40f);
        var flat = new List<LevelOp> { PlacedLocationShape.DoorFlat };
        var locRecord = new PlacedLocationRecord
        {
            Prefab = towerPrefab, Centre = locCentre, Yaw = 0f, Root = 40f, RockRadius = 0f,
            Ops = flat, X0 = 60, Z0 = -20, W = 121, H = 121,
        };
        Func<float, float, float> flatGround = (_, _) => 40f;
        PlacedLocationShape fallback = PlacedLocationShape.Of(locCentre, 0f, PlacedLocationShape.DoorFlat, 0f, null, flatGround, false, 40f, towerPrefab);
        PlacedLocationShape entrance = PlacedLocationShape.Of(locCentre, 0f, PlacedLocationShape.DoorFlat, 0f, null, flatGround, false, 40f, towerPrefab, entrance: 0);
        var placed = new PlacedLocation
        {
            Record = locRecord, Ground = flatGround, Shape = entrance, Fallback = fallback,
            Entrances = new[] { entrance },
        };
        PlacedLocations.Ready(placed);
        Assert.False(PlacedLocations.Landed(locCentre));

        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.PlannedPath road = MakePlan(new Vector2(100f, 40f), new Vector2(120f, 40f), height: 40f);
        var crossing = new RoadCrossing
        {
            FromBank = new Vector2(104f, 40f),
            ToBank = new Vector2(110f, 40f),
        };
        var stairPlan = new StairPlan();
        stairPlan.Pieces.Add(new StairPiece
        {
            Kind = StairPieceKind.Stair,
            Prefab = StairKit.Stone.Stair,
            Position = new Vector3(114f, 40f, 40f),
            YawDegrees = 90f,
        });
        var stairRun = new StairRun
        {
            From = new Vector2(113f, 40f),
            To = new Vector2(115f, 40f),
            Width = 2f,
            Kit = StairKit.Stone,
        };
        stairRun.Pieces.Add(new StructurePiece
        {
            Kind = StructurePieceKind.StairStep,
            Prefab = StairKit.Stone.Stair,
            Position = new Vector3(114f, 40f, 40f),
            Staircase = stairRun,
        });
        var append = new RoadNetworkGenerator.ManualAppend();
        append.WithFills.Add(road);
        append.Runs.Add((stairRun, stairPlan, StairKit.Stone));
        append.Arrivals.Add((placed, new EntranceArrivals.Arrival(fallback, ""), new Vector2(120f, 40f)));

        RoadNetworkGenerator.AppendManualRoad(new[] { road }, new List<RoadCrossing> { crossing },
            Array.Empty<RoadStairSpan>(), road.Points[0], v0, RoadRules.Plain, append);

        Assert.True(PlacedLocations.Landed(locCentre));
        Assert.NotEmpty(WalkOn.All);
        Assert.Single(StairStructures.Runs);
        Assert.Single(RoadNetworkGenerator.CopyRoadCrossings());
        Assert.True(RoadStairRuns.LaidCountForTests >= 1);

        // Warm StructurePlans so the manual structures are present in the cache.
        _ = StructurePlans.TotalPlannedPieces;
        int buildsAfterAppend = StructurePlans.Builds;

        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());
        Assert.Contains(locCentre, commit.AddedLandedLocations);
        Assert.NotEmpty(commit.AddedWalkOns);

        // Revert through TryRevertCommit -> ManualUndo.PutBack puts every record back and updates StructurePlans incrementally!
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit.CommitId, RoadRules.Plain, out _, out string err), err);
        Assert.False(PlacedLocations.Landed(locCentre));
        Assert.Empty(WalkOn.All);
        Assert.Empty(StairStructures.Runs);
        Assert.Equal(0, RoadStairRuns.LaidCountForTests);
        Assert.Empty(BuiltStairs.Sites);
        Assert.Empty(BuiltBridges.Sites);
        Assert.Empty(RoadNetworkGenerator.CopyRoadCrossings());

        // Incremental StructurePlans update must NOT have triggered a full-world InvalidatePlans rebuild!
        _ = StructurePlans.TotalPlannedPieces;
        Assert.Equal(buildsAfterAppend, StructurePlans.Builds);
        Assert.True(buildsAfterAppend >= buildsBefore);
    }

    // ---- RoadNetworkSync: AddRecord Delta Size, Resync Cooldown & Client Revert Terrain ----

    [Fact]
    public void DeltaSyncWithLargeSiblingAddRecordStillSendsCompactDelta()
    {
        SeedBaseNetwork();
        byte[] siblingPayload = new byte[4096];
        for (int i = 0; i < siblingPayload.Length; i++) siblingPayload[i] = (byte)(i & 0xFF);
        byte[]? receivedSibling = null;
        RoadNetworkSync.AddRecord("TestSiblingRecord", () => siblingPayload, bytes => receivedSibling = bytes);

        JoinPeer(20);
        RoadNetworkSync.Publish();
        Assert.Single(SyncRpc.Sent);
        byte[] fullV0 = SyncRpc.Sent[0].Package.GetArray();

        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.CommitAppend(new[] { MakePlan(new Vector2(10f, 2f), new Vector2(10f, 10f)) }, v0);
        int v1 = RoadSpatialGrid.RoadNetworkVersion;
        RoadNetworkSync.Publish();

        Assert.Equal(2, SyncRpc.Sent.Count);
        Assert.Equal(1, RoadNetworkSync.DeltasSent);
        byte[] deltaPkg = SyncRpc.Sent[1].Package.GetArray();
        Assert.True(deltaPkg.Length < fullV0.Length);

        ZNet.instance.Server = false;
        RoadNetworkGenerator.ResetData();
        RoadNetworkPersistence.Reset();
        Assert.True(RoadNetworkSync.Receive(new ZPackage(fullV0)));
        Assert.True(RoadNetworkSync.Receive(new ZPackage(deltaPkg)));
        Assert.Equal(v1, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(siblingPayload, receivedSibling);
    }

    [Fact]
    public async System.Threading.Tasks.Task ResyncRequestInsideCooldownClearsSentAndDeliversDeferredFullSnapshot()
    {
        SeedBaseNetwork();
        double fakeTime = 10.0;
        RoadNetworkSync.ClockSeconds = () => fakeTime;

        JoinPeer(30);
        RoadNetworkSync.Publish();
        Assert.Single(SyncRpc.Sent);

        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.CommitAppend(new[] { MakePlan(new Vector2(12f, 2f), new Vector2(12f, 12f)) }, v0);
        int v1 = RoadSpatialGrid.RoadNetworkVersion;
        RoadNetworkSync.Publish();
        Assert.Equal(2, SyncRpc.Sent.Count);

        // First resync request at t=10.0 succeeds immediately.
        Assert.True(RoadNetworkSync.HandleServerRequest(30, new ZPackage(RoadNetworkSync.ResyncRequestPackage(v0))));
        Assert.Equal(3, SyncRpc.Sent.Count);

        // Second change + failed delta at t=10.5 (inside 2 s cooldown): request is rate-limited, NOT permanently dropped!
        fakeTime = 10.5;
        RoadSpatialGrid.CommitAppend(new[] { MakePlan(new Vector2(18f, 2f), new Vector2(18f, 12f)) }, v1);
        RoadNetworkSync.Publish();
        int sentAfterDelta = SyncRpc.Sent.Count;
        Assert.False(RoadNetworkSync.HandleServerRequest(30, new ZPackage(RoadNetworkSync.ResyncRequestPackage(v1))));
        Assert.Equal(sentAfterDelta, SyncRpc.Sent.Count);

        // Still inside cooldown at t=11.5 -> Tick does not resend yet.
        fakeTime = 11.5;
        RoadNetworkSync.Tick();
        Assert.Equal(sentAfterDelta, SyncRpc.Sent.Count);

        // Past cooldown at t=12.1 -> Tick promotes deferred resync and delivers full snapshot!
        fakeTime = 12.1;
        RoadNetworkSync.Tick();
        if (RoadNetworkSync.PendingBackgroundSnapshotForTests is { } pending)
            await pending;
        RoadNetworkSync.Tick();
        Assert.Equal(sentAfterDelta + 1, SyncRpc.Sent.Count);
        Assert.Equal(30L, SyncRpc.Sent[sentAfterDelta].Peer);
    }

    // ---- Performance & Memory Guards (Active Manual Zones, Staged Payload Pruning) ----

    [Fact]
    public void ActiveManualZoneGuardSkipsUnrelatedZonesAndAttachesWithinHalo()
    {
        SeedBaseNetwork();
        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        // Manual road in zone (3, 0) around (192, 0).
        RoadSpatialGrid.PlannedPath manual = MakePlan(new Vector2(190f, 0f), new Vector2(204f, 0f), height: 40f);
        RoadNetworkGenerator.AppendManualRoad(new[] { manual }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            manual.Points[0], v0, RoadRules.Plain);

        Assert.True(RoadNetworkCommitLog.HasActiveCommits);
        // Far away zone (10, 10) around (640, 640) is rejected immediately by lock-free active-zone check.
        Assert.False(RoadNetworkCommitLog.TryFindCommitAdditionAt(new Vector2(640f, 640f), 12f, out _));
        Assert.False(RoadNetworkCommitLog.RecordClearedVegetation(
            "Beech1".GetStableHashCode(), new Vector3(640f, 40f, 640f), Quaternion.identity, Vector3.one,
            false, Quaternion.identity, new ZDOID(1L, 1u), searchRadius: 12f));
        // Inside manual road zone attaches cleanly.
        Assert.True(RoadNetworkCommitLog.TryFindCommitAdditionAt(new Vector2(196f, 2f), 12f, out int addition));
        Assert.True(addition > 0);
    }

    [Fact]
    public void StagedIslandPayloadsPruneOncePeersAdvanceAndFallbackToFullSnapshot()
    {
        SeedBaseNetwork();
        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        var pts = new List<CellPointEntry> { new(new Vector2i(0, 0), new RoadSpatialGrid.RoadPoint(new Vector2(5f, 5f), 4f, 40f)) };
        NetworkDeltaCommit staged = RoadNetworkCommitLog.Record(new NetworkDeltaCommit
        {
            ParentVersion = v0,
            PostVersion = v0 + 1,
            AdditionIndex = 1,
            Kind = CommitKind.StagedIsland,
            Label = "Staged island 2",
            AddedCellPoints = pts,
        });
        Assert.Single(staged.AddedCellPoints);
        Assert.True(RoadNetworkCommitLog.TryGetDeltaChain(v0, v0 + 1, out _));

        // Once no live peer trails the staged commit, pruning clears its point copy and TryGetDeltaChain returns false (full snapshot fallback).
        RoadNetworkCommitLog.PruneStagedIslandPayloads(Array.Empty<int>());
        Assert.Empty(staged.AddedCellPoints);
        Assert.False(RoadNetworkCommitLog.TryGetDeltaChain(v0, v0 + 1, out _));
    }

    // ---- Topology Delta Fixes (Skip Revert Geometry Delta + Re-send Overlay) ----

    [Fact]
    public void TopologyServiceSkipsGeometryDeltaForRevertAndReattachesOverlayAfterGeometryDelta()
    {
        SeedBaseNetwork();
        RoadTopologyService.ResetForTests();
        RoadTopologyService.Tick();

        var ptsBase = new List<RoadTopology.SourcePoint>();
        for (int i = 0; i < 600; i++)
        {
            float x = -300f + i * 1.13f;
            float z = Mathf.Sin(i * 0.37f) * 80f;
            float h = 40f + Mathf.Cos(i * 0.23f) * 6f;
            ptsBase.Add(new RoadTopology.SourcePoint(new Vector2(x, z), h, 4f, walked: true));
        }
        var ptsFar = MakeRoadPoints(new Vector2(420f, 0f), new Vector2(460f, 0f));
        var toggle = new[] { new RoadTopology.ToggleableLink("link_1", new RoadTopology.SourceLink(new Vector2(377f, 0f), new Vector2(419f, 0f)), active: true) };

        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadTopology topo0 = RoadTopology.Build(v0, RoadRide.Reach, ptsBase.Concat(ptsFar), Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>(), toggle);

        long peer = 77L;
        JoinPeer(peer);
        RoadTopologyService.SubscribePeerForTests(peer, topo0.Hash);

        // Append a small manual branch -> geometry delta (< 50% of snapshot) + overlay MUST be sent so client keeps overlay!
        RoadSpatialGrid.PlannedPath branch = MakePlan(new Vector2(0f, 2f), new Vector2(0f, 5f), height: 40f);
        RoadNetworkGenerator.AppendManualRoad(new[] { branch }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            branch.Points[0], v0, RoadRules.Plain);
        int v1 = RoadSpatialGrid.RoadNetworkVersion;
        var branchPts = MakeRoadPoints(new Vector2(0f, 2f), new Vector2(0f, 5f));
        RoadTopology topo1 = RoadTopology.Build(v1, RoadRide.Reach, ptsBase.Concat(ptsFar).Concat(branchPts),
            Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>(), toggle);

        var sentKinds = new List<byte>();
        RoadTopologyService.OnDataSentForTests = (_, kind, _) => sentKinds.Add(kind);
        RoadTopologyService.DispatchForTests(topo0, topo1);
        // Must have sent KindGeometryDelta (3) followed by KindOverlay (4).
        Assert.Contains((byte)3, sentKinds);
        Assert.Contains((byte)4, sentKinds);

        // Now revert -> DispatchUpdateToSubscribers MUST skip KindGeometryDelta (3) and enqueue full snapshot instead.
        NetworkDeltaCommit c1 = Assert.Single(RoadNetworkCommitLog.GetCommits());
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(c1.CommitId, RoadRules.Plain, out _, out string err), err);
        int v2 = RoadSpatialGrid.RoadNetworkVersion;
        RoadTopology topo2 = RoadTopology.Build(v2, RoadRide.Reach, ptsBase.Concat(ptsFar),
            Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>(), toggle);

        var revertKinds = new List<byte>();
        RoadTopologyService.OnDataSentForTests = (_, kind, _) => revertKinds.Add(kind);
        RoadTopologyService.DispatchForTests(topo1, topo2);
        Assert.DoesNotContain((byte)3, revertKinds);
    }

    // ---- ClearArea Cache Invalidation on Append, Client Delta & Snapshot Receive ----

    [Fact]
    public void ClearAreaCacheInvalidatesOnAppendClientDeltaAndSnapshotReceive()
    {
        SeedBaseNetwork();
        JoinPeer(40);
        RoadNetworkSync.Publish();
        byte[] fullV0 = SyncRpc.Sent[0].Package.GetArray();

        Vector2s targetZone = new(2, 0); // (128, 0), initially empty.
        Assert.Empty(RoadClearAreaManager.GetOrCreateClearAreas(targetZone));

        // 1. Direct CommitAppend invalidates ClearArea cache.
        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.CommitAppend(new[] { MakePlan(new Vector2(124f, 0f), new Vector2(132f, 0f), height: 40f) }, v0);
        Assert.NotEmpty(RoadClearAreaManager.GetOrCreateClearAreas(targetZone));

        RoadNetworkSync.Publish();
        byte[] deltaPkg = SyncRpc.Sent[1].Package.GetArray();

        // 2. Client receives fullV0 (empty at targetZone), caches empty, then applies delta -> cache invalidated!
        ZNet.instance.Server = false;
        RoadNetworkGenerator.ResetData();
        RoadNetworkPersistence.Reset();
        RoadClearAreaManager.ClearCache();
        Assert.True(RoadNetworkSync.Receive(new ZPackage(fullV0)));
        Assert.Empty(RoadClearAreaManager.GetOrCreateClearAreas(targetZone));

        Assert.True(RoadNetworkSync.Receive(new ZPackage(deltaPkg)));
        Assert.NotEmpty(RoadClearAreaManager.GetOrCreateClearAreas(targetZone));

        // 3. Client receives fullV0 snapshot again -> cache invalidated back to empty!
        Assert.True(RoadNetworkSync.Receive(new ZPackage(fullV0)));
        Assert.Empty(RoadClearAreaManager.GetOrCreateClearAreas(targetZone));
    }

    // ---- Correctness Cleanups: Self-Raise, Rock Upgrade/Player-Mined Guard, RaisedPoint Width/Walked ----

    [Fact]
    public void SelfRaisedNewPointCapturedAtFinalHeightAndRemovedWithoutMatchingOtherAdditions()
    {
        SeedBaseNetwork();
        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        int recordsV0 = RoadSpatialGrid.StoredPointRecords;

        RoadSpatialGrid.PlannedPath branch = MakePlan(new Vector2(128f, 0f), new Vector2(128f, 10f), height: 40f);
        var selfRaiseTarget = new RoadSpatialGrid.RoadPoint(new Vector2(128f, 5f), 4f, 40f);
        var append = new RoadNetworkGenerator.ManualAppend();
        append.WithFills.Add(branch);
        append.Ground.Raised.Add((selfRaiseTarget, 41.25f));

        RoadNetworkGenerator.AppendManualRoad(new[] { branch }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            branch.Points[0], v0, RoadRules.Plain, append);
        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());

        // Self-raised point has final height 41.25 in AddedCellPoints and is NOT left as a stale self-raise in RaisedPoints.
        Assert.Contains(commit.AddedCellPoints, e => e.Point.p == new Vector2(128f, 5f) && e.Point.h == 41.25f);
        Assert.DoesNotContain(commit.RaisedPoints, r => r.OldAddition == commit.AdditionIndex);

        Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit.CommitId, RoadRules.Plain, out _, out string err), err);
        Assert.Equal(recordsV0, RoadSpatialGrid.StoredPointRecords);
        Assert.Empty(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(128f, 0f, 5f), 2f));
    }

    [Fact]
    public void RockUndoUpgradesSwappedRockToRemovedWholeAndSkipsPlayerMinedHealth()
    {
        SeedBaseNetwork();
        ZNetScene.instance.AddPrefab("rock4_coast");
        ZNetScene.instance.AddPrefab("rock4_coast_frac").AddComponent<MineRock5>();
        ZNetScene.instance.AddPrefab("MineRock_Tin").AddComponent<MineRock5>();

        Vector2s zone = new(2, 0);
        _scope.RegisterHeightmap(zone, 64);
        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.PlannedPath manual = MakePlan(new Vector2(128f, -15f), new Vector2(128f, 15f), height: 40f);
        RoadNetworkGenerator.AppendManualRoad(new[] { manual }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            manual.Points[0], v0, RoadRules.Plain);
        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());

        int boulderHash = "rock4_coast".GetStableHashCode();
        int fracHash = "rock4_coast_frac".GetStableHashCode();
        int tinHash = "MineRock_Tin".GetStableHashCode();

        // 1. Rock first SwappedToFractured, then later removed whole -> upgraded to RemovedWhole preserving original boulder prefab!
        Vector3 upgradedPos = new(128f, 40f, 8f);
        ZDO swappedThenRemoved = ZDOMan.instance.CreateNewZDO(upgradedPos, fracHash);
        Assert.True(RoadNetworkCommitLog.RecordCarvedRock(
            RockUndoKind.SwappedToFractured, boulderHash, upgradedPos, Quaternion.identity, new Vector3(1.2f, 1.2f, 1.2f), swappedThenRemoved.m_uid));
        Assert.True(RoadNetworkCommitLog.RecordCarvedRock(
            RockUndoKind.RemovedWhole, fracHash, upgradedPos, Quaternion.identity, Vector3.one, swappedThenRemoved.m_uid));
        StructurePlacement.Destroy(swappedThenRemoved);
        ZDOMan.instance.ProcessDestroyed();

        // 2. CarvedMineRock5 later mined by a player (ZDOVars.s_health changed since carve) -> MUST be skipped on undo!
        Vector3 minedPos = new(128f, 40f, -8f);
        ZDO minedZdo = ZDOMan.instance.CreateNewZDO(minedPos, tinHash);
        minedZdo.Set(ZDOVars.s_health, "AFTER_MOD_CARVE");
        Assert.True(RoadNetworkCommitLog.RecordCarvedRock(
            RockUndoKind.CarvedMineRock5, tinHash, minedPos, Quaternion.identity, Vector3.one, minedZdo.m_uid, previousHealthData: "BEFORE_MOD_CARVE"));
        // Player mines more ore out of the rock.
        minedZdo.Set(ZDOVars.s_health, "PLAYER_MINED_LOWER");

        Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit.CommitId, RoadRules.Plain, out RevertResult rev, out string err), err);
        Assert.Equal(1, rev.RestoredRocks); // Upgraded boulder restored; player-mined tin rock skipped!
        Assert.Equal("PLAYER_MINED_LOWER", minedZdo.GetString(ZDOVars.s_health));

        var zdos = new List<ZDO>();
        ZDOMan.instance.FindObjects(zone, zdos, new HashSet<ZoneSystem.SectorIndex>());
        Assert.Contains(zdos, z => z.GetPrefab() == boulderHash && Vector3.Distance(z.GetPosition(), upgradedPos) < 0.01f);
    }

    [Fact]
    public void RaisedPointEntryPreservesActualWidthAndWalkedInTopologyDelta()
    {
        var commit = new NetworkDeltaCommit
        {
            CommitId = 1,
            ParentVersion = 10,
            PostVersion = 11,
            RaisedPoints = new List<RaisedPointEntry>
            {
                new(new Vector2i(0, 0), new Vector2(10f, 20f), 40f, 0, 41f, 1, width: 6.5f, walked: false),
            },
        };
        RoadTopology topo = RoadTopology.Build(11, RoadRide.Reach, Array.Empty<RoadTopology.SourcePoint>(),
            Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>());
        RoadTopology.GeometryDelta delta = RoadNetworkCommitLog.BuildTopologyDelta(123L, topo, commit,
            Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLink>());

        RoadTopology.RaisedPointDelta raised = Assert.Single(delta.RaisedPoints);
        Assert.Equal(6.5f, raised.Width);
        Assert.False(raised.Walked);
    }
}
