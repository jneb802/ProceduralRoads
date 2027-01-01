using System;
using System.Collections.Generic;

namespace ProceduralRoads;

/// <summary>
/// What a peer's build can be sent by the mod: a number each build says after its version in the handshake (<see cref="Say"/>). A build
/// that says none speaks the first; a peer without the mod, or with a 1.x release (JoinHold.Legacy), speaks none. Each peer is sent
/// the newest format both sides speak, and nothing it has not said it knows. The one owner of it (docs/OWNERS.md): no other code
/// compares mod versions to decide what a peer is sent.
/// <list type="number">
/// <item>the road network whole, or "gone" (RoadNetworkSync), and the road topology whole (RoadTopologyService, which clients ask for);</item>
/// <item>each network package with its place among the server's networks, and why a join is held (JoinHold.HeldRpc);</item>
/// <item>one change of the network, or of the topology, sent as its delta, a client's request for the network whole again, and the
/// ground still to be put back where roads were torn up, which such a client does in the zones it owns;</item>
/// <item>players' own roads (PlayerRoadSync): the server's rules for them, a record with the network and by themselves as they change, a
/// client's survey, order, Construction Yard and undo, and what it is answered. A client of a server that speaks less offers none.</item>
/// </list>
/// A change to any of these, to a record sent with the network or to how its version is worked out is a new number, and what the older
/// numbers are sent stays as it is.
/// </summary>
internal readonly struct PeerFormat
{
    internal const int Oldest = 1, FirstWithDeltas = 3, Newest = 4;

    /// <summary>The newest format both sides speak; 0 for none.</summary>
    internal readonly int Number;
    /// <summary>The mod version the peer said; null for a peer without the mod.</summary>
    internal readonly string? Version;

    internal PeerFormat(int number, string? version) { Number = number; Version = version; }

    /// <summary>This build's own.</summary>
    internal static PeerFormat Ours => new(Newest, ProceduralRoadsPlugin.ModVersion);

    internal bool GetsTheNetwork => Number >= Oldest;
    internal bool Ordered => Number >= 2;
    internal bool ToldOfHolds => Number >= 2;
    internal bool Deltas => Number >= FirstWithDeltas;
    /// <summary>It works out a version of its own for a network an undo gave its earlier points back.</summary>
    internal bool VersionsNeverRepeat => Number >= 3;
    internal bool PutsGroundBack => Number >= 3;
    internal bool PlayerRoads => Number >= 4;

    /// <summary>The server: what each connected peer said (<see cref="Heard"/>).</summary>
    private static readonly Dictionary<ZRpc, PeerFormat> s_said = new();

    /// <summary>The handshake: this build's version, all an older build reads of it, then the newest format it speaks.</summary>
    internal static ZPackage Say()
    {
        var package = new ZPackage();
        package.Write(ProceduralRoadsPlugin.ModVersion);
        package.Write(Newest);
        return package;
    }

    /// <summary>The other side's handshake.</summary>
    internal static PeerFormat Read(ZPackage package)
    {
        string version = package.ReadString();
        int says = package.GetPos() < package.Size() ? package.ReadInt() : Oldest;
        return new PeerFormat(JoinHold.Legacy(version) || says < Oldest ? 0 : Math.Min(says, Newest), version);
    }

    /// <summary>The server: a connected peer said this (<see cref="Of"/>).</summary>
    internal static void Heard(ZRpc rpc, PeerFormat said) => s_said[rpc] = said;

    /// <summary>What a connected peer can be sent: nothing for one that said nothing.</summary>
    internal static PeerFormat Of(ZRpc rpc) => s_said.TryGetValue(rpc, out PeerFormat said) ? said : default;

    /// <summary>A client: what the server it is connected to said, and so can be sent; nothing until it has, as each new connection begins.</summary>
    internal static PeerFormat OfTheServer { get; set; }

    internal static void Forget(ZRpc rpc) => s_said.Remove(rpc);
}
