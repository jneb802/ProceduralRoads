using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Keeps the current <see cref="RoadTopology"/>: on the server (or host) it is rebuilt whenever the network's version
/// changes (a generation, a load, a road added or undone, a clear). A client with the mod asks for it once, when it joins, and is sent it
/// as soon as the server has built it, a client a frame; then each change of it, as a delta where that gives it the server's copy and its build reads one
/// (<see cref="PeerFormat.Deltas"/>), else whole. It asks for it whole again only where a delta does not fit its copy. A client
/// never holds a network or writes terrain: the copy is read-only shape and connections. A client without the mod never
/// asks and is unaffected.
/// </summary>
public static class RoadTopologyService
{
    private const string RequestRpc = "ProceduralRoads.Topology.Request1";
    private const string DataRpc = "ProceduralRoads.Topology.Data1";
    private const byte KindChunk = 1;
    private const byte KindGeometryDelta = 2;
    /// <summary>The largest piece of a copy sent in one message, under the transport's reliable message size.</summary>
    private const int ChunkBytes = 256 * 1024;
    /// <summary>Maximum number of peers sent a full topology snapshot per server frame so join storms or resyncs never spike a tick.</summary>
    internal const int MaxFullSnapshotPeersPerTick = 1;

    private static ZNet? s_session;
    private static ZRoutedRpc? s_rpc;
    /// <summary>The copy being built, with the delta to it from <see cref="s_buildingFrom"/> (RoadNetworkCommitLog.TopologyDelta).</summary>
    private static Task<(RoadTopology topology, byte[]? delta)>? s_building;
    private static RoadTopology? s_buildingFrom;
    private static int s_buildingVersion, s_failedVersion;
    /// <summary>Client: the one initial request of this session has been sent.</summary>
    private static bool s_requested;
    /// <summary>Server: subscribed peers and the topology hash each peer was last sent (0: awaiting full snapshot).</summary>
    private static readonly Dictionary<long, long> s_peerHash = new();
    /// <summary>Server: FIFO queue of peers awaiting a paced full snapshot.</summary>
    private static readonly Queue<long> s_fullSendQueue = new();
    private static readonly HashSet<long> s_fullSendQueued = new();
    private static long s_receivingHash;
    private static byte[][]? s_received;

    /// <summary>The copy this peer answers from, or null.</summary>
    public static RoadTopology? Current { get; private set; }
    /// <summary>Counts every change of <see cref="Current"/> in this session.</summary>
    public static int Revision { get; private set; }
    /// <summary>Whether there is a copy with road in it.</summary>
    public static bool Ready => Current != null && Current.PointCount > 0;

    /// <summary>The ancestor network version that subscribed topology peers still need staged commit payloads from
    /// until <see cref="ServerTick"/> builds and dispatches the current topology; 0 when no subscribers await a delta.</summary>
    internal static int PendingTopologyParentVersion =>
        s_peerHash.Count > 0 && Current != null ? Current.NetworkVersion : 0;

#if ROADS_TESTS
    internal static Action<long, byte, ZPackage>? OnDataSentForTests;
    internal static void ResetForTests() { OnDataSentForTests = null; Forget(); }
    internal static void SubscribePeerForTests(long peer, long hash) => s_peerHash[peer] = hash;
    internal static void DispatchForTests(RoadTopology? previous, RoadTopology current)
    {
        Publish(current);
        DispatchUpdateToSubscribers(previous, current, previous != null ? RoadNetworkCommitLog.TopologyDelta(previous, current) : null);
        DrainFullSnapshotQueue();
    }
#endif

    /// <summary>Called once a frame (ProceduralRoadsPlugin.Update).</summary>
    internal static void Tick()
    {
        if (ZNet.instance == null)
        {
            if (s_session != null) Forget();
            return;
        }
        if (!ReferenceEquals(s_session, ZNet.instance)) { Forget(); s_session = ZNet.instance; }
        if (ZRoutedRpc.instance == null) return;
        if (!ReferenceEquals(s_rpc, ZRoutedRpc.instance))
        {
            s_rpc = ZRoutedRpc.instance;
            s_rpc.Register<ZPackage>(RequestRpc, OnRequest);
            s_rpc.Register<ZPackage>(DataRpc, OnData);
        }
        if (RoadLifecycleManager.HoldsTheNetwork) ServerTick();
        else ClientTick();
    }

    private static void Forget()
    {
        s_session = null; s_rpc = null; s_building = null; s_buildingFrom = null; s_buildingVersion = s_failedVersion = s_seenVersion = 0; s_requested = false;
        s_peerHash.Clear(); s_fullSendQueue.Clear(); s_fullSendQueued.Clear(); s_received = null; s_receivingHash = 0;
        Publish(null);
    }

    private static void Publish(RoadTopology? topology)
    {
        if (ReferenceEquals(Current, topology)) return;
        Current = topology;
        Revision++;
    }

    private static int s_seenVersion;

    private static void ServerTick()
    {
        if (s_building != null)
        {
            if (!s_building.IsCompleted) return;
            var (done, from) = (s_building, s_buildingFrom);
            s_building = null; s_buildingFrom = null;
            if (done.IsFaulted || done.IsCanceled)
            {
                s_failedVersion = s_buildingVersion;
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError("Road topology could not be built: " + done.Exception?.GetBaseException().Message);
                return;
            }
            RoadTopology? previous = Current;
            // A network changed while it was built is built again on the next frame.
            var (topology, delta) = done.Result;
            Publish(topology);
            Log(topology);
            DispatchUpdateToSubscribers(previous, topology, ReferenceEquals(previous, from) ? delta : null);
            RoadNetworkSync.PruneStagedPayloadsForLivePeers();
            DrainFullSnapshotQueue();
            return;
        }
        // Drain at most MaxFullSnapshotPeersPerTick full snapshots per frame so joiners/resyncs never spike a server tick.
        if (Current != null && s_fullSendQueue.Count > 0)
            DrainFullSnapshotQueue();

        // While a generation holds the world the copy is left as it was: its old network stays until the new one is published.
        if (RoadLifecycleManager.HoldsTheWorld) return;
        if (!RoadLifecycleManager.HasNetwork)
        {
            if (Current != null) Publish(null);
            return;
        }
        int version = RoadSpatialGrid.RoadNetworkVersion;
        if (Current != null && Current.NetworkVersion == version) return;
        if (s_failedVersion == version) return;
        // From the frame after the change: the one that made it has its own work done in it.
        if (s_seenVersion != version) { s_seenVersion = version; return; }
        // Nor in a frame that writes a loaded zone's terrain, as those after a new road do.
        if (RoadTerrainModifier.WroteLoadedZone) return;
        // Copied here, on the main thread: the grid, the records and the location list are the game's.
        List<RoadSpatialGrid.RoadPoint> stored = RoadSpatialGrid.SnapshotAllRoadPoints();
        List<RoadTopology.SourceLink> links = new();
        foreach (RoadCrossing c in RoadNetworkGenerator.CopyRoadCrossings())
            if (!c.Invalid) links.Add((c.FromBank, c.ToBank));
        foreach (StairRun run in StairStructures.Runs)
            links.Add(RoadNetworkGenerator.TopologyLink(run));
        var rules = RoadRules.OfNetwork;
        List<RoadTopology.SourceLocation> locations = new();
        if (ZoneSystem.instance != null && ZoneSystem.instance.GetLocationList() is { } instances)
            foreach (ZoneSystem.LocationInstance location in instances)
            {
                // Every location joins the roads arriving at it; only a registered or configured one has its road end recorded. Its
                // yard carries no arrival level (RoadNetworkGenerator.Yard): the level on a side reads the location's prefab, which
                // the build below, off the main thread, may not; roads here join at any height.
                ZoneSystem.ZoneLocation? definition = location.m_location;
                string? name = definition?.m_prefab.name;
                if (definition == null || name == null) continue;
                Vector2 centre = new(location.m_position.x, location.m_position.z);
                bool offered = RoadNetworkGenerator.IsCustomLocation(name, rules);
                locations.Add(new RoadTopology.SourceLocation(centre, offered
                    ? RoadNetworkGenerator.RoadEndReach(centre, definition.m_exteriorRadius)
                    : RoadNetworkGenerator.ArrivalReach(centre, definition.m_exteriorRadius), offered));
            }
        float reach = RoadRide.Reach;
        s_buildingVersion = version;
        RoadTopology? held = s_buildingFrom = s_peerHash.Count > 0 ? Current : null;
        s_building = Task.Run(() =>
        {
            List<RoadTopology.SourcePoint> points = new(stored.Count);
            foreach (RoadSpatialGrid.RoadPoint p in stored)
                if (!p.cutOnly) points.Add(new RoadTopology.SourcePoint(p.p, p.h, p.w, p.IsRoad));
            RoadTopology next = RoadTopology.Build(version, reach, points, links, locations);
            return (next, held != null ? RoadNetworkCommitLog.TopologyDelta(held, next) : null);
        });
    }

    private static void Log(RoadTopology t)
    {
        List<int> sizes = t.ComponentSizes();
        string largest = string.Join(", ", sizes.GetRange(0, Math.Min(5, sizes.Count)));
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
            $"Road topology {t.Hash:x16} for network {t.NetworkVersion}: {t.PointCount} points, {t.Components} connected network(s) " +
            $"(largest {largest}), {t.LinksJoined}/{t.LinksGiven} bridge and staircase ends joined, {t.AccessCount} location(s) with a road end, " +
            $"{t.Bytes.Length} bytes to send.");
    }

    /// <summary>Client: ask the server once this session, as soon as it is known. Its answer comes when it has a copy.</summary>
    private static void ClientTick()
    {
        if (s_requested) return;
        long server = ZRoutedRpc.instance!.GetServerPeerID();
        if (server == 0) return;
        s_requested = true;
        SendRequest(server);
    }

    private static void SendRequest(long server)
    {
        ZPackage request = new();
        request.Write(RoadTopology.FormatVersion);
        ZRoutedRpc.instance!.InvokeRoutedRPC(server, RequestRpc, request);
    }

    private static void RequestResync()
    {
        if (ZRoutedRpc.instance == null) return;
        long server = ZRoutedRpc.instance.GetServerPeerID();
        if (server == 0) return;
        SendRequest(server);
    }

    /// <summary>Server: a joining client asks once (or after a delta hash mismatch), and is queued for paced delivery.</summary>
    private static void OnRequest(long sender, ZPackage package)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || sender == ZNet.GetUID() || ZNet.instance.GetPeer(sender) == null) return;
        try
        {
            // A client of another format gets nothing: it keeps no copy and its road features stay unavailable.
            if (package.ReadInt() != RoadTopology.FormatVersion) return;
            s_peerHash[sender] = 0;
            EnqueueFullSnapshot(sender);
        }
        catch (Exception e) when (e is System.IO.EndOfStreamException || e is ArgumentException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning("Ignored a malformed road topology request: " + e.Message);
        }
    }

    /// <summary>Whether a peer's build reads the topology's deltas and what they need (<see cref="PeerFormat.Deltas"/>): any other is sent it
    /// whole at each change.</summary>
    private static bool ReadsDeltas(long peer) => ZNet.instance?.GetPeer(peer) is { } its && RoadNetworkSync.FormatOf(its).Deltas;

    private static void EnqueueFullSnapshot(long peer)
    {
        if (s_fullSendQueued.Add(peer))
            s_fullSendQueue.Enqueue(peer);
    }

    private static void PruneDisconnectedSubscribers()
    {
        if (ZNet.instance == null) { s_peerHash.Clear(); return; }
        List<long>? gone = null;
        foreach (long peer in s_peerHash.Keys)
            if (ZNet.instance.GetPeer(peer) == null) (gone ??= new List<long>()).Add(peer);
        if (gone != null)
            foreach (long peer in gone) s_peerHash.Remove(peer);
    }

    /// <summary>Server: send at most <see cref="MaxFullSnapshotPeersPerTick"/> full snapshots per frame.</summary>
    private static void DrainFullSnapshotQueue()
    {
        if (Current is not RoadTopology current || ZNet.instance == null || ZRoutedRpc.instance == null) return;
        int sent = 0;
        while (sent < MaxFullSnapshotPeersPerTick && s_fullSendQueue.Count > 0)
        {
            long peer = s_fullSendQueue.Dequeue();
            s_fullSendQueued.Remove(peer);
            if (ZNet.instance.GetPeer(peer) == null) { s_peerHash.Remove(peer); continue; }
            if (s_peerHash.TryGetValue(peer, out long have) && have == current.Hash) continue;
            SendTo(peer, current);
            s_peerHash[peer] = current.Hash;
            sent++;
        }
    }

    /// <summary>Server: pushes a compact geometry delta to live peers at <paramref name="previous"/>'s hash when eligible,
    /// queueing paced full snapshots for lagging or waiting peers.</summary>
    /// <param name="deltaBytes">The change from <paramref name="previous"/> (RoadNetworkCommitLog.TopologyDelta); null where there is none to send.</param>
    private static void DispatchUpdateToSubscribers(RoadTopology? previous, RoadTopology current, byte[]? deltaBytes)
    {
        if (ZNet.instance == null || ZRoutedRpc.instance == null) return;
        PruneDisconnectedSubscribers();
        if (s_peerHash.Count == 0) return;

        if (deltaBytes != null && deltaBytes.Length >= current.Bytes.Length * RoadNetworkSync.DeltaMaxSnapshotRatio) deltaBytes = null;

        var peers = new List<long>(s_peerHash.Keys);
        foreach (long peer in peers)
        {
            if (ZNet.instance.GetPeer(peer) == null) { s_peerHash.Remove(peer); continue; }
            long have = s_peerHash[peer];
            if (have == current.Hash) continue;
            if (deltaBytes != null && previous != null && have == previous.Hash && ReadsDeltas(peer))
            {
                ZPackage msg = EncodeGeometryDeltaPackage(previous.Hash, current.Hash, current.NetworkVersion, deltaBytes);
                SendDataRpc(peer, KindGeometryDelta, msg);
                s_peerHash[peer] = current.Hash;
            }
            else
            {
                EnqueueFullSnapshot(peer);
            }
        }
    }

    internal static ZPackage EncodeGeometryDeltaPackage(long parentHash, long expectedHash, int networkVersion, byte[] deltaBytes)
    {
        ZPackage msg = new();
        msg.Write(KindGeometryDelta);
        msg.Write(parentHash);
        msg.Write(expectedHash);
        msg.Write(networkVersion);
        msg.Write(deltaBytes);
        return msg;
    }

    private static void SendTo(long peer, RoadTopology current)
    {
        byte[] bytes = current.Bytes;
        int chunks = Math.Max(1, (bytes.Length + ChunkBytes - 1) / ChunkBytes);
        for (int i = 0; i < chunks; i++)
        {
            int offset = i * ChunkBytes, length = Math.Min(ChunkBytes, bytes.Length - offset);
            byte[] part = new byte[length];
            Buffer.BlockCopy(bytes, offset, part, 0, length);
            ZPackage chunk = new();
            chunk.Write(KindChunk);
            chunk.Write(current.Hash);
            chunk.Write(i);
            chunk.Write(chunks);
            chunk.Write(part);
            SendDataRpc(peer, KindChunk, chunk);
        }
    }

    private static void SendDataRpc(long peer, byte kind, ZPackage msg)
    {
#if ROADS_TESTS
        OnDataSentForTests?.Invoke(peer, kind, new ZPackage(msg.GetArray()));
#endif
        ZRoutedRpc.instance!.InvokeRoutedRPC(peer, DataRpc, msg);
    }

    private static void OnData(long sender, ZPackage package)
    {
        if (RoadLifecycleManager.HoldsTheNetwork || ZRoutedRpc.instance == null || sender != ZRoutedRpc.instance.GetServerPeerID()) return;
        try
        {
            byte kind = package.ReadByte();
            if (kind == KindChunk)
            {
                long hash = package.ReadLong();
                int index = package.ReadInt(), count = package.ReadInt();
                byte[] part = package.ReadByteArray();
                if (count <= 0 || count > 4096 || index < 0 || index >= count) return;
                if (s_received == null || s_receivingHash != hash || s_received.Length != count)
                {
                    s_received = new byte[count][];
                    s_receivingHash = hash;
                }
                s_received[index] = part;
                foreach (byte[]? piece in s_received) if (piece == null) return;
                int total = 0;
                foreach (byte[] piece in s_received) total += piece.Length;
                byte[] whole = new byte[total];
                int at = 0;
                foreach (byte[] piece in s_received) { Buffer.BlockCopy(piece, 0, whole, at, piece.Length); at += piece.Length; }
                s_received = null;
                RoadTopology? copy = RoadTopology.Deserialize(whole);
                if (copy == null || copy.Hash != hash)
                {
                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning("The server's road topology could not be read; road features that need it stay unavailable.");
                    return;
                }
                Publish(copy);
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                    $"Received road topology {copy.Hash:x16}: {copy.PointCount} points, {copy.Components} connected network(s), {copy.AccessCount} location(s) with a road end.");
                return;
            }
            if (kind == KindGeometryDelta)
            {
                long parentHash = package.ReadLong();
                long expectedHash = package.ReadLong();
                int networkVersion = package.ReadInt();
                byte[] deltaBytes = package.ReadByteArray();
                RoadTopology.GeometryDelta? delta = RoadTopology.GeometryDelta.Deserialize(deltaBytes);
                if (Current == null || delta == null || delta.ParentHash != parentHash || delta.ExpectedHash != expectedHash || delta.NewNetworkVersion != networkVersion)
                {
                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"Road topology geometry delta mismatch (have {Current?.Hash ?? 0:x16}, expected {parentHash:x16}); requesting full snapshot.");
                    RequestResync();
                    return;
                }
                RoadTopology? next = Current.TryApplyGeometryDelta(delta);
                if (next == null || next.Hash != expectedHash)
                {
                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"Road topology geometry delta hash mismatch (expected {expectedHash:x16}); requesting full snapshot.");
                    RequestResync();
                    return;
                }
                Publish(next);
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                    $"Applied road topology delta {parentHash:x16} -> {next.Hash:x16} ({deltaBytes.Length} bytes, {next.PointCount} points, {next.Components} connected network(s)).");
            }
        }
        catch (Exception e) when (e is System.IO.EndOfStreamException || e is ArgumentException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning("Ignored a malformed road topology message: " + e.Message);
        }
    }
}
