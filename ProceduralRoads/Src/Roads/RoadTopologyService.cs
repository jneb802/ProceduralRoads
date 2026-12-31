using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Keeps the current <see cref="RoadTopology"/>. On the server (or host) it is rebuilt off the main thread whenever the network's
/// version changes (a generation, a staged island's publication, a load, a clear), and only its link states are updated, also off
/// the main thread, when a bridge job's link turns on or off with the network unchanged (<see cref="BridgeJobRegistry.LinkRevision"/>).
/// A client with the mod asks for it once, when it joins, and is sent it whole once (paced, <see cref="MaxFullSnapshotPeersPerTick"/>
/// a frame, in <see cref="ChunkBytes"/> pieces), with its overlay where it has toggleable links and the client's build follows them
/// (<see cref="PeerFormat.GetsChanges"/>). After that it is sent only what changed of the copy it holds: the whole copy again once per
/// rebuild that changes it (a copy at the same <see cref="RoadTopology.Hash"/> is never sent again), and a link delta, a few bytes,
/// for a bridge job's link (a client of an older format: the whole copy). A client decodes and applies what it is sent off the main
/// thread, in the order sent. A client never holds a network or writes terrain: the copy is read-only shape and connections. A client
/// without the mod never asks and is unaffected.
/// </summary>
public static class RoadTopologyService
{
    private const string RequestRpc = "ProceduralRoads.Topology.Request1";
    private const string DataRpc = "ProceduralRoads.Topology.Data1";
    private const byte KindChunk = 1;
    private const byte KindLinkDelta = 2;
    private const byte KindOverlay = 4;
    /// <summary>The largest piece of a copy (or its overlay) sent in one message, under the transport's reliable message size.</summary>
    private const int ChunkBytes = 256 * 1024;
    /// <summary>The most pieces one copy is sent in: a corrupt or hostile message is refused before it allocates.</summary>
    private const int MostChunks = 4096;
    /// <summary>The most link states one delta carries.</summary>
    private const int MostLinkStates = 4096;
    /// <summary>How many peers are sent a whole copy per server frame, so a join storm or resyncs never spike a frame.</summary>
    internal const int MaxFullSnapshotPeersPerTick = 1;

    private static ZNet? s_session;
    private static ZRoutedRpc? s_rpc;
    private static Task<RoadTopology>? s_building;
    /// <summary>Server: the copy <see cref="s_building"/> starts from and the link states it changes; null for a full build.</summary>
    private static (long parentHash, Dictionary<string, bool> states)? s_buildingDelta;
    private static int s_buildingVersion, s_failedVersion;
    private static int s_builtJobsLinkRevision = -1, s_buildingJobsLinkRevision = -1, s_failedJobsLinkRevision = -1;
    /// <summary>Client: the one request of this session has been sent.</summary>
    private static bool s_requested;
    /// <summary>Client: a whole copy was asked for again; link deltas are dropped until one is taken.</summary>
    private static bool s_awaitingCopy;
    /// <summary>Server: the peers that asked, each with the hash of the copy it was last sent (0: none yet).</summary>
    private static readonly Dictionary<long, long> s_peerHash = new();
    /// <summary>Server: the peers waiting for a whole copy, sent <see cref="MaxFullSnapshotPeersPerTick"/> a frame.</summary>
    private static readonly Queue<long> s_fullSendQueue = new();
    private static readonly HashSet<long> s_fullSendQueued = new();
    /// <summary>Client: the pieces of the copy and of its overlay on their way.</summary>
    private static Pieces? s_copyPieces, s_overlayPieces;
    /// <summary>Client: what was received and not yet applied, in the order sent, and the one being applied off the main thread.</summary>
    private static readonly Queue<Func<RoadTopology?, Applied>> s_clientWork = new();
    private static Task<Applied>? s_applying;

    /// <summary>A client's result of applying one message: the copy it holds after, what to log, and whether to ask for a whole copy.</summary>
    private readonly struct Applied
    {
        internal readonly RoadTopology? Copy;
        internal readonly string? Said;
        internal readonly bool Resync;
        /// <summary>A whole copy, decoded: link deltas are followed again.</summary>
        internal readonly bool Whole;
        internal Applied(RoadTopology? copy, string? said = null, bool resync = false, bool whole = false)
        { Copy = copy; Said = said; Resync = resync; Whole = whole; }
    }

    /// <summary>The copy this peer answers from, or null.</summary>
    public static RoadTopology? Current { get; private set; }
    /// <summary>Counts every change of <see cref="Current"/> in this session.</summary>
    public static int Revision { get; private set; }
    /// <summary>The <see cref="BridgeJobRegistry.LinkRevision"/> reflected in <see cref="Current"/> (-1 when none built yet).</summary>
    public static int BridgeJobsLinkRevision => s_builtJobsLinkRevision;
    /// <summary>Whether there is a copy with road in it.</summary>
    public static bool Ready => Current != null && Current.PointCount > 0;

    /// <summary>Whether the server needs to rebuild topology for the given network version and bridge-job link revision.</summary>
    internal static bool NeedsRebuild(int networkVersion, int jobsLinkRevision)
    {
        if (Current != null && Current.NetworkVersion == networkVersion && s_builtJobsLinkRevision == jobsLinkRevision)
            return false;
        if (s_failedVersion == networkVersion && s_failedJobsLinkRevision == jobsLinkRevision)
            return false;
        return true;
    }

#if ROADS_TESTS
    /// <summary>Tests: how many full builds started, link updates applied and link delta messages sent in this session.</summary>
    internal static int FullBuildsStarted { get; private set; }
    internal static int LinkDeltasApplied { get; private set; }
    internal static int LinkDeltaPacketsSent { get; private set; }
    internal static Action<long, byte, ZPackage>? OnDataSentForTests;
    /// <summary>Tests: what each peer can be sent, in place of the handshake's (<see cref="RoadNetworkSync.FormatOf"/>).</summary>
    internal static Func<long, PeerFormat>? FormatOfForTests;

    /// <summary>Tests: installs a topology directly and bumps Revision/BridgeJobsLinkRevision.</summary>
    internal static void PublishForTests(RoadTopology? topology, int jobsLinkRevision = 0)
    {
        s_builtJobsLinkRevision = topology != null ? jobsLinkRevision : -1;
        Publish(topology);
    }

    /// <summary>Tests: resets service session, peer state, counters, and current topology.</summary>
    internal static void ResetForTests() { OnDataSentForTests = null; FormatOfForTests = null; Forget(); }
    internal static void SubscribePeerForTests(long peer, long hash) => s_peerHash[peer] = hash;
    /// <summary>Tests: the server's background work waited for and taken as a frame takes it.</summary>
    internal static void FinishBuildForTests()
    {
        s_building?.Wait();
        TakeBuild();
    }
    /// <summary>Tests: <paramref name="built"/> taken as a finished full build is.</summary>
    internal static void TakeBuiltForTests(RoadTopology built, int jobsLinkRevision)
    {
        s_buildingJobsLinkRevision = jobsLinkRevision;
        s_buildingDelta = null;
        s_building = Task.FromResult(built);
        TakeBuild();
    }
    /// <summary>Tests: a message as a client receives it from the server, and all received applied as frames apply them.</summary>
    internal static void ReceiveForTests(ZPackage package) => Receive(package);
    internal static void FinishClientWorkForTests()
    {
        while (s_applying != null || s_clientWork.Count > 0)
        {
            s_applying?.Wait();
            ApplyClientWork();
        }
    }
    internal static void SendWholeForTests(long peer) { s_peerHash[peer] = 0; EnqueueFullSnapshot(peer); DrainFullSnapshotQueue(); }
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
        s_session = null; s_rpc = null; s_building = null; s_buildingDelta = null;
        s_buildingVersion = s_failedVersion = 0;
        s_builtJobsLinkRevision = s_buildingJobsLinkRevision = s_failedJobsLinkRevision = -1;
        s_requested = false; s_awaitingCopy = false;
        s_peerHash.Clear(); s_fullSendQueue.Clear(); s_fullSendQueued.Clear();
        s_copyPieces = s_overlayPieces = null;
        s_clientWork.Clear(); s_applying = null;
#if ROADS_TESTS
        FullBuildsStarted = 0; LinkDeltasApplied = 0; LinkDeltaPacketsSent = 0;
#endif
        Publish(null);
    }

    private static void Publish(RoadTopology? topology)
    {
        if (ReferenceEquals(Current, topology)) return;
        Current = topology;
        Revision++;
    }

    /// <summary>
    /// Splits committed crossings into permanent <see cref="RoadTopology.SourceLink"/>s and bridge-job
    /// <see cref="RoadTopology.ToggleableLink"/>s keyed by <see cref="BridgeJobRecord.JobId"/>, active where the one owner of a
    /// crossing's link (<see cref="BridgeJobRegistry.BlocksTopologyLink(RoadCrossing?, out BridgeJobRecord?)"/>) does not block it.
    /// </summary>
    internal static void CollectCrossingLinks(
        IEnumerable<RoadCrossing> crossings,
        List<RoadTopology.SourceLink> permanentLinks,
        List<RoadTopology.ToggleableLink> toggleableLinks)
    {
        foreach (RoadCrossing c in crossings)
        {
            if (c.Invalid) continue;
            bool blocked = BridgeJobRegistry.BlocksTopologyLink(c, out BridgeJobRecord? job);
            if (job != null)
                toggleableLinks.Add(new RoadTopology.ToggleableLink(job.JobId, (c.FromBank, c.ToBank), active: !blocked));
            else
                permanentLinks.Add((c.FromBank, c.ToBank));
        }
    }

    /// <summary>
    /// Server: a <see cref="BridgeJobRegistry.LinkRevision"/> change with the network unchanged, as a link update of the current
    /// copy (<see cref="RoadTopology.WithLinkStates"/>, off the main thread; sent as a link delta) instead of a full build. The
    /// link states are the crossings' as <see cref="CollectCrossingLinks"/> gives them now; a job's key no longer among them
    /// (its job retired: its crossing a permanent link) is turned on, and keys of no bridge job are left as they are. False where
    /// a full build is needed: another network, no overlay, or a crossing whose job is not in the copy yet. The crossings are the
    /// network's (<paramref name="crossings"/>: tests give their own).
    /// </summary>
    internal static bool TrySyncBridgeJobLinkStates(int networkVersion, int jobsLinkRevision, IEnumerable<RoadCrossing>? crossings = null)
    {
        RoadTopology? current = Current;
        if (current == null || current.NetworkVersion != networkVersion || !current.HasOverlay || s_building != null) return false;
        if (s_builtJobsLinkRevision == jobsLinkRevision) return true;

        var permanent = new List<RoadTopology.SourceLink>();
        var toggleable = new List<RoadTopology.ToggleableLink>();
        CollectCrossingLinks(crossings ?? RoadNetworkGenerator.CopyRoadCrossings(), permanent, toggleable);
        var held = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach ((string key, bool active) in current.LinkStates) held[key] = active;
        var states = new Dictionary<string, bool>(StringComparer.Ordinal);
        var collected = new HashSet<string>(StringComparer.Ordinal);
        foreach (RoadTopology.ToggleableLink link in toggleable)
        {
            if (!held.TryGetValue(link.Key, out bool active)) return false;
            collected.Add(link.Key);
            if (active != link.Active) states[link.Key] = link.Active;
        }
        foreach (KeyValuePair<string, bool> link in held)
            if (!link.Value && !collected.Contains(link.Key) && BridgeJobSelector.IsJobToggleKey(link.Key)) states[link.Key] = true;

        if (states.Count == 0)
        {
            s_builtJobsLinkRevision = jobsLinkRevision;
            return true;
        }
        s_buildingVersion = networkVersion;
        s_buildingJobsLinkRevision = jobsLinkRevision;
        s_buildingDelta = (current.Hash, states);
        s_building = Task.Run(() => current.WithLinkStates(states, encode: true));
        return true;
    }

    private static void ServerTick()
    {
        DrainFullSnapshotQueue();
        if (s_building != null)
        {
            if (s_building.IsCompleted) TakeBuild();
            return;
        }
        // While a generation holds the world the copy is left as it was: its old network stays until the new one is published.
        if (RoadLifecycleManager.HoldsTheWorld) return;
        if (!RoadLifecycleManager.HasNetwork)
        {
            if (Current != null) { s_builtJobsLinkRevision = -1; Publish(null); }
            return;
        }
        int version = RoadSpatialGrid.RoadNetworkVersion;
        int jobsLinkRevision = BridgeJobRegistry.LinkRevision;
        if (!NeedsRebuild(version, jobsLinkRevision)) return;
        if (TrySyncBridgeJobLinkStates(version, jobsLinkRevision)) return;
        // Copied here, on the main thread: the grid, the records and the location list are the game's.
        List<RoadTopology.SourcePoint> points = new();
        foreach (RoadSpatialGrid.RoadPoint p in RoadSpatialGrid.SnapshotAllRoadPoints())
            if (!p.cutOnly) points.Add(new RoadTopology.SourcePoint(p.p, p.h, p.w, p.IsRoad));
        List<RoadTopology.SourceLink> links = new();
        List<RoadTopology.ToggleableLink> toggleableLinks = new();
        CollectCrossingLinks(RoadNetworkGenerator.CopyRoadCrossings(), links, toggleableLinks);
        foreach (StairRun run in StairStructures.Runs)
            links.Add(RoadNetworkGenerator.TopologyLink(run));
        var rules = RoadRules.FromConfig();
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
        s_buildingJobsLinkRevision = jobsLinkRevision;
        s_buildingDelta = null;
#if ROADS_TESTS
        FullBuildsStarted++;
#endif
        s_building = Task.Run(() => RoadTopology.Build(version, reach, points, links, locations, toggleableLinks));
    }

    /// <summary>Server: the finished background work published (a change arriving meanwhile is taken on the next frame), and sent
    /// to the peers: a link update as a link delta, a build as the whole copy to every peer whose copy it changes.</summary>
    private static void TakeBuild()
    {
        Task<RoadTopology>? done = s_building;
        if (done == null) return;
        var delta = s_buildingDelta;
        s_building = null;
        s_buildingDelta = null;
        if (done.IsFaulted || done.IsCanceled)
        {
            s_failedVersion = s_buildingVersion;
            s_failedJobsLinkRevision = s_buildingJobsLinkRevision;
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError("Road topology could not be built: " + done.Exception?.GetBaseException().Message);
            return;
        }
        RoadTopology built = done.Result;
        s_builtJobsLinkRevision = s_buildingJobsLinkRevision;
        Publish(built);
        if (delta is { } d)
        {
#if ROADS_TESTS
            LinkDeltasApplied++;
#endif
            BroadcastLinkDelta(d.parentHash, built, d.states);
        }
        else
        {
            Log(built);
            DispatchFullUpdateToSubscribers(built);
        }
        DrainFullSnapshotQueue();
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

    /// <summary>Client: ask the server once this session, as soon as it is known; then apply what it sends, in order.</summary>
    private static void ClientTick()
    {
        if (!s_requested)
        {
            long server = ZRoutedRpc.instance!.GetServerPeerID();
            if (server != 0)
            {
                s_requested = true;
                SendRequest(server);
            }
        }
        ApplyClientWork();
    }

    private static void SendRequest(long server)
    {
        ZPackage request = new();
        request.Write(RoadTopology.FormatVersion);
        ZRoutedRpc.instance!.InvokeRoutedRPC(server, RequestRpc, request);
    }

    /// <summary>Client: the copy it holds no longer follows the server's: a whole one asked for, once until it comes.</summary>
    private static void RequestResync()
    {
        if (s_awaitingCopy) return;
        s_awaitingCopy = true;
        if (ZRoutedRpc.instance == null) return;
        long server = ZRoutedRpc.instance.GetServerPeerID();
        if (server != 0) SendRequest(server);
    }

    /// <summary>Server: a joining client asks once (or after a link delta it could not follow), and is queued for a whole copy.</summary>
    private static void OnRequest(long sender, ZPackage package)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || sender == ZNet.GetUID() || ZNet.instance.GetPeer(sender) == null) return;
        try
        {
            // A client of another format gets nothing: it keeps no copy and its road features stay unavailable.
            if (package.ReadInt() != RoadTopology.FormatVersion) return;
            s_peerHash[sender] = 0;
            EnqueueFullSnapshot(sender);
            DrainFullSnapshotQueue();
        }
        catch (Exception e) when (e is System.IO.EndOfStreamException || e is ArgumentException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning("Ignored a malformed road topology request: " + e.Message);
        }
    }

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

    /// <summary>Server: send at most <see cref="MaxFullSnapshotPeersPerTick"/> whole copies per frame, each to a peer not already at it.</summary>
    private static void DrainFullSnapshotQueue()
    {
        if (!Ready || !CanSend) return;
        RoadTopology current = Current!;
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

    /// <summary>Server: queues the peers whose copy is not <paramref name="current"/> (by hash) for a whole one; a peer already at it
    /// is sent nothing.</summary>
    private static void DispatchFullUpdateToSubscribers(RoadTopology current)
    {
        if (!Ready || !CanSend) return;
        PruneDisconnectedSubscribers();
        foreach (KeyValuePair<long, long> peer in s_peerHash)
            if (peer.Value != current.Hash) EnqueueFullSnapshot(peer.Key);
    }

    /// <summary>Server: whether there is a session to send to.</summary>
    private static bool CanSend =>
#if ROADS_TESTS
        OnDataSentForTests != null && ZNet.instance != null ||
#endif
        ZNet.instance != null && ZRoutedRpc.instance != null;

    /// <summary>What <paramref name="peer"/> can be sent (<see cref="RoadNetworkSync.FormatOf"/>).</summary>
    private static PeerFormat FormatOf(long peer)
    {
#if ROADS_TESTS
        if (FormatOfForTests != null) return FormatOfForTests(peer);
#endif
        return RoadNetworkSync.FormatOf(peer);
    }

    /// <summary>Server: each peer at <paramref name="parentHash"/> whose build follows link deltas (<see cref="PeerFormat.GetsChanges"/>)
    /// is sent the changed link states; any other peer not at <paramref name="next"/> is queued for the whole copy.</summary>
    private static void BroadcastLinkDelta(long parentHash, RoadTopology next, IReadOnlyDictionary<string, bool> states)
    {
        if (!CanSend) return;
        PruneDisconnectedSubscribers();
        ZPackage? pkg = null;
        foreach (long peer in new List<long>(s_peerHash.Keys))
        {
            long have = s_peerHash[peer];
            if (have == next.Hash) continue;
            if (have == parentHash && FormatOf(peer).GetsChanges)
            {
                pkg ??= EncodeLinkDeltaPackage(parentHash, next.Hash, next.NetworkVersion, states);
                SendDataRpc(peer, KindLinkDelta, new ZPackage(pkg.GetArray()));
#if ROADS_TESTS
                LinkDeltaPacketsSent++;
#endif
                s_peerHash[peer] = next.Hash;
            }
            else EnqueueFullSnapshot(peer);
        }
    }

    internal static ZPackage EncodeLinkDeltaPackage(long parentHash, long expectedHash, int networkVersion, IReadOnlyDictionary<string, bool> states)
    {
        ZPackage msg = new();
        msg.Write(KindLinkDelta);
        msg.Write(parentHash);
        msg.Write(expectedHash);
        msg.Write(networkVersion);
        msg.Write(states.Count);
        foreach (var kv in states) { msg.Write(kv.Key); msg.Write(kv.Value); }
        return msg;
    }

    /// <summary>Server: the whole copy, then its overlay where it has toggleable links and the peer's build follows them, each in
    /// <see cref="ChunkBytes"/> pieces. Both were made with the copy, off the main thread.</summary>
    private static void SendTo(long peer, RoadTopology current)
    {
        SendPieces(peer, KindChunk, current.Hash, current.Bytes);
        if (current.OverlayBytes is { } overlay && FormatOf(peer).GetsChanges)
            SendPieces(peer, KindOverlay, current.Hash, overlay);
    }

    private static void SendPieces(long peer, byte kind, long hash, byte[] bytes)
    {
        int pieces = Math.Max(1, (bytes.Length + ChunkBytes - 1) / ChunkBytes);
        for (int i = 0; i < pieces; i++)
        {
            int offset = i * ChunkBytes, length = Math.Min(ChunkBytes, bytes.Length - offset);
            byte[] part = new byte[length];
            Buffer.BlockCopy(bytes, offset, part, 0, length);
            ZPackage msg = new();
            msg.Write(kind);
            msg.Write(hash);
            msg.Write(i);
            msg.Write(pieces);
            msg.Write(part);
            SendDataRpc(peer, kind, msg);
        }
    }

    private static void SendDataRpc(long peer, byte kind, ZPackage msg)
    {
#if ROADS_TESTS
        OnDataSentForTests?.Invoke(peer, kind, new ZPackage(msg.GetArray()));
        if (ZRoutedRpc.instance == null) return;
#endif
        ZRoutedRpc.instance!.InvokeRoutedRPC(peer, DataRpc, msg);
    }

    /// <summary>Client: the pieces of one copy (or overlay) of one hash on their way.</summary>
    private sealed class Pieces
    {
        internal readonly long Hash;
        private readonly byte[]?[] m_parts;
        internal Pieces(long hash, int count) { Hash = hash; m_parts = new byte[count][]; }
        internal int Count => m_parts.Length;

        /// <summary>The whole, once the last piece is in; null before.</summary>
        internal byte[]? Add(int index, byte[] part)
        {
            m_parts[index] = part;
            int total = 0;
            foreach (byte[]? piece in m_parts)
            {
                if (piece == null) return null;
                total += piece.Length;
            }
            byte[] whole = new byte[total];
            int at = 0;
            foreach (byte[]? piece in m_parts) { Buffer.BlockCopy(piece!, 0, whole, at, piece!.Length); at += piece.Length; }
            return whole;
        }
    }

    /// <summary>Client: one piece in; the whole when it was the last.</summary>
    private static byte[]? Gather(ref Pieces? pieces, ZPackage package)
    {
        long hash = package.ReadLong();
        int index = package.ReadInt(), count = package.ReadInt();
        byte[] part = package.ReadByteArray();
        if (count <= 0 || count > MostChunks || index < 0 || index >= count) return null;
        if (pieces == null || pieces.Hash != hash || pieces.Count != count) pieces = new Pieces(hash, count);
        byte[]? whole = pieces.Add(index, part);
        if (whole != null) pieces = null;
        return whole;
    }

    private static void OnData(long sender, ZPackage package)
    {
        if (RoadLifecycleManager.HoldsTheNetwork || ZRoutedRpc.instance == null || sender != ZRoutedRpc.instance.GetServerPeerID()) return;
        Receive(package);
    }

    /// <summary>Client: a message from the server, queued to be applied off the main thread in the order sent (<see cref="ApplyClientWork"/>).</summary>
    private static void Receive(ZPackage package)
    {
        try
        {
            byte kind = package.ReadByte();
            if (kind == KindChunk)
            {
                long hash = PeekHash(package);
                if (Gather(ref s_copyPieces, package) is { } whole) s_clientWork.Enqueue(_ => Decode(whole, hash));
            }
            else if (kind == KindOverlay)
            {
                long hash = PeekHash(package);
                if (Gather(ref s_overlayPieces, package) is { } whole) s_clientWork.Enqueue(held => Attach(held, whole, hash));
            }
            else if (kind == KindLinkDelta && !s_awaitingCopy)
            {
                long parentHash = package.ReadLong();
                long expectedHash = package.ReadLong();
                int networkVersion = package.ReadInt();
                int count = package.ReadInt();
                if (count < 0 || count > MostLinkStates) { RequestResync(); return; }
                var states = new Dictionary<string, bool>(count, StringComparer.Ordinal);
                for (int i = 0; i < count; i++) states[package.ReadString()] = package.ReadBool();
                s_clientWork.Enqueue(held => Follow(held, parentHash, expectedHash, networkVersion, states));
            }
        }
        catch (Exception e) when (e is System.IO.EndOfStreamException || e is ArgumentException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning("Ignored a malformed road topology message: " + e.Message);
        }
    }

    private static long PeekHash(ZPackage package)
    {
        int at = package.GetPos();
        long hash = package.ReadLong();
        package.SetPos(at);
        return hash;
    }

    private static Applied Decode(byte[] whole, long hash)
    {
        RoadTopology? copy = RoadTopology.Deserialize(whole);
        if (copy == null || copy.Hash != hash)
            return new Applied(null, "The server's road topology could not be read; road features that need it stay unavailable.");
        return new Applied(copy, $"Received road topology {copy.Hash:x16}: {copy.PointCount} points, {copy.Components} connected network(s), " +
            $"{copy.AccessCount} location(s) with a road end.", whole: true);
    }

    private static Applied Attach(RoadTopology? held, byte[] overlay, long hash)
    {
        if (held == null || held.Hash != hash) return new Applied(null);
        return held.WithOverlay(overlay) is { } attached
            ? new Applied(attached)
            : new Applied(null, "The road topology's overlay could not be read; its link changes come as whole copies.");
    }

    private static Applied Follow(RoadTopology? held, long parentHash, long expectedHash, int networkVersion, Dictionary<string, bool> states)
    {
        if (held == null || held.Hash != parentHash || !held.HasOverlay)
            return new Applied(null, $"Road topology link delta mismatch (have {held?.Hash ?? 0:x16}, expected {parentHash:x16}); requesting full snapshot.", resync: true);
        RoadTopology next = held.WithLinkStates(states, networkVersion);
        if (next.Hash != expectedHash)
            return new Applied(null, $"Road topology link delta hash mismatch (got {next.Hash:x16}, expected {expectedHash:x16}); requesting full snapshot.", resync: true);
        return new Applied(next);
    }

    /// <summary>Client: the message being applied taken once done, and the next started off the main thread from the copy then held.</summary>
    private static void ApplyClientWork()
    {
        if (s_applying != null)
        {
            if (!s_applying.IsCompleted) return;
            Task<Applied> done = s_applying;
            s_applying = null;
            if (done.IsFaulted || done.IsCanceled)
            {
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning("A road topology message could not be applied: " + done.Exception?.GetBaseException().Message);
                RequestResync();
            }
            else
            {
                Applied applied = done.Result;
                if (applied.Resync)
                {
                    if (applied.Said != null) ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning(applied.Said);
                    RequestResync();
                }
                else if (applied.Copy != null)
                {
                    if (applied.Whole) s_awaitingCopy = false;
                    Publish(applied.Copy);
                    if (applied.Said != null) ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(applied.Said);
                }
                else if (applied.Said != null) ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning(applied.Said);
            }
        }
        if (s_clientWork.Count == 0) return;
        Func<RoadTopology?, Applied> next = s_clientWork.Dequeue();
        RoadTopology? held = Current;
        s_applying = Task.Run(() => next(held));
    }
}
