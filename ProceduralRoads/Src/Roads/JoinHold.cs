namespace ProceduralRoads;

/// <summary>
/// Holds joining players off while the world is held for the road network (the server or the hosting player builds it, or the host is asked about an explored world). A zone a player loads
/// before the network exists gets its roads later from the server bake, which levels the road over whatever was built
/// there meanwhile; a refused player can join again once generation has finished. The refusal is vanilla's own, so a
/// player without the mod understands it; a client whose build knows the message is told why first, and adds a line. The hosting player is not a joining peer and is never held.
/// </summary>
internal static class JoinHold
{
    /// <summary>Only players admitted to the world can stream zones. A peer refused at PeerInfo
    /// can remain listed until its socket closes. It must not stop the run that refused it.</summary>
    internal static string? ConnectedPlayerRefusal()
    {
        int others = ConnectedPlayers();
        if (others > 0)
            return $"{others} other player(s) are connected. While roads are built the server makes no new land, so theirs would stay bare: build roads with no one else connected.";
        return null;
    }

    /// <summary>The other players admitted to the world (ready peers): the one count behind every "no one else connected" rule,
    /// generation (<see cref="ConnectedPlayerRefusal"/>) and manual road builds (ManualRoadCommands.RequireSoloBuild).</summary>
    internal static int ConnectedPlayers()
    {
        if (ZNet.instance == null) return 0;
        int others = 0;
        foreach (var peer in ZNet.instance.GetPeers())
            if (peer != null && peer.IsReady()) others++;
        return others;
    }

    /// <summary>The status a held peer is refused with: the game's "server full", which a vanilla client shows as
    /// "Server full", the nearest of its messages to "come back later".</summary>
    internal const ZNet.ConnectionStatus Status = ZNet.ConnectionStatus.ErrorFull;

    /// <summary>What holds joins. Sent to a refused client by its number (<see cref="HeldRpc"/>).</summary>
    internal enum Hold { None, HostNotIn, Loading, Building, Asking, ManualRoad }

    /// <summary>What holds joins now. They are held while the world is (<see cref="RoadLifecycleManager.HoldsTheWorld"/>): a
    /// generation building or stopping, a saved network loading, the host being asked about an explored world's first network, or
    /// a manual road being built. A zone streamed meanwhile would have no roads. The one owner of joining a network
    /// (docs/OWNERS.md).</summary>
    internal static Hold Now =>
        !RoadLifecycleManager.HoldsTheWorld ? Hold.None
        // The host waits to play on its starting area (Play now): its world is not entered yet. No progress is sent to
        // anyone; a peer joining after the host is in gets the network published by then (RoadNetworkSync).
        : RoadLifecycleManager.WaitingToPlay ? Hold.HostNotIn
        : RoadLifecycleManager.LoadingNetwork ? Hold.Loading
        : RoadLifecycleManager.IsGenerating ? Hold.Building
        : RoadLifecycleManager.ChoicePending ? Hold.Asking
        : Hold.ManualRoad;

    /// <summary>Why joins are held (<see cref="Now"/>), as the server's log says it, with how far generation is; null when nothing
    /// holds them.</summary>
    internal static string? Reason
    {
        get
        {
            var progress = RoadLifecycleManager.Progress;
            return Now switch
            {
                Hold.HostNotIn => $"{progress.Text}; the host has not entered the world yet",
                Hold.Loading => "the world's roads are still loading",
                Hold.Building => $"{progress.Text}, {progress.ElapsedSeconds:F0} s in",
                Hold.Asking => "waiting for the host's answer about the explored world",
                Hold.ManualRoad => "a manual road is being built",
                _ => null,
            };
        }
    }

    /// <summary>The line a refused client adds to the game's "Server full" for <paramref name="hold"/>, or null for one it does not
    /// know.</summary>
    private static string? HeldNote(Hold hold) => hold switch
    {
        Hold.HostNotIn => "The host is not in the world yet. Try again in a few minutes.",
        Hold.Loading => "The roads are still loading. Try again in a minute.",
        Hold.Building => "The roads are still being built. Try again in a few minutes.",
        Hold.Asking => "The host is still choosing where roads go. Try again in a few minutes.",
        Hold.ManualRoad => "A road is being built. Try again in a minute.",
        _ => null,
    };

    /// <summary>The server's word to a client that knows it (<see cref="PeerFormat.ToldOfHolds"/>), just before it refuses it, of what
    /// holds joins (<see cref="Hold"/>): the game's own refusal looks the same as a full server's.</summary>
    internal const string HeldRpc = ProceduralRoadsPlugin.ModName + "_JoinHeld";

    /// <summary>Whether a handshake's <paramref name="version"/> is a 1.x release: refused both ways (1.x has no "only the
    /// server writes" rule, and a 1.x server turns away every other version). No reply (null) is vanilla, not legacy.</summary>
    internal static bool Legacy(string? version) =>
        version != null && int.TryParse(version.Split('.')[0], System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out int major) && major < 2;

    /// <summary>The line this client adds to the game's connection-failed panel for its current connection, with the one refusal it
    /// explains, or null: set by the server's version reply (<see cref="ServerVersion"/>) or its word that joins are held
    /// (<see cref="HeldRpc"/>), cleared as each connection starts (<see cref="Connecting"/>).</summary>
    private static (ZNet.ConnectionStatus on, string text)? s_serverNote;

    /// <summary>A connection to <paramref name="server"/> starts on this client: no note from an earlier server is carried over to
    /// it, and what this one says of its hold is heard.</summary>
    internal static void Connecting(ZRpc server)
    {
        s_serverNote = null;
        server.Register<int>(HeldRpc, (_, hold) => s_serverNote = HeldNote((Hold)hold) is string note ? (Status, note) : null);
    }

    /// <summary>The server this client is connecting to answered the version check with <paramref name="version"/>. Only a
    /// 1.x server turns this client away for its version (2.x servers admit every 2.x version and vanilla).</summary>
    internal static void ServerVersion(string version) =>
        s_serverNote = Legacy(version)
            ? (ZNet.ConnectionStatus.ErrorVersion,
               $"This server runs {ProceduralRoadsPlugin.ModName} {version}, which turns away {ProceduralRoadsPlugin.ModName} 2.0 and later. " +
               $"Join it with {ProceduralRoadsPlugin.ModName} {version} installed.")
            : null;

    /// <summary>What this client adds to the connection-failed panel showing <paramref name="status"/>, or null: the server's
    /// note, and only on the refusal it explains (its version on the game's version refusal, its hold on "server full", which a
    /// server that is full shows with no line).</summary>
    internal static string? ConnectFailedNote(ZNet.ConnectionStatus status) =>
        s_serverNote is var (on, text) && on == status ? text : null;

    /// <summary>At PeerInfo, a generation hold takes precedence over version checks.
    /// No reply means vanilla. A legacy client may still generate roads locally. A client that knows the message
    /// (<see cref="PeerFormat.ToldOfHolds"/>) is told what holds joins first, on the same connection, so it knows as the refusal
    /// arrives; any other is sent the game's refusal alone.</summary>
    internal static bool Refuse(ZRpc rpc, PeerFormat peer = default)
    {
        string? reason = Reason;
        if (reason == null)
        {
            if (!Legacy(peer.Version)) return false;
            rpc.Invoke("Error", (int)ZNet.ConnectionStatus.ErrorVersion);
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning(
                $"Refused ProceduralRoads {peer.Version}. Update to 2.0 or later or join without the mod.");
            return true;
        }
        if (peer.ToldOfHolds) rpc.Invoke(HeldRpc, (int)Now);
        rpc.Invoke("Error", (int)Status);
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
            $"Peer ({rpc.GetSocket().GetHostName()}) held off while the world is held for the road network ({reason}); " +
            "it is told the server is full and can join once the hold ends");
        return true;
    }
}
