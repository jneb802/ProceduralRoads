namespace ProceduralRoads;

/// <summary>
/// Holds joining players off while the world is held for the road network (the server or the hosting player builds it, or the host is asked about an explored world). A zone a player loads
/// before the network exists gets its roads later from the server bake, which levels the road over whatever was built
/// there meanwhile; a refused player can join again once generation has finished. The refusal is vanilla's own, so a
/// player without the mod understands it. The hosting player is not a joining peer and is never held.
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

    /// <summary>Why joins are held, with how far generation is; null when nothing holds them. They are held while the world is
    /// (<see cref="RoadLifecycleManager.HoldsTheWorld"/>): a generation building or stopping, a saved network loading, or the host being asked about an
    /// explored world's first network. A zone streamed meanwhile would have no roads. The one owner of joining a network (docs/OWNERS.md).</summary>
    internal static string? Reason
    {
        get
        {
            if (!RoadLifecycleManager.HoldsTheWorld) return null;
            // The host waits to play on its starting area (Play now): its world is not entered yet. No progress is sent to
            // anyone; a peer joining after the host is in gets the network published by then (RoadNetworkSync).
            if (RoadLifecycleManager.WaitingToPlay) return $"{RoadLifecycleManager.Progress.Text}; the host has not entered the world yet";
            if (RoadLifecycleManager.LoadingNetwork) return "the world's roads are still loading";
            if (!RoadLifecycleManager.IsGenerating) return "waiting for the host's answer about the explored world";
            var progress = RoadLifecycleManager.Progress;
            return $"{progress.Text}, {progress.ElapsedSeconds:F0} s in";
        }
    }

    /// <summary>Whether a handshake's <paramref name="version"/> is a 1.x release: refused both ways (1.x has no "only the
    /// server writes" rule, and a 1.x server turns away every other version). No reply (null) is vanilla, not legacy.</summary>
    internal static bool Legacy(string? version) =>
        version != null && int.TryParse(version.Split('.')[0], System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out int major) && major < 2;

    /// <summary>The line this client adds to the game's connection-failed panel for its current connection, or null: set by
    /// the server's version reply (<see cref="ServerVersion"/>), cleared as each connection starts (<see cref="Connecting"/>).</summary>
    private static string? s_serverNote;

    /// <summary>A connection starts on this client: no note from an earlier server is carried over to it.</summary>
    internal static void Connecting() => s_serverNote = null;

    /// <summary>The server this client is connecting to answered the version check with <paramref name="version"/>. Only a
    /// 1.x server turns this client away for its version (2.x servers admit every 2.x version and vanilla).</summary>
    internal static void ServerVersion(string version) =>
        s_serverNote = Legacy(version)
            ? $"This server runs {ProceduralRoadsPlugin.ModName} {version}, which turns away {ProceduralRoadsPlugin.ModName} 2.0 and later. " +
              $"Join it with {ProceduralRoadsPlugin.ModName} {version} installed."
            : null;

    /// <summary>What this client adds to the connection-failed panel showing <paramref name="status"/>, or null: the server's
    /// version note, and only on the game's version refusal (a "server full" or any other failure says nothing of versions).</summary>
    internal static string? ConnectFailedNote(ZNet.ConnectionStatus status) =>
        status == ZNet.ConnectionStatus.ErrorVersion ? s_serverNote : null;

    /// <summary>At PeerInfo, a generation hold takes precedence over version checks.
    /// No reply means vanilla. A legacy client may still generate roads locally.</summary>
    internal static bool Refuse(ZRpc rpc, string? version = null)
    {
        string? reason = Reason;
        if (reason == null)
        {
            if (!Legacy(version)) return false;
            rpc.Invoke("Error", (int)ZNet.ConnectionStatus.ErrorVersion);
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning(
                $"Refused ProceduralRoads {version}. Update to 2.0 or later or join without the mod.");
            return true;
        }
        rpc.Invoke("Error", (int)Status);
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
            $"Peer ({rpc.GetSocket().GetHostName()}) held off while the world is held for the road network ({reason}); " +
            "it is told the server is full and can join once the hold ends");
        return true;
    }
}
