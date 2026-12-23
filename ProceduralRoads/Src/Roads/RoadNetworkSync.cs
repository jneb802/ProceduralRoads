using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx.Logging;
using Jotunn.Entities;
using Jotunn.Managers;

namespace ProceduralRoads;

/// <summary>
/// The road network's points, sent by the server to its validated same-version modded peers (the version handshake's
/// RpcHandlers.ValidatedPeers) so a client can read them: its road queries answer (RoadSpatialGrid.RoadHeightAt,
/// GetRoadPointsNearPosition, the on-road checks) and RoadLifecycleManager.HasNetwork is true; it writes nothing
/// (RoadLifecycleManager.WritesTheNetwork). Over one Jotunn CustomRPC, which compresses and slices a big package.
/// The one rule for what is sent and when (docs/OWNERS.md), event-driven, never on a timer, a poll or an Update loop:
/// <list type="bullet">
/// <item>the whole network once, when a peer joins (its PeerInfo handled: <see cref="Publish"/>);</item>
/// <item>after that only when the network changed (RoadSpatialGrid.RoadNetworkVersion: a generation ended, road_regen_islands,
/// a manual road), once per change (<see cref="Publish"/> from the lifecycle and ManualRoads.Commit);</item>
/// <item>"gone" when a generation starts (<see cref="Gone"/>);</item>
/// <item>never again to a peer already sent the current version (<see cref="s_sent"/>).</item>
/// </list>
/// A vanilla peer, a peer with another version, a dedicated server alone and single player are sent nothing.
/// Another owner hears of each real change (<see cref="NetworkChanged"/>) and may add a record of its own to the same send
/// (<see cref="AddRecord"/>): it rides the package above, at the same times, with no RPC of its own.
/// </summary>
public static class RoadNetworkSync
{
    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;

    internal const string RpcName = "ProceduralRoads_RoadNetwork";

    /// <summary>The package's own layout: [format][mod version][network version][kind], then for <see cref="Full"/> [count]
    /// and per record [name][bytes], or for <see cref="DeltaKind"/> [parentVersion][commitCount][wire deltas...][extraCount][extra records...].
    /// A client refuses any other format or version.</summary>
    internal const int Format = 1;
    private const byte Full = 1, GoneKind = 2, DeltaKind = 3, ResyncRequestKind = 4;

    /// <summary>Send a delta packet only when it is strictly smaller than this share of the full snapshot size.</summary>
    internal const float DeltaMaxSnapshotRatio = 0.5f;

    /// <summary>Maximum full-snapshot peers sent per frame when <see cref="PublishAsync"/> paces delivery.</summary>
    internal const int MaxFullSnapshotPeersPerTick = 1;

    /// <summary>Minimum interval (seconds) between honoured client resync requests from the same peer.</summary>
    private const double ResyncCooldownSeconds = 2.0;

    private static CustomRPC? s_rpc;

    /// <summary>Whether a connected peer is one the version handshake validated (same version, modded): given once, with the
    /// RPC (<see cref="Register"/>; the plugin's is RpcHandlers.ValidatedPeers). Before that, no peer is.</summary>
    private static Func<ZNetPeer, bool> s_isValidated = _ => false;

    /// <summary>Whether <paramref name="peer"/> is connected, ready, and validated by the version handshake.</summary>
    internal static bool IsValidatedPeer(ZNetPeer? peer) => peer != null && peer.IsReady() && s_isValidated(peer);

    /// <summary>The network version each peer (by id) was last sent: 0 for "gone". A peer not here was sent nothing yet.</summary>
    private static readonly Dictionary<long, int> s_sent = new();

    /// <summary>Paced full-snapshot delivery state for <see cref="PublishAsync"/> / <see cref="Tick"/>.</summary>
    private static readonly Queue<long> s_pacedFullQueue = new();
    private static readonly HashSet<long> s_pacedFullQueued = new();
    private static System.Threading.Tasks.Task<byte[]>? s_preparingFull;
    private static int s_preparingVersion;
    private static byte[]? s_preparedFullBytes;
    private static int s_preparedFullVersion;

    /// <summary>Per-peer timestamp (seconds) of last honoured client resync request.</summary>
    private static readonly Dictionary<long, double> s_lastResyncAt = new();
    /// <summary>Peers whose resync request arrived inside cooldown and must be sent a full snapshot once cooldown expires.</summary>
    private static readonly Dictionary<long, double> s_deferredResyncDue = new();
    private static readonly System.Diagnostics.Stopwatch s_clock = System.Diagnostics.Stopwatch.StartNew();
    internal static Func<double> ClockSeconds = () => s_clock.Elapsed.TotalSeconds;

#if ROADS_TESTS
    internal static System.Threading.Tasks.Task? PendingBackgroundSnapshotForTests => s_preparingFull;
    internal static bool HasPreparedFullBytesForTests => s_preparedFullBytes != null;
#endif

    /// <summary>Diagnostics/tests: count of automatic full-snapshot resync requests sent by this client.</summary>
    internal static int ResyncRequestsSent { get; private set; }
    /// <summary>Diagnostics/tests: count of delta packages sent by this server in the current session.</summary>
    internal static int DeltasSent { get; private set; }

    /// <summary>
    /// Raised once per real change of the network this peer holds or reads, with its version (0: none). On the server when
    /// <see cref="Publish"/> or <see cref="Gone"/> finds a version other than the one last raised (a generation's end,
    /// road_regen_islands, a manual road, a loaded network; "gone" as a generation starts), before any peer is sent it, so a
    /// record's writer (<see cref="AddRecord"/>) reads the new network. On a client once a package was read
    /// (<see cref="Receive"/>: taken, gone or refused). A peer joining changes nothing and raises nothing: it is sent the
    /// current network, every record included. Never on a timer, a poll or an Update loop.
    /// </summary>
    public static event Action<int>? NetworkChanged;

    /// <summary>The version <see cref="NetworkChanged"/> was last raised for on this peer (0: none yet, or none).</summary>
    private static int s_raised;

    /// <summary>The records other owners send with the network (<see cref="AddRecord"/>), after
    /// RoadNetworkPersistence.SentRecords, in the order added.</summary>
    private static readonly List<(string name, Func<byte[]?> write, Action<byte[]?> read)> s_records = new();

    /// <summary>
    /// Another owner's record, sent with the road network in the same package, to the same peers, at the same times (a join,
    /// once per change): no second RPC, and the road points are not sent twice. <paramref name="write"/> runs on the server as
    /// a package is made, after <see cref="NetworkChanged"/> (null leaves the record out of it); <paramref name="read"/> on a
    /// client once the network it came with was taken, with the record's bytes, or null where the package had none. A client
    /// whose network goes is told by <see cref="NetworkChanged"/> (0). Added once, before the game starts, on server and client
    /// alike (one build: a record a client's build does not send refuses the package, as any other). With none added the
    /// package is byte for byte what it was without this.
    /// </summary>
    public static void AddRecord(string name, Func<byte[]?> write, Action<byte[]?> read)
    {
        if (write == null) throw new ArgumentNullException(nameof(write));
        if (read == null) throw new ArgumentNullException(nameof(read));
        if (string.IsNullOrEmpty(name) || Array.Exists(RoadNetworkPersistence.SentRecords, r => r.name == name) || s_records.Exists(r => r.name == name))
            throw new ArgumentException($"a road network record named \"{name}\" is sent already", nameof(name));
        s_records.Add((name, write, read));
    }

    /// <summary>Tests: the records other owners added, dropped.</summary>
    internal static void ForgetRecords() => s_records.Clear();

    /// <summary>Register the RPC, once, before the game starts (Jotunn registers its RPCs at Game.Start), with the check of
    /// which peers the version handshake validated.</summary>
    public static void Register(Func<ZNetPeer, bool> isValidated)
    {
        s_isValidated = isValidated;
        s_rpc = NetworkManager.Instance.AddRPC(RpcName, OnServerReceive, OnClientReceive);
    }

    /// <summary>The world unloaded, or a peer left: what it was sent is forgotten.</summary>
    internal static void Reset()
    {
        s_sent.Clear();
        s_raised = 0;
        s_pacedFullQueue.Clear();
        s_pacedFullQueued.Clear();
        s_preparingFull = null;
        s_preparingVersion = 0;
        s_preparedFullBytes = null;
        s_preparedFullVersion = 0;
        s_lastResyncAt.Clear();
        s_deferredResyncDue.Clear();
        ClockSeconds = () => s_clock.Elapsed.TotalSeconds;
        ResyncRequestsSent = 0;
        DeltasSent = 0;
    }

    internal static void PeerLeft(long uid)
    {
        s_sent.Remove(uid);
        s_lastResyncAt.Remove(uid);
        s_deferredResyncDue.Remove(uid);
    }

    /// <summary>The server, once anything may have changed what its peers should hold (a peer joined, a generation ended, a
    /// manual road was added, a network was loaded): every validated peer not already at the current network is sent a compact
    /// delta when on a contiguous ancestor commit, or the full network otherwise, or "gone" when there is none. A peer at the
    /// current version is sent nothing.</summary>
    internal static void Publish() => SendTo(RoadLifecycleManager.HasNetwork ? RoadSpatialGrid.RoadNetworkVersion : 0, paceFullSnapshots: false);

    /// <summary>
    /// Server non-blocking publish: immediately dispatches compact delta packets to live peers at an ancestor version, while
    /// serializing any required full snapshots off the main thread and pacing full-snapshot delivery at
    /// <see cref="MaxFullSnapshotPeersPerTick"/> peer per frame via <see cref="Tick"/>.
    /// </summary>
    internal static void PublishAsync() => SendTo(RoadLifecycleManager.HasNetwork ? RoadSpatialGrid.RoadNetworkVersion : 0, paceFullSnapshots: true);

    /// <summary>Server per-frame pump (ProceduralRoadsPlugin.Update) draining at most <see cref="MaxFullSnapshotPeersPerTick"/>
    /// paced full snapshots queued by <see cref="PublishAsync"/>.</summary>
    internal static void Tick()
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || s_rpc == null || ZNet.instance == null) return;
        if (s_deferredResyncDue.Count > 0)
            PromoteDeferredResyncs();
        if (s_preparingFull != null)
        {
            if (!s_preparingFull.IsCompleted) return;
            var done = s_preparingFull;
            int builtVersion = s_preparingVersion;
            s_preparingFull = null;
            if (done.IsFaulted || done.IsCanceled)
            {
                Log.LogError($"[SYNC] background road network serialization failed: {done.Exception?.GetBaseException().Message}");
                return;
            }
            if (RoadLifecycleManager.HasNetwork && RoadSpatialGrid.RoadNetworkVersion == builtVersion && s_pacedFullQueue.Count > 0)
            {
                s_preparedFullBytes = done.Result;
                s_preparedFullVersion = builtVersion;
            }
            else
            {
                s_preparedFullBytes = null;
                s_preparedFullVersion = 0;
            }
        }
        if (s_pacedFullQueue.Count == 0 || !RoadLifecycleManager.HasNetwork)
        {
            s_preparedFullBytes = null;
            s_preparedFullVersion = 0;
            return;
        }
        int version = RoadSpatialGrid.RoadNetworkVersion;
        if (version == 0)
        {
            s_pacedFullQueue.Clear();
            s_pacedFullQueued.Clear();
            s_preparedFullBytes = null;
            s_preparedFullVersion = 0;
            return;
        }
        if (s_preparedFullBytes == null || s_preparedFullVersion != version)
        {
            s_preparedFullBytes = null;
            s_preparedFullVersion = 0;
            StartBackgroundSnapshot(version);
            return;
        }
        int sent = 0;
        while (sent < MaxFullSnapshotPeersPerTick && s_pacedFullQueue.Count > 0)
        {
            long uid = s_pacedFullQueue.Dequeue();
            s_pacedFullQueued.Remove(uid);
            ZNetPeer? peer = ZNet.instance.GetPeer(uid);
            if (peer == null || !peer.IsReady() || !s_isValidated(peer)) continue;
            if (s_sent.TryGetValue(uid, out int at) && at == version) continue;
            s_rpc.SendPackage(uid, new ZPackage(s_preparedFullBytes));
            s_sent[uid] = version;
            s_deferredResyncDue.Remove(uid);
            sent++;
            Log.LogInfo($"[SYNC] sent peer {uid} the road network {version} ({s_preparedFullBytes.Length} bytes before compression)");
        }
        if (s_pacedFullQueue.Count == 0)
        {
            s_preparedFullBytes = null;
            s_preparedFullVersion = 0;
            PruneStagedPayloadsForLivePeers();
        }
    }

    private static void PromoteDeferredResyncs()
    {
        double now = ClockSeconds();
        List<long>? duePeers = null;
        foreach (var kv in s_deferredResyncDue)
            if (now >= kv.Value) (duePeers ??= new List<long>()).Add(kv.Key);
        if (duePeers == null) return;
        int version = RoadLifecycleManager.HasNetwork ? RoadSpatialGrid.RoadNetworkVersion : 0;
        foreach (long uid in duePeers)
        {
            s_deferredResyncDue.Remove(uid);
            ZNetPeer? peer = ZNet.instance!.GetPeer(uid);
            if (peer == null || !peer.IsReady() || !s_isValidated(peer)) continue;
            s_lastResyncAt[uid] = now;
            if (version == 0)
            {
                s_rpc!.SendPackage(uid, new ZPackage(Package(0, null)));
                s_sent[uid] = 0;
                continue;
            }
            if (s_pacedFullQueued.Add(uid)) s_pacedFullQueue.Enqueue(uid);
            StartBackgroundSnapshot(version);
        }
    }

    private static void PruneStagedPayloadsForLivePeers()
    {
        if (ZNet.instance == null) return;
        var versions = new List<int>();
        foreach (ZNetPeer peer in ZNet.instance.GetPeers())
        {
            if (peer == null || !peer.IsReady() || !s_isValidated(peer)) continue;
            if (s_sent.TryGetValue(peer.m_uid, out int v)) versions.Add(v);
        }
        RoadNetworkCommitLog.PruneStagedIslandPayloads(versions);
    }

    private static void StartBackgroundSnapshot(int version)
    {
        if (s_preparingFull != null && s_preparingVersion == version) return;
        var extra = ExtraRecords();
        var starts = RoadNetworkGenerator.GetRoadStartPoints();
        s_preparingVersion = version;
        s_preparingFull = System.Threading.Tasks.Task.Run(() =>
        {
            var records = new List<(string name, byte[] bytes)>();
            foreach (var (name, key) in RoadNetworkPersistence.SentRecords)
                if (RoadNetworkPersistence.CurrentRecord(key, starts) is byte[] bytes) records.Add((name, bytes));
            records.AddRange(extra);
            return Package(version, records);
        });
    }

    /// <summary>The server: a generation started; every peer sent a network is told it is gone.</summary>
    internal static void Gone() => SendTo(0, paceFullSnapshots: false);

    private static void SendTo(int version, bool paceFullSnapshots)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork) return;
        Changed(version);
        if (s_rpc == null || ZNet.instance == null) return;
        if (version == 0 || s_preparedFullVersion != version)
        {
            if (version == 0)
            {
                s_pacedFullQueue.Clear();
                s_pacedFullQueued.Clear();
                s_deferredResyncDue.Clear();
            }
            s_preparedFullBytes = null;
            s_preparedFullVersion = 0;
        }
        byte[]? full = null;
        List<(string name, byte[] bytes)>? extraRecords = null;
        int extraRecordsBytes = 0;
        int estimatedSnapshotBytes = Math.Max(256, RoadSpatialGrid.StoredPointRecords * 36);
        foreach (ZNetPeer peer in ZNet.instance.GetPeers())
        {
            if (peer == null || !peer.IsReady() || !s_isValidated(peer)) continue;
            bool known = s_sent.TryGetValue(peer.m_uid, out int at);
            if (known ? at == version : version == 0) { s_sent[peer.m_uid] = version; continue; }
            if (version == 0)
            {
                s_rpc.SendPackage(peer.m_uid, new ZPackage(Package(0, null)));
                s_sent[peer.m_uid] = 0;
                s_deferredResyncDue.Remove(peer.m_uid);
                Log.LogInfo($"[SYNC] told peer {peer.m_uid} the road network is gone");
                continue;
            }
            if (known && at != 0 && RoadNetworkCommitLog.TryGetDeltaChain(at, version, out List<NetworkDeltaCommit> chain))
            {
                if (extraRecords == null)
                {
                    extraRecords = ExtraRecords();
                    extraRecordsBytes = MeasureExtraRecordsBytes(extraRecords);
                }
                byte[] deltaBytes = DeltaPackage(at, version, chain, extraRecords);
                int deltaNetworkBytes = Math.Max(0, deltaBytes.Length - extraRecordsBytes);
                int fullNetworkBytes = full != null ? Math.Max(256, full.Length - extraRecordsBytes) : estimatedSnapshotBytes;
                int threshold = (int)(fullNetworkBytes * DeltaMaxSnapshotRatio);
                if (deltaNetworkBytes < threshold)
                {
                    s_rpc.SendPackage(peer.m_uid, new ZPackage(deltaBytes));
                    s_sent[peer.m_uid] = version;
                    s_deferredResyncDue.Remove(peer.m_uid);
                    DeltasSent++;
                    Log.LogInfo($"[SYNC] sent peer {peer.m_uid} road network delta {at} -> {version} ({chain.Count} commit(s), {deltaBytes.Length} bytes before compression)");
                    continue;
                }
            }
            if (paceFullSnapshots)
            {
                if (s_pacedFullQueued.Add(peer.m_uid)) s_pacedFullQueue.Enqueue(peer.m_uid);
                StartBackgroundSnapshot(version);
                continue;
            }
            byte[] bytes = full ??= Package(version, Records());
            s_rpc.SendPackage(peer.m_uid, new ZPackage(bytes));
            s_sent[peer.m_uid] = version;
            s_deferredResyncDue.Remove(peer.m_uid);
            Log.LogInfo($"[SYNC] sent peer {peer.m_uid} the road network {version} ({bytes.Length} bytes before compression)");
        }
        if (version != 0 && s_pacedFullQueue.Count == 0)
            PruneStagedPayloadsForLivePeers();
    }

    private static int MeasureExtraRecordsBytes(IReadOnlyList<(string name, byte[] bytes)> extraRecords)
    {
        int total = 0;
        for (int i = 0; i < extraRecords.Count; i++)
            total += System.Text.Encoding.UTF8.GetByteCount(extraRecords[i].name) + extraRecords[i].bytes.Length + 8;
        return total;
    }

    /// <summary>The server: the records sent with the network, the road network's own (RoadNetworkGenerator.SentRecords), then
    /// each added one its writer gave bytes for (<see cref="AddRecord"/>). A writer that throws leaves its record out.</summary>
    private static List<(string name, byte[] bytes)> Records()
    {
        List<(string name, byte[] bytes)> records = RoadNetworkGenerator.SentRecords();
        records.AddRange(ExtraRecords());
        return records;
    }

    private static List<(string name, byte[] bytes)> ExtraRecords()
    {
        var extra = new List<(string name, byte[] bytes)>(s_records.Count);
        foreach (var (name, write, _) in s_records)
        {
            byte[]? bytes = null;
            try { bytes = write(); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Log.LogError($"[SYNC] the {name} record could not be written, sent without it: {e}"); }
            if (bytes != null) extra.Add((name, bytes));
        }
        return extra;
    }

    /// <summary><see cref="NetworkChanged"/>, raised where <paramref name="version"/> is not the one last raised. A listener that
    /// throws is logged and keeps no other from hearing it.</summary>
    private static void Changed(int version)
    {
        if (version == s_raised) return;
        s_raised = version;
        if (NetworkChanged == null) return;
        foreach (Delegate listener in NetworkChanged.GetInvocationList())
        {
            try { ((Action<int>)listener)(version); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Log.LogError($"[SYNC] a road network change listener failed: {e}"); }
        }
    }

    /// <summary>The package for <paramref name="version"/> (0: gone) and its records.</summary>
    internal static byte[] Package(int version, IReadOnlyList<(string name, byte[] bytes)>? records)
    {
        var pkg = new ZPackage();
        pkg.Write(Format);
        pkg.Write(ProceduralRoadsPlugin.ModVersion);
        pkg.Write(version);
        pkg.Write(version == 0 ? GoneKind : Full);
        if (version != 0)
        {
            pkg.Write(records!.Count);
            foreach (var (name, bytes) in records) { pkg.Write(name); pkg.Write(bytes); }
        }
        return pkg.GetArray();
    }

    /// <summary>Compact delta package moving a client from <paramref name="parentVersion"/> to <paramref name="version"/>.</summary>
    internal static byte[] DeltaPackage(int parentVersion, int version, IReadOnlyList<NetworkDeltaCommit> chain,
        IReadOnlyList<(string name, byte[] bytes)>? extraRecords = null)
    {
        var pkg = new ZPackage();
        pkg.Write(Format);
        pkg.Write(ProceduralRoadsPlugin.ModVersion);
        pkg.Write(version);
        pkg.Write(DeltaKind);
        pkg.Write(parentVersion);
        using (var ms = new System.IO.MemoryStream())
        {
            using (var w = new System.IO.BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write(chain.Count);
                for (int i = 0; i < chain.Count; i++) RoadNetworkCommitLog.WriteWireDelta(w, chain[i]);
            }
            pkg.Write(ms.ToArray());
        }
        int extraCount = extraRecords?.Count ?? 0;
        pkg.Write(extraCount);
        if (extraRecords != null)
            foreach (var (name, bytes) in extraRecords) { pkg.Write(name); pkg.Write(bytes); }
        return pkg.GetArray();
    }

    /// <summary>Client -> server full-snapshot resync request after a delta hash/version mismatch.</summary>
    internal static byte[] ResyncRequestPackage(int haveVersion)
    {
        var pkg = new ZPackage();
        pkg.Write(Format);
        pkg.Write(ProceduralRoadsPlugin.ModVersion);
        pkg.Write(haveVersion);
        pkg.Write(ResyncRequestKind);
        return pkg.GetArray();
    }

    private static void RequestFullSnapshotFromServer()
    {
        ResyncRequestsSent++;
        if (s_rpc == null || ZRoutedRpc.instance == null) return;
        long server = ZRoutedRpc.instance.GetServerPeerID();
        if (server == 0) return;
        s_rpc.SendPackage(server, new ZPackage(ResyncRequestPackage(RoadSpatialGrid.RoadNetworkVersion)));
    }

    /// <summary>Server: handles full-snapshot resync requests from validated clients whose delta failed version verification.</summary>
    private static IEnumerator OnServerReceive(long sender, ZPackage package)
    {
        HandleServerRequest(sender, package);
        yield break;
    }

    internal static bool HandleServerRequest(long sender, ZPackage package)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || s_rpc == null || ZNet.instance == null) return false;
        ZNetPeer? peer = ZNet.instance.GetPeer(sender);
        if (peer == null || !peer.IsReady() || !s_isValidated(peer)) return false;
        try
        {
            int format = package.ReadInt();
            if (format != Format) return false;
            string mod = package.ReadString();
            if (mod != ProceduralRoadsPlugin.ModVersion) return false;
            int clientVersion = package.ReadInt();
            byte kind = package.ReadByte();
            if (kind != ResyncRequestKind) return false;
            double now = ClockSeconds();
            if (s_lastResyncAt.TryGetValue(sender, out double last) && now - last < ResyncCooldownSeconds)
            {
                s_sent.Remove(sender);
                s_deferredResyncDue[sender] = last + ResyncCooldownSeconds;
                return false;
            }
            s_lastResyncAt[sender] = now;
            s_deferredResyncDue.Remove(sender);
            s_sent.Remove(sender);
            if (!RoadLifecycleManager.HasNetwork)
            {
                s_rpc.SendPackage(sender, new ZPackage(Package(0, null)));
                s_sent[sender] = 0;
                return true;
            }
            int version = RoadSpatialGrid.RoadNetworkVersion;
            byte[] full = Package(version, Records());
            s_rpc.SendPackage(sender, new ZPackage(full));
            s_sent[sender] = version;
            Log.LogInfo($"[SYNC] resent full road network {version} to peer {sender} after delta resync request (client had {clientVersion}, {full.Length} bytes)");
            return true;
        }
        catch (Exception e) when (!(e is OutOfMemoryException))
        {
            Log.LogWarning($"[SYNC] ignored malformed road network request from peer {sender}: {e.Message}");
            return false;
        }
    }

    private static IEnumerator OnClientReceive(long sender, ZPackage package)
    {
        if (ZNet.instance == null || ZNet.instance.IsServer()) yield break;
        if (ZRoutedRpc.instance == null || sender != ZRoutedRpc.instance.GetServerPeerID())
        {
            Log.LogWarning($"[SYNC] a road network package from peer {sender}, not the server: ignored");
            yield break;
        }
        Receive(package);
    }

    /// <summary>
    /// A client: the server's package read. A full network is read through the one reader (RoadNetworkGenerator.LoadReceivedNetwork)
    /// and must come out at the server's version; a delta package (<see cref="DeltaKind"/>) patches the client grid in place
    /// and verifies <see cref="RoadSpatialGrid.RoadNetworkVersion"/> == server version, automatically requesting a full snapshot
    /// on any mismatch; "gone", another format or mod version, a record not sent by this build, or a full-read failure leaves
    /// this client no network. Never generates one. True when a network was taken. The records other owners added
    /// (<see cref="AddRecord"/>) go to their readers once the network was taken; then <see cref="NetworkChanged"/>.
    /// </summary>
    internal static bool Receive(ZPackage package)
    {
        if (RoadLifecycleManager.HoldsTheNetwork) return false;
        string? refused = null;
        int version = 0;
        var records = new Dictionary<int, byte[]>();
        var added = new Dictionary<string, byte[]>();
        try
        {
            int format = package.ReadInt();
            string mod = format == Format ? package.ReadString() : "";
            if (format != Format) refused = $"package format {format} (this build reads {Format})";
            else if (mod != ProceduralRoadsPlugin.ModVersion) refused = $"sent by {ProceduralRoadsPlugin.ModName} {mod} (this client runs {ProceduralRoadsPlugin.ModVersion})";
            else
            {
                version = package.ReadInt();
                byte kind = package.ReadByte();
                if (kind == GoneKind && version == 0)
                {
                    RoadNetworkGenerator.ForgetReceivedNetwork();
                    Log.LogInfo("[SYNC] the server's road network is gone (a generation started there)");
                    Changed(0);
                    return false;
                }
                if (kind == DeltaKind && version != 0)
                {
                    return ReceiveDelta(package, version);
                }
                if (kind != Full || version == 0) refused = $"package kind {kind} for version {version}";
                else
                {
                    int count = package.ReadInt();
                    if (count < 0 || count > RoadNetworkPersistence.SentRecords.Length + s_records.Count) refused = $"{count} records";
                    for (int i = 0; refused == null && i < count; i++)
                    {
                        string name = package.ReadString();
                        byte[] bytes = package.ReadByteArray();
                        int key = Array.FindIndex(RoadNetworkPersistence.SentRecords, r => r.name == name);
                        if (key >= 0 && !records.ContainsKey(RoadNetworkPersistence.SentRecords[key].key)) records[RoadNetworkPersistence.SentRecords[key].key] = bytes;
                        else if (key < 0 && s_records.Exists(r => r.name == name) && !added.ContainsKey(name)) added[name] = bytes;
                        else refused = $"record {name}";
                    }
                }
            }
        }
        catch (Exception e) when (!(e is OutOfMemoryException)) { refused = $"{e.GetType().Name}: {e.Message}"; }
        if (refused == null && !RoadNetworkGenerator.LoadReceivedNetwork(records)) refused = "its records could not be read (see above)";
        if (refused == null && RoadSpatialGrid.RoadNetworkVersion != version)
            refused = $"it read as network {RoadSpatialGrid.RoadNetworkVersion}, the server's is {version} (another world seed?)";
        if (refused != null)
        {
            RoadNetworkGenerator.ForgetReceivedNetwork();
            Log.LogError($"[SYNC] the server's road network was refused: {refused}; this client has no roads to read");
            Changed(0);
            return false;
        }
        Log.LogInfo($"[SYNC] received the road network {version}: {RoadSpatialGrid.StoredPointRecords} stored records, " +
                    $"{RoadSpatialGrid.GridCellsWithRoads} cells, {RoadNetworkGenerator.GetRoadStartPoints().Count} start points");
        RoadClearAreaManager.ClearCache();
        ReadAddedRecords(added);
        Changed(version);
        return true;
    }

    private static bool ReceiveDelta(ZPackage package, int version)
    {
        int parentVersion;
        List<NetworkDeltaCommit> chain;
        var added = new Dictionary<string, byte[]>();
        try
        {
            parentVersion = package.ReadInt();
            byte[] payload = package.ReadByteArray();
            using var ms = new System.IO.MemoryStream(payload);
            using var reader = new System.IO.BinaryReader(ms, System.Text.Encoding.UTF8);
            int commitCount = reader.ReadInt32();
            if (commitCount <= 0 || commitCount > RoadNetworkCommitLog.MaxInMemoryCommits)
                throw new System.IO.InvalidDataException($"delta commit count {commitCount} out of range");
            chain = new List<NetworkDeltaCommit>(commitCount);
            for (int i = 0; i < commitCount; i++) chain.Add(RoadNetworkCommitLog.ReadWireDelta(reader));
            if (ms.Position != ms.Length) throw new System.IO.InvalidDataException("trailing bytes in delta payload");

            int extraCount = package.ReadInt();
            if (extraCount < 0 || extraCount > s_records.Count)
                throw new System.IO.InvalidDataException($"delta extra record count {extraCount} out of range");
            for (int i = 0; i < extraCount; i++)
            {
                string name = package.ReadString();
                byte[] bytes = package.ReadByteArray();
                if (!s_records.Exists(r => r.name == name) || added.ContainsKey(name))
                    throw new System.IO.InvalidDataException($"unexpected delta extra record {name}");
                added[name] = bytes;
            }
        }
        catch (Exception e) when (!(e is OutOfMemoryException))
        {
            Log.LogWarning($"[SYNC] malformed road network delta for version {version} ({e.Message}); requesting full snapshot");
            RequestFullSnapshotFromServer();
            return false;
        }

        if (!RoadLifecycleManager.HasNetwork || RoadSpatialGrid.RoadNetworkVersion != parentVersion)
        {
            Log.LogWarning($"[SYNC] road network delta expects parent {parentVersion}, client holds {RoadSpatialGrid.RoadNetworkVersion}; requesting full snapshot");
            RequestFullSnapshotFromServer();
            return false;
        }

        if (!RoadNetworkCommitLog.TryApplyClientDeltaChain(chain, version, out string? error))
        {
            Log.LogWarning($"[SYNC] road network delta failed verification ({error}); requesting full snapshot");
            RequestFullSnapshotFromServer();
            return false;
        }

        for (int i = 0; i < chain.Count; i++)
        {
            NetworkDeltaCommit c = chain[i];
            if (c.Kind == CommitKind.Revert && c.RemovedCellPoints.Count > 0)
                RoadTerrainModifier.RecordRevertedZones(c.ReachedZones, c.RemovedCellPoints);
        }

        Log.LogInfo($"[SYNC] applied road network delta {parentVersion} -> {version} ({chain.Count} commit(s)): " +
                    $"{RoadSpatialGrid.StoredPointRecords} stored records, {RoadSpatialGrid.GridCellsWithRoads} cells");
        ReadAddedRecords(added);
        Changed(version);
        return true;
    }

    private static void ReadAddedRecords(Dictionary<string, byte[]> added)
    {
        foreach (var (name, _, read) in s_records)
        {
            try { read(added.TryGetValue(name, out byte[]? bytes) ? bytes : null); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Log.LogError($"[SYNC] the {name} record could not be read: {e}"); }
        }
    }
}
