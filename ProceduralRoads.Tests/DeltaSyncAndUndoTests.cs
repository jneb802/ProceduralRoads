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
/// Covers topology geometry deltas, the road commit log with explicit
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
    private readonly Dictionary<long, PeerFormat> _modded = new();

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
        RoadNetworkSync.Register(peer => _modded.TryGetValue(peer.m_uid, out PeerFormat said) ? said : default);
    }

    public void Dispose()
    {
        RoadNetworkCommitLog.PacedUndoEnabled = false;
        RoadLocationProtection.Source = null;
        RoadLocationProtection.Reset();
        RoadTopologyService.ResetForTests();
        RoadNetworkSync.Register(_ => default);
        RoadNetworkSync.ForgetRecords();
        RoadNetworkSync.Reset();
        RoadNetworkCommitLog.Reset();
        RoadTerrainModifier.ResetForWorld();
        RoadNetworkGenerator.Reset();
        NetworkCutoff.Forget();
        _scope.Dispose();
    }

    private static Jotunn.Entities.CustomRPC SyncRpc => Jotunn.Managers.NetworkManager.Instance.Rpcs[RoadNetworkSync.RpcName];

    private void JoinPeer(long uid, PeerFormat? says = null)
    {
        ZNet.instance.Peers[uid] = new ZNetPeer();
        _modded[uid] = says ?? PeerFormat.Ours;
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
        float len = Vector2.Distance(from, to);
        int steps = Math.Max(1, Mathf.CeilToInt(len));
        for (int i = 0; i <= steps; i++)
        {
            pts.Add(Vector2.Lerp(from, to, i / (float)steps));
            hs.Add(height);
        }
        return new RoadSpatialGrid.PlannedPath(pts, hs, width, len, false);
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

    // ---- Topology Geometry Delta ----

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
        SyncPump.Publish();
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
        SyncPump.Publish();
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
        SyncPump.Publish();
        byte[] fullV0 = SyncRpc.Sent[0].Package.GetArray();

        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.CommitAppend(new[] { MakePlan(new Vector2(10f, 2f), new Vector2(10f, 12f)) }, v0);
        int v1 = RoadSpatialGrid.RoadNetworkVersion;
        NetworkDeltaCommit c1 = Assert.Single(RoadNetworkCommitLog.GetCommits());
        SyncPump.Publish();
        byte[] deltaV0ToV1 = SyncRpc.Sent[1].Package.GetArray();
        byte[] serverV1Grid = RoadSpatialGrid.SerializeAllRoadPoints()!;

        // Client receives V0, then receives a corrupted/wrong-parent delta -> must request full snapshot & stay intact!
        ZNet.instance.Server = false;
        RoadNetworkGenerator.ResetData();
        RoadNetworkPersistence.Reset();
        Assert.True(RoadNetworkSync.Receive(new ZPackage(fullV0)));
        Assert.Equal(v0, RoadSpatialGrid.RoadNetworkVersion);

        // Build an out-of-order delta expecting parentVersion = v0 + 999.
        byte[] wrongParentDelta = RoadNetworkSync.DeltaPackage(v0 + 999, v1, new[] { c1 }, null, PeerFormat.Ours);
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
        SyncPump.Deliver();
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

    private const string HistoryKey = "ProceduralRoads_CommitLog", HistoryAsideKey = "ProceduralRoads_CommitLogAside";

    /// <summary>A manual road along z from (x, 60) to (x, 80), built.</summary>
    private static void BuildRoadAt(float x)
    {
        RoadSpatialGrid.PlannedPath road = MakePlan(new Vector2(x, 60f), new Vector2(x, 80f));
        RoadNetworkGenerator.AppendManualRoad(new[] { road }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            road.Points[0], RoadSpatialGrid.RoadNetworkVersion, RoadRules.Plain);
    }

    private static void SaveAndLoad(Action? between = null)
    {
        RoadNetworkGenerator.SaveGlobalRoadData();
        between?.Invoke();
        RoadTerrainModifier.ResetForWorld();
        RoadSpatialGrid.Clear();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
    }

    /// <summary>A world with a road history this build cannot read takes roads, which can be undone. Once the old history can be
    /// read again its roads can be undone too, after the later ones, and the ground it still owed is owed again.</summary>
    [Fact]
    public void ARoadHistoryKeptAsideIsTakenBackBeforeTheOneBegunSince()
    {
        SeedBaseNetwork();
        BuildRoadAt(128f);
        BuildRoadAt(0f);
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(1, RoadRules.Plain, out _, out string refused), refused);
        var owed = new Vector2s(2, 1);
        Assert.True(RoadTerrainModifier.HasPendingTerrainRevert(owed));

        byte[] first = Array.Empty<byte>(), newer = Array.Empty<byte>();
        SaveAndLoad(() =>
        {
            first = RoadNetworkPersistence.SavedRecord(HistoryKey)!;
            newer = (byte[])first.Clone();
            newer[0]++;
            RoadNetworkPersistence.SetSavedRecord(HistoryKey, newer);
        });
        Assert.Equal(0, RoadNetworkCommitLog.Count);
        Assert.False(RoadTerrainModifier.HasPendingTerrainRevert(owed));
        ManualRoads.RefuseOnReleasedNetwork(); // refuses nothing
        BuildRoadAt(4f); // beside the road at 0
        BuildRoadAt(-128f);
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(2, RoadRules.Plain, out _, out refused), refused);

        SaveAndLoad(() =>
        {
            Assert.Equal(newer, RoadNetworkPersistence.SavedRecord(HistoryAsideKey));
            RoadNetworkPersistence.SetSavedRecord(HistoryAsideKey, first);
        });
        List<NetworkDeltaCommit> all = RoadNetworkCommitLog.GetCommits().ToList();
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, all.Select(c => c.CommitId));
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, all.Select(c => c.AdditionIndex));
        Assert.Equal((5, true), (all[5].RevertedCommitId, all[4].IsReverted));
        Assert.StartsWith("Revert #5: ", all[5].Label);
        Assert.True(RoadTerrainModifier.HasPendingTerrainRevert(owed));
        Assert.True(RoadTerrainModifier.HasPendingTerrainRevert(new Vector2s(-2, 1)));
        SaveAndLoad(() => Assert.Empty(RoadNetworkPersistence.SavedRecord(HistoryAsideKey)!));
        Assert.Equal(6, RoadNetworkCommitLog.Count);

        Assert.False(RoadNetworkCommitLog.TryRevertCommit(2, RoadRules.Plain, out _, out _));
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(4, RoadRules.Plain, out _, out refused), refused);
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(2, RoadRules.Plain, out _, out refused), refused);
        Assert.Empty(RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(0f, 0f, 70f), 6f));
    }

    /// <summary>A history kept aside whose roads are not this network's, as after its roads were built again, is dropped.</summary>
    [Fact]
    public void ARoadHistoryKeptAsideOfAnotherNetworkIsDropped()
    {
        SeedBaseNetwork();
        BuildRoadAt(0f);
        RoadNetworkGenerator.SaveGlobalRoadData();
        // Another version of the network before its first road: another network's.
        byte[] old = (byte[])RoadNetworkPersistence.SavedRecord(HistoryKey)!.Clone();
        BitConverter.GetBytes(12345).CopyTo(old, 16); // after the format, next id, count and id
        RoadNetworkPersistence.SetSavedRecord(HistoryAsideKey, old);
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        Assert.Equal(1, RoadNetworkCommitLog.Count);
        RoadNetworkGenerator.SaveGlobalRoadData();
        Assert.Empty(RoadNetworkPersistence.SavedRecord(HistoryAsideKey)!);
    }

    [Fact]
    public void TryRevertCommitRestoresRaisedPointsEmitsMonotonicVersionAndSyncsRevertDelta()
    {
        SeedBaseNetwork();
        JoinPeer(2);
        SyncPump.Publish();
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
        SyncPump.Publish();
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
        SyncPump.Publish();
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

        // Attempting to revert c1 while c2 depends on it MUST be refused, in words for anyone; an admin is told which road c2 is.
        Assert.False(RoadNetworkCommitLog.TryRevertCommit(c1.CommitId, RoadRules.Plain, out _, out string refusal));
        Assert.Equal(RoadNetworkCommitLog.LaterRoadText, refusal);
        Assert.Same(c2, RoadNetworkCommitLog.LaterRoadOn(c1.CommitId));
        Assert.Null(RoadNetworkCommitLog.LaterRoadOn(c2.CommitId));
        Assert.False(c1.IsReverted);

        // Reverting c2 first succeeds; then reverting c1 succeeds!
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(c2.CommitId, RoadRules.Plain, out _, out string err2), err2);
        Assert.True(c2.IsReverted);
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(c1.CommitId, RoadRules.Plain, out _, out string err1), err1);
        Assert.True(c1.IsReverted);
    }

    /// <summary>A save keeps the bytes of the cells it wrote before (RoadSpatialGrid.SerializeAllRoadPoints): a road undone since then
    /// is not in the next one, and the road beside it in the same cell is.</summary>
    [Fact]
    public void ASaveAfterAnUndoHoldsTheNetworkWithoutTheRoad()
    {
        SeedBaseNetwork();
        RoadSpatialGrid.PlannedPath stays = MakePlan(new Vector2(-20f, 26f), new Vector2(31f, 26f));
        RoadNetworkGenerator.AppendManualRoad(new[] { stays }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            stays.Points[0], RoadSpatialGrid.RoadNetworkVersion, RoadRules.Plain);
        RoadSpatialGrid.PlannedPath goes = MakePlan(new Vector2(-20f, 13f), new Vector2(31f, 13f));
        RoadNetworkGenerator.AppendManualRoad(new[] { goes }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            goes.Points[0], RoadSpatialGrid.RoadNetworkVersion, RoadRules.Plain);
        byte[] with = RoadSpatialGrid.SerializeAllRoadPoints()!;

        List<NetworkDeltaCommit> commits = RoadNetworkCommitLog.GetCommits();
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(commits[commits.Count - 1].CommitId, RoadRules.Plain, out _, out string error), error);
        byte[] without = RoadSpatialGrid.SerializeAllRoadPoints()!;
        int version = RoadSpatialGrid.RoadNetworkVersion;

        Assert.True(without.Length < with.Length);
        RoadSpatialGrid.Clear();
        Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(without));
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
        Assert.False(RoadSpatialGrid.TryGetRoadWithin(new Vector2(10f, 13f), 1.5f, out _));
        Assert.True(RoadSpatialGrid.TryGetRoadWithin(new Vector2(10f, 26f), 1.5f, out _));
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
        Assert.Equal(RoadNetworkCommitLog.LaterRoadText, refusal);
        Assert.Same(c3, RoadNetworkCommitLog.LaterRoadOn(c2.CommitId));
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
        StructurePlacement.DrainPendingUndoZdos(int.MaxValue);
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

        // Add a manual road through (128, -10) -> (128, -2) inside zone (2, 0), written there.
        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.PlannedPath road = MakePlan(new Vector2(128f, -10f), new Vector2(128f, -2f), height: 41.5f);
        RoadNetworkGenerator.AppendManualRoad(new[] { road }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            road.Points[0], v0, RoadRules.Plain);
        int roadIdx = (-6 + 32) * 65 + (0 + 32);
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        Assert.Equal(1.5f, tc.m_levelDelta[roadIdx], 3);
        Assert.True(tc.m_modifiedPaint[roadIdx]);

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

    /// <summary>A road torn up beside an older one in the same zone: its ground, where it met the older road too (a point of it raised to
    /// meet it), is again what the older road alone leaves, height and paint, and what a player dug and painted on the older road
    /// stays. The zone carries the network only once that is written, however late its heightmap rebuilds.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ARoadTornUpLeavesTheOlderRoadAsItWasWithWhatAPlayerDugOnIt(bool rebuiltLater, bool tornUpBeforeItsOwnWrite)
    {
        RoadNetworkGenerator.MarkLocationsReady();
        RoadSpatialGrid.Commit(MakePlan(new Vector2(-30f, 0f), new Vector2(30f, 0f), height: 41.5f));
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        Heightmap hm = _scope.RegisterHeightmap(new Vector2s(0, 0), 64);
        TerrainComp tc = hm.m_terrainComp!;
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        static int At(int x, int z) => (z + 32) * 65 + (x + 32);
        Assert.Equal(1.5f, tc.m_levelDelta[At(-20, 0)], 3);

        // A player digs and paints on the older road, away from where the next one comes.
        tc.m_levelDelta[At(-20, 0)] = -3f; tc.m_smoothDelta[At(-20, 0)] = 0.5f;
        tc.m_paintMask[At(-24, 0)] = new Color(1f, 0f, 0f, 1f);
        var level = (float[])tc.m_levelDelta.Clone(); var smooth = (float[])tc.m_smoothDelta.Clone();
        var modified = (bool[])tc.m_modifiedHeight.Clone();
        var paint = (Color[])tc.m_paintMask.Clone(); var painted = (bool[])tc.m_modifiedPaint.Clone();

        if (tornUpBeforeItsOwnWrite) hm.AutoRebuild = false;
        RoadSpatialGrid.RoadPoint met = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(10f, 0f, 0f), 1f)
            .First(p => p.IsRoad && Mathf.Abs(p.p.x - 10f) < 0.1f);
        var append = new RoadNetworkGenerator.ManualAppend();
        RoadSpatialGrid.PlannedPath branch = MakePlan(new Vector2(10f, 2f), new Vector2(10f, 26f), height: 42.5f);
        append.WithFills.Add(branch);
        append.Ground.Raised.Add((met, 42.5f));
        RoadNetworkGenerator.AppendManualRoad(new[] { branch }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            branch.Points[0], RoadSpatialGrid.RoadNetworkVersion, RoadRules.Plain, append);
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        if (!tornUpBeforeItsOwnWrite)
        {
            Assert.Equal(2.5f, tc.m_levelDelta[At(10, 15)], 3);
            Assert.NotEqual(level[At(10, 0)], tc.m_levelDelta[At(10, 0)]);
            Assert.Equal(-3f, tc.m_levelDelta[At(-20, 0)]);
        }

        hm.AutoRebuild = !rebuiltLater;
        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit.CommitId, RoadRules.Plain, out _, out string err), err);
        if (rebuiltLater)
        {
            Assert.False(RoadTerrainModifier.CarriesCurrentRoads(tc));
            Assert.True(RoadTerrainModifier.HasPendingTerrainRevert(new Vector2s(0, 0)));
            hm.RebuildTerrain();
        }
        Assert.True(RoadTerrainModifier.CarriesCurrentRoads(tc));
        Assert.False(RoadTerrainModifier.HasPendingTerrainRevert(new Vector2s(0, 0)));
        for (int z = -32; z <= 32; z++)
            for (int x = -32; x <= 32; x++)
            {
                int i = At(x, z);
                Assert.True(level[i] == tc.m_levelDelta[i] && smooth[i] == tc.m_smoothDelta[i] && modified[i] == tc.m_modifiedHeight[i],
                    $"height at ({x}, {z}): {level[i]} + {smooth[i]} ({modified[i]}) before, {tc.m_levelDelta[i]} + {tc.m_smoothDelta[i]} ({tc.m_modifiedHeight[i]}) after");
                Assert.True(paint[i] == tc.m_paintMask[i] && painted[i] == tc.m_modifiedPaint[i],
                    $"paint at ({x}, {z}): {paint[i]} ({painted[i]}) before, {tc.m_paintMask[i]} ({tc.m_modifiedPaint[i]}) after");
            }
    }

    /// <summary>A paved road, dug three times on and beside it, then a second road raised close by: the second road's adding and its
    /// tearing up change no vertex and no paint but what it wrote itself, and torn up it leaves both zones as they were
    /// before it, the digging it was raised over included.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARoadTornUpPutsBackWhatAPlayerDugBeforeItAndTouchesNothingItDidNotChange(bool reloaded)
    {
        TerrainComp[] zones = DugRoad(out Vector2[] second);
        var before = zones.Select(TerrainSnapshot.Of).ToArray();
        BuildSecondRoad(second);
        int raisedOverDigging = 0;
        foreach (Vector2 at in ChangedSince(before, zones))
        {
            Assert.True(second.Min(p => Vector2.Distance(p, at)) < RoadTerrainModifier.GatherRadius(4f) + 1.5f, $"({at.x}, {at.y}) changed by the second road");
            Assert.False(at.x <= 42f && at.y <= -31f, $"({at.x}, {at.y}) changed, metres from the second road");
            if (Diggings.Any(d => Vector2.Distance(d, at) <= 1.5f)) raisedOverDigging++;
        }
        Assert.True(raisedOverDigging > 0, "the second road was raised over no digging");
        if (reloaded)
        {
            RoadNetworkGenerator.SaveGlobalRoadData();
            RoadNetworkCommitLog.Reset();
            Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
            RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
            foreach (TerrainComp tc in zones) Assert.True(tc.Load());
        }
        int last = RoadNetworkCommitLog.LatestRevertibleManualCommit()!.CommitId;
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(last, RoadRules.Plain, out _, out string err), err);
        for (int z = 0; z < zones.Length; z++) TerrainAssert.Unchanged(before[z], zones[z]);
    }

    /// <summary>Ground a road changed that a player digs or paints since keeps it from being torn up, said in words for anyone;
    /// digging beside it does not, and stays. Forced, it goes, that ground as it was before the road and the rest as it is.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARoadIsNotTornUpWhereItsGroundWasDugSinceUnlessForced(bool dig)
    {
        TerrainComp[] zones = DugRoad(out Vector2[] second);
        var before = zones.Select(TerrainSnapshot.Of).ToArray();
        BuildSecondRoad(second);
        var beside = new Vector2(60f, -4f); // off both roads
        Dig(zones, beside);
        int last = RoadNetworkCommitLog.LatestRevertibleManualCommit()!.CommitId;
        Assert.Equal(0, RoadNetworkCommitLog.EarthworksOn(last, out _));

        int on = At(zones[0], 50, -26);
        if (dig) zones[0].m_levelDelta[on] -= 1f;
        else zones[0].m_paintMask[on] = Heightmap.m_paintMaskCultivated;
        zones[0].Save();
        var dug = zones.Select(TerrainSnapshot.Of).ToArray();
        int version = RoadSpatialGrid.RoadNetworkVersion;
        Assert.False(RoadNetworkCommitLog.TryRevertCommit(last, RoadRules.Plain, out _, out string refusal));
        Assert.Equal(RoadNetworkCommitLog.EarthworksText, refusal);
        Assert.Equal(1, RoadNetworkCommitLog.EarthworksOn(last, out Vector2 at));
        Assert.Equal(new Vector2(50f, -26f), at);
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Empty(ChangedSince(dug, zones));

        Assert.True(RoadNetworkCommitLog.TryRevertCommit(last, RoadRules.Plain, out RevertResult result, out refusal, force: true), refusal);
        Assert.Equal((1, at), (result.Earthworks, result.EarthworksAt));
        // A client that owns a zone of it puts it back the same way.
        using var wire = new System.IO.MemoryStream();
        RoadNetworkCommitLog.WriteWireDelta(new System.IO.BinaryWriter(wire), RoadNetworkCommitLog.GetCommit(result.RevertCommitId)!);
        wire.Position = 0;
        Assert.True(RoadNetworkCommitLog.ReadWireDelta(new System.IO.BinaryReader(wire)).With != null);
        Assert.All(ChangedSince(before, zones), v => Assert.True(Vector2.Distance(v, beside) <= 2.5f, $"({v.x}, {v.y}) is not as before the road"));
        Assert.DoesNotContain(ChangedSince(dug, zones), v => Vector2.Distance(v, beside) <= 2.5f);
    }

    /// <summary>Two roads near a zone border, 9 m apart, that no zone was written for until both stood, or each written on its own: either
    /// torn up leaves the ground and paint of both zones as the other alone leaves them, a player's digging and painting on the
    /// other road included, forced or not, whoever holds the ground (a client is sent the tear-up).</summary>
    [Theory]
    [MemberData(nameof(TearUps))]
    public void ARoadTornUpLeavesTheOneBesideItAsItAloneWouldBe(bool writtenTogether, bool laterOne, bool client, bool dug, bool forced, bool firstRoads)
    {
        Vector2[] digs = laterOne ? new[] { new Vector2(42f, -33f), new Vector2(46f, -33f), new Vector2(46f, -34f) } : new[] { new Vector2(44f, -20f), new Vector2(50f, -20f) };
        void Digging(TerrainComp[] zones) { if (dug) foreach (Vector2 at in digs) Dig(zones, at); }
        TerrainComp[] alone = Beside(!laterOne ? null : Edge, laterOne ? null : Near, writtenTogether, firstRoads);
        Digging(alone);
        var left = alone.Select(TerrainSnapshot.Of).ToArray();

        TerrainComp[] zones = Beside(Edge, Near, writtenTogether, firstRoads);
        Digging(zones);
        TearUp(zones, RoadNetworkCommitLog.GetCommits()[laterOne ? 1 : 0].CommitId, forced, client ? Way.Client : Way.Host);
        for (int z = 0; z < zones.Length; z++) TerrainAssert.Unchanged(left[z], zones[z]);
        if (client || dug) return;
        // The other after it: the ground from before both, a player's digging on it included.
        TearUp(zones, RoadNetworkCommitLog.GetCommits()[laterOne ? 0 : 1].CommitId, forced, Way.Host);
        var bare = Beside(null, null, writtenTogether, firstRoads).Select(TerrainSnapshot.Of).ToArray();
        for (int z = 0; z < zones.Length; z++) TerrainAssert.Unchanged(bare[z], zones[z]);
    }

    /// <summary>Ground two roads both changed belongs to both: dug since, it keeps the later one from being torn up; forced, that road
    /// goes, the digging with it, and the other is laid again, on a client as on the host. Told once more to take the road out, the zones
    /// stay as they are, whatever a player has dug on the other road by then.</summary>
    [Theory]
    [InlineData(false, Way.Host)]
    [InlineData(true, Way.Host)]
    [InlineData(false, Way.Client)]
    [InlineData(true, Way.Client)]
    public void GroundTwoRoadsChangedIsLaidAgainForTheOneThatStays(bool writtenTogether, Way way)
    {
        Vector2[] close = { new(34f, -20f), new(48f, -27.5f), new(58f, -20f) };
        var bare = Beside(null, null, writtenTogether, true).Select(TerrainSnapshot.Of).ToArray();
        TerrainComp[] alone = Beside(Edge, null, writtenTogether, true);
        var edges = ChangedSince(bare, alone);
        var left = alone.Select(TerrainSnapshot.Of).ToArray();
        TerrainComp[] zones = Beside(Edge, close, writtenTogether, true);
        Vector2 shared = ChangedSince(left, zones).First(v => v.y > -30f && Mathf.Abs(v.x - 48f) <= 2f && edges.Contains(v) // nearer the later road
            && alone[0].m_levelDelta[At(alone[0], (int)v.x, (int)v.y)] != zones[0].m_levelDelta[At(zones[0], (int)v.x, (int)v.y)]);

        zones[0].m_levelDelta[At(zones[0], (int)shared.x, (int)shared.y)] -= 1f;
        zones[0].Save();
        NetworkDeltaCommit last = RoadNetworkCommitLog.LatestRevertibleManualCommit()!;
        Assert.Equal(1, RoadNetworkCommitLog.EarthworksOn(last.CommitId, out Vector2 at));
        Assert.Equal(shared, at);
        Assert.False(RoadNetworkCommitLog.TryRevertCommit(last.CommitId, RoadRules.Plain, out _, out string refused));
        Assert.Equal(RoadNetworkCommitLog.EarthworksText, refused);
        TearUp(zones, last.CommitId, true, way);
        for (int z = 0; z < zones.Length; z++) TerrainAssert.Unchanged(left[z], zones[z]);

        zones[0].m_levelDelta[At(zones[0], (int)shared.x, (int)shared.y)] -= 1f;
        foreach (TerrainComp tc in zones) tc.Save();
        var dug = zones.Select(TerrainSnapshot.Of).ToArray();
        RoadTerrainModifier.RecordRevertedZones(last.ReachedZones, last.AdditionIndex, null, last.AddedCellPoints, last.RaisedPoints, Array.Empty<Vector2>());
        RoadTerrainModifier.ApplyRevertedZonesToLoaded();
        for (int z = 0; z < zones.Length; z++) TerrainAssert.Unchanged(dug[z], zones[z]);
    }

    /// <summary>A client puts back the ground of a road torn up in a zone it owns and lays nothing the zone was not written for: a road
    /// built there since stays owed, and the server writes it once the zone is its again.</summary>
    [Fact]
    public void AClientLeavesARoadNotWrittenYetToTheServer()
    {
        Vector2[] since = { new(34f, -4f), new(58f, -4f) };
        var left = Beside(Edge, null, true, true).Select(TerrainSnapshot.Of).ToArray();
        TerrainComp[] zones = Beside(Edge, Near, true, true);
        AddRoad(since, 41f);
        TearUp(zones, RoadNetworkCommitLog.GetCommits()[1].CommitId, false, Way.Client);
        for (int z = 0; z < zones.Length; z++) TerrainAssert.Unchanged(left[z], zones[z]);
        Assert.False(RoadTerrainModifier.CarriesCurrentRoads(zones[0]));

        ZNet.instance.Server = true;
        KnowLocations(true);
        RoadNetworkGenerator.MarkNetworkDirty();
        SaveAndLoad();
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        Assert.All(zones, tc => Assert.True(RoadTerrainModifier.CarriesCurrentRoads(tc)));
        var now = zones.Select(TerrainSnapshot.Of).ToArray();
        TerrainComp[] built = Beside(Edge, null, true, true);
        AddRoad(since, 41f);
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        for (int z = 0; z < built.Length; z++) TerrainAssert.Unchanged(now[z], built[z]);
    }

    public static IEnumerable<object[]> TearUps() => Enumerable.Range(0, 64).Select(i => Enumerable.Range(0, 6).Select(b => (object)((i >> b & 1) == 1)).ToArray());

    /// <summary>A road torn up puts its ground back whoever holds that ground and however they hear of it, the network's last road
    /// (none left), and the greater part of one, which is sent whole, alike.</summary>
    [Theory]
    [InlineData(Way.Host, true)]
    [InlineData(Way.Loaded, true)]
    [InlineData(Way.Client, true)]
    [InlineData(Way.Missed, true)]
    [InlineData(Way.Joined, true)]
    [InlineData(Way.Loaded, false)]
    [InlineData(Way.Client, false)]
    [InlineData(Way.Missed, false)]
    [InlineData(Way.Joined, false)]
    public void ARoadTornUpGivesItsGroundBackHoweverItsNewsArrives(Way way, bool last)
    {
        var left = Beside(null, last ? null : Near, true, true).Select(TerrainSnapshot.Of).ToArray();
        TerrainComp[] zones = Beside(Edge, last ? null : Near, true, true);
        Assert.NotEmpty(ChangedSince(left, zones));
        Assert.Equal(way >= Way.Client, TearUp(zones, RoadNetworkCommitLog.GetCommits()[0].CommitId, false, way));
        Assert.Equal(last ? 0 : 1, RoadNetworkGenerator.GetRoadStartPoints().Count);
        for (int z = 0; z < zones.Length; z++) TerrainAssert.Unchanged(left[z], zones[z]);
    }

    /// <summary>The network whole and an undo's delta, on their way to a client together with the network whole after the undo: in any order
    /// it ends on the newest, and the undone road's ground goes back, an older network that arrives late changing neither.</summary>
    [Fact]
    public void AnUndoAndTheNetworkSentWholeEndOnTheNewestWhateverOrderTheyArriveIn()
    {
        var left = Beside(Edge, null, true, true).Select(TerrainSnapshot.Of).ToArray();
        foreach (int[] order in new[] { new[] { 0, 1, 2 }, new[] { 0, 2, 1 }, new[] { 1, 0, 2 }, new[] { 1, 2, 0 }, new[] { 2, 0, 1 }, new[] { 2, 1, 0 } })
        {
            TerrainComp[] zones = Beside(Edge, Near, true, true);
            var loaded = Heightmap.s_heightmaps.ToList();
            Heightmap.s_heightmaps.Clear();
            FirstPeer();
            Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.GetCommits()[1].CommitId, RoadRules.Plain, out _, out string refused), refused);
            int newest = RoadSpatialGrid.RoadNetworkVersion;
            SyncPump.Publish();
            Assert.Equal(1, RoadNetworkSync.DeltasSent);
            JoinPeer(3);
            SyncPump.Publish();
            byte[][] packages = SyncRpc.Sent.Select(s => s.Package.GetArray()).ToArray();
            Assert.Equal(3, packages.Length);
            BecomeClient();
            foreach (int k in order) RoadNetworkSync.Receive(new ZPackage(packages[k]));
            string at = string.Join(" ", order);
            Assert.True(RoadSpatialGrid.RoadNetworkVersion == newest, at);
            Assert.Equal(order[0] == 1 ? 1 : 0, RoadNetworkSync.ResyncRequestsSent);
            Heightmap.s_heightmaps.AddRange(loaded);
            Assert.True(RoadTerrainModifier.HasPendingTerrainRevert(new Vector2s(1, 0)), at);
            RoadTerrainModifier.ApplyRevertedZonesToLoaded();
            for (int z = 0; z < zones.Length; z++) TerrainAssert.Unchanged(left[z], zones[z]);
        }
    }

    /// <summary>A client whose build puts no ground back is sent the network whole after an undo, as it reads it, with nothing of the ground
    /// owed. The zones it owns keep the road's ground until they are the server's again, which puts it back then.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void TheServerPutsBackTheGroundOfAClientThatDoesNot(int format)
    {
        const long other = 2;
        var left = Beside(Edge, null, true, true).Select(TerrainSnapshot.Of).ToArray();
        int alone = RoadSpatialGrid.RoadNetworkVersion;
        TerrainComp[] zones = Beside(Edge, Near, true, true);
        foreach (TerrainComp tc in zones) tc.m_nview.GetZDO().SetOwner(other);
        var built = zones.Select(TerrainSnapshot.Of).ToArray();
        FirstPeer(new PeerFormat(format, "2.0.0"));
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.GetCommits()[1].CommitId, RoadRules.Plain, out _, out string refused), refused);
        SyncPump.Publish();
        Assert.Equal(0, RoadNetworkSync.DeltasSent);
        Assert.Equal(2, SyncRpc.Sent.Count);
        var records = RoadNetworkGenerator.SentRecords();
        Assert.Equal(3, records.Count);
        var sent = new ZPackage(SyncRpc.Sent[1].Package.GetArray());
        Assert.Equal(format, sent.ReadInt());
        sent.ReadString(); if (format > 1) sent.ReadLong();
        Assert.NotEqual(alone, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(alone, sent.ReadInt()); // what such a build works out of the points, and compares
        sent.ReadByte();
        Assert.Equal(2, sent.ReadInt());
        Assert.False(RoadNetworkSync.HandleServerRequest(2, new ZPackage(RoadNetworkSync.ResyncRequestPackage(1))));
        byte[] package = SyncRpc.Sent[1].Package.GetArray();

        RoadTerrainModifier.ApplyRevertedZonesToLoaded();
        for (int z = 0; z < zones.Length; z++) TerrainAssert.Unchanged(built[z], zones[z]);
        foreach (TerrainComp tc in zones) tc.m_nview.GetZDO().SetOwner(0);
        RoadTerrainModifier.ApplyRevertedZonesToLoaded();
        for (int z = 0; z < zones.Length; z++) TerrainAssert.Unchanged(left[z], zones[z]);
        Assert.All(zones, tc => Assert.True(RoadTerrainModifier.CarriesCurrentRoads(tc)));
        // Read here as its server's format says: with that server's version.
        BecomeClient();
        Assert.True(RoadNetworkSync.Receive(new ZPackage(package)));
        Assert.Equal(alone, RoadSpatialGrid.RoadNetworkVersion);
    }

    /// <summary>With no road left the network is as short as one that never had any, whatever the roads' lengths leave of each other, and
    /// is read again.</summary>
    [Fact]
    public void ANetworkWithEveryRoadTornUpIsReadAgain()
    {
        Beside(null, null, true, true);
        AddRoad(Edge, 41f, length: 430.9694f);
        AddRoad(Near, 41f, length: 699.01166f);
        foreach (int road in new[] { 1, 0 })
            Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.GetCommits()[road].CommitId, RoadRules.Plain, out _, out string refused), refused);
        Assert.Equal(0f, RoadSpatialGrid.CommittedPathLengthMeters);
        SaveAndLoad();
        AddRoad(Near, 41f);
    }

    /// <summary>A forced undo takes with it what players had done when it was given. Work done after it, while the zones wait for their
    /// owner to let them go, stays as it is, and so does what is told of it across a save.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WorkDoneWhileAForcedUndoWaitsStays(bool saved)
    {
        var left = Beside(Edge, null, true, true).Select(TerrainSnapshot.Of).ToArray();
        TerrainComp[] zones = Beside(Edge, Near, true, true);
        void Owned(long by) { foreach (TerrainComp tc in zones) tc.m_nview.GetZDO().SetOwner(by); }
        Dig(zones, new Vector2(38f, -19f));
        Owned(2);
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.GetCommits()[1].CommitId, RoadRules.Plain, out _, out string refused, force: true), refused);
        var given = zones.Select(TerrainSnapshot.Of).ToArray();
        var levels = (float[])zones[0].m_levelDelta.Clone();
        Owned(ZDOMan.GetSessionID());
        Dig(zones, new Vector2(52f, -19f));
        Owned(2);
        var since = ChangedSince(given, zones);
        var dug = (float[])zones[0].m_levelDelta.Clone();
        if (saved) SaveAndLoad();
        Owned(0);
        RoadTerrainModifier.ApplyRevertedZonesToLoaded();
        Assert.All(since, v =>
        {
            int i = At(zones[0], (int)v.x, (int)v.y);
            if (dug[i] != levels[i]) Assert.Equal(dug[i], zones[0].m_levelDelta[i]); // else painted alone, on ground that goes back
            Assert.Equal(Heightmap.m_paintMaskDirt, zones[0].m_paintMask[i]);
        });
        Assert.Empty(ChangedSince(left, zones).Except(since));
    }

    /// <summary>A player's piece on ground a road raised or lowered keeps it from being torn up; one beside it, on the ground of the road
    /// that stays, or high over it does not. Forced, the ground goes from under it.</summary>
    [Theory]
    [InlineData(46f, 41f, -20f, true)]
    [InlineData(46f, 41f, -10f, false)]
    [InlineData(46f, 41f, -32f, false)]
    [InlineData(46f, 48f, -20f, false)]
    public void ARoadPlayersBuiltOnIsNotTornUp(float x, float y, float z, bool on)
    {
        var left = Beside(Edge, null, true, true).Select(TerrainSnapshot.Of).ToArray();
        TerrainComp[] zones = Beside(Edge, Near, true, true);
        Build(new Vector3(x, y, z));
        int last = RoadNetworkCommitLog.GetCommits()[1].CommitId;
        Assert.Equal(!on, RoadNetworkCommitLog.TryRevertCommit(last, RoadRules.Plain, out _, out string refused));
        if (on)
        {
            Assert.Contains("built", refused);
            Assert.True(RoadNetworkCommitLog.TryRevertCommit(last, RoadRules.Plain, out _, out refused, force: true), refused);
        }
        for (int i = 0; i < zones.Length; i++) TerrainAssert.Unchanged(left[i], zones[i]);
    }

    /// <summary>A piece built while an undo waits for the zone keeps the height of the ground it stands on, forced or not; the rest goes back,
    /// the paving under it too.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void APieceBuiltWhileAnUndoWaitsKeepsItsGround(bool forced, bool saved)
    {
        var left = Beside(Edge, null, true, true).Select(TerrainSnapshot.Of).ToArray();
        TerrainComp[] zones = Beside(Edge, Near, true, true);
        foreach (TerrainComp tc in zones) tc.m_nview.GetZDO().SetOwner(2);
        if (forced) Build(new Vector3(38f, 41f, -19f));
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.GetCommits()[1].CommitId, RoadRules.Plain, out _, out string refused, forced), refused);
        var built = zones.Select(TerrainSnapshot.Of).ToArray();
        var at = new Vector2(52f, -19f);
        Build(new Vector3(at.x, 41f, at.y));
        if (saved) SaveAndLoad();
        foreach (TerrainComp tc in zones) tc.m_nview.GetZDO().SetOwner(0);
        RoadTerrainModifier.ApplyRevertedZonesToLoaded();
        for (int i = 0; i < zones.Length; i++)
        {
            Assert.DoesNotContain(built[i].ChangesIn(zones[i]), c => (c.What.Contains("level") || c.What.Contains("smooth")) && Vector2.Distance(new Vector2(c.X, c.Z), at) <= 1.5f);
            Assert.DoesNotContain(left[i].ChangesIn(zones[i]), c => c.What.Contains("paint") || Vector2.Distance(new Vector2(c.X, c.Z), at) > 3f);
        }
    }

    /// <summary>A client knows no location's footprint, so what an undone road changed inside the one it ran into stays as it is there, for the
    /// server to put back once the zone is its again; outside it the client does.</summary>
    [Fact]
    public void AClientLeavesTheGroundInsideALocationToTheServer()
    {
        var centre = new Vector2(46f, -12f);
        const float radius = 4f;
        void Location()
        {
            RoadLocationProtection.Source = () => new[] { new RoadLocationProtection.Footprint(centre, radius) };
            RoadLocationProtection.Reset();
            PlacedLocations.Preload(centre, (_, _) => 40f);
        }
        TerrainComp[] zones = Beside(Edge, null, true, true);
        var left = zones.Select(TerrainSnapshot.Of).ToArray();
        Location();
        var line = Enumerable.Range(0, 15).Select(i => new Vector2(46f, -26f + i)).ToList();
        var road = RoadSpatialGrid.PlanLocationEntry(line, 4f, WorldGenerator.instance, RoadRules.Plain, 41f, 41f, _ => 40f, new RoadLocationProtection.Targets(null, centre))!;
        RoadSpatialGrid.CommitAppend(new[] { road }, RoadSpatialGrid.RoadNetworkVersion, intoLocation: true);
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        var built = zones.Select(TerrainSnapshot.Of).ToArray();
        bool Inside(Vector2 v) => Vector2.Distance(v, centre) <= radius;
        Assert.Contains(ChangedSince(left, zones), Inside);
        Assert.Contains(ChangedSince(left, zones), v => !Inside(v));

        NetworkDeltaCommit last = RoadNetworkCommitLog.LatestRevertibleManualCommit()!;
        TearUp(zones, last.CommitId, false, Way.Client);
        Assert.DoesNotContain(ChangedSince(built, zones), Inside);
        float near = radius + 2f * RoadLocationEntry.InsideReach(4f); // of a point that levels ground inside
        Assert.DoesNotContain(ChangedSince(left, zones), v => Vector2.Distance(v, centre) > near);

        ZNet.instance.Server = true;
        RoadNetworkGenerator.MarkNetworkDirty();
        SaveAndLoad();
        Location();
        RoadTerrainModifier.RecordRevertedZones(last.ReachedZones, last.AdditionIndex, null, last.AddedCellPoints, last.RaisedPoints, Array.Empty<Vector2>());
        RoadTerrainModifier.ApplyRevertedZonesToLoaded();
        for (int z = 0; z < zones.Length; z++) TerrainAssert.Unchanged(left[z], zones[z]);
        PlacedLocations.Reset();
    }

    /// <summary>A piece on ground a road only painted neither refuses its undo nor keeps the paving.</summary>
    [Fact]
    public void APieceBesideAFlatRoadKeepsNoneOfItsPaving()
    {
        TerrainComp[] zones = Beside(Edge, null, true, true);
        var left = zones.Select(TerrainSnapshot.Of).ToArray();
        AddRoad(Near, 40f);
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        Assert.NotEmpty(ChangedSince(left, zones));
        Build(new Vector3(46f, 40f, -20f));
        TearUp(zones, RoadNetworkCommitLog.GetCommits()[1].CommitId, false, Way.Host);
        for (int z = 0; z < zones.Length; z++) TerrainAssert.Unchanged(left[z], zones[z]);
    }

    /// <summary>Two roads whose banks meet, dug before the second and after it, both torn up by force while the zone waits for its owner: it
    /// ends as it does where each is put back before the next is torn up.</summary>
    [Fact]
    public void TwoForcedUndosWaitingInAZoneEndAsOneAfterTheOther()
    {
        _scope.WithWorld(new Rolling());
        Vector2[] edge = { new(30f, -32f), new(48f, -32.4f), new(56f, -31f), new(70f, -24f) };
        Vector2[] near = { new(34f, -18f), new(43f, -22.5f), new(47f, -23.5f), new(50f, -21f), new(58f, -12f) };
        TerrainComp[] TornUp(bool waiting)
        {
            TerrainComp[] zones = Beside(edge, null, false, true, planned: true);
            var first = zones.Select(TerrainSnapshot.Of).ToArray();
            for (int x = 36; x <= 52; x += 4) Dig(zones, new Vector2(x, -27.5f));
            var dug = ChangedSince(first, zones);
            first = zones.Select(TerrainSnapshot.Of).ToArray();
            AddRoad(near, 40.8f, planned: true);
            RoadTerrainModifier.ApplyAdditionsToLoadedZones();
            Assert.Contains(ChangedSince(first, zones), dug.Contains);
            foreach (Vector2 at in new Vector2[] { new(42f, -31f), new(46f, -31f), new(47f, -22f) }) Dig(zones, at);
            if (waiting) foreach (TerrainComp tc in zones) tc.m_nview.GetZDO().SetOwner(2);
            foreach (int road in new[] { 1, 0 })
                Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.GetCommits()[road].CommitId, RoadRules.Plain, out _, out string refused, force: true), refused);
            foreach (TerrainComp tc in zones) tc.m_nview.GetZDO().SetOwner(0);
            RoadTerrainModifier.ApplyRevertedZonesToLoaded();
            return zones;
        }
        var left = TornUp(false).Select(TerrainSnapshot.Of).ToArray();
        TerrainComp[] waited = TornUp(true);
        for (int i = 0; i < waited.Length; i++) TerrainAssert.Unchanged(left[i], waited[i]);
    }

    /// <summary>A player's piece that stands on a road's own bridge or staircase refuses its undo as one on its ground; one under it does not.
    /// What players move about, a cart or a boat, refuses nothing.</summary>
    [Theory]
    [InlineData(45.2f, false, true)]
    [InlineData(43f, false, false)]
    [InlineData(45.2f, true, false)]
    public void APieceOnARoadsOwnStructureRefusesItsUndo(float y, bool moves, bool refuses)
    {
        Beside(Edge, Near, true, true);
        NetworkDeltaCommit road = RoadNetworkCommitLog.GetCommits()[1];
        road.BuiltPieces.Add(new StructurePieceRef("stone_floor_2x2", new Vector3(46f, 45f, -5f)));
        if (moves) ZNetScene.instance!.AddPrefab("Cart").AddComponent<Rigidbody>();
        Build(new Vector3(46.5f, y, -5f), moves ? "Cart" : "wood_floor");
        Assert.Equal(!refuses, RoadNetworkCommitLog.TryRevertCommit(road.CommitId, RoadRules.Plain, out _, out string refused));
        if (refuses) Assert.Equal(RoadNetworkCommitLog.BuiltOnText, refused);
    }

    /// <summary>A road added again after its undo gives the network a version it never had, in every build: a zone that carries it is known
    /// to by an older one.</summary>
    [Fact]
    public void ARoadAddedAgainGivesANetworkEveryBuildKnowsFromTheFirst()
    {
        Beside(Edge, Near, true, true);
        int first = RoadSpatialGrid.RoadNetworkVersion;
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.GetCommits()[1].CommitId, RoadRules.Plain, out _, out string refused), refused);
        AddRoad(Near, 40.8f);
        int again = RoadSpatialGrid.RoadNetworkVersion;
        Assert.NotEqual(first, again);
        Assert.Equal(again, RoadSpatialGrid.VersionOfPointsAlone());
        SaveAndLoad();
        Assert.Equal(again, RoadSpatialGrid.RoadNetworkVersion);
    }

    /// <summary>A saved network's history as a build leaves it that knows no undo and added a road since one: read as this build would have
    /// kept it. Where that build gave a version twice, it is the later network's, which the zones were last written for.</summary>
    [Fact]
    public void AHistoryAnOlderBuildWentOnFromIsReadAsItStood()
    {
        Beside(Edge, Near, true, true);
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.GetCommits()[1].CommitId, RoadRules.Plain, out _, out string refused), refused);
        AddRoad(new[] { new Vector2(34f, -4f), new Vector2(58f, -4f) }, 41f);
        int version = RoadSpatialGrid.RoadNetworkVersion;
        var before = Enumerable.Range(1, 4).Select(RoadSpatialGrid.VersionBefore).ToArray(); // none, A, A and B, A again
        byte[] saved = RoadSpatialGrid.SerializeAllRoadPoints()!;
        byte[] With(params int[] parents)
        {
            var bytes = (byte[])saved.Clone();
            for (int i = 0; i < 4; i++) BitConverter.GetBytes(parents[i]).CopyTo(bytes, bytes.Length - 5 - 4 * (4 - i));
            return bytes;
        }
        Assert.Equal(saved, With(before));
        Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(With(before[0], before[3], before[2], before[1])), RoadSpatialGrid.LastReadRefusal);
        Assert.Equal(before, Enumerable.Range(1, 4).Select(RoadSpatialGrid.VersionBefore));
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);

        Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(With(before[0], before[1], before[2], before[1])), RoadSpatialGrid.LastReadRefusal);
        Assert.Equal(3, RoadSpatialGrid.AppendsCarriedBy(before[1]));
        Assert.Equal(4, Enumerable.Range(1, 4).Select(RoadSpatialGrid.VersionBefore).Distinct().Count());
        Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(RoadSpatialGrid.SerializeAllRoadPoints()!));
        Assert.Equal(3, RoadSpatialGrid.AppendsCarriedBy(before[1]));
    }

    /// <summary>A build that knows no undo adds a road again while a zone still waits for its undo: what the zone remembers of the ground
    /// before each road stays in the order they were written.</summary>
    [Fact]
    public void TheGroundBeforeRoadsKeepsItsOrderWhereAnOlderBuildAddedOneAgain()
    {
        TerrainComp[] zones = Beside(Edge, Near, false, true);
        int both = RoadSpatialGrid.RoadNetworkVersion;
        AddRoad(Near, 41.6f);
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        AddRoad(new[] { new Vector2(34f, -4f), new Vector2(58f, -4f) }, 41f);
        byte[] saved = RoadSpatialGrid.SerializeAllRoadPoints()!;
        int end = saved.Length - 5, count = RoadSpatialGrid.AppendCount, at = end - 4 * count - 4;
        Assert.Equal(count, BitConverter.ToInt32(saved, at));
        byte[] older = saved.Take(at).Concat(BitConverter.GetBytes(count + 2)).Concat(saved.Skip(at + 4).Take(4 * count))
            .Concat(BitConverter.GetBytes(77)).Concat(BitConverter.GetBytes(both)).Concat(saved.Skip(end)).ToArray();
        Assert.True(RoadSpatialGrid.DeserializeAllRoadPoints(older), RoadSpatialGrid.LastReadRefusal);
        Assert.Equal(count + 1, RoadSpatialGrid.AppendsCarriedBy(both));
        var written = WrittenGround.Read(zones[0].m_nview.GetZDO())!.At.Values.Where(w => w.Count > 1).ToList();
        Assert.Contains(written, w => w.Count > 1 && w[w.Count - 2].Newest == 2);
        Assert.All(written, w => Assert.Equal(w.Select(e => e.Newest).OrderBy(n => n), w.Select(e => e.Newest)));
    }

    private static void Build(Vector3 at, string prefab = "wood_floor")
    {
        ZDO piece = ZDOMan.instance.CreateNewZDO(at, prefab.GetStableHashCode());
        piece.SetPrefab(prefab.GetStableHashCode());
        piece.Set(ZDOVars.s_creator, 1234L);
    }

    /// <summary>After an undo that brings back an earlier network's points, a build that works a version out of the points alone reads the
    /// saved network with no version twice in its history, though it adds a road and saves; it knows what the zones carry; and here
    /// the saved network reads back as it was.</summary>
    [Fact]
    public void ANetworkSavedAfterAnUndoIsOneAnOlderBuildCanGoOnFrom()
    {
        TerrainComp[] zones = Beside(Edge, Near, false, true);
        int alone = RoadSpatialGrid.VersionBefore(2);
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.GetCommits()[1].CommitId, RoadRules.Plain, out _, out string refused), refused);
        int version = RoadSpatialGrid.RoadNetworkVersion, stamp = zones[0].m_nview.GetZDO().GetInt(RoadTerrainModifier.AppliedVersionHash);
        Assert.Equal(version, stamp);
        byte[] saved = RoadSpatialGrid.SerializeAllRoadPoints()!;
        // The append block: the count and the versions before each append, then the length's byte and value.
        var parents = Enumerable.Range(0, 3).Select(i => BitConverter.ToInt32(saved, saved.Length - 5 - 4 * (3 - i))).ToList();
        Assert.Equal(3, BitConverter.ToInt32(saved, saved.Length - 5 - 16));
        Assert.DoesNotContain(alone, parents);              // its version there, the parent of what it appends
        Assert.Equal(1, parents.IndexOf(stamp));            // carries the first road
        Assert.Equal(3, parents.Distinct().Count());
        SaveAndLoad();
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(alone, RoadSpatialGrid.VersionBefore(2));
        Assert.True(RoadTerrainModifier.CarriesCurrentRoads(zones[0]));
        Assert.Equal(2, RoadNetworkCommitLog.GetCommits().Count(c => c.Kind == CommitKind.ManualRoad));
    }

    /// <summary>A road history of another network says nothing of this one: no road of it can be torn up, and no ground of it is owed.</summary>
    [Fact]
    public void ARoadHistoryOfAnotherNetworkIsNotUsed()
    {
        Beside(Edge, Near, true, true);
        Heightmap.s_heightmaps.Clear();
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.GetCommits()[1].CommitId, RoadRules.Plain, out _, out string refused), refused);
        byte[] history = RoadNetworkCommitLog.Serialize();
        RoadNetworkCommitLog.LoadOrBegin(history, null);
        Assert.Equal(3, RoadNetworkCommitLog.GetCommits().Count);
        Beside(Near, Edge, true, true);
        RoadNetworkCommitLog.LoadOrBegin(history, null);
        Assert.Empty(RoadNetworkCommitLog.GetCommits());
        Assert.Empty(RoadTerrainModifier.PendingTerrainRevertZones());
        // Its first road began its network: not one that nothing was added to.
        Beside(Edge, null, true, true);
        history = RoadNetworkCommitLog.Serialize();
        Beside(null, null, true, false);
        RoadNetworkCommitLog.LoadOrBegin(history, null);
        Assert.Empty(RoadNetworkCommitLog.GetCommits());
    }

    /// <summary>Islands built in the background leave the history before a road players added does.</summary>
    [Fact]
    public void ManualRoadsOutlastIslandsInTheHistory()
    {
        Beside(Edge, null, true, true);
        for (int i = 0; i < RoadNetworkCommitLog.MaxInMemoryCommits + 2; i++)
            RoadNetworkCommitLog.Record(new NetworkDeltaCommit { Kind = CommitKind.StagedIsland, AdditionIndex = i + 2 });
        Assert.Equal(RoadNetworkCommitLog.MaxInMemoryCommits, RoadNetworkCommitLog.Count);
        Assert.NotNull(RoadNetworkCommitLog.LatestRevertibleManualCommit());
    }

    /// <summary>Roads undone since, with their undos, leave the history before a road that stands does, in memory and saved.</summary>
    [Fact]
    public void StandingRoadsOutlastUndoneOnesInTheHistory()
    {
        Beside(Edge, null, true, true);
        int standing = RoadNetworkCommitLog.LatestRevertibleManualCommit()!.CommitId, last = 0;
        for (int i = 0; i < RoadNetworkCommitLog.MaxInMemoryCommits; i++)
        {
            NetworkDeltaCommit road = RoadNetworkCommitLog.Record(new NetworkDeltaCommit { Kind = CommitKind.ManualRoad, AdditionIndex = 2 * i + 2, IsReverted = true });
            last = RoadNetworkCommitLog.Record(new NetworkDeltaCommit { Kind = CommitKind.Revert, AdditionIndex = 2 * i + 3, RevertedCommitId = road.CommitId }).CommitId;
        }
        Assert.Equal(RoadNetworkCommitLog.MaxInMemoryCommits, RoadNetworkCommitLog.Count);
        Assert.Equal(standing, RoadNetworkCommitLog.LatestRevertibleManualCommit()?.CommitId);
        RoadNetworkCommitLog.Load(RoadNetworkCommitLog.Serialize());
        Assert.Equal(RoadNetworkCommitLog.MaxPersistedCommits, RoadNetworkCommitLog.Count);
        Assert.Equal(standing, RoadNetworkCommitLog.LatestRevertibleManualCommit()?.CommitId);
        Assert.NotNull(RoadNetworkCommitLog.GetCommit(last));
    }

    /// <summary>An island published into a full history is sent as its change: undone roads leave first, then older entries, never the one just made.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnIslandInAFullHistoryIsSentAsItsChange(bool withAnUndoneRoad)
    {
        Beside(Edge, Near, true, true);
        if (withAnUndoneRoad) Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.GetCommits()[1].CommitId, RoadRules.Plain, out _, out string refused), refused);
        for (int i = RoadNetworkCommitLog.Count; i < RoadNetworkCommitLog.MaxInMemoryCommits - 1; i++)
            RoadNetworkCommitLog.Record(new NetworkDeltaCommit { Kind = CommitKind.ManualRoad, AdditionIndex = i + 1 });
        NetworkDeltaCommit Island(int from) => RoadNetworkCommitLog.Record(new NetworkDeltaCommit { Kind = CommitKind.StagedIsland, AdditionIndex = 500 + from, ParentVersion = from, PostVersion = from + 1 });
        NetworkDeltaCommit older = Island(11), newest = Island(12);
        Assert.Equal(RoadNetworkCommitLog.MaxInMemoryCommits, RoadNetworkCommitLog.Count);
        Assert.True(RoadNetworkCommitLog.TryGetDeltaChain(12, 13, out _));
        Assert.Same(newest, RoadNetworkCommitLog.GetCommits().Last());
        Assert.Equal(withAnUndoneRoad, RoadNetworkCommitLog.GetCommit(older.CommitId) != null);
        Assert.NotNull(RoadNetworkCommitLog.GetCommit(1));
        // Among standing roads alone.
        for (int i = 0; i < RoadNetworkCommitLog.MaxInMemoryCommits; i++)
            RoadNetworkCommitLog.Record(new NetworkDeltaCommit { Kind = CommitKind.ManualRoad, AdditionIndex = 1000 + i });
        Island(13);
        Assert.True(RoadNetworkCommitLog.TryGetDeltaChain(13, 14, out _));
    }

    /// <summary>What an undo may not do now or here is a refusal, said in one line, with nothing in the log for a defect.</summary>
    [Fact]
    public void AnUndoThatIsRefusedIsNoDefect()
    {
        SeedBaseNetwork();
        ZNet.instance.Server = false;
        var log = _scope.CaptureLog();
        var console = new Terminal();
        ManualRoadCommands.ExecuteUndo(new Terminal.ConsoleEventArgs("road_undo last", console));
        Assert.Equal("Undo refused: Run this command on the host, dedicated-server console, or as a server admin.", Assert.Single(console.Output));
        Assert.DoesNotContain(log, l => l.Contains("   at "));
        Assert.True(ManualRoads.IsRefusal(new InvalidOperationException("told to one who waits, never thrown")));
    }

    /// <summary>A save keeps as many standing roads as it has room for: the last road undone, with its undo, puts none out.</summary>
    [Fact]
    public void AnUndoPutsNoStandingRoadOutOfTheSavedHistory()
    {
        Beside(Edge, null, true, true);
        for (int i = 1; i < RoadNetworkCommitLog.MaxPersistedCommits; i++)
            RoadNetworkCommitLog.Record(new NetworkDeltaCommit { Kind = CommitKind.ManualRoad, AdditionIndex = i + 1 });
        var standing = RoadNetworkCommitLog.GetCommits().Select(c => c.CommitId).ToList();
        NetworkDeltaCommit undone = RoadNetworkCommitLog.Record(new NetworkDeltaCommit { Kind = CommitKind.ManualRoad, AdditionIndex = 70, IsReverted = true });
        RoadNetworkCommitLog.Record(new NetworkDeltaCommit { Kind = CommitKind.Revert, AdditionIndex = 71, RevertedCommitId = undone.CommitId });
        RoadNetworkCommitLog.Load(RoadNetworkCommitLog.Serialize());
        Assert.Equal(standing, RoadNetworkCommitLog.GetCommits().Select(c => c.CommitId));
    }

    /// <summary>The road of a commit whose undo is the one entry too many leaves the history itself, not a road that stands.</summary>
    [Fact]
    public void AnUndoInAFullHistoryPutsNoStandingRoadOutOfIt()
    {
        Beside(Edge, Near, true, true);
        for (int i = RoadNetworkCommitLog.Count; i < RoadNetworkCommitLog.MaxInMemoryCommits; i++)
            RoadNetworkCommitLog.Record(new NetworkDeltaCommit { Kind = CommitKind.ManualRoad, AdditionIndex = i + 1 });
        List<NetworkDeltaCommit> before = RoadNetworkCommitLog.GetCommits();
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(before[1].CommitId, RoadRules.Plain, out RevertResult result, out string refused), refused);
        Assert.Equal(before.Where(c => c != before[1]).Select(c => c.CommitId).Append(result.RevertCommitId), RoadNetworkCommitLog.GetCommits().Select(c => c.CommitId));
    }

    /// <summary>What a road's structures alone painted, in a zone no point of it reaches, goes with it whoever holds that zone.</summary>
    [Theory]
    [InlineData(Way.Host)]
    [InlineData(Way.Client)]
    [InlineData(Way.Joined)]
    public void GroundOnlyARoadsStructuresPaintedGoesBack(Way way)
    {
        TerrainComp[] zones = Beside(Edge, Near, true, true);
        var beside = new Vector2s(3, 0);
        TerrainComp under = _scope.RegisterHeightmap(beside, 64).m_terrainComp!;
        NetworkDeltaCommit road = RoadNetworkCommitLog.GetCommits()[1];
        const int vertex = 2000;
        under.m_modifiedPaint[vertex] = true;
        under.m_paintMask[vertex] = Heightmap.m_paintMaskPaved;
        under.Save();
        ZDO compiler = under.m_nview.GetZDO();
        var ground = new WrittenGround();
        ground.Add(vertex, new WrittenGround.Entry(0, RoadSpatialGrid.RoadNetworkVersion, new[] { road.AdditionIndex }, default, WrittenGround.Now(under)[vertex]));
        ground.Save(compiler);
        compiler.Set(RoadTerrainModifier.AppliedVersionHash, RoadSpatialGrid.RoadNetworkVersion);
        road.ReachedZones.Add(beside);
        TearUp(zones.Append(under).ToArray(), road.CommitId, false, way);
        Assert.False(under.m_modifiedPaint[vertex]);
    }

    /// <summary>A bridge that stands keeps its kit when a road is undone, whichever road chose it: since that road, or as it let the bridge be built.</summary>
    [Fact]
    public void AnUndoLeavesTheKitsOfTheBridgesThatStand()
    {
        SeedBaseNetwork();
        RoadCrossing since = new() { FromBank = new Vector2(104f, 40f), ToBank = new Vector2(110f, 40f) }, its = new() { FromBank = new Vector2(104f, 80f), ToBank = new Vector2(110f, 80f) };
        void Build(float z, params RoadCrossing[] crossings)
        {
            RoadSpatialGrid.PlannedPath road = MakePlan(new Vector2(100f, z), new Vector2(120f, z));
            RoadNetworkGenerator.AppendManualRoad(new[] { road }, crossings.ToList(), Array.Empty<RoadStairSpan>(), road.Points[0], RoadSpatialGrid.RoadNetworkVersion, RoadRules.Plain);
        }
        Build(60f, since, its);
        since.Kit = its.Kit = BridgeStructures.Kit.Undecided;
        try
        {
            RoadNetworkGenerator.ManualRoadRecordedForTests = () => its.Kit = BridgeStructures.Kit.WoodRail;
            Build(-60f);
        }
        finally { RoadNetworkGenerator.ManualRoadRecordedForTests = null; }
        since.Kit = BridgeStructures.Kit.Stone;
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.LatestRevertibleManualCommit()!.CommitId, RoadRules.Plain, out _, out string refused), refused);
        Assert.Equal((BridgeStructures.Kit.Stone, BridgeStructures.Kit.WoodRail), (since.Kit, its.Kit));
        // No road that is in holds the world's crossings.
        Assert.All(RoadNetworkCommitLog.GetCommits().Where(c => c.UndoSessionState != null),
            c => Assert.Null(typeof(RoadNetworkGenerator.ManualUndo).GetField("m_kits", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(c.UndoSessionState)));
    }

    /// <summary>A manual road along x from (100, z) to (120, z), with a staircase of one step at x 114.</summary>
    private static void BuildStaired(float z)
    {
        RoadSpatialGrid.PlannedPath road = MakePlan(new Vector2(100f, z), new Vector2(120f, z));
        var run = new StairRun { From = new Vector2(113f, z), To = new Vector2(115f, z), Width = 2f, Kit = StairKit.Stone };
        run.Pieces.Add(new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = StairKit.Stone.Stair, Position = new Vector3(114f, 40f, z), Staircase = run });
        run.Clearances.Add(new StairClearance(new Vector3(114f, 41f, z), new Vector3(1f, 1f, 1f), 90f, 40f));
        var plan = new StairPlan();
        plan.Pieces.Add(new StairPiece { Kind = StairPieceKind.Stair, Prefab = StairKit.Stone.Stair, Position = new Vector3(114f, 40f, z), YawDegrees = 90f });
        var append = new RoadNetworkGenerator.ManualAppend();
        append.WithFills.Add(road);
        append.Runs.Add((run, plan, StairKit.Stone));
        RoadNetworkGenerator.AppendManualRoad(new[] { road }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(), road.Points[0], RoadSpatialGrid.RoadNetworkVersion, RoadRules.Plain, append);
    }

    /// <summary>An undo is an append whose scope is its road's: the zones the bake, the clearing and the rocks looked at for the road are looked at
    /// again without it, those beyond its points alike (a tree next door over it, what it built and walks on to), also after a load.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUndoReachesWhatItsRoadReached(bool loaded)
    {
        SeedBaseNetwork();
        int before = RoadSpatialGrid.RoadNetworkVersion;
        var beyond = new Vector2s(5, 5);
        try
        {
            RoadNetworkGenerator.ManualRoadRecordedForTests = () => RoadSpatialGrid.AppendReaches(new[] { beyond });
            BuildStaired(90f); // a tree of the zone north of it, from z = 96 on, reaches over it
        }
        finally { RoadNetworkGenerator.ManualRoadRecordedForTests = null; }
        var road = RoadSpatialGrid.ZonesChangedSince(before)!.ToList();
        Assert.Contains(beyond, road);
        Assert.Contains(new Vector2s(1, 2), road);
        if (loaded) SaveAndLoad();
        int with = RoadSpatialGrid.RoadNetworkVersion;
        VegetationClearing.Load(with, road, with);
        Assert.True(RoadRockPolicy.StillFinished(ZoneSystem.GetZonePos(beyond), 10f, with));
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.LatestRevertibleManualCommit()!.CommitId, RoadRules.Plain, out _, out string refused), refused);
        RoadSpatialGrid.ZoneSet undone = RoadSpatialGrid.ZonesChangedSince(with)!;
        Assert.Empty(road.Where(z => !undone.Contains(z)));
        Assert.False(RoadRockPolicy.StillFinished(ZoneSystem.GetZonePos(beyond), 10f, with));
        Assert.All(road, z => Assert.False(VegetationClearing.IsCleared(z, RoadSpatialGrid.RoadNetworkVersion)));
    }

    /// <summary>An undone road's staircase is nowhere left: not among those a walk is looked for on, not in what a cut may take, and neither it
    /// nor its road in what a save kept of them, written ahead or not; the other stands in each. The history is saved with the network.</summary>
    [Fact]
    public void AnUndoneStaircaseIsNowhereLeft()
    {
        SeedBaseNetwork();
        BuildStaired(40f);
        BuildStaired(80f);
        float Floor(float z) => StairStructures.CutFloor(new Vector2(114f, z));
        List<StairRun> Walked() => StructurePlans.StairWalks().Near(new Vector2(114f, 60f), 40f).Select(w => w.run).ToList();
        RoadNetworkGenerator.SaveGlobalRoadData();
        int laid = RoadSpatialGrid.ReadLaidRoads().Count;
        Assert.Equal(2, Walked().Count);
        Assert.True(Floor(40f) > 0f && Floor(80f) > 0f);

        Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.LatestRevertibleManualCommit()!.CommitId, RoadRules.Plain, out _, out string refused), refused);
        Assert.Equal(40f, Assert.Single(Walked()).From.y);
        Assert.True(Floor(40f) > 0f);
        Assert.True(float.IsNegativeInfinity(Floor(80f)));
        RoadSpatialGrid.KeepLaid();
        StairStructures.KeepSaved();
        SaveAndLoad();
        Assert.Equal(40f, Assert.Single(StairStructures.Runs).From.y);
        Assert.Equal(laid - 1, RoadSpatialGrid.ReadLaidRoads().Count);
        Assert.Equal(3, RoadNetworkCommitLog.Count);
        Assert.Equal(40f, Assert.Single(Walked()).From.y);
    }

    /// <summary>What a search off the islands remembered of a structure goes with an undo: the next asks of the network as it is.</summary>
    [Fact]
    public void AnUndoLeavesNothingRememberedOfItsRoad()
    {
        SeedBaseNetwork();
        BuildStaired(40f);
        IslandMemos.For(WorldGenerator.instance!, RoadRules.OfNetwork).BridgeIsRoad.Set(1L, true);
        Assert.NotEqual(0, IslandMemos.Held(0));
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.LatestRevertibleManualCommit()!.CommitId, RoadRules.Plain, out _, out string refused), refused);
        Assert.Equal(0, IslandMemos.Held(0));
    }

    /// <summary>A zone whose other structure players took down is not built there again as a road's structures leave it: its record goes with the
    /// last structure planned there.</summary>
    [Fact]
    public void AnUndoDoesNotBringBackAnotherStructurePlayersTookDown()
    {
        SeedBaseNetwork();
        void Undo()
        {
            // Asked zone by zone: the plans of the whole world are not made for it.
            StructurePlans.InvalidatePlans();
            int plans = StructurePlans.Builds;
            Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.LatestRevertibleManualCommit()!.CommitId, RoadRules.Plain, out _, out string refused), refused);
            Assert.Equal(plans, StructurePlans.Builds);
        }
        BuildStaired(40f);
        BuildStaired(80f);
        var zone = new Vector2s(2, 1);
        StructurePlans.MarkSpawned(zone);
        Assert.False(StructurePlans.ZoneHasLivePieces(zone));
        Undo();
        Assert.True(StructurePlans.IsSpawned(zone));
        Undo();
        Assert.False(StructurePlans.IsSpawned(zone));
    }

    /// <summary>A history of another network is not kept: the save after the load writes the one begun.</summary>
    [Fact]
    public void AHistoryOfAnotherNetworkIsNotReadAgain()
    {
        Beside(Edge, Near, true, true);
        byte[] history = RoadNetworkCommitLog.Serialize();
        Beside(Near, Edge, true, true);
        RoadNetworkCommitLog.LoadOrBegin(history, null);
        Assert.Empty(RoadNetworkCommitLog.GetCommits());
        Assert.True(RoadNetworkCommitLog.CommitLogDirty);
    }

    /// <summary>A save of an unchanged network writes the road history only where that changed.</summary>
    [Fact]
    public void AnUnchangedHistoryIsNotWrittenAgain()
    {
        SeedBaseNetwork();
        BuildRoadAt(0f);
        SaveAndLoad();
        byte[] saved = RoadNetworkPersistence.SavedRecord(HistoryKey)!;
        var other = new byte[] { 1 };
        RoadNetworkPersistence.SetSavedRecord(HistoryKey, other);
        RoadLifecycleManager.OnPrepareSave();
        Assert.Equal(other, RoadNetworkPersistence.SavedRecord(HistoryKey));
        // Nor as the network is saved whole: from its first change on every save does.
        RoadNetworkGenerator.MarkNetworkDirty();
        RoadLifecycleManager.OnPrepareSave();
        Assert.Equal(other, RoadNetworkPersistence.SavedRecord(HistoryKey));
        RoadNetworkCommitLog.MarkDirty();
        RoadLifecycleManager.OnPrepareSave();
        Assert.Equal(saved, RoadNetworkPersistence.SavedRecord(HistoryKey));
        Assert.False(RoadNetworkCommitLog.CommitLogDirty);
        // A history begun anew is written over it.
        RoadNetworkCommitLog.Reset();
        RoadLifecycleManager.OnPrepareSave();
        RoadNetworkCommitLog.Load(RoadNetworkPersistence.SavedRecord(HistoryKey));
        Assert.Equal(0, RoadNetworkCommitLog.Count);
    }

    /// <summary>A world with a saved record this build could not read takes no undo, as it takes no road: the record is written back as it was, and
    /// what an undo took out of the network would come back with it.</summary>
    [Fact]
    public void AnUndoIsRefusedWhereASavedRecordIsKeptUnread()
    {
        SeedBaseNetwork();
        BuildRoadAt(0f);
        SaveAndLoad(() => RoadNetworkPersistence.SetSavedRecord("ProceduralRoads_StairRuns", new byte[] { 9, 9, 9, 9 }));
        Assert.NotEmpty(RoadNetworkPersistence.KeptRecords);
        string added = Assert.Throws<InvalidOperationException>(() => BuildRoadAt(8f)).Message;
        Assert.False(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.LatestRevertibleManualCommit()!.CommitId, RoadRules.Plain, out _, out string refused, force: true));
        Assert.Equal(added, refused);
        Assert.EndsWith("so roads can't be changed this session.", refused);
    }

    /// <summary>Peers at one version, of builds that read the same, are sent the same bytes, written once.</summary>
    [Fact]
    public void AChangeIsWrittenOnceForThePeersAtOneVersion()
    {
        SeedBaseNetwork();
        foreach (long uid in new[] { 2L, 3L, 4L }) JoinPeer(uid);
        SyncPump.Publish();
        SyncRpc.Sent.Clear();
        (int sent, int written) = (RoadNetworkSync.DeltasSent, RoadNetworkSync.DeltasWrittenForTests);
        BuildRoadAt(0f);
        SyncPump.Publish();
        Assert.Equal((sent + 3, written + 1), (RoadNetworkSync.DeltasSent, RoadNetworkSync.DeltasWrittenForTests));
        Assert.Single(SyncRpc.Sent.Select(s => Convert.ToBase64String(s.Package.GetArray())).Distinct());
    }

    /// <summary>A road is known by what is stored of it, whatever its label: one the history does not have, named like the road undone beside it, stands on
    /// in the record of laid roads and keeps its zone open. After a load as before it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARoadWithALabelOfItsOwnKeepsItsZoneWithoutTheHistory(bool saved)
    {
        Beside(null, null, true, true);
        Vector2s north = new(1, 0);
        NetworkCutoff.Forget();
        NetworkCutoff.SnapshotWorld(new[] { north });
        ZoneSystem.instance!.m_generatedZones.Add(north);
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing);
        NetworkCutoff.UseNewNetwork();
        AddRoad(new[] { new Vector2(34f, 20f), new Vector2(58f, 20f) }, 41f);
        NetworkDeltaCommit undone = RoadNetworkCommitLog.GetCommits().Single();
        RoadSpatialGrid.PlannedPath named = MakePlan(new Vector2(34f, -4f), new Vector2(58f, -4f));
        float length = RoadSpatialGrid.CommitAppendTracked(new[] { named }, RoadSpatialGrid.RoadNetworkVersion, recordCommit: false);
        RoadSpatialGrid.RecordLaid(new[] { named }, undone.Label, manual: true, length);
        RoadNetworkGenerator.MarkNetworkDirty();
        if (saved) { RoadNetworkGenerator.SaveNetworkCutoff(); SaveAndLoad(); }
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(undone.CommitId, RoadRules.Plain, out _, out string refused), refused);
        RoadTerrainModifier.ApplyRevertedZonesToLoaded();
        Assert.False(RoadTerrainModifier.HasPendingTerrainRevert(north));
        Assert.False(NetworkCutoff.Excludes(north));
        Vector2[] left = Assert.Single(RoadSpatialGrid.ReadLaidRoads()).Pieces.SelectMany(piece => piece).Select(p => new Vector2(p.x, p.z)).ToArray();
        Assert.Equal(-4f, left[0].y);
        // Nor does one missing from the record take out another that only shares some of its line.
        Assert.False(RoadSpatialGrid.ForgetLaid(new HashSet<Vector2>(left.Take(left.Length / 2)), length));
        Assert.Single(RoadSpatialGrid.ReadLaidRoads());
    }

    /// <summary>The zones either side of z = -32 at x = 64, explored before the network, whose own road runs through <paramref name="through"/>
    /// of them.</summary>
    private TerrainComp[] Explored(Vector2s[] through, bool leftAlone = true)
    {
        TerrainComp[] zones = Beside(null, null, true, true);
        foreach (Vector2s zone in through)
            RoadSpatialGrid.Commit(MakePlan(new Vector2(40f, zone.y * 74f + 20f), new Vector2(90f, zone.y * 74f + 20f)));
        RoadSpatialGrid.FinalizeRoadNetwork();
        NetworkCutoff.Forget();
        NetworkCutoff.SnapshotWorld(leftAlone ? new Vector2s[] { new(1, 0), new(1, -1) } : Array.Empty<Vector2s>());
        ZoneSystem.instance!.m_generatedZones.UnionWith(new Vector2s[] { new(1, 0), new(1, -1) });
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing);
        NetworkCutoff.UseNewNetwork();
        return zones;
    }

    /// <summary>Their ground with that road alone in it, had they not been explored.</summary>
    private TerrainSnapshot[] WithTheNetworksRoad(params Vector2s[] through)
    {
        TerrainComp[] zones = Explored(through, leftAlone: false);
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        RoadTerrainModifier.SweepUnstamped();
        return zones.Select(TerrainSnapshot.Of).ToArray();
    }

    /// <summary>A road undone before anybody came to the explored land it opened: a zone the network's own road runs through stays open and gets that
    /// road, the other is left alone again with nothing written.</summary>
    [Fact]
    public void LandNotWrittenBeforeTheUndoGetsOnlyTheNetworksRoad()
    {
        Vector2s north = new(1, 0), south = new(1, -1);
        TerrainSnapshot[] expected = WithTheNetworksRoad(north);
        TerrainComp[] zones = Explored(new[] { north });
        AddRoad(Edge, 41.2f);
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.GetCommits().Single().CommitId, RoadRules.Plain, out _, out string refused), refused);
        RoadTerrainModifier.ApplyRevertedZonesToLoaded();
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        RoadTerrainModifier.SweepUnstamped();
        Assert.Equal((false, true), (NetworkCutoff.Excludes(north), NetworkCutoff.Excludes(south)));
        for (int z = 0; z < zones.Length; z++) TerrainAssert.Unchanged(expected[z], zones[z]);
    }

    /// <summary>Explored land a road was built through is left alone again once the road is undone and its ground is as it was, but where a road
    /// that stands uses it, the network's own too, which stays there whole, or a bridge or staircase the road let be built stands. After a load as
    /// before it.</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    public void AnUndoLeavesTheExploredLandItsRoadOpenedAloneAgain(bool saved, bool bridge, bool networksOwn)
    {
        Vector2s north = new(1, 0), south = new(1, -1);
        Vector2s[] own = networksOwn ? new[] { north, south } : Array.Empty<Vector2s>();
        TerrainSnapshot[]? withOwn = networksOwn ? WithTheNetworksRoad(own) : null;
        TerrainComp[] zones = Explored(own);
        TerrainSnapshot[] expected = withOwn ?? zones.Select(TerrainSnapshot.Of).ToArray();
        bool closes = !bridge && !networksOwn;
        Assert.True(NetworkCutoff.Excludes(north) && NetworkCutoff.Excludes(south));
        AddRoad(Edge, 41.2f); // both zones
        AddRoad(new[] { new Vector2(34f, -4f), new Vector2(58f, -4f) }, 40.8f); // the north one
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        Assert.False(NetworkCutoff.Excludes(north) || NetworkCutoff.Excludes(south));
        if (bridge)
            Assert.NotNull(BuiltBridges.Store.Keep(new Vector2(50f, -50f), new Vector2(56f, -50f), 0,
                new[] { new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = "wood_floor", Position = new Vector3(53f, 40f, -50f) } }, Array.Empty<GroundPin>()));
        BuiltBridges.Store.Keep(new Vector2(500f, 500f), new Vector2(506f, 500f), 0,
            new[] { new StructurePiece { Kind = StructurePieceKind.StairStep, Prefab = "wood_floor", Position = new Vector3(503f, 40f, 500f) } }, Array.Empty<GroundPin>());
        int goneOver = StructurePlans.SitesGoneOverForTests;
        if (saved) { RoadNetworkGenerator.SaveNetworkCutoff(); SaveAndLoad(); }
        var hidden = Heightmap.s_heightmaps.ToList();
        Heightmap.s_heightmaps.Clear();
        int[] roads = RoadNetworkCommitLog.GetCommits().Select(c => c.CommitId).ToArray();
        void Undo(int road) => Assert.True(RoadNetworkCommitLog.TryRevertCommit(roads[road], RoadRules.Plain, out _, out string refused), refused);
        Undo(0);
        // The road undone leaves the history before its ground is back.
        while (RoadNetworkCommitLog.GetCommit(roads[0]) != null) RoadNetworkCommitLog.Record(new NetworkDeltaCommit { Kind = CommitKind.StagedIsland, AdditionIndex = 500 });
        if (saved) { RoadNetworkCommitLog.MarkDirty(); RoadNetworkCommitLog.Load(RoadNetworkCommitLog.Serialize()); }
        // Not before its ground is put back.
        Assert.False(NetworkCutoff.Excludes(south));
        Heightmap.s_heightmaps.AddRange(hidden);
        RoadTerrainModifier.ApplyRevertedZonesToLoaded();
        Assert.Equal((false, closes), (NetworkCutoff.Excludes(north), NetworkCutoff.Excludes(south)));
        Undo(1);
        Assert.Equal((!networksOwn, closes), (NetworkCutoff.Excludes(north), NetworkCutoff.Excludes(south)));
        // Only the pieces of a structure near them are gone over.
        Assert.Equal(bridge, StructurePlans.SitesGoneOverForTests > goneOver);
        for (int z = 0; z < zones.Length; z++) TerrainAssert.Unchanged(expected[z], zones[z]);
        if (networksOwn) Assert.Empty(PlayerChanges.Zones(own, PlayerChanges.CompilerIsPlayers)); // the same road again is asked about by nobody
    }

    /// <summary>What is undone while a package is on its way to a peer goes after it as one change from the network it leaves the peer at; a
    /// peer that asks for the network again meanwhile is sent it whole then, or told that it is gone.</summary>
    [Fact]
    public void AnUndoWaitsForThePackageOnItsWayToAPeer()
    {
        var left = Beside(null, null, true, false).Select(TerrainSnapshot.Of).ToArray();
        TerrainComp[] zones = Beside(Edge, Near, true, false);
        var loaded = Heightmap.s_heightmaps.ToList();
        Heightmap.s_heightmaps.Clear();
        SyncRpc.Slow.Add(2);
        FirstPeer();
        foreach (int road in new[] { 1, 0 })
        {
            Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.GetCommits()[road].CommitId, RoadRules.Plain, out _, out string refused), refused);
            SyncPump.Publish();
        }
        int newest = RoadSpatialGrid.RoadNetworkVersion;
        Assert.Single(SyncRpc.Sent);
        SyncRpc.Slow.Clear();
        ZNet.instance.RunRoutines(); SyncPump.Deliver();
        Assert.Equal(2, SyncRpc.Sent.Count);

        SyncRpc.Slow.Add(2);
        RoadNetworkSync.PeerLeft(2);
        SyncPump.Publish();
        Assert.Equal(3, SyncRpc.Sent.Count);
        Assert.True(RoadNetworkSync.HandleServerRequest(2, new ZPackage(RoadNetworkSync.ResyncRequestPackage(1))));
        SyncPump.Deliver();
        Assert.Equal(3, SyncRpc.Sent.Count);
        SyncRpc.Slow.Clear();
        ZNet.instance.RunRoutines(); SyncPump.Deliver();
        Assert.Equal(4, SyncRpc.Sent.Count);
        byte[][] packages = SyncRpc.Sent.Select(s => s.Package.GetArray()).ToArray();
        Assert.Equal(packages[2], packages[3]);
        RoadNetworkSync.ClockSeconds = () => 1e6;
        Assert.True(RoadNetworkSync.HandleServerRequest(2, new ZPackage(RoadNetworkSync.ResyncRequestPackage(1))));
        RoadNetworkSync.Gone();
        SyncPump.Deliver();
        Assert.Equal(5, SyncRpc.Sent.Count);
        byte[] gone = SyncRpc.Sent[4].Package.GetArray();

        BecomeClient();
        Assert.True(RoadNetworkSync.Receive(new ZPackage(packages[0])));
        Assert.True(RoadNetworkSync.Receive(new ZPackage(packages[1])));
        Assert.Equal(newest, RoadSpatialGrid.RoadNetworkVersion);
        Heightmap.s_heightmaps.AddRange(loaded);
        RoadTerrainModifier.ApplyRevertedZonesToLoaded();
        for (int z = 0; z < zones.Length; z++) TerrainAssert.Unchanged(left[z], zones[z]);
        RoadNetworkSync.Receive(new ZPackage(gone));
        Assert.False(RoadLifecycleManager.HasNetwork);
    }

    /// <summary>Peers are sent the copy of a network with no road left as any other, so none keeps the one with its last road.</summary>
    [Fact]
    public void ANetworkWithNoRoadLeftIsSentAsAnyOther()
    {
        SeedBaseNetwork();
        JoinPeer(7);
        RoadTopology Copy(params RoadTopology.SourcePoint[] points) => RoadTopology.Build(1 + points.Length, RoadRide.Reach, points,
            Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>());
        RoadTopology with = Copy(MakeRoadPoints(new Vector2(0f, 0f), new Vector2(20f, 0f)).ToArray()), none = Copy();
        RoadTopologyService.SubscribePeerForTests(7, with.Hash);
        var sent = new List<long>();
        RoadTopologyService.OnDataSentForTests = (peer, _, _) => sent.Add(peer);
        RoadTopologyService.DispatchForTests(with, none);
        Assert.Equal(new[] { 7L }, sent);
        Assert.Equal(0, RoadTopology.Deserialize(none.Bytes)!.PointCount);
    }

    /// <summary>A road just south of the border at z = -32, reaching over it, and one north of it.</summary>
    private static readonly Vector2[] Edge = { new(30f, -32.5f), new(70f, -32.5f) }, Near = { new(34f, -18f), new(46f, -21f), new(58f, -18f) };

    /// <summary>Hills of a metre or two on a slope, both ways.</summary>
    private sealed class Rolling : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => Mathf.Abs(wx) > 500f || Mathf.Abs(wy) > 500f ? 0f
            : 80f - wy * 0.1f - wx * 0.03f + 0.9f * Mathf.Sin(wx * 0.33f + 1f) * Mathf.Cos(wy * 0.41f) + 0.5f * Mathf.Sin(wx * 0.9f + wy * 0.7f);
        public override Heightmap.Biome GetBiome(float wx, float wy, float oceanLevel = 0.02f, bool waterAlwaysOcean = false) => Heightmap.Biome.Meadows;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => 4243;
    }

    /// <summary>On hilly ground, where a road's bank ends in the bank of the road beside it: digging there, nearer that other road, is on
    /// that road. It refuses nothing, and forced or not it stays as deep as it was dug, in the ground as the other road alone leaves it.
    /// Ground the one write for both left as it was stays so.</summary>
    [Theory]
    [InlineData(false, false, Way.Host)]
    [InlineData(true, false, Way.Host)]
    [InlineData(true, true, Way.Host)]
    [InlineData(false, false, Way.Client)]
    [InlineData(true, false, Way.Client)]
    public void DiggingWhereTwoBanksMeetIsOnTheNearerRoad(bool writtenTogether, bool forced, Way way)
    {
        _scope.WithWorld(new Rolling());
        Vector2[] edge = { new(30f, -32f), new(48f, -32.4f), new(56f, -31f), new(70f, -24f) };
        Vector2[] near = { new(34f, -18f), new(43f, -22.5f), new(47f, -23.5f), new(50f, -21f), new(58f, -12f) };
        var bare = Beside(null, null, true, true).Select(TerrainSnapshot.Of).ToArray();
        void Digging(TerrainComp[] zones) { Dig(zones, new Vector2(42f, -31f)); Dig(zones, new Vector2(46f, -31f)); }
        TerrainComp[] alone = Beside(edge, null, true, true, planned: true);
        var laid = alone.Select(TerrainSnapshot.Of).ToArray();
        Digging(alone);
        var digging = ChangedSince(laid, alone);
        TerrainComp[] zones = Beside(edge, near, writtenTogether, true, planned: true);
        var written = ChangedSince(bare, zones);
        Assert.Contains(ChangedSince(laid, zones), digging.Contains); // the near road's bank is in the ground dug
        Digging(zones);
        Build(new Vector3(44f, WorldGenerator.instance.GetHeight(44f, -31f), -31f)); // and what stands there
        int last = RoadNetworkCommitLog.LatestRevertibleManualCommit()!.CommitId;
        Assert.Equal(0, RoadNetworkCommitLog.EarthworksOn(last, out _));
        TearUp(zones, last, forced, way);
        for (int z = 0; z < zones.Length; z++)
            for (int i = 0; i < zones[z].m_levelDelta.Length; i++)
                if (written.Contains(VertexAt(zones[z], i)))
                {
                    Assert.Equal(alone[z].m_levelDelta[i], zones[z].m_levelDelta[i], 4);
                    Assert.Equal(alone[z].m_paintMask[i], zones[z].m_paintMask[i]);
                }
    }

    /// <summary>A zone of a saved world, two roads 9 m apart written at once and a player's digging along the first, where the
    /// second one's bank ends in the first one's: the second is torn up, and the digging stays as deep as it was. In one of them the
    /// square the game marks round the digging ends on the second road's own ground. What is changed there, however little, refuses it.</summary>
    [Theory]
    [InlineData("undo-beside-a-road")]
    [InlineData("undo-marked-unchanged")]
    public void ASavedWorldsRoadIsTornUpBesideTheDiggingOnAnother(string world)
    {
        var saved = RecordFixture.Read(world);
        _scope.WithWorld(new SavedGround());
        (float[] height, TerrainComp zone, WrittenGround.Vertex[] written) Torn(bool dug)
        {
            Beside(null, null, true, true);
            Heightmap.s_heightmaps.RemoveAt(1);
            ZDO metadata = ZDOMan.instance.m_objectsByID.Values.Single(z => z.GetPrefab() == RoadNetworkPersistence.MetadataPrefabName.GetStableHashCode());
            TerrainComp zone = Heightmap.s_heightmaps[0].m_terrainComp!;
            ZDO compiler = zone.m_nview.GetZDO();
            foreach (var record in saved)
                (record.Key is "TCData" or "ProceduralRoads_GroundBefore" ? compiler : metadata).Set(record.Key.GetStableHashCode(), record.Value);
            RoadNetworkGenerator.ResetData(); RoadNetworkPersistence.Reset();
            Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
            RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
            compiler.Set(RoadTerrainModifier.AppliedVersionHash, RoadSpatialGrid.RoadNetworkVersion);
            WrittenGround.Vertex[] now = WrittenGround.Saved(compiler)!, written = (WrittenGround.Vertex[])now.Clone();
            foreach (var at in WrittenGround.Read(compiler)!.At) written[at.Key] = at.Value[at.Value.Count - 1].After;
            Set(zone, dug ? now : written);
            NetworkDeltaCommit last = RoadNetworkCommitLog.LatestRevertibleManualCommit()!;
            Assert.Equal(0, RoadNetworkCommitLog.EarthworksOn(last.CommitId, out _));
            foreach (var (level, dirt) in new[] { (-0.5f, 0f), (-0.001f, 0f), (0f, 1f / 255f) })
            {
                WrittenGround.Vertex[] standing = WrittenGround.Now(zone);
                int on = At(zone, 47, -26);
                zone.m_modifiedHeight[on] = zone.m_modifiedPaint[on] = true;
                zone.m_levelDelta[on] += level;
                zone.m_paintMask[on] = new Color(dirt, 0f, 0f, 1f);
                zone.Save();
                Assert.Equal(1, RoadNetworkCommitLog.EarthworksOn(last.CommitId, out Vector2 at));
                Assert.Equal(new Vector2(47f, -26f), at);
                Assert.False(RoadNetworkCommitLog.TryRevertCommit(last.CommitId, RoadRules.Plain, out _, out _));
                Set(zone, standing);
            }
            Assert.True(RoadNetworkCommitLog.TryRevertCommit(last.CommitId, RoadRules.Plain, out _, out string refused), refused);
            return (zone.m_levelDelta.Zip(zone.m_smoothDelta, (l, s) => l + s).ToArray(), zone, dug ? written : now);
        }
        var clean = Torn(false);
        var kept = Torn(true);
        WrittenGround.Vertex[] dug = clean.written, before = kept.written;
        int deep = 0;
        for (int i = 0; i < dug.Length; i++)
        {
            float depth = dug[i].Level + dug[i].Smooth - before[i].Level - before[i].Smooth;
            if (depth < -0.2f) deep++;
            Assert.Equal(clean.height[i] + depth, kept.height[i], 3);
            Color was = clean.zone.m_paintMask[i], now = kept.zone.m_paintMask[i];
            if (!dug[i].SamePaint(before[i])) Assert.Equal(dug[i].Paint, now);
            else Assert.Equal((was.r, was.g, was.b), (now.r, now.g, now.b));
        }
        Assert.True(deep > 10);
    }

    /// <summary>Ground whose paint a tear-up takes away shows the generator's again, with how much grows there: a road that stays and is laid
    /// again over it, and one painted there later, leave it as where the road torn up never was.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void PaintAfterATearUpGrowsAsWhereTheRoadNeverWas(bool another, bool byAnotherPeer)
    {
        Vector2[] across = { new(34f, -18f), new(48f, -32f), new(58f, -18f) };
        TerrainComp[] Generated()
        {
            TerrainComp[] zones = Beside(null, null, true, true);
            foreach (TerrainComp tc in zones)
            {
                Heightmap hmap = tc.m_hmap;
                hmap.m_buildData = new HeightmapBuilder.HMBuildData(hmap.transform.position, hmap.m_width, hmap.m_scale, false, WorldGenerator.instance)
                {
                    m_baseMask = Enumerable.Range(0, tc.m_paintMask.Length).Select(i => new Color(0f, 0f, 0f, i % 3 == 0 ? 0.6f : 1f)).ToArray()
                };
                for (int i = 0; i < tc.m_paintMask.Length; i++) if (!tc.m_modifiedPaint[i]) tc.m_paintMask[i] = hmap.m_buildData.m_baseMask[i];
            }
            if (another) AddRoad(Edge, 41.2f);
            return zones;
        }
        Color[][] Paint(TerrainComp[] zones)
        {
            RoadTerrainModifier.ApplyAdditionsToLoadedZones();
            return zones.Select(tc => tc.m_paintMask.Select((paint, i) => tc.m_modifiedPaint[i] ? paint : tc.m_hmap.m_buildData!.m_baseMask[i]).ToArray()).ToArray();
        }
        Color[][] without = Paint(Generated());
        TerrainComp[] zones = Generated();
        AddRoad(across, 40.8f);
        Color[][] once = Paint(zones);
        Assert.NotEqual(without[0], once[0]);
        TearUp(zones, RoadNetworkCommitLog.LatestRevertibleManualCommit()!.CommitId, false, Way.Host);
        Assert.Equal(without, Paint(zones));
        if (another) return;
        // Told of it by another peer that put the ground back, the game takes the mark off here and leaves the colour (TerrainComp.Load).
        if (byAnotherPeer)
            for (int z = 0; z < zones.Length; z++)
                for (int i = 0; i < once[z].Length; i++) if (!zones[z].m_modifiedPaint[i]) zones[z].m_paintMask[i] = once[z][i];
        AddRoad(across, 40.8f);
        Assert.Equal(once, Paint(zones));
    }

    /// <summary>The game's tools mark every vertex in their reach, level the smoothing in and paint over with what its texture holds, also where
    /// nothing changes. That is no player's work: it refuses no undo, is not counted, and the ground goes back as without
    /// it, also where the marks come while forced undos of a road dug before wait for the zone's owner.</summary>
    [Theory]
    [InlineData(true, false, Way.Host)]
    [InlineData(false, false, Way.Host)]
    [InlineData(true, false, Way.Client)]
    [InlineData(false, false, Way.Client)]
    [InlineData(true, true, Way.Host)]
    [InlineData(false, true, Way.Host)]
    public void MarksOnGroundThatDidNotChangeAreNoPlayersWork(bool writtenTogether, bool waiting, Way way)
    {
        void Same(TerrainComp[] want, TerrainComp[] zones)
        {
            for (int z = 0; z < zones.Length; z++)
                for (int i = 0; i < zones[z].m_levelDelta.Length; i++)
                {
                    Assert.Equal(want[z].m_levelDelta[i] + want[z].m_smoothDelta[i], zones[z].m_levelDelta[i] + zones[z].m_smoothDelta[i], 4);
                    Color a = want[z].m_modifiedPaint[i] ? want[z].m_paintMask[i] : default, b = zones[z].m_modifiedPaint[i] ? zones[z].m_paintMask[i] : default;
                    Assert.InRange(Mathf.Max(Mathf.Abs(a.r - b.r), Mathf.Max(Mathf.Abs(a.g - b.g), Mathf.Abs(a.b - b.b))), 0f, 0.002f);
                }
        }
        TerrainComp[] bare = Beside(null, null, writtenTogether, true), alone = Beside(Edge, null, writtenTogether, true);
        TerrainComp[] zones = Beside(Edge, Near, writtenTogether, true);
        int first = RoadNetworkCommitLog.GetCommits()[0].CommitId, last = RoadNetworkCommitLog.GetCommits()[1].CommitId;
        Mark(zones);
        Assert.Equal((0, 0), (RoadNetworkCommitLog.EarthworksOn(first, out _), RoadNetworkCommitLog.EarthworksOn(last, out _)));
        if (!waiting)
        {
            TearUp(zones, last, false, way);
            Same(alone, zones);
            return;
        }
        int dug = At(zones[0], 46, -20);
        zones[0].m_levelDelta[dug] -= 1f;
        zones[0].m_paintMask[dug] = Heightmap.m_paintMaskDirt;
        zones[0].Save();
        foreach (int road in new[] { last, first })
        {
            foreach (TerrainComp tc in zones) tc.m_nview.GetZDO().SetOwner(2);
            Assert.True(RoadNetworkCommitLog.TryRevertCommit(road, RoadRules.Plain, out RevertResult result, out string refused, force: road == last), refused);
            Assert.Equal(road == last ? 1 : 0, result.Earthworks);
            foreach (TerrainComp tc in zones) tc.m_nview.GetZDO().SetOwner(ZDOMan.GetSessionID());
            Mark(zones);
        }
        RoadTerrainModifier.ApplyRevertedZonesToLoaded();
        Same(bare, zones);
    }

    /// <summary>As the game's tools leave ground they change nothing of (TerrainComp.LevelTerrain, PaintCleared).</summary>
    private static void Mark(TerrainComp[] zones)
    {
        static float Read(float channel) => Mathf.Round(channel * 255f) / 255f;
        foreach (TerrainComp tc in zones)
        {
            for (int i = 0; i < tc.m_levelDelta.Length; i++)
            {
                Color shown = tc.m_modifiedPaint[i] ? tc.m_paintMask[i] : Heightmap.m_paintMaskNothing;
                (tc.m_levelDelta[i], tc.m_smoothDelta[i]) = (tc.m_levelDelta[i] + tc.m_smoothDelta[i], 0f);
                tc.m_paintMask[i] = new Color(Read(shown.r), Read(shown.g), Read(shown.b), Read(shown.a));
                tc.m_modifiedHeight[i] = tc.m_modifiedPaint[i] = true;
            }
            tc.Save();
        }
    }

    private static void Set(TerrainComp zone, WrittenGround.Vertex[] to)
    {
        for (int i = 0; i < to.Length; i++)
            (zone.m_modifiedHeight[i], zone.m_levelDelta[i], zone.m_smoothDelta[i], zone.m_modifiedPaint[i], zone.m_paintMask[i]) =
                (to[i].Modified, to[i].Level, to[i].Smooth, to[i].Painted, to[i].Paint);
        zone.Save();
    }

    /// <summary>Ground near the saved world's, with its seed.</summary>
    private sealed class SavedGround : WorldGenerator
    {
        public override float GetHeight(float wx, float wy) => 83f;
        public override void GetRiverWeight(float wx, float wy, out float weight, out float width) { weight = 0f; width = 0f; }
        public override int GetSeed() => "UndoTestA".GetStableHashCode();
    }

    /// <summary>A world with these two roads (null: not built), level or, <paramref name="planned"/>, following the ground, through the zones either side of z = -32 at x = 64, its ground
    /// written once for both, or for each as it is built.</summary>
    private TerrainComp[] Beside(Vector2[]? first, Vector2[]? second, bool writtenTogether, bool firstRoads, bool planned = false)
    {
        RoadNetworkGenerator.Reset(); RoadTerrainModifier.ResetForWorld(); RoadNetworkCommitLog.Reset(); Heightmap.s_heightmaps.Clear();
        _scope.WithZdos();
        ZNet.instance.Server = true;
        KnowLocations(true);
        RoadNetworkGenerator.MarkLocationsReady();
        RoadNetworkPersistence.EnsureMetadataInstance();
        if (!firstRoads)
        {
            RoadSpatialGrid.Commit(MakePlan(new Vector2(-40f, 100f), new Vector2(40f, 100f)));
            RoadSpatialGrid.FinalizeRoadNetwork();
            RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        }
        var zones = new[] { new Vector2s(1, 0), new Vector2s(1, -1) }.Select(z => _scope.RegisterHeightmap(z, 64).m_terrainComp!).ToArray();
        Dig(zones, new Vector2(54f, -32f)); // before either road
        Dig(zones, new Vector2(40f, -19f));
        foreach (var (line, height) in new[] { (first, 41.2f), (second, 40.8f) })
        {
            if (line == null) continue;
            AddRoad(line, height, planned);
            if (!writtenTogether) RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        }
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        return zones;
    }

    private static void AddRoad(Vector2[] line, float height, bool planned = false, float length = 30f)
    {
        var points = line.Zip(line.Skip(1), (a, b) => MakePlan(a, b).Points).SelectMany(p => p).Distinct().ToList();
        var road = planned ? RoadSpatialGrid.PlanRoadPath(line.ToList(), 4f, WorldGenerator.instance, RoadRules.Plain)!
            : new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => height), 4f, length, false);
        RoadNetworkGenerator.AppendManualRoad(new[] { road }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(), points[0], RoadSpatialGrid.RoadNetworkVersion, RoadRules.Plain);
    }

    private void FirstPeer(PeerFormat? says = null)
    {
        RoadNetworkSync.Reset();
        _modded.Clear(); ZNet.instance.Peers.Clear(); SyncRpc.Sent.Clear();
        JoinPeer(2, says);
        SyncPump.Publish();
    }

    /// <summary>This peer as a client that was sent nothing yet.</summary>
    private static void BecomeClient()
    {
        ZNet.instance.Server = false;
        KnowLocations(false);
        RoadNetworkGenerator.ResetData(); RoadNetworkPersistence.Reset(); RoadTerrainModifier.ResetForWorld(); RoadNetworkCommitLog.Reset();
        RoadNetworkSync.Reset();
    }

    private static void SaveAndLoad()
    {
        RoadNetworkGenerator.SaveGlobalRoadData();
        RoadNetworkGenerator.ResetData(); RoadNetworkPersistence.Reset(); RoadTerrainModifier.ResetForWorld(); RoadNetworkCommitLog.Reset();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
    }

    /// <summary>A world without locations, whose index the server has built; the game tells a client of none, so its source has nothing
    /// to give.</summary>
    private static void KnowLocations(bool server)
    {
        RoadLocationProtection.Source = server ? () => Array.Empty<RoadLocationProtection.Footprint>() : () => null;
        RoadLocationProtection.Reset();
    }

    /// <summary>Whose the ground is as a road is torn up: the host's; nobody's until the world was saved and loaded; a client's that is
    /// sent the change, or missed it and asks for the network; or that of one who joins after it.</summary>
    public enum Way { Host, Loaded, Client, Missed, Joined }

    /// <summary>Tears a road up, and lets the peer whose ground it is put the zones back. Whether it was sent the network whole.</summary>
    private bool TearUp(TerrainComp[] zones, int commit, bool forced, Way way)
    {
        bool whole = false;
        var loaded = Heightmap.s_heightmaps.ToList();
        if (way != Way.Host) Heightmap.s_heightmaps.Clear();
        if (way >= Way.Client) FirstPeer();
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit, RoadRules.Plain, out _, out string refused, forced), refused);
        if (way == Way.Loaded) SaveAndLoad();
        if (way >= Way.Client)
        {
            if (way == Way.Joined) RoadNetworkSync.PeerLeft(2);
            SyncPump.Publish();
            if (way == Way.Missed)
            {
                Assert.True(RoadNetworkSync.HandleServerRequest(2, new ZPackage(RoadNetworkSync.ResyncRequestPackage(1))));
                SyncPump.Deliver();
            }
            byte[] had = SyncRpc.Sent[0].Package.GetArray(), sent = SyncRpc.Sent[SyncRpc.Sent.Count - 1].Package.GetArray();
            whole = way != Way.Client || RoadNetworkSync.DeltasSent == 0;
            BecomeClient();
            if (way != Way.Joined) Assert.True(RoadNetworkSync.Receive(new ZPackage(had)));
            Assert.True(RoadNetworkSync.Receive(new ZPackage(sent)));
        }
        if (way != Way.Host) Heightmap.s_heightmaps.AddRange(loaded);
        RoadTerrainModifier.ApplyRevertedZonesToLoaded();
        Assert.All(zones, tc => Assert.False(RoadTerrainModifier.HasPendingTerrainRevert(ZoneSystem.GetZone(tc.m_hmap.transform.position))));
        return whole;
    }

    private static List<Vector2> ChangedSince(TerrainSnapshot[] before, TerrainComp[] zones) =>
        zones.SelectMany((tc, z) => before[z].ChangesIn(tc).Select(c => new Vector2(c.X, c.Z))).ToList();

    private static readonly Vector2[] Diggings = { new(42f, -31f), new(46f, -30f), new(46f, -31f) };

    /// <summary>The zones either side of z = -32 at x = 64, with a paved road through them, 1.2 m up, dug at <see cref="Diggings"/>;
    /// <paramref name="second"/> the line of another road that bends down beside it.</summary>
    private TerrainComp[] DugRoad(out Vector2[] second)
    {
        RoadNetworkGenerator.MarkLocationsReady();
        RoadSpatialGrid.Commit(MakePlan(new Vector2(30f, -32f), new Vector2(70f, -30f), height: 41.2f));
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        var zones = new[] { new Vector2s(1, 0), new Vector2s(1, -1) }.Select(z => _scope.RegisterHeightmap(z, 64).m_terrainComp!).ToArray();
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        foreach (Vector2 at in Diggings) Dig(zones, at);
        second = new[] { new Vector2(34f, -18f), new Vector2(42f, -23f), new Vector2(48f, -26f), new Vector2(52f, -24f), new Vector2(58f, -12f) }
            .Zip(new[] { new Vector2(42f, -23f), new Vector2(48f, -26f), new Vector2(52f, -24f), new Vector2(58f, -12f) }, (a, b) => MakePlan(a, b).Points).SelectMany(p => p).ToArray();
        return zones;
    }

    private static void BuildSecondRoad(Vector2[] line)
    {
        var points = line.ToList();
        var road = new RoadSpatialGrid.PlannedPath(points, points.ConvertAll(_ => 41.6f), 4f, 30f, false);
        RoadNetworkGenerator.AppendManualRoad(new[] { road }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(), points[0], RoadSpatialGrid.RoadNetworkVersion, RoadRules.Plain);
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
    }

    // ---- A Construction Yard on the roads' ground ----

    private static ZDO Yard(Vector2 at)
    {
        ZDO yard = ZDOMan.instance.CreateNewZDO(new Vector3(at.x, 41f, at.y), 0);
        yard.SetPrefab(RoadSupplies.PrefabHash);
        yard.Set(ZDOVars.s_creator, 77L);
        yard.Set(RoadSupplies.TokenHash, PlayerRoadLedger.AddYard("player:77", 77L, yard.GetPosition()));
        return yard;
    }

    /// <summary>A yard paints via a live TerrainModifier and never writes saved terrain: a road beside or under it
    /// tears up cleanly, ignores temporary live yard dirt in its faded edge, and player builds/paint beside it stay protected.</summary>
    [Fact]
    public void AStandingYardNeverPollutesSavedTerrainOrBlocksRevertWhilePlayerWorkStaysProtected()
    {
        var bare = Beside(null, null, true, true).Select(TerrainSnapshot.Of).ToArray();
        var at = new Vector2(44f, -31f);
        ZDO yard = Yard(at);

        // Slim last-stake Road Yard paints zero terrain dirt, so a nearby road writes and reverts cleanly.
        TerrainComp[] withYard = Beside(Edge, null, true, true);
        int commit = RoadNetworkCommitLog.GetCommits()[0].CommitId;
        Assert.Equal(0, RoadNetworkCommitLog.EarthworksOn(commit, out _));

        // Standing yard itself does NOT block tearing up the road, and ground returns to bare cleanly.
        TearUp(withYard, commit, false, Way.Host);
        for (int z = 0; z < withYard.Length; z++) TerrainAssert.Unchanged(bare[z], withYard[z]);

        // A player's own building beside the yard still blocks tearing up a road there.
        TerrainComp[] withWall = Beside(Edge, null, true, true);
        int commit2 = RoadNetworkCommitLog.GetCommits()[0].CommitId;
        ZDO wall = ZDOMan.instance.CreateNewZDO(new Vector3(45f, 41f, -31f), 0);
        wall.SetPrefab("wood_wall".GetStableHashCode());
        wall.Set(ZDOVars.s_creator, 77L);
        Assert.False(RoadNetworkCommitLog.TryRevertCommit(commit2, RoadRules.Plain, out RevertResult refused, out string refusal));
        Assert.Equal((1, new Vector2(45f, -31f)), (refused.Pieces, refused.PiecesAt));
        Assert.Equal(RoadNetworkCommitLog.BuiltOnText, refusal);
        Assert.NotNull(yard);
        Assert.NotEmpty(withWall);
    }

    /// <summary>As a pickaxe: 0.5 m down within 1.5 m, dirt within 2.5 m, in every zone that holds the vertex.</summary>
    private static void Dig(TerrainComp[] zones, Vector2 at)
    {
        foreach (TerrainComp tc in zones)
        {
            for (int i = 0; i < tc.m_levelDelta.Length; i++)
            {
                float d = Vector2.Distance(VertexAt(tc, i), at);
                if (d <= 1.5f) { tc.m_modifiedHeight[i] = true; tc.m_levelDelta[i] -= 0.5f; }
                if (d <= 2.5f) { tc.m_modifiedPaint[i] = true; tc.m_paintMask[i] = Heightmap.m_paintMaskDirt; }
            }
            tc.Save();
        }
    }

    private static int At(TerrainComp tc, int x, int z) =>
        (z - (int)tc.m_hmap.transform.position.z + 32) * 65 + x - (int)tc.m_hmap.transform.position.x + 32;

    private static Vector2 VertexAt(TerrainComp tc, int i) =>
        new(tc.m_hmap.transform.position.x + i % 65 - 32, tc.m_hmap.transform.position.z + i / 65 - 32);

    [Fact]
    public async System.Threading.Tasks.Task TheWholeNetworkGoesToAtMostOnePeerPerTick()
    {
        SeedBaseNetwork();
        JoinPeer(10); JoinPeer(11); JoinPeer(12);
        RoadNetworkSync.Publish();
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
        // Zone (2, 0) centred at (128, 0) is loaded and written when the manual road is appended, and NOT loaded when it is reverted.
        Vector2s unloadedZone = new(2, 0);
        RoadSpatialGrid.PlannedPath road = MakePlan(new Vector2(128f, -10f), new Vector2(128f, 10f), height: 41.5f);
        RoadNetworkGenerator.AppendManualRoad(new[] { road }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            road.Points[0], v0, RoadRules.Plain);
        Heightmap hm = _scope.RegisterHeightmap(unloadedZone, 64);
        TerrainComp tc = hm.m_terrainComp!;
        int roadIdx = (0 + 32) * 65 + (0 + 32); // at (128, 0) directly on the road
        int playerIdx = (24 + 32) * 65 + (24 + 32);
        tc.m_modifiedHeight[playerIdx] = true; tc.m_levelDelta[playerIdx] = 2.25f;
        var before = TerrainSnapshot.Of(tc);
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        Assert.Equal(1.5f, tc.m_levelDelta[roadIdx], 3);
        Heightmap.s_heightmaps.Remove(hm);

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

        // Later, the zone loads and its compiler comes alive.
        Heightmap.s_heightmaps.Add(hm);
        Assert.True(tc.Load());
        RoadTerrainModifier.OnTerrainCompilerReady(tc);
        Assert.False(RoadTerrainModifier.HasPendingTerrainRevert(unloadedZone));
        TerrainAssert.Unchanged(before, tc);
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

        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.PlannedPath manual = MakePlan(new Vector2(110f, 0f), new Vector2(210f, 0f), height: 41f);
        RoadNetworkGenerator.AppendManualRoad(new[] { manual }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            manual.Points[0], v0, RoadRules.Plain);
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        Assert.True(hm2.m_terrainComp!.m_modifiedHeight[centerIdx] && hm3.m_terrainComp!.m_modifiedHeight[centerIdx]);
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
        int owed = commit.ReachedZones.Count;
        var console = new Terminal();
        ManualRoadCommands.ExecuteUndo(new Terminal.ConsoleEventArgs("road_undo last", console));
        // What is still to be put back, as it is all done over the frames to come.
        string said = Assert.Single(console.Output);
        Assert.Contains("20 ", said);
        Assert.Contains("15 plant(s)", said);
        Assert.Contains("0 rock(s)", said);
        Assert.Contains($"{owed} zone(s)", said);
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

    /// <summary>A world saved with a road's tear-up part way through its frames saves no piece of that road, and its
    /// vegetation back: the network saved with them has no such road, and the queues are held in memory only.</summary>
    [Fact]
    public void AWorldSavedWhileARoadIsBeingTornUpHoldsNoneOfItsPieces()
    {
        SeedBaseNetwork();
        ZNetScene.instance.AddPrefab("Beech1");
        ZNetScene.instance.AddPrefab("wood_floor");
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadSpatialGrid.PlannedPath manual = MakePlan(new Vector2(110f, 0f), new Vector2(210f, 0f), height: 40f);
        RoadNetworkGenerator.AppendManualRoad(new[] { manual }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            manual.Points[0], RoadSpatialGrid.RoadNetworkVersion, RoadRules.Plain);
        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());
        int floorHash = "wood_floor".GetStableHashCode(), beechHash = "Beech1".GetStableHashCode();
        var pieces = new List<ZDO>();
        for (int i = 0; i < 40; i++)
        {
            var pos = new Vector3(115f + i * 2f, 40f, 0f);
            ZDO zdo = ZDOMan.instance.CreateNewZDO(pos, floorHash);
            zdo.Set(StructurePlans.MarkerHash, 1);
            pieces.Add(zdo);
            commit.BuiltPieces.Add(new StructurePieceRef("wood_floor", pos));
        }
        for (int i = 0; i < 15; i++)
            Assert.True(RoadNetworkCommitLog.RecordClearedVegetation(beechHash, new Vector3(120f + i * 4f, 40f, 2f), Quaternion.identity,
                Vector3.one, false, Quaternion.identity, new ZDOID(7L, (uint)(100 + i))));

        RoadNetworkCommitLog.PacedUndoEnabled = true;
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit.CommitId, RoadRules.Plain, out _, out string err), err);
        RoadNetworkCommitLog.TickUndoRollout();
        Assert.True(RoadNetworkCommitLog.HasPendingUndoRollout);
        Assert.Contains(pieces, z => !ZDOMan.instance.DestroyQueue.Contains(z));

        RoadLifecycleManager.OnPrepareSave();

        Assert.False(RoadNetworkCommitLog.HasPendingUndoRollout);
        Assert.All(pieces, z => Assert.Contains(z, ZDOMan.instance.DestroyQueue));
    }

    // ---- ManualUndo Unified Metadata PutBack ----

    [Fact]
    public void ManualUndoPutsBackBridgeStairsLandedLocationWalkOnAndPlans()
    {
        SeedBaseNetwork();
        int before = StructurePlans.TotalPlannedPieces;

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

        Assert.True(StructurePlans.TotalPlannedPieces > before);

        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());
        Assert.Contains(locCentre, commit.AddedLandedLocations);
        Assert.NotEmpty(commit.AddedWalkOns);

        // Revert through TryRevertCommit -> ManualUndo.PutBack puts every record back, the plans with them.
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit.CommitId, RoadRules.Plain, out _, out string err), err);
        Assert.False(PlacedLocations.Landed(locCentre));
        Assert.Empty(WalkOn.All);
        Assert.Empty(StairStructures.Runs);
        Assert.Equal(0, RoadStairRuns.LaidCountForTests);
        Assert.Empty(BuiltStairs.Sites);
        Assert.Empty(BuiltBridges.Sites);
        Assert.Empty(RoadNetworkGenerator.CopyRoadCrossings());

        Assert.Equal(before, StructurePlans.TotalPlannedPieces);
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
        SyncPump.Publish();
        Assert.Single(SyncRpc.Sent);
        byte[] fullV0 = SyncRpc.Sent[0].Package.GetArray();

        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.CommitAppend(new[] { MakePlan(new Vector2(10f, 2f), new Vector2(10f, 10f)) }, v0);
        int v1 = RoadSpatialGrid.RoadNetworkVersion;
        SyncPump.Publish();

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
        SyncPump.Publish();
        Assert.Single(SyncRpc.Sent);

        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.CommitAppend(new[] { MakePlan(new Vector2(12f, 2f), new Vector2(12f, 12f)) }, v0);
        int v1 = RoadSpatialGrid.RoadNetworkVersion;
        SyncPump.Publish();
        Assert.Equal(2, SyncRpc.Sent.Count);

        // First resync request at t=10.0 is taken, and answered over the next frames, never in the one it came in.
        Assert.True(RoadNetworkSync.HandleServerRequest(30, new ZPackage(RoadNetworkSync.ResyncRequestPackage(v0))));
        Assert.Equal(2, SyncRpc.Sent.Count);
        SyncPump.Deliver();
        Assert.Equal(3, SyncRpc.Sent.Count);

        // Second change + failed delta at t=10.5 (inside 2 s cooldown): request is rate-limited, NOT permanently dropped!
        fakeTime = 10.5;
        RoadSpatialGrid.CommitAppend(new[] { MakePlan(new Vector2(18f, 2f), new Vector2(18f, 12f)) }, v1);
        SyncPump.Publish();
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

    // ---- What a Change of the Topology is Sent as ----

    /// <summary>An addition is sent as its delta to a peer whose build reads it, and whole to any other; an undo is sent whole.</summary>
    [Fact]
    public void AnAdditionToTheTopologyIsSentAsItsDeltaAndAnUndoWhole()
    {
        SeedBaseNetwork();
        RoadTopologyService.ResetForTests();
        RoadTopologyService.Tick();

        var points = new List<RoadTopology.SourcePoint>();
        for (int i = 0; i < 600; i++)
            points.Add(new RoadTopology.SourcePoint(new Vector2(-300f + i * 1.13f, Mathf.Sin(i * 0.37f) * 80f), 40f + Mathf.Cos(i * 0.23f) * 6f, 4f, walked: true));
        RoadTopology Copy(params RoadTopology.SourcePoint[] more) => RoadTopology.Build(RoadSpatialGrid.RoadNetworkVersion, RoadRide.Reach, points.Concat(more),
            Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>());
        RoadTopology without = Copy();
        const long deltas = 77L;
        for (int format = PeerFormat.Oldest; format <= PeerFormat.FirstWithDeltas; format++)
        {
            long peer = format == PeerFormat.FirstWithDeltas ? deltas : format;
            JoinPeer(peer, new PeerFormat(format, "2.0.0"));
            RoadTopologyService.SubscribePeerForTests(peer, without.Hash);
        }
        var sent = new List<(long to, byte kind)>();
        RoadTopologyService.OnDataSentForTests = (to, kind, _) => sent.Add((to, kind));

        Vector2 from = new(0f, 2f), to = new(0f, 5f);
        RoadSpatialGrid.PlannedPath branch = MakePlan(from, to);
        RoadNetworkGenerator.AppendManualRoad(new[] { branch }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(), from, RoadSpatialGrid.RoadNetworkVersion, RoadRules.Plain);
        RoadTopology with = Copy(MakeRoadPoints(from, to).ToArray());
        RoadTopologyService.DispatchForTests(without, with);
        RoadTopologyService.DispatchForTests(with, with); // a peer a frame is sent it whole
        Assert.Equal(new[] { (deltas, (byte)2), (1L, (byte)1), (2L, (byte)1) }, sent);

        sent.Clear();
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(Assert.Single(RoadNetworkCommitLog.GetCommits()).CommitId, RoadRules.Plain, out _, out string refused), refused);
        RoadTopology undone = Copy();
        RoadTopologyService.DispatchForTests(with, undone);
        for (int more = 0; more < 3; more++) RoadTopologyService.DispatchForTests(undone, undone); // one more than there are peers left
        Assert.Equal(new[] { (1L, (byte)1), (2L, (byte)1), (deltas, (byte)1) }, sent.OrderBy(s => s.to));
    }

    /// <summary>A change of the topology is sent as its delta only where that gives the peer the server's own copy: roads that meet in a location's yard
    /// alone are joined by a build and not by the delta, so that change goes whole.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATopologyDeltaThatDoesNotGiveTheCopyIsNotSent(bool meetInAYard)
    {
        SeedBaseNetwork();
        RoadTopologyService.ResetForTests();
        RoadTopologyService.Tick();
        var old = MakeRoadPoints(new Vector2(-300f, 0f), new Vector2(-20f, 0f));
        for (int i = 0; i < old.Count; i++) old[i] = new RoadTopology.SourcePoint(old[i].Position, 40f + Mathf.Cos(i * 0.23f) * 0.5f, 4f, walked: true);
        var yard = meetInAYard ? new[] { new RoadTopology.SourceLocation(new Vector2(0f, 0f), 25f) } : Array.Empty<RoadTopology.SourceLocation>();
        RoadTopology Copy(params RoadTopology.SourcePoint[] more) =>
            RoadTopology.Build(RoadSpatialGrid.RoadNetworkVersion, RoadRide.Reach, old.Concat(more), Array.Empty<RoadTopology.SourceLink>(), yard);
        RoadTopology before = Copy();
        JoinPeer(77L);
        RoadTopologyService.SubscribePeerForTests(77L, before.Hash);
        Vector2 from = new(20f, 0f), to = new(28f, 0f);
        RoadSpatialGrid.PlannedPath branch = MakePlan(from, to);
        RoadNetworkGenerator.AppendManualRoad(new[] { branch }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(), from, RoadSpatialGrid.RoadNetworkVersion, RoadRules.Plain);
        RoadTopology after = Copy(MakeRoadPoints(from, to).ToArray());
        Assert.Equal(meetInAYard ? before.Components : before.Components + 1, after.Components);
        var kinds = new List<byte>();
        RoadTopologyService.OnDataSentForTests = (_, kind, _) => kinds.Add(kind);
        RoadTopologyService.DispatchForTests(before, after);
        Assert.Equal(new[] { (byte)(meetInAYard ? 1 : 2) }, kinds);
    }

    /// <summary>A topology whose delta cannot be made is sent whole.</summary>
    [Fact]
    public void ATopologyWhoseDeltaFailsIsSentWhole()
    {
        SeedBaseNetwork();
        RoadTopologyService.ResetForTests();
        RoadTopologyService.Tick();
        RoadTopology Copy(int version, float to) =>
            RoadTopology.Build(version, RoadRide.Reach, MakeRoadPoints(new Vector2(0f, 0f), new Vector2(to, 0f)), Array.Empty<RoadTopology.SourceLink>(), Array.Empty<RoadTopology.SourceLocation>());
        RoadTopology before = Copy(11, 20f), after = Copy(12, 21f);
        RoadNetworkCommitLog.Record(new NetworkDeltaCommit { Kind = CommitKind.ManualRoad, AdditionIndex = 1, ParentVersion = 11, PostVersion = 12, AddedCrossingEnds = null! });
        JoinPeer(77L);
        RoadTopologyService.SubscribePeerForTests(77L, before.Hash);
        var kinds = new List<byte>();
        RoadTopologyService.OnDataSentForTests = (_, kind, _) => kinds.Add(kind);
        RoadTopologyService.DispatchForTests(before, after);
        Assert.Equal(new byte[] { 1 }, kinds);
    }

    // ---- ClearArea Cache Invalidation on Append, Client Delta & Snapshot Receive ----

    [Fact]
    public void ClearAreaCacheInvalidatesOnAppendClientDeltaAndSnapshotReceive()
    {
        SeedBaseNetwork();
        JoinPeer(40);
        SyncPump.Publish();
        byte[] fullV0 = SyncRpc.Sent[0].Package.GetArray();

        Vector2s targetZone = new(2, 0); // (128, 0), initially empty.
        Assert.Empty(RoadClearAreaManager.GetOrCreateClearAreas(targetZone));

        // 1. Direct CommitAppend invalidates ClearArea cache.
        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.CommitAppend(new[] { MakePlan(new Vector2(124f, 0f), new Vector2(132f, 0f), height: 40f) }, v0);
        Assert.NotEmpty(RoadClearAreaManager.GetOrCreateClearAreas(targetZone));

        SyncPump.Publish();
        byte[] deltaPkg = SyncRpc.Sent[1].Package.GetArray();
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(RoadNetworkCommitLog.LatestRevertibleManualCommit()!.CommitId, RoadRules.Plain, out _, out _));
        RoadNetworkSync.PeerLeft(40);
        SyncPump.Publish();
        byte[] fullWithout = SyncRpc.Sent[2].Package.GetArray();

        // 2. Client receives fullV0 (empty at targetZone), caches empty, then applies delta -> cache invalidated!
        ZNet.instance.Server = false;
        RoadNetworkGenerator.ResetData();
        RoadNetworkPersistence.Reset();
        RoadClearAreaManager.ClearCache();
        Assert.True(RoadNetworkSync.Receive(new ZPackage(fullV0)));
        Assert.Empty(RoadClearAreaManager.GetOrCreateClearAreas(targetZone));

        Assert.True(RoadNetworkSync.Receive(new ZPackage(deltaPkg)));
        Assert.NotEmpty(RoadClearAreaManager.GetOrCreateClearAreas(targetZone));

        // 3. Client receives the network whole without the road again -> cache invalidated back to empty!
        Assert.True(RoadNetworkSync.Receive(new ZPackage(fullWithout)));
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
        RoadTopology.GeometryDelta delta = RoadNetworkCommitLog.BuildTopologyDelta(123L, topo, commit, Array.Empty<RoadTopology.SourceLink>());

        RoadTopology.RaisedPointDelta raised = Assert.Single(delta.RaisedPoints);
        Assert.Equal(6.5f, raised.Width);
        Assert.False(raised.Walked);
    }

    [Fact]
    public void GeometryDeltaDeserializeRejectsTruncatedHugeCountWithoutOom()
    {
        using var ms = new System.IO.MemoryStream();
        using (var w = new System.IO.BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(1); // DeltaFormatVersion
            w.Write(123L); // parentHash
            w.Write(456L); // expectedHash
            w.Write(7); // newVersion
            // Claim 40,000,000 added points (LEB128 varint) with zero trailing payload bytes.
            uint v = 40_000_000u;
            while (v >= 0x80) { w.Write((byte)(v | 0x80)); v >>= 7; }
            w.Write((byte)v);
        }
        using var compressed = new System.IO.MemoryStream();
        using (var gz = new System.IO.Compression.GZipStream(compressed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            gz.Write(ms.ToArray(), 0, (int)ms.Length);
        Assert.Null(RoadTopology.GeometryDelta.Deserialize(compressed.ToArray()));
    }

    [Fact]
    public void WrittenGroundRoundTripsMoreThan255AdditionsWithoutTruncation()
    {
        SeedBaseNetwork();
        RoadSpatialGrid.FillAppendsForTests(300);
        int to = RoadSpatialGrid.RoadNetworkVersion;
        int[] many = Enumerable.Range(1, 260).ToArray();
        var ground = new WrittenGround();
        var before = new WrittenGround.Vertex(false, 0f, 0f, false, default);
        var after = new WrittenGround.Vertex(true, 1.5f, 0f, true, new Color(0f, 0f, 1f, 1f));
        ground.Add(42, new WrittenGround.Entry(0, to, many, before, after));

        ZDO zdo = ZDOMan.instance.CreateNewZDO(Vector3.zero, 0);
        ground.Save(zdo);
        WrittenGround? loaded = WrittenGround.Read(zdo);
        Assert.NotNull(loaded);
        WrittenGround.Entry entry = Assert.Single(loaded!.At[42]);
        Assert.Equal(260, entry.Roads.Length);
        Assert.Equal(1, entry.Roads[0]);
        Assert.Equal(260, entry.Roads[259]);
    }

    [Fact]
    public void DedicatedServerUndoDrainsStructureZdosImmediatelyEvenWhenPacedUndoEnabled()
    {
        SeedBaseNetwork();
        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        Vector2s zone = new(2, 0);
        int pieceHash = "wood_beam".GetStableHashCode();
        ZNetScene.instance.AddPrefab("wood_beam");

        // Build a manual commit with 40 structure pieces (> MaxUndoZdosPerFrame = 16).
        RoadSpatialGrid.PlannedPath manual = MakePlan(new Vector2(128f, -15f), new Vector2(128f, 15f), height: 40f);
        RoadNetworkGenerator.AppendManualRoad(new[] { manual }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            manual.Points[0], v0, RoadRules.Plain);
        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());

        var pieces = new List<ZDO>();
        for (int i = 0; i < 40; i++)
        {
            Vector3 pos = new(128f, 40f, -15f + i * 0.7f);
            ZDO zdo = ZDOMan.instance.CreateNewZDO(pos, pieceHash);
            zdo.Set(StructurePlans.MarkerHash, 1);
            pieces.Add(zdo);
            commit.BuiltPieces.Add(new StructurePieceRef("wood_beam", pos));
        }

        bool prevPaced = RoadNetworkCommitLog.PacedUndoEnabled;
        bool prevDrain = RoadNetworkCommitLog.s_drainUndoZdosImmediatelyForTests;
        try
        {
            RoadNetworkCommitLog.PacedUndoEnabled = true;
            RoadNetworkCommitLog.s_drainUndoZdosImmediatelyForTests = true;
            Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit.CommitId, RoadRules.Plain, out RevertResult rev, out string err), err);
            Assert.Equal(40, rev.DestroyedZdos);
            // All 40 unloaded structure ZDOs drained immediately (0 left queued).
            Assert.Equal(0, StructurePlacement.PendingUndoZdoCount);
            Assert.All(pieces, z => Assert.Contains(z, ZDOMan.instance.DestroyQueue));
            ZDOMan.instance.ProcessDestroyed();
            var remaining = new List<ZDO>();
            ZDOMan.instance.FindObjects(zone, remaining, new HashSet<ZoneSystem.SectorIndex>());
            Assert.DoesNotContain(remaining, z => z.GetInt(StructurePlans.MarkerHash) == 1);
        }
        finally
        {
            RoadNetworkCommitLog.PacedUndoEnabled = prevPaced;
            RoadNetworkCommitLog.s_drainUndoZdosImmediatelyForTests = prevDrain;
        }
    }

    [Fact]
    public void ClientRevertOnZoneStampedWithRevertedVersionReplaysSurvivingBaseRoad()
    {
        // Zone (0, 0) carries base road (addition == 0) along x in [-40, 40], z == 0 at height 40.0 m.
        SeedBaseNetwork();
        JoinPeer(55);
        SyncPump.Publish();
        byte[] fullV0 = SyncRpc.Sent[0].Package.GetArray();

        Vector2s sharedZone = new(0, 0);
        Heightmap hm = _scope.RegisterHeightmap(sharedZone, 64);
        TerrainComp tc = hm.m_terrainComp!;
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();

        int junctionIdx = (0 + 32) * 65 + (0 + 32); // (0, 0) where the branch meets the base road
        float baseJunctionDelta = tc.m_levelDelta[junctionIdx];

        // Append a higher manual branch joining the base road at (0, 0) and heading north to (0, 20) at height 41.5 m.
        int v0 = RoadSpatialGrid.RoadNetworkVersion;
        RoadSpatialGrid.PlannedPath branch = MakePlan(new Vector2(0f, 0f), new Vector2(0f, 20f), height: 41.5f);
        RoadNetworkGenerator.AppendManualRoad(new[] { branch }, new List<RoadCrossing>(), Array.Empty<RoadStairSpan>(),
            branch.Points[0], v0, RoadRules.Plain);
        NetworkDeltaCommit commit = Assert.Single(RoadNetworkCommitLog.GetCommits());
        int vBranch = RoadSpatialGrid.RoadNetworkVersion;
        SyncPump.Publish();
        byte[] appendDelta = SyncRpc.Sent[1].Package.GetArray();

        // Stamp zone (0, 0) with the branch (AppliedVersionHash == vBranch).
        RoadTerrainModifier.ApplyAdditionsToLoadedZones();
        Assert.Equal(vBranch, tc.m_nview.GetZDO().GetInt(RoadTerrainModifier.AppliedVersionHash, 0));
        Assert.True(tc.m_levelDelta[junctionIdx] > baseJunctionDelta + 0.15f, "branch should have raised the shared junction");

        // Revert the branch on server and capture the revert delta sent to client.
        Assert.True(RoadNetworkCommitLog.TryRevertCommit(commit.CommitId, RoadRules.Plain, out _, out string err), err);
        SyncPump.Publish();
        byte[] revertDelta = SyncRpc.Sent[2].Package.GetArray();

        // Simulate a CLIENT (NetworkReceived == true) with an unowned/released compiler (e.g. written by dedicated
        // server bake and released back to owner 0) stamped with vBranch receiving the revert delta.
        ZNet.instance.Server = false;
        tc.m_nview.GetZDO().SetOwner(0L);
        RoadNetworkGenerator.ResetData();
        RoadNetworkPersistence.Reset();
        Assert.True(RoadNetworkSync.Receive(new ZPackage(fullV0)));
        Assert.True(RoadNetworkSync.Receive(new ZPackage(appendDelta)));
        Assert.True(RoadNetworkGenerator.NetworkReceived);

        Assert.True(RoadNetworkSync.Receive(new ZPackage(revertDelta)));
        // CarriedAdditionsForWrite also recovers the addition ceiling if a compiler carries an unknown/evicted version hash.
        Assert.Equal(commit.AdditionIndex, RoadTerrainModifier.CarriedAdditionsForWrite(unchecked((int)0xDEADBEEF), sharedZone, tornUp: true));
        RoadTerrainModifier.ApplyRevertedZonesToLoaded();

        // Surviving base road (addition == 0) MUST be replayed at the shared junction (0, 0),
        // restoring the exact pre-branch base road height rather than erasing it to raw ground!
        Assert.Equal(baseJunctionDelta, tc.m_levelDelta[junctionIdx], 2);
        // Branch-only terrain north of the junction (0, 14) is back to unmodified ground (0.0 m).
        int branchOnlyIdx = (14 + 32) * 65 + (0 + 32);
        Assert.Equal(0f, tc.m_levelDelta[branchOnlyIdx], 2);
    }

    [Fact]
    public void GhostRepairLedgerWakeDeferredAllowsImmediateAppendAndRevertAdmission()
    {
        var ledger = new GhostRepairLedger();
        var requests = new ServerBakeBuilderRequests(8);
        var queue = new List<Vector2s>();

        Vector2s deferredA = new(26, -44);
        Vector2s deferredB = new(26, -43);
        Vector2s failedZone = new(27, -44);
        Vector2s freshZone = new(27, -43);

        // Two zones deferred for 10 s (e.g. vegetation waiting for nearby peer after build), one zone with a failed write.
        ledger.Defer(deferredA, now: 100f, delay: 10f);
        ledger.Defer(deferredB, now: 100f, delay: 10f);
        Assert.False(ledger.FailedWrite(failedZone, now: 100f, delay: 10f));

        Vector2s[] revertZones = { deferredA, deferredB, failedZone, freshZone };

        // Waking pure deferrals lets revert immediately admit them without disturbing failed-write repair tracking.
        int woken = ledger.WakeDeferred(revertZones);
        Assert.Equal(2, woken);
        Assert.False(ledger.Holds(deferredA));
        Assert.False(ledger.Holds(deferredB));
        Assert.True(ledger.Holds(failedZone));
        Assert.Equal(1, ledger.FailedWrites(failedZone));

        int added = requests.Admit(queue, 0, revertZones, ledger.Holds);
        Assert.Equal(3, added);
        Assert.Contains(deferredA, queue);
        Assert.Contains(deferredB, queue);
        Assert.Contains(freshZone, queue);
        Assert.DoesNotContain(failedZone, queue);
    }

    [Fact]
    public void StructureUndoQueueTracksZdoIdsSoRecycledPooledZdosAreNeverDestroyed()
    {
        SeedBaseNetwork();
        int pieceHash = "wood_beam".GetStableHashCode();
        int yardHash = RoadSupplies.PrefabHash;
        ZNetScene.instance.AddPrefab("wood_beam");
        ZNetScene.instance.AddPrefab(RoadSupplies.PrefabName);

        Vector3 piecePos = new(128f, 40f, 0f);
        ZDO bridgePiece = ZDOMan.instance.CreateNewZDO(piecePos, pieceHash);
        bridgePiece.Set(StructurePlans.MarkerHash, 1);
        ZDOID bridgeId = bridgePiece.m_uid;

        int queued = StructurePlacement.UndoStructureZdos(
            new[] { new StructurePieceRef("wood_beam", piecePos) },
            new[] { ZoneSystem.GetZone(piecePos) });
        Assert.Equal(1, queued);
        Assert.Equal(1, StructurePlacement.PendingUndoZdoCount);

        // Simulate the bridge piece being destroyed before its frame-paced undo turn AND ZDOPool recycling the
        // same ZDO object instance in place for a newly spawned live Road Supplies yard with a fresh ZDOID.
        ZDOMan.instance.DestroyZDO(bridgePiece);
        ZDOMan.instance.ProcessDestroyed();
        ZDO liveYard = ZDOMan.instance.CreateNewZDO(piecePos, yardHash);
        ZDOID liveYardId = liveYard.m_uid;
        Assert.NotEqual(bridgeId, liveYardId);
        // Overwrite the old ZDO reference's m_uid in place (exactly what ZDOPool.Create does on pooled ZDO reuse).
        bridgePiece.m_uid = liveYardId;

        // Draining the undo queue must resolve by the original value-typed ZDOID (now gone) and leave liveYard untouched.
        int drained = StructurePlacement.DrainPendingUndoZdos(int.MaxValue);
        Assert.Equal(0, drained);
        Assert.Equal(0, StructurePlacement.PendingUndoZdoCount);
        Assert.DoesNotContain(liveYard, ZDOMan.instance.DestroyQueue);
        Assert.Same(liveYard, ZDOMan.instance.GetZDO(liveYardId));
    }

    [Fact]
    public void ClientCanWriteRevertCompilerLeavesOuterRingUnownedCompilersToServerBake()
    {
        SeedBaseNetwork();
        Vector2s outerZone = new(26, -44);
        Heightmap hm = _scope.RegisterHeightmap(outerZone, 64);
        TerrainComp tc = hm.m_terrainComp!;
        ZNetView nview = tc.m_nview;
        ZDO zdo = nview.GetZDO();

        bool prevServer = ZNet.instance.Server;
        bool prevActiveArea = RoadTerrainModifier.s_inLocalActiveAreaForTests;
        try
        {
            ZNet.instance.Server = false;

            // Unowned compiler outside the client's active area (e.g. NearSimulationDistance outer ring):
            // client must NOT claim ownership, leaving it for ServerTerrainBake (where AnyPeerNear == false).
            zdo.SetOwner(0L);
            RoadTerrainModifier.s_inLocalActiveAreaForTests = false;
            Assert.False(RoadTerrainModifier.CanWriteRevertCompiler(nview));
            Assert.False(nview.HasOwner());

            // An unowned compiler INSIDE the client's active area IS claimed so the client reverts it locally.
            RoadTerrainModifier.s_inLocalActiveAreaForTests = true;
            Assert.True(RoadTerrainModifier.CanWriteRevertCompiler(nview));
            Assert.True(nview.IsOwner());

            // An already-owned compiler always remains writable regardless of active area.
            RoadTerrainModifier.s_inLocalActiveAreaForTests = false;
            Assert.True(RoadTerrainModifier.CanWriteRevertCompiler(nview));

            // A compiler owned by another peer is never claimed.
            zdo.SetOwner(999_999L);
            RoadTerrainModifier.s_inLocalActiveAreaForTests = true;
            Assert.False(RoadTerrainModifier.CanWriteRevertCompiler(nview));
            Assert.Equal(999_999L, zdo.GetOwner());
        }
        finally
        {
            ZNet.instance.Server = prevServer;
            RoadTerrainModifier.s_inLocalActiveAreaForTests = prevActiveArea;
        }
    }
}
