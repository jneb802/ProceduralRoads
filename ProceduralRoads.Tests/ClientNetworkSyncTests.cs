using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The road network a modded client receives (RoadNetworkSync): the server sends it to its modded peers once, each in a format it reads,
/// when they join and once per network change, never on a timer and never again to a peer already at the current version; the
/// client reads it through the one reader (RoadNetworkPersistence.ReadNetwork) and its road queries answer; a client holding a
/// received network writes nothing (RoadLifecycleManager.WritesTheNetwork) on every write path.
/// </summary>
public sealed class ClientNetworkSyncTests : IDisposable
{
    private readonly ValheimWorldScope _scope = new ValheimWorldScope()
        .WithWorld(new BridgeTests.WideRiverWorld()).WithZdos().WithZoneSystem().WithScene().WithNetwork(server: true);
    private readonly Dictionary<long, PeerFormat> _modded = new();
    private static readonly Vector2s Zone = new(0, 0);

    public ClientNetworkSyncTests()
    {
        RoadNetworkGenerator.Reset();
        RoadTerrainModifier.ResetForWorld();
        RoadNetworkSync.Reset();
        NetworkCutoff.Forget();
        NetworkCutoff.SnapshotWorld(Array.Empty<Vector2s>());
        NetworkCutoff.BeginNewNetwork(NetworkCutoff.Next.Nothing);
        NetworkCutoff.UseNewNetwork();
        RoadNetworkSync.Register(peer => _modded.TryGetValue(peer.m_uid, out PeerFormat said) ? said : default);
    }

    public void Dispose()
    {
        RoadNetworkSync.Register(_ => default);
        RoadNetworkSync.ForgetRecords();
        RoadNetworkSync.NetworkChanged -= OnChanged;
        RoadNetworkSync.Reset();
        RoadTerrainModifier.ResetForWorld();
        RoadNetworkGenerator.Reset();
        NetworkCutoff.Forget();
        _scope.Dispose();
    }

    private static Jotunn.Entities.CustomRPC Rpc => Jotunn.Managers.NetworkManager.Instance.Rpcs[RoadNetworkSync.RpcName];
    private static int Sent => Rpc.Sent.Count;

    /// <summary>The server's network: a road across the zone, saved with a labelled start point and loaded as a server loads it.</summary>
    private static void ServerNetwork(float height = 40f)
    {
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(-16f, 0f), new(0f, 0f), new(16f, 0f) },
            new List<float> { height, height, height }, RoadConstants.RoadWidth);
        RoadSpatialGrid.FinalizeRoadNetwork();
        RoadNetworkPersistence.EnsureMetadataInstance();
        RoadNetworkPersistence.SaveGlobalRoadData(new List<(Vector2, string)> { (new Vector2(-16f, 0f), "Road to the test location") },
            new List<RoadCrossing>(), new HashSet<Vector2s>());
        RoadSpatialGrid.Clear();
        Assert.True(RoadNetworkGenerator.TryLoadGlobalRoadData());
        RoadNetworkGenerator.MarkRoadsLoadedFromZDO();
        Assert.True(RoadLifecycleManager.WritesTheNetwork);
    }

    private void Join(long uid, bool modded = true, PeerFormat? says = null)
    {
        ZNet.instance.Peers[uid] = new ZNetPeer();
        if (modded) _modded[uid] = says ?? PeerFormat.Ours;
    }

    /// <summary>This process as the client: the server's package received after the client's own state was dropped.</summary>
    private static bool BecomeClientAndReceive(byte[] package)
    {
        ZNet.instance.Server = false;
        RoadNetworkGenerator.ResetData();
        RoadNetworkPersistence.Reset();
        Assert.False(RoadLifecycleManager.HasNetwork);
        return RoadNetworkSync.Receive(new ZPackage(package));
    }

    /// <summary>A client holding the server's network, received through the RPC as a real package.</summary>
    private void ClientWithReceivedNetwork()
    {
        ServerNetwork();
        Join(2);
        SyncPump.Publish();
        Assert.Equal(1, Sent);
        Assert.True(BecomeClientAndReceive(Rpc.Sent[0].Package.GetArray()));
        Assert.True(RoadLifecycleManager.HasNetwork);
        Assert.False(RoadLifecycleManager.WritesTheNetwork);
    }

    // ---- The bandwidth rule ----

    [Fact]
    public void TheNetworkIsSentOncePerPeerAndNeverAgainWithoutAChange()
    {
        ServerNetwork();
        Join(2); Join(3); Join(4, modded: false);
        SyncPump.Publish();
        Assert.Equal(new long[] { 2, 3 }, Rpc.Sent.Select(s => s.Peer).OrderBy(p => p));
        // Ticks and repeated publications with no change: nothing more is sent.
        for (int i = 0; i < 100; i++)
        {
            RoadLifecycleManager.Tick();
            SyncPump.Publish();
        }
        Assert.Equal(2, Sent);
    }

    [Fact]
    public void OneChangeSendsExactlyOncePerValidatedPeer()
    {
        ServerNetwork();
        Join(2); Join(3); Join(4, modded: false);
        SyncPump.Publish();
        int before = RoadSpatialGrid.RoadNetworkVersion;
        // A change of the network (a regeneration publishes a new version).
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(0f, -16f), new(0f, 16f) }, new List<float> { 41f, 41f }, RoadConstants.RoadWidth);
        RoadSpatialGrid.FinalizeRoadNetwork();
        Assert.NotEqual(before, RoadSpatialGrid.RoadNetworkVersion);
        SyncPump.Publish(); SyncPump.Publish(); SyncPump.Publish();
        Assert.Equal(4, Sent);
        Assert.Equal(new long[] { 2, 3 }, Rpc.Sent.Skip(2).Select(s => s.Peer).OrderBy(p => p));
    }

    [Fact]
    public void APeerThatJoinsLateIsSentTheNetworkOnce()
    {
        ServerNetwork();
        Join(2);
        SyncPump.Publish();
        Join(3);
        SyncPump.Publish();
        SyncPump.Publish();
        Assert.Equal(new long[] { 2, 3 }, Rpc.Sent.Select(s => s.Peer));
        // One who leaves and comes back is sent it again, once.
        RoadNetworkSync.PeerLeft(3);
        SyncPump.Publish(); SyncPump.Publish();
        Assert.Equal(new long[] { 2, 3, 3 }, Rpc.Sent.Select(s => s.Peer));
    }

    /// <summary>A player joining holds no frame of the server's: the network is written off the main thread and sent as soon as that is
    /// done, once, as it is then where it changed meanwhile; one who left before it was sent nothing.</summary>
    [Fact]
    public void AJoiningPeerIsSentTheNetworkInAFrameAfterItsJoinAndOnce()
    {
        ServerNetwork();
        Join(2); Join(3);
        RoadNetworkSync.Publish();
        Assert.Equal(0, Sent);
        SyncPump.UntilWritten();
        RoadNetworkSync.Tick();
        Assert.Equal(new long[] { 2 }, Rpc.Sent.Select(s => s.Peer));
        RoadNetworkSync.Publish();
        SyncPump.Deliver();
        Assert.Equal(new long[] { 2, 3 }, Rpc.Sent.Select(s => s.Peer));

        Join(4); Join(5);
        RoadNetworkSync.Publish();
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(0f, -16f), new(0f, 16f) }, new List<float> { 41f, 41f }, RoadConstants.RoadWidth);
        RoadSpatialGrid.FinalizeRoadNetwork();
        ZNet.instance.Peers.Remove(5);
        RoadNetworkSync.PeerLeft(5);
        SyncPump.Publish();
        Assert.Equal(new long[] { 2, 3, 4 }, Rpc.Sent.Skip(2).Select(s => s.Peer).OrderBy(p => p));
        byte[] now = RoadNetworkSync.Package(RoadSpatialGrid.RoadNetworkVersion, RoadNetworkGenerator.SentRecords(), PeerFormat.Ours);
        Assert.All(Rpc.Sent.Skip(2), s => Assert.Equal(now, s.Package.GetArray()));
    }

    [Fact]
    public void AGenerationStartTellsEachHolderOnceThatTheNetworkIsGone()
    {
        ServerNetwork();
        Join(2); Join(3);
        RoadNetworkSync.Gone();
        Assert.Equal(0, Sent);                 // never sent a network: nothing to take back
        SyncPump.Publish();
        RoadNetworkSync.Gone(); RoadNetworkSync.Gone();
        Assert.Equal(4, Sent);
        // The client told: no network to read.
        Assert.False(BecomeClientAndReceive(Rpc.Sent[3].Package.GetArray()));
        Assert.False(RoadLifecycleManager.HasNetwork);
    }

    [Fact]
    public void AClientAndAServerAloneSendNothing()
    {
        ServerNetwork();
        SyncPump.Publish();
        Assert.Equal(0, Sent);                 // a dedicated server or a host with no modded peer
        Join(2);
        ZNet.instance.Server = false;          // a client never sends
        SyncPump.Publish();
        Assert.Equal(0, Sent);
    }

    // ---- The newest, whatever order packages end in ----

    /// <summary>The server's network changed: another road, and a new version.</summary>
    private static int ChangedNetwork(float x)
    {
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(x, -16f), new(x, 16f) }, new List<float> { 41f, 41f }, RoadConstants.RoadWidth);
        RoadSpatialGrid.FinalizeRoadNetwork();
        return RoadSpatialGrid.RoadNetworkVersion;
    }

    private static IEnumerable<int[]> Orders(int count) => count == 1 ? new[] { new[] { 0 } }
        : Orders(count - 1).SelectMany(o => Enumerable.Range(0, count).Select(at => o.Take(at).Append(count - 1).Concat(o.Skip(at)).ToArray()));

    /// <summary>A client delivered the server's packages in any order ends on the newest: a network, or none where the last was
    /// "gone"; one older than what it was told already changes nothing and is told to nobody. Back in the same server's world, or in
    /// another's whose count is lower, it takes what it is sent there.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhateverOrderPackagesArriveInAClientEndsOnTheNewest(bool endsGone)
    {
        ServerNetwork();
        Join(2);
        SyncPump.Publish();
        ChangedNetwork(0f);
        SyncPump.Publish();
        RoadNetworkSync.Gone();
        int last = ChangedNetwork(8f);
        SyncPump.Publish();
        if (endsGone) { RoadNetworkSync.Gone(); last = 0; }
        byte[][] packages = Rpc.Sent.Select(s => s.Package.GetArray()).ToArray();
        Assert.Equal(endsGone ? 5 : 4, packages.Length);
        int newest = packages.Length - 1;
        RoadNetworkSync.NetworkChanged += OnChanged;
        foreach (int[] order in Orders(packages.Length))
        {
            RoadNetworkSync.Reset();
            ZNet.instance.Server = false;
            RoadNetworkGenerator.ResetData();
            RoadNetworkPersistence.Reset();
            string at = string.Join(" ", order);
            int told = 0;
            foreach (int k in order)
            {
                if (k == newest) { RoadNetworkSync.Receive(new ZPackage(packages[k])); _changes.Clear(); told = 1; continue; }
                bool taken = RoadNetworkSync.Receive(new ZPackage(packages[k]));
                Assert.True(told == 0 || !taken && _changes.Count == 0, $"{at}: package {k} taken after the newest");
            }
            Assert.True(last == 0 ? !RoadLifecycleManager.HasNetwork : RoadSpatialGrid.RoadNetworkVersion == last, at);
        }
        // Gone from that world and back: the first it is sent there is taken, whatever it was told before.
        RoadNetworkSync.Reset();
        Assert.True(BecomeClientAndReceive(packages[0]));
    }

    /// <summary>While a package is on its way to a peer, networks changed meanwhile are sent to it as one package of the newest, once
    /// that is out; another peer is not kept waiting for it. "Gone" waits its turn alike, and is left out where a network
    /// follows it before.</summary>
    [Fact]
    public void WhatChangesWhileAPackageIsOnItsWayGoesAfterItAsTheNewestAlone()
    {
        ServerNetwork();
        Join(2); Join(3);
        Rpc.Slow.Add(2);
        int VersionOf(int sent) { var p = new ZPackage(Rpc.Sent[sent].Package.GetArray()); p.ReadInt(); p.ReadString(); p.ReadLong(); return p.ReadInt(); }
        long[] To() => Rpc.Sent.Select(s => s.Peer).ToArray();
        SyncPump.Publish();
        ChangedNetwork(0f);
        SyncPump.Publish();
        int third = ChangedNetwork(8f);
        SyncPump.Publish();
        ZNet.instance.RunRoutines(); SyncPump.Deliver();
        Assert.Equal(new long[] { 2, 3, 3, 3 }, To());
        Rpc.Slow.Clear();
        ZNet.instance.RunRoutines(); SyncPump.Deliver();
        Assert.Equal(new long[] { 2, 3, 3, 3, 2 }, To());
        Assert.Equal(third, VersionOf(4));

        // Gone while one is on its way, and a network again before that is out: the network alone.
        Rpc.Slow.Add(2);
        ChangedNetwork(-8f);
        SyncPump.Publish();
        RoadNetworkSync.Gone();
        int next = ChangedNetwork(12f);
        SyncPump.Publish();
        Rpc.Slow.Clear();
        ZNet.instance.RunRoutines(); SyncPump.Deliver();
        Assert.Equal(new long[] { 2, 3, 3, 3, 2, 2, 3, 3, 3, 2 }, To());
        Assert.Equal(next, VersionOf(9));

        // Nothing changed since: nothing more goes.
        ZNet.instance.RunRoutines(); SyncPump.Deliver();
        SyncPump.Publish();
        Assert.Equal(10, Sent);
    }

    /// <summary>A network taken away while it is being written for a peer, and put back as it was, is written again: sent as first written, the
    /// peer would leave it out as older than the "gone" it was told since.</summary>
    [Fact]
    public void ANetworkPutBackWhileItWasBeingWrittenReachesAPeerToldItWasGone()
    {
        ServerNetwork();
        Join(2);
        SyncPump.Publish();
        int version = ChangedNetwork(0f);
        RoadNetworkSync.Publish();
        RoadNetworkSync.Gone();
        SyncPump.Publish();
        byte[][] packages = Rpc.Sent.Select(s => s.Package.GetArray()).ToArray();
        Assert.Equal(3, packages.Length);
        Assert.True(BecomeClientAndReceive(packages[0]));
        Assert.False(RoadNetworkSync.Receive(new ZPackage(packages[1])));
        Assert.False(RoadLifecycleManager.HasNetwork);
        Assert.True(RoadNetworkSync.Receive(new ZPackage(packages[2])));
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
    }

    /// <summary>A send that broke off, and a peer that left and is back while its old one is still going, hold back nothing.</summary>
    [Fact]
    public void ASendThatNeverEndsHoldsNoLaterOneBack()
    {
        ServerNetwork();
        Join(2);
        Rpc.Slow.Add(2);
        SyncPump.Publish();
        ZNet.instance.BreakOffRoutines();
        ChangedNetwork(0f);
        SyncPump.Publish();
        Assert.Equal(2, Sent);
        RoadNetworkSync.PeerLeft(2);
        SyncPump.Publish();
        Assert.Equal(3, Sent);
        Rpc.Slow.Clear();
        ZNet.instance.RunRoutines(); SyncPump.Deliver();
        Assert.Equal(3, Sent);
    }

    // ---- Peers of other builds ----

    /// <summary>What a peer can be sent is what it said it speaks, no more than this build does: one that says no format speaks the
    /// first, whatever later 2.x it is, and a 1.x release none.</summary>
    [Theory]
    [InlineData("2.0.0", null, 1)]
    [InlineData("2.0.1", 2, 2)]
    [InlineData("3.1.0", 99, PeerFormat.Newest)]
    [InlineData("1.4.4", null, 0)]
    [InlineData("2.0.0", 0, 0)]
    public void APeerIsSentWhatItSaidItSpeaks(string version, int? says, int expected)
    {
        var handshake = new ZPackage();
        handshake.Write(version);
        if (says is int format) handshake.Write(format);
        PeerFormat said = PeerFormat.Read(new ZPackage(handshake.GetArray()));
        Assert.Equal((expected, version), (said.Number, said.Version));
        var ours = new ZPackage(PeerFormat.Say().GetArray());
        Assert.Equal(ProceduralRoadsPlugin.ModVersion, ours.ReadString()); // all a build that says no format reads
    }

    /// <summary>Peers of each format are sent the same network at once, each in its own, one whose build says no format with the mod
    /// version it compares; whatever mod version sent it, a client reads each. With no place among the networks the client takes them as they arrive.</summary>
    [Fact]
    public void EachPeerIsSentTheNetworkInItsOwnFormat()
    {
        int written = 0;
        RoadNetworkSync.AddRecord("Test_Extra", () => { written++; return new byte[] { 1 }; }, _ => { });
        ServerNetwork();
        Join(2, says: new PeerFormat(1, "2.0.0")); Join(3); Join(4, says: new PeerFormat(PeerFormat.Newest, "2.7.1")); Join(5, says: new PeerFormat(1, "2.0.3"));
        SyncPump.Publish();
        Assert.Equal(1, written);
        int first = RoadSpatialGrid.RoadNetworkVersion, second = ChangedNetwork(0f);
        SyncPump.Publish();
        RoadNetworkSync.Gone();
        var sent = Rpc.Sent.GroupBy(s => s.Peer).ToDictionary(g => g.Key, g => g.Select(s => s.Package.GetArray()).ToArray());
        (int format, string mod) Says(long peer) { var p = new ZPackage(sent[peer][0]); return (p.ReadInt(), p.ReadString()); }
        Assert.Equal((1, "2.0.0"), Says(2));
        Assert.Equal((PeerFormat.Newest, ProceduralRoadsPlugin.ModVersion), Says(3));
        Assert.Equal(sent[3], sent[4]);
        Assert.Equal((1, "2.0.3"), Says(5));

        Assert.True(BecomeClientAndReceive(sent[2][1]));
        Assert.Equal(second, RoadSpatialGrid.RoadNetworkVersion);
        Assert.True(RoadNetworkSync.Receive(new ZPackage(sent[2][0])));
        Assert.Equal(first, RoadSpatialGrid.RoadNetworkVersion);
        Assert.False(RoadNetworkSync.Receive(new ZPackage(sent[5][2])));
        Assert.False(RoadLifecycleManager.HasNetwork);
        Assert.True(RoadNetworkSync.Receive(new ZPackage(sent[4][1])));
        Assert.Equal(second, RoadSpatialGrid.RoadNetworkVersion);
    }

    /// <summary>A client offers players' roads only on a server that builds them, whatever its own settings say; its server's rules, once
    /// sent, stand.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    public void AClientOffersPlayersRoadsOnlyWhereItsServerBuildsThem(int serverSpeaks, bool offers)
    {
        ServerNetwork();
        PlayerRoadSettings.Reset();
        Assert.True(PlayerRoadSettings.Current.Enabled); // on this host, by its settings
        ZNet.instance.Server = false;
        PeerFormat.OfTheServer = new PeerFormat(serverSpeaks, "2.0.0");
        try
        {
            Assert.Equal(offers, PlayerRoadSettings.Current.Enabled);
            PlayerRoadSettings.SetSyncedFromServer(PlayerRoadSettings.Default with { Enabled = true });
            Assert.True(PlayerRoadSettings.Current.Enabled);
        }
        finally
        {
            PeerFormat.OfTheServer = default;
            PlayerRoadSettings.Reset();
        }
    }

    // ---- Another owner's hook: the change event and a record riding the same send ----

    private readonly List<int> _changes = new();
    private void OnChanged(int version) => _changes.Add(version);

    [Fact]
    public void TheNetworkChangedEventFiresOncePerChange()
    {
        RoadNetworkSync.NetworkChanged += OnChanged;
        ServerNetwork();
        int first = RoadSpatialGrid.RoadNetworkVersion;
        // The load's publication is the change; publications with nothing changed, and a peer joining, raise nothing more.
        SyncPump.Publish(); SyncPump.Publish();
        Join(2);
        SyncPump.Publish();
        for (int i = 0; i < 10; i++) RoadLifecycleManager.Tick();
        Assert.Equal(new[] { first }, _changes);
        Assert.Equal(1, Sent);
        // One change: one event, one send per validated peer.
        RoadSpatialGrid.CommitLevelled(new List<Vector2> { new(0f, -16f), new(0f, 16f) }, new List<float> { 41f, 41f }, RoadConstants.RoadWidth);
        RoadSpatialGrid.FinalizeRoadNetwork();
        int second = RoadSpatialGrid.RoadNetworkVersion;
        SyncPump.Publish(); SyncPump.Publish();
        Assert.Equal(new[] { first, second }, _changes);
        Assert.Equal(2, Sent);
        // A generation starting: "gone", once.
        RoadNetworkSync.Gone(); RoadNetworkSync.Gone();
        Assert.Equal(new[] { first, second, 0 }, _changes);
        // The client hears the change it took, and the network going.
        byte[] taken = Rpc.Sent[1].Package.GetArray(), gone = Rpc.Sent[2].Package.GetArray();
        _changes.Clear();
        RoadNetworkSync.Reset();
        Assert.True(BecomeClientAndReceive(taken));
        Assert.False(RoadNetworkSync.Receive(new ZPackage(gone)));
        Assert.Equal(new[] { second, 0 }, _changes);
    }

    [Fact]
    public void WithNoRecordAddedThePackageIsTheNetworksOwn()
    {
        ServerNetwork();
        Join(2);
        SyncPump.Publish();
        Assert.Equal(RoadNetworkSync.Package(RoadSpatialGrid.RoadNetworkVersion, RoadNetworkGenerator.SentRecords(), PeerFormat.Ours), Rpc.Sent[0].Package.GetArray());
    }

    [Fact]
    public void AnAddedRecordRidesTheSameSendAndIsReadOnTheClient()
    {
        // The writer reads what the change listener made of the new network: the event comes first.
        int written = 0;
        byte[]? read = null;
        RoadNetworkSync.NetworkChanged += OnChanged;
        RoadNetworkSync.AddRecord("Test_Extra", () => { written++; return BitConverter.GetBytes(_changes.Last()); }, b => read = b);
        Assert.Throws<ArgumentException>(() => RoadNetworkSync.AddRecord("Test_Extra", () => null, _ => { }));
        Assert.Throws<ArgumentException>(() => RoadNetworkSync.AddRecord(RoadNetworkPersistence.SentRecords[0].name, () => null, _ => { }));
        ServerNetwork();
        Join(2); Join(3); Join(4, modded: false);
        SyncPump.Publish();
        // One package per validated peer, the record in it: no second RPC, the road points once.
        Assert.Equal(new long[] { 2, 3 }, Rpc.Sent.Select(s => s.Peer).OrderBy(p => p));
        Assert.Equal(1, written);
        byte[] package = Rpc.Sent[0].Package.GetArray();
        var expected = RoadNetworkGenerator.SentRecords();
        expected.Add(("Test_Extra", BitConverter.GetBytes(RoadSpatialGrid.RoadNetworkVersion)));
        Assert.Equal(RoadNetworkSync.Package(RoadSpatialGrid.RoadNetworkVersion, expected, PeerFormat.Ours), package);
        // No change: nothing more is sent or written.
        SyncPump.Publish();
        Assert.Equal(2, Sent);
        Assert.Equal(1, written);
        int version = RoadSpatialGrid.RoadNetworkVersion;
        Assert.True(BecomeClientAndReceive(package));
        Assert.Equal(BitConverter.GetBytes(version), read);
        Assert.True(RoadLifecycleManager.HasNetwork);
        // A package without the record: its reader is told it had none.
        Assert.True(BecomeClientAndReceive(RoadNetworkSync.Package(version, RoadNetworkGenerator.SentRecords(), PeerFormat.Ours)));
        Assert.Null(read);
    }

    // ---- The client's read ----

    [Fact]
    public void AClientReadsTheServersNetworkAndItsQueriesAnswer()
    {
        ServerNetwork();
        int version = RoadSpatialGrid.RoadNetworkVersion;
        int records = RoadSpatialGrid.StoredPointRecords;
        float height = RoadSpatialGrid.RoadHeightAt(0f, 0.5f, 3f);
        int near = RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(0f, 0f, 0f), 6f).Count;
        Assert.False(float.IsNaN(height));
        Join(2);
        SyncPump.Publish();
        Assert.True(BecomeClientAndReceive(Rpc.Sent[0].Package.GetArray()));
        Assert.True(RoadNetworkGenerator.NetworkReceived);
        Assert.Equal(version, RoadSpatialGrid.RoadNetworkVersion);
        Assert.Equal(records, RoadSpatialGrid.StoredPointRecords);
        Assert.Equal(height, RoadSpatialGrid.RoadHeightAt(0f, 0.5f, 3f));
        Assert.Equal(near, RoadSpatialGrid.GetRoadPointsNearPosition(new Vector3(0f, 0f, 0f), 6f).Count);
        Assert.True(RoadSpatialGrid.AnyRoadAt(0f, 0f));
        Assert.True(RoadSpatialGrid.TryGetRoadWithin(new Vector2(0f, 1f), 3f, out _));
        Assert.Equal("Road to the test location", Assert.Single(RoadNetworkGenerator.GetRoadStartPoints()).label);
        Assert.False(RoadLifecycleManager.IsGenerating);
    }

    /// <summary>A client reads the network from the package alone: the metadata ZDO it happens to see (here the server's own,
    /// with its record of the zones generated with the network) is not read for the cutoff, which only a writer needs.</summary>
    [Fact]
    public void AClientReadsNoCutoffFromTheMetadataItSees()
    {
        ServerNetwork();
        RoadNetworkPersistence.SaveZonesWithNetwork(NetworkCutoff.Record(RoadSpatialGrid.RoadNetworkVersion, new HashSet<Vector2s> { Zone })!);
        Assert.NotNull(RoadNetworkPersistence.LoadZonesWithNetwork());
        Join(2);
        SyncPump.Publish();
        byte[] package = Rpc.Sent[0].Package.GetArray();
        // The client's own world: one zone generated before it joined. Read with the metadata's record, that zone was left alone.
        NetworkCutoff.Forget();
        NetworkCutoff.SnapshotWorld(new[] { new Vector2s(5, 5) });
        Assert.True(BecomeClientAndReceive(package));
        Assert.True(RoadLifecycleManager.HasNetwork);
        Assert.Equal(0, NetworkCutoff.ExcludedCount);
        Assert.False(NetworkCutoff.Keep().HadNetwork);
    }

    [Theory]
    [InlineData("format")]
    [InlineData("record")]
    [InlineData("points")]
    [InlineData("identity")]
    public void ARefusedPackageLeavesNoNetworkAndGeneratesNone(string fault)
    {
        ServerNetwork();
        int version = RoadSpatialGrid.RoadNetworkVersion;
        var records = RoadNetworkGenerator.SentRecords();
        byte[] package = fault switch
        {
            "format" => Rewrite(p => { p.Write(PeerFormat.Newest + 1); p.Write(ProceduralRoadsPlugin.ModVersion); }),
            "record" => RoadNetworkSync.Package(version, new List<(string, byte[])> { ("ProceduralRoads_StairRuns", new byte[] { 1 }) }, PeerFormat.Ours),
            // A road-point record of a format this build does not read: the saved network's own refusal.
            "points" => RoadNetworkSync.Package(version, new List<(string, byte[])> { ("ProceduralRoads_GlobalData", BitConverter.GetBytes(99)) }, PeerFormat.Ours),
            _ => RoadNetworkSync.Package(version + 1, records, PeerFormat.Ours),
        };
        Assert.False(BecomeClientAndReceive(package));
        Assert.False(RoadLifecycleManager.HasNetwork);
        Assert.Equal(0, RoadSpatialGrid.StoredPointRecords);
        Assert.False(RoadLifecycleManager.IsGenerating);
        // Nor is anything generated or loaded at the spawn or the load decision: the client holds no network.
        RoadLifecycleManager.OnPlayerSpawn(Vector3.zero);
        Assert.False(RoadLifecycleManager.IsGenerating);
        Assert.False(RoadLifecycleManager.HasNetwork);
    }

    private static byte[] Rewrite(Action<ZPackage> write)
    {
        var p = new ZPackage();
        write(p);
        return p.GetArray();
    }

    // ---- A client holding a received network writes nothing ----

    [Theory]
    [InlineData(ZoneSystem.SpawnMode.Full)]
    [InlineData(ZoneSystem.SpawnMode.Client)]
    public void AClientWritesNoTerrainWhenAZoneSpawns(ZoneSystem.SpawnMode mode)
    {
        ClientWithReceivedNetwork();
        var compiler = _scope.RegisterHeightmap(Zone).m_terrainComp!;
        bool spawned = true;
        ZoneSystem_Patch.ZoneSystem_SpawnZone_Patch.Postfix(ZoneSystem.instance!, Zone, mode, ref spawned);
        Assert.Equal(0, compiler.m_nview.GetZDO().GetInt(RoadTerrainModifier.AppliedVersionHash));
        Assert.DoesNotContain(true, compiler.m_modifiedHeight);
        Assert.Equal(0, RoadTerrainModifier.PendingWriteCount);
    }

    [Fact]
    public void AClientSavesNothing()
    {
        ServerNetwork();
        Join(2);
        SyncPump.Publish();
        byte[] package = Rpc.Sent[0].Package.GetArray();
        byte[] saved = RoadNetworkPersistence.SavedRecord("ProceduralRoads_GlobalData")!;
        // The client's world: the server's metadata is not in it (it sits far outside every player's area).
        _scope.WithZdos();
        Assert.True(BecomeClientAndReceive(package));
        RoadLifecycleManager.OnPrepareSave();
        RoadNetworkGenerator.SaveGlobalRoadData();
        RoadNetworkGenerator.SaveBridgeZones();
        RoadNetworkGenerator.SaveClearedZones();
        RoadNetworkGenerator.SaveNetworkCutoff();
        Assert.Null(RoadNetworkPersistence.SavedRecord("ProceduralRoads_GlobalData"));
        Assert.NotEmpty(saved);
    }

    [Fact]
    public void AClientAddsNoManualRoad()
    {
        ClientWithReceivedNetwork();
        var refused = Assert.Throws<InvalidOperationException>(() => ManualRoads.RefuseOnReleasedNetwork());
        Assert.Equal(RoadLifecycleManager.NotTheServer, refused.Message);
        Assert.Equal(RoadLifecycleManager.NotTheServer, RoadLifecycleManager.BeginForOperator(RoadRules.Plain, null, _ => { }));
    }

    /// <summary>
    /// Every write path in the files the tests cannot compile (Harmony patches and game-loop code) asks the write owner:
    /// vegetation placing, terrain compilers coming alive, the terrain sweep, the rock pass and the server bake. And the
    /// network's availability is read nowhere but through the two owners, so a new path cannot pass a client's network as
    /// one it may write.
    /// </summary>
    [Fact]
    public void EveryWritePathAsksTheWriteOwner()
    {
        string src = Path.Combine(OwnersDocTests.RepoRoot(), "ProceduralRoads", "Src");
        string Code(string file) => OwnerLiteralTests.Code(File.ReadAllText(Path.Combine(src, file)));
        (string file, string line)[] writes =
        {
            ("Patches/ZoneSystem.SpawnZone.cs", "if (!__result || !RoadLifecycleManager.WritesTheNetwork)"),
            ("Patches/ZoneSystem_Patch.cs", "if (!RoadLifecycleManager.WritesTheNetwork)\n                return;\n"),
            ("Patches/TerrainComp_Patch.cs", "if (!RoadLifecycleManager.WritesTheNetwork)\n                return;\n            RoadTerrainModifier.OnTerrainCompilerReady"),
            ("Plugin.cs", "if (RoadLifecycleManager.WritesTheNetwork)\n                RoadTerrainModifier.SweepUnstamped();"),
            ("Roads/RoadRockClearing.cs", "if (!RoadLifecycleManager.WritesTheNetwork || ZoneSystem.instance == null || ZNetScene.instance == null) return;"),
            ("Roads/ServerTerrainBake.cs", "if (s_faults.IsPaused || !RoadLifecycleManager.WritesTheNetwork) return false;"),
            ("Roads/ServerTerrainBake.cs", "if (!RoadLifecycleManager.WritesTheNetwork)\n                return;\n            int version"),
            ("Roads/ServerTerrainBake.cs", "if (!RoadLifecycleManager.WritesTheNetwork || hmap == null"),
        };
        var missing = writes.Where(w => !Regex.Replace(Code(w.file), @"\r", "").Contains(w.line)).Select(w => $"{w.file}: {w.line}").ToList();
        Assert.True(missing.Count == 0, "These write paths no longer ask RoadLifecycleManager.WritesTheNetwork:\n" + string.Join("\n", missing));

        var readers = new List<string>();
        foreach (string file in Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            string[] lines = OwnerLiteralTests.Code(File.ReadAllText(file)).Split('\n');
            for (int i = 0; i < lines.Length; i++)
                if (Regex.IsMatch(lines[i], @"\bRoadsAvailable\b") && !lines[i].Contains("public static bool RoadsAvailable =>")
                    && !lines[i].Contains("internal static bool HasNetwork =>") && !lines[i].Contains("internal static bool WritesTheNetwork =>"))
                    readers.Add($"{file.Substring(src.Length)}:{i + 1}: {lines[i].Trim()}");
        }
        Assert.True(readers.Count == 0, "RoadsAvailable is read outside its two owners (read: RoadLifecycleManager.HasNetwork, write: " +
            "RoadLifecycleManager.WritesTheNetwork):\n" + string.Join("\n", readers));
    }
}
