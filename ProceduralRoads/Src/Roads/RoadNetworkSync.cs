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
/// Each package says which of the server's networks it is by its place among them (<see cref="s_order"/>), and a client takes
/// none older than one it was told of already (<see cref="Receive"/>), "gone" among them: whatever order they arrive in, it
/// ends on the newest. A build that gives or reads no place (<see cref="PeerFormat.Ordered"/>) takes them in the order they arrive.
/// A vanilla peer, a dedicated server alone and single player are sent nothing.
/// Another owner hears of each real change (<see cref="NetworkChanged"/>) and may add a record of its own to the same send
/// (<see cref="AddRecord"/>): it rides the package above, at the same times, with no RPC of its own. A record that changes
/// while the network does not (<see cref="RecordChanged"/>) goes once per change to each peer holding the network, as a package
/// of the added records alone, never the points again.
/// </summary>
public static class RoadNetworkSync
{
    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;

    internal const string RpcName = "ProceduralRoads_RoadNetwork";

    /// <summary>The package's own layout: [format][mod version][order, where <see cref="PeerFormat.Ordered"/>][network version][kind], then
    /// for <see cref="Full"/> [count] and per record [name][bytes], and for <see cref="RecordsKind"/> (<see cref="PeerFormat.GetsChanges"/>
    /// only) the same of the added records alone, zero bytes for one its writer gave none. A client refuses a format newer than its own.
    /// The mod version is only said in the log, but the first format's readers refuse any other than their own, so they are sent theirs.</summary>
    private const byte Full = 1, GoneKind = 2, RecordsKind = 3;

    private static CustomRPC? s_rpc;

    /// <summary>What a connected peer can be sent: given once, with the RPC (<see cref="Register"/>; the plugin's is
    /// <see cref="PeerFormat.Of"/>). Before that, nothing.</summary>
    private static Func<ZNetPeer, PeerFormat> s_formatOf = _ => default;

    /// <summary>What the connected, ready peer <paramref name="uid"/> can be sent (<see cref="PeerFormat"/>); nothing for any other.</summary>
    internal static PeerFormat FormatOf(long uid)
    {
        ZNetPeer? peer = ZNet.instance == null ? null : ZNet.instance.GetPeer(uid);
        return peer != null && peer.IsReady() ? s_formatOf(peer) : default;
    }

    /// <summary>The network version each peer (by id) was last sent: 0 for "gone". A peer not here was sent nothing yet.</summary>
    private static readonly Dictionary<long, int> s_sent = new();

    /// <summary>The server: which of its networks, "gone" among them, the current one is, one more at each change (<see cref="Changed"/>).
    /// A version is a hash and says nothing of which came first. Never back, not for another world either.</summary>
    private static long s_order;

    /// <summary>The server: one more at each change of an added record between networks (<see cref="RecordChanged"/>).</summary>
    private static long s_recordRevision;

    /// <summary>The server: the <see cref="s_recordRevision"/> each peer holding a network was last sent its records at.</summary>
    private static readonly Dictionary<long, long> s_recordsAt = new();

    /// <summary>A client: the <see cref="s_order"/> of the newest package of this session it was sent; 0 for none.</summary>
    private static long s_newestReceived;

    /// <summary>The peers (by id) a package is on its way to, each with that send's own mark.</summary>
    private static readonly Dictionary<long, object> s_onItsWay = new();

    /// <summary>The current network whole, kept while any peer is being sent one.</summary>
    private static Whole? s_whole;

    /// <summary>The added records as sent between networks, written once per <see cref="s_recordRevision"/>.</summary>
    private static (long revision, List<(string name, byte[] bytes, Func<PeerFormat, bool> to)> records)? s_update;

    /// <summary>One of the server's networks as it is sent whole: its records written once, and its package once for each format.</summary>
    private sealed class Whole
    {
        internal readonly long Order;
        internal readonly long Revision;
        private readonly int m_version;
        private readonly IReadOnlyList<(string name, byte[] bytes, Func<PeerFormat, bool> to)> m_records;
        private readonly Dictionary<(int format, string? version), byte[]> m_packages = new();
        internal Whole(int version, long order, long revision, IReadOnlyList<(string name, byte[] bytes, Func<PeerFormat, bool> to)> records)
        { m_version = version; Order = order; Revision = revision; m_records = records; }
        internal byte[] For(PeerFormat to)
        {
            var key = (to.Number, to.Ordered ? null : to.Version);
            return m_packages.TryGetValue(key, out byte[]? bytes) ? bytes : m_packages[key] = Package(m_version, SentTo(m_records, to), to, Order);
        }
    }

    /// <summary>The records of <paramref name="records"/> that <paramref name="to"/> is sent.</summary>
    private static List<(string name, byte[] bytes)> SentTo(IReadOnlyList<(string name, byte[] bytes, Func<PeerFormat, bool> to)> records, PeerFormat to)
    {
        var sent = new List<(string name, byte[] bytes)>(records.Count);
        foreach (var (name, bytes, sentTo) in records) if (sentTo(to)) sent.Add((name, bytes));
        return sent;
    }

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
    /// RoadNetworkPersistence.SentRecords, in the order added, each with the peers it is sent to.</summary>
    private static readonly List<(string name, Func<PeerFormat, bool> to, Func<byte[]?> write, Action<byte[]?> read)> s_records = new();

    /// <summary>
    /// Another owner's record, sent with the road network in the same package, to the same peers, at the same times (a join,
    /// once per change): no second RPC, and the road points are not sent twice. <paramref name="write"/> runs on the server as
    /// a package is made, after <see cref="NetworkChanged"/> (null leaves the record out of it); <paramref name="read"/> on a
    /// client once the network it came with was taken, with the record's bytes, or null where the package had none, and again
    /// with each change of the record sent between networks (<see cref="RecordChanged"/>). A client whose network goes is told
    /// by <see cref="NetworkChanged"/> (0). Added once, before the game starts, on server and client alike (one build: a record a
    /// client's build does not send refuses the package, as any other). With none added the package is byte for byte what it
    /// was without this.
    /// </summary>
    public static void AddRecord(string name, Func<byte[]?> write, Action<byte[]?> read) => AddRecord(name, _ => true, write, read);

    /// <summary><see cref="AddRecord(string, Func{byte[]}, Action{byte[]})"/> sent only to the peers whose format
    /// <paramref name="to"/> accepts (<see cref="PeerFormat"/>: a record is a format of its own, never sent to a build that
    /// would refuse the package for it).</summary>
    internal static void AddRecord(string name, Func<PeerFormat, bool> to, Func<byte[]?> write, Action<byte[]?> read)
    {
        if (to == null) throw new ArgumentNullException(nameof(to));
        if (write == null) throw new ArgumentNullException(nameof(write));
        if (read == null) throw new ArgumentNullException(nameof(read));
        if (string.IsNullOrEmpty(name) || Array.Exists(RoadNetworkPersistence.SentRecords, r => r.name == name) || s_records.Exists(r => r.name == name))
            throw new ArgumentException($"a road network record named \"{name}\" is sent already", nameof(name));
        s_records.Add((name, to, write, read));
    }

    /// <summary>Tests: the records other owners added, dropped.</summary>
    internal static void ForgetRecords() => s_records.Clear();

    /// <summary>
    /// The server: the added record <paramref name="name"/> changed while the network did not (a bridge job completed). Each
    /// peer holding the current network whose build reads such a change (<see cref="PeerFormat.GetsChanges"/>) is sent the
    /// added records once (<see cref="RecordsKind"/>), one with a package on its way once that is out; a peer of an older
    /// format has them with the next network. A change while the network in memory is not the one published goes with its
    /// publication (<see cref="Publish"/>). Event-driven, from the record's owner, once per change.
    /// </summary>
    internal static void RecordChanged(string name)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || !s_records.Exists(r => r.name == name)) return;
        s_recordRevision++;
        s_whole = null;
        if (s_raised != 0 && RoadLifecycleManager.HasNetwork && RoadSpatialGrid.RoadNetworkVersion == s_raised) SendTo(s_raised);
    }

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
        s_sent.Clear(); s_recordsAt.Clear(); s_onItsWay.Clear(); s_whole = null; s_update = null; s_raised = 0; s_newestReceived = 0;
    }

    internal static void PeerLeft(long uid) { s_sent.Remove(uid); s_recordsAt.Remove(uid); s_onItsWay.Remove(uid); }

    /// <summary>The server, once anything may have changed what its peers should hold (a peer joined, a generation ended, a
    /// manual road was added, a network was loaded): every peer that reads it and is not already at the current network is sent it
    /// whole, or "gone" when there is none, one with a package on its way once that is out. A peer at the current version is sent nothing.</summary>
    internal static void Publish() => SendTo(RoadLifecycleManager.HasNetwork ? RoadSpatialGrid.RoadNetworkVersion : 0);

    /// <summary>The server: a generation started; every peer sent a network is told it is gone.</summary>
    internal static void Gone() => SendTo(0);

    private static void SendTo(int version)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork) return;
        Changed(version);
        if (s_rpc == null || ZNet.instance == null) return;
        // A small package may be out before the next peer's turn, which lets go of the kept one (Sending).
        Whole? whole = s_whole?.Order == s_order && s_whole.Revision == s_recordRevision ? s_whole : null;
        foreach (ZNetPeer peer in ZNet.instance.GetPeers())
        {
            if (peer == null || !peer.IsReady() || s_formatOf(peer) is not { GetsTheNetwork: true } to) continue;
            if (s_onItsWay.ContainsKey(peer.m_uid) && s_rpc.IsSending) continue;
            bool known = s_sent.TryGetValue(peer.m_uid, out int at);
            if (known ? at == version : version == 0)
            {
                s_sent[peer.m_uid] = version;
                if (version != 0 && s_recordsAt.TryGetValue(peer.m_uid, out long revision) && revision != s_recordRevision) SendRecords(peer.m_uid, version, to);
                continue;
            }
            byte[] bytes;
            if (version == 0)
            {
                bytes = Package(0, null, to);
                s_recordsAt.Remove(peer.m_uid);
            }
            else
            {
                s_whole = whole ??= new Whole(version, s_order, s_recordRevision, Records());
                bytes = whole.For(to);
                s_recordsAt[peer.m_uid] = whole.Revision;
            }
            s_sent[peer.m_uid] = version;
            Send(peer.m_uid, bytes);
            Log.LogInfo(version == 0
                ? $"[SYNC] told peer {peer.m_uid} the road network is gone"
                : $"[SYNC] sent peer {peer.m_uid} the road network {version} ({bytes.Length} bytes before compression)");
        }
        if (s_onItsWay.Count == 0) s_whole = null;
    }

    /// <summary>The server: the added records, rewritten once per change (<see cref="RecordChanged"/>), to a peer holding the
    /// network <paramref name="version"/>. A peer whose build reads no such package is only marked: it has them with the next network.</summary>
    private static void SendRecords(long uid, int version, PeerFormat to)
    {
        s_recordsAt[uid] = s_recordRevision;
        if (!to.GetsChanges) return;
        if (s_update is not { } update || update.revision != s_recordRevision)
        {
            var records = new List<(string name, byte[] bytes, Func<PeerFormat, bool> to)>();
            foreach (var (name, sentTo, bytes) in Added()) records.Add((name, bytes ?? Array.Empty<byte>(), sentTo));
            s_update = update = (s_recordRevision, records);
        }
        byte[] package = RecordsPackage(version, SentTo(update.records, to), to);
        Send(uid, package);
        Log.LogInfo($"[SYNC] sent peer {uid} the road network {version}'s changed records ({package.Length} bytes before compression)");
    }

    /// <summary>The one way a package goes to a peer. Jotunn sends each in a routine of its own, a slice at a time as the peer's
    /// queue takes them, so two begun together end in either order: a peer's next waits until this one is out, and is then of the
    /// network last published (<see cref="Sending"/>). A send that broke off (the RPC sends nothing any more) holds back none.</summary>
    private static void Send(long uid, byte[] bytes)
    {
        var mark = new object();
        s_onItsWay[uid] = mark;
        ZNet.instance.StartCoroutine(Sending(uid, mark, s_rpc!.SendPackageRoutine(uid, new ZPackage(bytes))));
    }

    private static IEnumerator Sending(long uid, object mark, IEnumerator send)
    {
        yield return send;
        if (!s_onItsWay.TryGetValue(uid, out object? now) || !ReferenceEquals(now, mark)) yield break;
        s_onItsWay.Remove(uid);
        // What was last published, "gone" too, and its records as they are now. A network changed since is published by whoever changed it.
        if (s_raised == 0 || RoadLifecycleManager.HasNetwork && RoadSpatialGrid.RoadNetworkVersion == s_raised) SendTo(s_raised);
    }

    /// <summary>The server: the records sent with the network, the road network's own (RoadNetworkGenerator.SentRecords), to every
    /// peer, then each added one its writer gave bytes for (<see cref="AddRecord"/>).</summary>
    private static List<(string name, byte[] bytes, Func<PeerFormat, bool> to)> Records()
    {
        var records = new List<(string name, byte[] bytes, Func<PeerFormat, bool> to)>();
        foreach (var (name, bytes) in RoadNetworkGenerator.SentRecords()) records.Add((name, bytes, _ => true));
        foreach (var (name, sentTo, bytes) in Added()) if (bytes != null) records.Add((name, bytes, sentTo));
        return records;
    }

    /// <summary>The server: each added record as its writer gives it now (null: none). A writer that throws gives none.</summary>
    private static List<(string name, Func<PeerFormat, bool> to, byte[]? bytes)> Added()
    {
        var added = new List<(string name, Func<PeerFormat, bool> to, byte[]? bytes)>(s_records.Count);
        foreach (var (name, to, write, _) in s_records)
        {
            byte[]? bytes = null;
            try { bytes = write(); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Log.LogError($"[SYNC] the {name} record could not be written, sent without it: {e}"); }
            added.Add((name, to, bytes));
        }
        return added;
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
    internal static byte[] Package(int version, IReadOnlyList<(string name, byte[] bytes)>? records, PeerFormat to, long? order = null)
    {
        var pkg = Head(version, version == 0 ? GoneKind : Full, to, order);
        if (version != 0) WriteRecords(pkg, records!);
        return pkg.GetArray();
    }

    /// <summary>The package of the added records alone (<see cref="RecordsKind"/>) for a peer holding the network
    /// <paramref name="version"/>, in the format <paramref name="to"/> (<see cref="PeerFormat.GetsChanges"/>).</summary>
    internal static byte[] RecordsPackage(int version, IReadOnlyList<(string name, byte[] bytes)> records, PeerFormat to, long? order = null)
    {
        var pkg = Head(version, RecordsKind, to, order);
        WriteRecords(pkg, records);
        return pkg.GetArray();
    }

    private static ZPackage Head(int version, byte kind, PeerFormat to, long? order)
    {
        var pkg = new ZPackage();
        pkg.Write(to.Number);
        pkg.Write(to.Ordered ? ProceduralRoadsPlugin.ModVersion : to.Version!);
        if (to.Ordered) pkg.Write(order ?? s_order);
        pkg.Write(version);
        pkg.Write(kind);
        return pkg;
    }

    private static void WriteRecords(ZPackage pkg, IReadOnlyList<(string name, byte[] bytes)> records)
    {
        pkg.Write(records.Count);
        foreach (var (name, bytes) in records) { pkg.Write(name); pkg.Write(bytes); }
    }

    /// <summary>Nothing is taken from a client: the server holds the network.</summary>
    private static IEnumerator OnServerReceive(long sender, ZPackage package) { yield break; }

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
    /// and must come out at the server's version; one older than another it was sent already changes nothing; "gone", a format this build does not
    /// speak, a record it does not know, or a read that fails leaves this client no network. Never generates one. True when a network was taken. The records
    /// other owners added (<see cref="AddRecord"/>) go to their readers once the network was taken; then
    /// <see cref="NetworkChanged"/>. The added records alone (<see cref="RecordsKind"/>) go to their readers where this client
    /// holds the network they were sent for, and change nothing else.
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
            string mod = package.ReadString();
            if (format < PeerFormat.Oldest || format > PeerFormat.Newest)
                refused = $"package format {format} from {ProceduralRoadsPlugin.ModName} {mod} (this build reads {PeerFormat.Oldest} to {PeerFormat.Newest})";
            else
            {
                var from = new PeerFormat(format, mod);
                long? order = from.Ordered ? package.ReadLong() : null;
                version = package.ReadInt();
                if (order < s_newestReceived)
                {
                    Log.LogInfo($"[SYNC] the road network {version} arrived after a newer one: ignored");
                    return false;
                }
                byte kind = package.ReadByte();
                if (kind == RecordsKind) return ReceiveRecords(package, from, order, version);
                s_newestReceived = order ?? s_newestReceived;
                if (kind == GoneKind && version == 0)
                {
                    RoadNetworkGenerator.ForgetReceivedNetwork();
                    Log.LogInfo("[SYNC] the server's road network is gone (a generation started there)");
                    Changed(0);
                    return false;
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
        foreach (var (name, _, _, read) in s_records)
        {
            try { read(added.TryGetValue(name, out byte[]? bytes) ? bytes : null); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Log.LogError($"[SYNC] the {name} record could not be read: {e}"); }
        }
        Changed(version);
        return true;
    }

    /// <summary>A client: the added records alone (<see cref="RecordsKind"/>), read where this client holds the network they were
    /// sent for (the newest package's, at its version), each by its reader (zero bytes: null). Anything else is ignored and leaves
    /// the network as it is. False: no network was taken.</summary>
    private static bool ReceiveRecords(ZPackage package, PeerFormat from, long? order, int version)
    {
        if (!from.GetsChanges || order != s_newestReceived || !RoadLifecycleManager.HasNetwork || RoadSpatialGrid.RoadNetworkVersion != version)
        {
            Log.LogInfo($"[SYNC] changed records for the road network {version}, which this client does not hold: ignored");
            return false;
        }
        var read = new List<(string name, Action<byte[]?> read, byte[]? bytes)>();
        try
        {
            int count = package.ReadInt();
            if (count < 0 || count > s_records.Count) throw new System.IO.InvalidDataException($"{count} records");
            for (int i = 0; i < count; i++)
            {
                string name = package.ReadString();
                byte[] bytes = package.ReadByteArray();
                int at = s_records.FindIndex(r => r.name == name);
                if (at < 0 || read.Exists(r => r.name == name)) throw new System.IO.InvalidDataException($"record {name}");
                read.Add((name, s_records[at].read, bytes.Length == 0 ? null : bytes));
            }
        }
        catch (Exception e) when (!(e is OutOfMemoryException))
        {
            Log.LogWarning($"[SYNC] changed records for the road network {version} could not be read ({e.Message}): ignored");
            return false;
        }
        foreach (var (name, reader, bytes) in read)
        {
            try { reader(bytes); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Log.LogError($"[SYNC] the {name} record could not be read: {e}"); }
        }
        Log.LogInfo($"[SYNC] received the road network {version}'s changed records: {read.Count}");
        return false;
    }
}
