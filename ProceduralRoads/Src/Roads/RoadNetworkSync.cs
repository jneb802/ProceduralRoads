using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx.Logging;
using Jotunn.Entities;
using Jotunn.Managers;

namespace ProceduralRoads;

/// <summary>
/// The road network's points, sent by the server to its modded peers, each in the newest format it said it speaks
/// (<see cref="PeerFormat"/>), so a client can read them: its road queries answer (RoadSpatialGrid.RoadHeightAt,
/// GetRoadPointsNearPosition, the on-road checks) and RoadLifecycleManager.HasNetwork is true; it writes nothing
/// (RoadLifecycleManager.WritesTheNetwork). Over one Jotunn CustomRPC, which compresses and slices a big package.
/// The one rule for what is sent and when (docs/OWNERS.md), event-driven, never on a timer, a poll or an Update loop:
/// <list type="bullet">
/// <item>the whole network once, when a peer joins (its PeerInfo handled: <see cref="Publish"/>);</item>
/// <item>after that only when the network changed (RoadSpatialGrid.RoadNetworkVersion: a generation ended, road_regen_islands,
/// a manual road), once per change (<see cref="Publish"/> from the lifecycle and ManualRoads.Commit);</item>
/// <item>"gone" when a generation starts (<see cref="Gone"/>);</item>
/// <item>never again to a peer already sent the current version (<see cref="s_sent"/>);</item>
/// <item>one package on its way to a peer at a time: what changed meanwhile goes once it is out, as the newest alone
/// (<see cref="Send"/>).</item>
/// </list>
/// The whole network is written off the main thread and sent a peer a frame (<see cref="SendWhole"/>), a change's delta at once.
/// Each package says which of the server's networks it is by its place among them (<see cref="s_order"/>), and a client takes
/// none older than one it was told of already (<see cref="Receive"/>), "gone" among them: whatever order they arrive in, it
/// ends on the newest. A build that gives or reads no place (<see cref="PeerFormat.Ordered"/>) takes them in the order they arrive.
/// A vanilla peer, a dedicated server alone and single player are sent nothing.
/// Another owner hears of each real change (<see cref="NetworkChanged"/>) and may add a record of its own to the same send
/// (<see cref="AddRecord"/>): it rides the package above, at the same times, with no RPC of its own.
/// </summary>
public static class RoadNetworkSync
{
    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;

    internal const string RpcName = "ProceduralRoads_RoadNetwork";

    /// <summary>The package's own layout: [format][mod version][order, where <see cref="PeerFormat.Ordered"/>][network version][kind], then
    /// for <see cref="Full"/> [count] and per record [name][bytes], or for <see cref="DeltaKind"/> (<see cref="PeerFormat.Deltas"/>)
    /// [parentVersion][commitCount][wire deltas...][extraCount][extra records...]. A client refuses a format newer than its own. The mod
    /// version is only said in the log, but the first format's readers refuse any other than their own, so they are sent theirs.
    /// A client's request holds no order.</summary>
    private const byte Full = 1, GoneKind = 2, DeltaKind = 3, ResyncRequestKind = 4;

    /// <summary>Send a delta packet only when it is strictly smaller than this share of the full snapshot size.</summary>
    internal const float DeltaMaxSnapshotRatio = 0.5f;

    /// <summary>Peers sent the whole network per frame (<see cref="Tick"/>).</summary>
    internal const int MaxFullSnapshotPeersPerTick = 1;

    /// <summary>Minimum interval (seconds) between honoured client resync requests from the same peer.</summary>
    private const double ResyncCooldownSeconds = 2.0;

    private static CustomRPC? s_rpc;

    /// <summary>What a connected peer can be sent: given once, with the RPC (<see cref="Register"/>; the plugin's is
    /// <see cref="PeerFormat.Of"/>). Before that, nothing.</summary>
    private static Func<ZNetPeer, PeerFormat> s_formatOf = _ => default;
    internal static PeerFormat FormatOf(ZNetPeer peer) => s_formatOf(peer);

    /// <summary>The network version each peer (by id) was last sent: 0 for "gone". A peer not here was sent nothing yet.</summary>
    private static readonly Dictionary<long, int> s_sent = new();

    /// <summary>The server: which of its networks, "gone" among them, the current one is, one more at each change (<see cref="Changed"/>).
    /// A version is a hash and says nothing of which came first. Never back, not for another world either.</summary>
    private static long s_order;

    /// <summary>A client: the <see cref="s_order"/> of the newest package of this session it was sent; 0 for none.</summary>
    private static long s_newestReceived;

    /// <summary>The peers (by id) a package is on its way to, each with that send's own mark.</summary>
    private static readonly Dictionary<long, object> s_onItsWay = new();

    /// <summary>One of the server's networks as it is sent whole: its records written once, and its package once for each format. One caller at a time.</summary>
    private sealed class Whole
    {
        internal readonly int Version;
        private readonly long m_order;
        private readonly int m_pointsAloneVersion;
        private readonly IReadOnlyList<(string name, byte[] bytes)> m_records;
        private readonly Dictionary<(int format, string? version), byte[]> m_packages = new();
        internal Whole(int version, long order, int pointsAloneVersion, IReadOnlyList<(string name, byte[] bytes)> records)
        {
            Version = version; m_order = order; m_pointsAloneVersion = pointsAloneVersion; m_records = records;
        }
        internal byte[] For(PeerFormat to)
        {
            var key = (to.Number, to.Ordered ? null : to.Version);
            return m_packages.TryGetValue(key, out byte[]? bytes) ? bytes : m_packages[key] = Package(Version, m_records, to, m_order, m_pointsAloneVersion);
        }
    }

    /// <summary>How long a whole network that could not be written waits before it is written again.</summary>
    private const double PrepareRetrySeconds = 5.0;

    /// <summary>The peers waiting for the whole network (<see cref="SendWhole"/>), and it, written off the main thread for them.</summary>
    private static readonly Queue<long> s_pacedFullQueue = new();
    private static readonly HashSet<long> s_pacedFullQueued = new();
    private static System.Threading.Tasks.Task<Whole>? s_preparingFull;
    private static System.Threading.CancellationTokenSource? s_preparingCts;
    private static int s_preparingVersion;
    private static Whole? s_prepared;
    private static double s_prepareAgainAt;

    /// <summary>Per-peer timestamp (seconds) of last honoured client resync request.</summary>
    private static readonly Dictionary<long, double> s_lastResyncAt = new();
    /// <summary>Peers whose resync request arrived inside cooldown and must be sent a full snapshot once cooldown expires.</summary>
    private static readonly Dictionary<long, double> s_deferredResyncDue = new();
    private static readonly System.Diagnostics.Stopwatch s_clock = System.Diagnostics.Stopwatch.StartNew();
    internal static Func<double> ClockSeconds = () => s_clock.Elapsed.TotalSeconds;

#if ROADS_TESTS
    internal static System.Threading.Tasks.Task? PendingBackgroundSnapshotForTests => s_preparingFull;
    internal static bool HasPreparedFullBytesForTests => s_prepared != null;
    internal static bool PeersWaitForTests => s_pacedFullQueue.Count > 0;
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

    /// <summary>Register the RPC, once, before the game starts (Jotunn registers its RPCs at Game.Start), with what each peer
    /// can be sent.</summary>
    internal static void Register(Func<ZNetPeer, PeerFormat> formatOf)
    {
        s_formatOf = formatOf;
        s_rpc = NetworkManager.Instance.AddRPC(RpcName, OnServerReceive, OnClientReceive);
    }

    /// <summary>The world unloaded, or a peer left: what it was sent is forgotten.</summary>
    internal static void Reset()
    {
        CancelBackgroundSnapshot(wait: true);
        s_sent.Clear();
        s_onItsWay.Clear();
        s_raised = 0;
        s_newestReceived = 0;
        s_pacedFullQueue.Clear();
        s_pacedFullQueued.Clear();
        s_prepared = null;
        s_prepareAgainAt = 0.0;
        s_lastResyncAt.Clear();
        s_deferredResyncDue.Clear();
        ClockSeconds = () => s_clock.Elapsed.TotalSeconds;
        ResyncRequestsSent = 0;
        DeltasSent = 0;
    }

    private static void CancelBackgroundSnapshot(bool wait)
    {
        var cts = s_preparingCts;
        s_preparingCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
            cts.Dispose();
        }
        var pending = s_preparingFull;
        s_preparingFull = null;
        s_preparingVersion = 0;
        if (pending == null) return;
        if (wait)
        {
            try { pending.GetAwaiter().GetResult(); }
            catch (Exception) { }
        }
        else if (!pending.IsCompleted)
        {
            _ = pending.ContinueWith(static t => _ = t.Exception, System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    internal static void PeerLeft(long uid)
    {
        s_sent.Remove(uid);
        s_onItsWay.Remove(uid);
        s_lastResyncAt.Remove(uid);
        s_deferredResyncDue.Remove(uid);
    }

    /// <summary>The server, once anything may have changed what its peers should hold (a peer joined, a generation ended, a
    /// manual road was added, a network was loaded): every peer that reads it and is not already at the current network is sent a compact
    /// delta at once when on a contiguous ancestor commit (and its build reads one, <see cref="PeerFormat.Deltas"/>), or the whole network over the next frames otherwise
    /// (<see cref="SendWhole"/>), or "gone" when there is none; one with a package on its way, once that is out (<see cref="Send"/>).
    /// A peer at the current version is sent nothing.</summary>
    internal static void Publish() => SendTo(RoadLifecycleManager.HasNetwork ? RoadSpatialGrid.RoadNetworkVersion : 0);

    /// <summary>Server, each frame (ProceduralRoadsPlugin.Update): the whole network to at most <see cref="MaxFullSnapshotPeersPerTick"/>
    /// of the peers waiting for it, once it is written (<see cref="StartBackgroundSnapshot"/>).</summary>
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
            s_preparingCts?.Dispose();
            s_preparingCts = null;
            if (done.IsFaulted || done.IsCanceled)
            {
                Log.LogError($"[SYNC] the road network could not be written to send, tried again in {PrepareRetrySeconds:F0} s: {done.Exception?.GetBaseException().Message}");
                s_prepareAgainAt = ClockSeconds() + PrepareRetrySeconds;
                return;
            }
            if (RoadLifecycleManager.HasNetwork && RoadSpatialGrid.RoadNetworkVersion == builtVersion && s_pacedFullQueue.Count > 0) s_prepared = done.Result;
            else s_prepared = null;
        }
        if (s_pacedFullQueue.Count == 0 || !RoadLifecycleManager.HasNetwork)
        {
            s_prepared = null;
            return;
        }
        int version = RoadSpatialGrid.RoadNetworkVersion;
        if (version == 0)
        {
            s_pacedFullQueue.Clear();
            s_pacedFullQueued.Clear();
            s_prepared = null;
            return;
        }
        if (s_prepared?.Version != version)
        {
            s_prepared = null;
            StartBackgroundSnapshot(version);
            return;
        }
        Whole whole = s_prepared!;
        int sent = 0;
        while (sent < MaxFullSnapshotPeersPerTick && s_pacedFullQueue.Count > 0)
        {
            long uid = s_pacedFullQueue.Dequeue();
            s_pacedFullQueued.Remove(uid);
            ZNetPeer? peer = ZNet.instance.GetPeer(uid);
            if (peer == null || !peer.IsReady() || FormatOf(peer) is not { GetsTheNetwork: true } to) continue;
            if (Waits(uid) || s_sent.TryGetValue(uid, out int at) && at == version) continue;
            s_sent[uid] = version;
            s_deferredResyncDue.Remove(uid);
            sent++;
            byte[] bytes = whole.For(to);
            Log.LogInfo($"[SYNC] sent peer {uid} the road network {version} ({bytes.Length} bytes before compression)");
            Send(uid, bytes);
        }
        if (s_pacedFullQueue.Count == 0)
        {
            s_prepared = null;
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
            if (peer == null || !peer.IsReady() || FormatOf(peer) is not { GetsTheNetwork: true } to) continue;
            s_lastResyncAt[uid] = now;
            SendWhole(uid, to, version);
        }
    }

    /// <summary>The one way a peer is sent the network whole: it waits its turn (<see cref="Tick"/>) while the network is written off the
    /// main thread, so a player joining, or one whose delta did not fit, holds no frame. With no network it is told so at once.
    /// One with a package on its way is given its turn once that is out (<see cref="Sending"/>).</summary>
    private static void SendWhole(long uid, PeerFormat to, int version)
    {
        if (Waits(uid)) return;
        if (version == 0)
        {
            s_sent[uid] = 0;
            s_deferredResyncDue.Remove(uid);
            Send(uid, Package(0, null, to));
            Log.LogInfo($"[SYNC] told peer {uid} the road network is gone");
            return;
        }
        if (s_pacedFullQueued.Add(uid)) s_pacedFullQueue.Enqueue(uid);
        StartBackgroundSnapshot(version);
    }

    internal static void PruneStagedPayloadsForLivePeers()
    {
        if (ZNet.instance == null) return;
        var versions = new List<int>();
        foreach (ZNetPeer peer in ZNet.instance.GetPeers())
        {
            if (peer == null || !peer.IsReady() || !FormatOf(peer).GetsTheNetwork) continue;
            if (s_sent.TryGetValue(peer.m_uid, out int v)) versions.Add(v);
        }
        int topoParent = RoadTopologyService.PendingTopologyParentVersion;
        if (topoParent != 0) versions.Add(topoParent);
        RoadNetworkCommitLog.PruneStagedIslandPayloads(versions);
    }

    private static void StartBackgroundSnapshot(int version)
    {
        if (s_preparingFull != null && s_preparingVersion == version || s_prepared?.Version == version) return;
        if (ClockSeconds() < s_prepareAgainAt) return;
        CancelBackgroundSnapshot(wait: false);
        Changed(version); // its place is this network's own, and the records' writers read this network
        long order = s_order;
        int pointsAloneVersion = RoadSpatialGrid.VersionOfPointsAlone();
        var extra = ExtraRecords();
        var starts = RoadNetworkGenerator.GetRoadStartPoints();
        var tornUp = RoadTerrainModifier.ExportPendingTerrainReverts();
        var formats = new List<PeerFormat>();
        foreach (ZNetPeer peer in ZNet.instance!.GetPeers())
            if (peer != null && FormatOf(peer) is { GetsTheNetwork: true } to) formats.Add(to);
        var cts = new System.Threading.CancellationTokenSource();
        s_preparingCts = cts;
        var ct = cts.Token;
        s_preparingVersion = version;
        s_preparingFull = System.Threading.Tasks.Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            List<(string name, byte[] bytes)> records = RoadNetworkGenerator.SentRecords(starts, tornUp);
            ct.ThrowIfCancellationRequested();
            records.AddRange(extra);
            var whole = new Whole(version, order, pointsAloneVersion, records);
            foreach (PeerFormat to in formats)
            {
                ct.ThrowIfCancellationRequested();
                whole.For(to);
            }
            return whole;
        });
    }

    /// <summary>The server: a generation started; every peer sent a network is told it is gone.</summary>
    internal static void Gone() => SendTo(0);

    private static void SendTo(int version)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork) return;
        Changed(version);
        if (s_rpc == null || ZNet.instance == null) return;
        if (version == 0 || s_prepared?.Version != version)
        {
            if (version == 0)
            {
                s_pacedFullQueue.Clear();
                s_pacedFullQueued.Clear();
                s_deferredResyncDue.Clear();
                CancelBackgroundSnapshot(wait: false); // its place is before this one, should the same network come back
            }
            s_prepared = null;
        }
        List<(string name, byte[] bytes)>? extraRecords = null;
        int extraRecordsBytes = 0;
        // By the version a peer is at and the format it reads: the bytes are the same for all of those.
        var written = new Dictionary<(int at, int format), byte[]>();
        int estimatedSnapshotBytes = Math.Max(256, RoadSpatialGrid.StoredPointRecords * 36);
        foreach (ZNetPeer peer in ZNet.instance.GetPeers())
        {
            if (peer == null || !peer.IsReady() || FormatOf(peer) is not { GetsTheNetwork: true } to) continue;
            if (Waits(peer.m_uid)) continue;
            bool known = s_sent.TryGetValue(peer.m_uid, out int at);
            // One that asked for the network again (HandleServerRequest) held one, and is told that it is gone.
            if (known ? at == version : version == 0 && !s_lastResyncAt.ContainsKey(peer.m_uid)) { s_sent[peer.m_uid] = version; continue; }
            if (to.Deltas && version != 0 && known && at != 0 && RoadNetworkCommitLog.TryGetDeltaChain(at, version, out List<NetworkDeltaCommit> chain))
            {
                if (extraRecords == null)
                {
                    extraRecords = ExtraRecords();
                    extraRecordsBytes = MeasureExtraRecordsBytes(extraRecords);
                }
                if (!written.TryGetValue((at, to.Number), out byte[]? deltaBytes))
                    written[(at, to.Number)] = deltaBytes = DeltaPackage(at, version, chain, extraRecords, to);
                int deltaNetworkBytes = Math.Max(0, deltaBytes.Length - extraRecordsBytes);
                int threshold = (int)(estimatedSnapshotBytes * DeltaMaxSnapshotRatio);
                if (deltaNetworkBytes < threshold)
                {
                    s_sent[peer.m_uid] = version;
                    s_deferredResyncDue.Remove(peer.m_uid);
                    DeltasSent++;
                    Send(peer.m_uid, deltaBytes);
                    Log.LogInfo($"[SYNC] sent peer {peer.m_uid} road network delta {at} -> {version} ({chain.Count} commit(s), {deltaBytes.Length} bytes before compression)");
                    continue;
                }
            }
            SendWhole(peer.m_uid, to, version);
        }
        if (version != 0 && s_pacedFullQueue.Count == 0)
            PruneStagedPayloadsForLivePeers();
    }

    /// <summary>Whether a package is on its way to a peer: nothing more goes to it until that is out (<see cref="Sending"/>). One that broke
    /// off (the RPC sends nothing any more) holds back none.</summary>
    private static bool Waits(long uid) => s_onItsWay.ContainsKey(uid) && s_rpc!.IsSending;

    /// <summary>The one way a package goes to a peer, whole, delta or "gone". Jotunn sends each in a routine of its own, a slice at a time as
    /// the peer's queue takes them, so two begun together end in either order: a peer's next waits until this one is out, and then
    /// takes it to the network last published, from the one this leaves it at.</summary>
    private static void Send(long uid, byte[] bytes)
    {
        var mark = new object();
        s_onItsWay[uid] = mark;
        ZNet.instance!.StartCoroutine(Sending(uid, mark, s_rpc!.SendPackageRoutine(uid, new ZPackage(bytes))));
    }

    private static IEnumerator Sending(long uid, object mark, IEnumerator send)
    {
        yield return send;
        if (!s_onItsWay.TryGetValue(uid, out object? now) || !ReferenceEquals(now, mark)) yield break;
        s_onItsWay.Remove(uid);
        // Nothing changed meanwhile, and the peer did not ask for the network again.
        if (s_sent.TryGetValue(uid, out int at) && at == s_raised) yield break;
        // What was last published, "gone" too. A network changed since is published by whoever changed it.
        if (s_raised == 0 || RoadLifecycleManager.HasNetwork && RoadSpatialGrid.RoadNetworkVersion == s_raised) SendTo(s_raised);
    }

    private static int MeasureExtraRecordsBytes(IReadOnlyList<(string name, byte[] bytes)> extraRecords)
    {
        int total = 0;
        for (int i = 0; i < extraRecords.Count; i++)
            total += System.Text.Encoding.UTF8.GetByteCount(extraRecords[i].name) + extraRecords[i].bytes.Length + 8;
        return total;
    }

    /// <summary>The server: the records sent after the road network's own (RoadNetworkGenerator.SentRecords), each added one its writer
    /// gave bytes for (<see cref="AddRecord"/>). A writer that throws leaves its record out. Main thread.</summary>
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
        if (RoadLifecycleManager.HoldsTheNetwork) s_order++;
        if (NetworkChanged == null) return;
        foreach (Delegate listener in NetworkChanged.GetInvocationList())
        {
            try { ((Action<int>)listener)(version); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Log.LogError($"[SYNC] a road network change listener failed: {e}"); }
        }
    }

    /// <summary>The package of the network <paramref name="version"/> (0: gone) and its records, in the format <paramref name="to"/>, with
    /// its place among the server's networks (<paramref name="order"/>; null: the current one's).</summary>
    internal static byte[] Package(int version, IReadOnlyList<(string name, byte[] bytes)>? records, PeerFormat to, long? order = null, int? pointsAloneVersion = null)
    {
        var pkg = new ZPackage();
        pkg.Write(to.Number);
        pkg.Write(to.Ordered ? ProceduralRoadsPlugin.ModVersion : to.Version!);
        if (to.Ordered) pkg.Write(order ?? s_order);
        // The version the reader works out of the records, and compares.
        pkg.Write(version == 0 || to.VersionsNeverRepeat ? version : pointsAloneVersion ?? RoadSpatialGrid.VersionOfPointsAlone());
        pkg.Write(version == 0 ? GoneKind : Full);
        if (version != 0)
        {
            WriteRecords(pkg, records!, to);
        }
        return pkg.GetArray();
    }

#if ROADS_TESTS
    internal static int DeltasWrittenForTests;
#endif

    /// <summary>Compact delta package moving a client from <paramref name="parentVersion"/> to <paramref name="version"/>.</summary>
    internal static byte[] DeltaPackage(int parentVersion, int version, IReadOnlyList<NetworkDeltaCommit> chain,
        IReadOnlyList<(string name, byte[] bytes)>? extraRecords, PeerFormat to)
    {
#if ROADS_TESTS
        DeltasWrittenForTests++;
#endif
        var pkg = new ZPackage();
        pkg.Write(to.Number);
        pkg.Write(ProceduralRoadsPlugin.ModVersion);
        pkg.Write(s_order);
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
        WriteRecords(pkg, extraRecords ?? Array.Empty<(string name, byte[] bytes)>(), to);
        return pkg.GetArray();
    }

    /// <summary>[count] and per record [name][bytes], of the records the peer's build knows (<see cref="RoadNetworkPersistence.GoesTo"/>).</summary>
    private static void WriteRecords(ZPackage pkg, IReadOnlyList<(string name, byte[] bytes)> records, PeerFormat to)
    {
        var its = new List<(string name, byte[] bytes)>(records);
        its.RemoveAll(r => !RoadNetworkPersistence.GoesTo(r.name, to));
        pkg.Write(its.Count);
        foreach (var (name, bytes) in its) { pkg.Write(name); pkg.Write(bytes); }
    }

    /// <summary>Client -> server full-snapshot resync request after a delta hash/version mismatch, in the format the delta came in: the
    /// server speaks it.</summary>
    internal static byte[] ResyncRequestPackage(int haveVersion, int format = PeerFormat.Newest)
    {
        var pkg = new ZPackage();
        pkg.Write(format);
        pkg.Write(ProceduralRoadsPlugin.ModVersion);
        pkg.Write(haveVersion);
        pkg.Write(ResyncRequestKind);
        return pkg.GetArray();
    }

    private static void RequestFullSnapshotFromServer(int format)
    {
        ResyncRequestsSent++;
        if (s_rpc == null || ZRoutedRpc.instance == null) return;
        long server = ZRoutedRpc.instance.GetServerPeerID();
        if (server == 0) return;
        s_rpc.SendPackage(server, new ZPackage(ResyncRequestPackage(RoadSpatialGrid.RoadNetworkVersion, format)));
    }

    /// <summary>Server: handles full-snapshot resync requests from clients whose delta failed version verification.</summary>
    private static IEnumerator OnServerReceive(long sender, ZPackage package)
    {
        HandleServerRequest(sender, package);
        yield break;
    }

    internal static bool HandleServerRequest(long sender, ZPackage package)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || s_rpc == null || ZNet.instance == null) return false;
        ZNetPeer? peer = ZNet.instance.GetPeer(sender);
        if (peer == null || !peer.IsReady() || FormatOf(peer) is not { Deltas: true } to) return false;
        try
        {
            if (package.ReadInt() is < PeerFormat.FirstWithDeltas or > PeerFormat.Newest) return false;
            package.ReadString();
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
            int version = RoadLifecycleManager.HasNetwork ? RoadSpatialGrid.RoadNetworkVersion : 0;
            Log.LogInfo($"[SYNC] peer {sender} asks for the road network {version} whole (it has {clientVersion})");
            SendWhole(sender, to, version);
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
    /// and must come out at the server's version; one older than another it was sent already (<see cref="s_order"/>) changes nothing; a delta package (<see cref="DeltaKind"/>) patches the client grid in place
    /// and verifies <see cref="RoadSpatialGrid.RoadNetworkVersion"/> == server version, automatically requesting a full snapshot
    /// on any mismatch; "gone", a format this build does not speak, a record it does not know, or a full-read failure leaves
    /// this client no network. Never generates one. True when a network was taken. The records other owners added
    /// (<see cref="AddRecord"/>) go to their readers once the network was taken; then <see cref="NetworkChanged"/>.
    /// </summary>
    internal static bool Receive(ZPackage package)
    {
        if (RoadLifecycleManager.HoldsTheNetwork) return false;
        string? refused = null;
        int version = 0;
        PeerFormat from = default;
        var records = new Dictionary<int, byte[]>();
        var added = new Dictionary<string, byte[]>();
        try
        {
            int format = package.ReadInt();
            string mod = package.ReadString();
            if (format < PeerFormat.Oldest || format > PeerFormat.Newest)
                refused = $"package format {format} from {ProceduralRoadsPlugin.ModName} {mod} (this build reads {PeerFormat.Oldest} to {PeerFormat.Newest})";
            else
            {
                from = new PeerFormat(format, mod);
                long? order = from.Ordered ? package.ReadLong() : null;
                version = package.ReadInt();
                if (order < s_newestReceived)
                {
                    Log.LogInfo($"[SYNC] the road network {version} arrived after a newer one: ignored");
                    return false;
                }
                s_newestReceived = order ?? s_newestReceived;
                byte kind = package.ReadByte();
                if (kind == GoneKind && version == 0)
                {
                    RoadNetworkGenerator.ForgetReceivedNetwork();
                    Log.LogInfo("[SYNC] the server's road network is gone (a generation started there)");
                    Changed(0);
                    return false;
                }
                if (kind == DeltaKind && version != 0 && from.Deltas) return ReceiveDelta(package, version, format);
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
        if (refused == null && !RoadNetworkGenerator.LoadReceivedNetwork(records, from)) refused = "its records could not be read (see above)";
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

    private static bool ReceiveDelta(ZPackage package, int version, int format)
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
            RequestFullSnapshotFromServer(format);
            return false;
        }

        if (RoadLifecycleManager.HasNetwork && RoadSpatialGrid.RoadNetworkVersion == version) return false; // sent it whole already
        if (!RoadLifecycleManager.HasNetwork || RoadSpatialGrid.RoadNetworkVersion != parentVersion)
        {
            Log.LogWarning($"[SYNC] road network delta expects parent {parentVersion}, client holds {RoadSpatialGrid.RoadNetworkVersion}; requesting full snapshot");
            RequestFullSnapshotFromServer(format);
            return false;
        }

        if (!RoadNetworkCommitLog.TryApplyClientDeltaChain(chain, version, out string? error))
        {
            Log.LogWarning($"[SYNC] road network delta failed verification ({error}); requesting full snapshot");
            RequestFullSnapshotFromServer(format);
            return false;
        }

        for (int i = 0; i < chain.Count; i++)
        {
            NetworkDeltaCommit c = chain[i];
            if (c.Kind == CommitKind.Revert && c.RemovedCellPoints.Count > 0)
                RoadTerrainModifier.RecordRevertedZones(c.ReachedZones, c.RemovedCellPoints[0].Point.addition, c.With, c.RemovedCellPoints, c.RaisedPoints, c.InLocations);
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
