using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Authenticated direct-<see cref="ZRpc"/> multiplayer &amp; local-host coordination for player road extensions:
/// <list type="bullet">
/// <item><c>ProceduralRoads.Extend.Policy1</c>: server-to-client initial policy &amp; weathered sync on join / config change.</item>
/// <item><c>ProceduralRoads.Extend.Snapshot1</c>: player-scoped anti-spoiler bounding-box snapshot request/response.</item>
/// <item><c>ProceduralRoads.Extend.Commit1</c>: bounded client commit request -&gt; server verification -&gt; admitted commit &amp; response.</item>
/// <item><c>ProceduralRoads.Extend.YardBuild1</c> / <c>YardHandOver1</c>: a Construction Yard built from its chest, and its chest handed over for that.</item>
/// <item><c>ProceduralRoads.Admin.Undo1</c>: transport-authenticated server-admin <c>road_undo</c>.</item>
/// </list>
/// Uses direct <see cref="ZRpc"/> handlers bound to <see cref="ZNet.GetPeer(ZRpc)"/> (never spoofable routed-RPC sender IDs)
/// and a single serialized <see cref="PlayerRoadVerificationQueue"/>.
/// The one owner of player extension multiplayer sync (docs/OWNERS.md).
/// </summary>
public static class PlayerRoadSync
{
    internal const string PolicySyncRpc = "ProceduralRoads.Extend.Policy1";
    internal const string SnapshotRequestRpc = "ProceduralRoads.Extend.Snapshot1";
    internal const string SnapshotResponseRpc = "ProceduralRoads.Extend.SnapshotResp1";
    internal const string CommitRequestRpc = "ProceduralRoads.Extend.Commit1";
    internal const string CommitResponseRpc = "ProceduralRoads.Extend.CommitResp1";
    internal const string YardBuildRpc = "ProceduralRoads.Extend.YardBuild1";
    internal const string YardValidateRpc = "ProceduralRoads.Extend.YardValidate1";
    internal const string YardNoticeRpc = "ProceduralRoads.Extend.YardNotice1";
    internal const string YardHandOverRpc = "ProceduralRoads.Extend.YardHandOver1";
    internal const string PlayerUndoLastRpc = "ProceduralRoads.Extend.UndoLast1";
    internal const string PlayerUndoLastResultRpc = "ProceduralRoads.Extend.UndoLastResp1";
    internal const string AdminUndoRequestRpc = "ProceduralRoads.Admin.Undo1";
    internal const string AdminUndoResponseRpc = "ProceduralRoads.Admin.UndoResp1";

    /// <summary>The game's prefabs that are wards, a player's and the Dvergr's alike, and how far each reaches.</summary>
    private static readonly Dictionary<int, float> s_wardReach = new();

    private static ZNet? s_session;
    private static readonly PlayerRoadVerificationQueue s_queue = new();
    private static readonly SnapshotRateLimiter s_snapshotRateLimiter = new();
    private static readonly SnapshotRateLimiter s_commitRateLimiter = new(PlayerRoadSnapshot.MinRequestIntervalSeconds, burstCapacity: 2);
    private static readonly SnapshotRateLimiter s_undoRateLimiter = new();
    private static readonly SnapshotRateLimiter s_validateRateLimiter = new();

    private static int s_nextSnapshotRequestId;
    private static int s_activeSnapshotRequestId;
    private static Action<PlayerRoadSnapshot>? s_pendingSnapshotCallback;

    private static int s_nextCommitRequestId;
    private static int s_activeCommitRequestId;
    private static Action<PlayerRoadCommitResponse>? s_pendingCommitCallback;
    private static Action<bool, string, bool>? s_pendingPlayerUndoCallback;

    /// <summary>The snapshots that wait for the islands to be found, by who asked (0: this game's player): the last each asked for.</summary>
    private static readonly Dictionary<long, Action> s_deferredAfterIslandWarm = new();
    /// <summary>Yards currently running background route validation/replanning on the server, plus main-thread completions.</summary>
    private static readonly HashSet<ZDOID> s_validatingYards = new();
    private static readonly Dictionary<ZDOID, (int netVer, float checkedAt)> s_lastValidatedYard = new();
    private static readonly ConcurrentQueue<Action> s_mainThreadCallbacks = new();
    private static CancellationTokenSource s_replanSessionCts = new();
    private static int s_replanSessionGen;
    private static bool s_replanActive;
    private const float YardReplanBudgetSeconds = 6f;
    internal const float ValidateCooldownSeconds = 10f;

    public static int PendingVerificationCount => s_queue.Count;

    /// <summary>
    /// Registers direct <see cref="ZRpc"/> handlers on every new connection (<see cref="ZNet.OnNewConnection"/>) so
    /// server actions bind strictly to the incoming socket's <see cref="ZNetPeer"/> rather than spoofable routed sender IDs.
    /// </summary>
    internal static void RegisterPeerRpcs(ZNetPeer peer, bool isServer)
    {
        if (peer?.m_rpc == null) return;
        if (isServer)
        {
            peer.m_rpc.Register<ZPackage>(SnapshotRequestRpc, OnServerSnapshotRequest);
            peer.m_rpc.Register<ZPackage>(CommitRequestRpc, OnServerCommitRequest);
            peer.m_rpc.Register<ZPackage>(YardBuildRpc, OnServerYardBuild);
            peer.m_rpc.Register<ZPackage>(YardValidateRpc, OnServerYardValidate);
            peer.m_rpc.Register<ZPackage>(PlayerUndoLastRpc, OnServerPlayerUndoLast);
            peer.m_rpc.Register<ZPackage>(AdminUndoRequestRpc, OnServerAdminUndoRequest);
        }
        else
        {
            peer.m_rpc.Register<ZPackage>(PolicySyncRpc, OnClientPolicySync);
            peer.m_rpc.Register<ZPackage>(SnapshotResponseRpc, OnClientSnapshotResponse);
            peer.m_rpc.Register<ZPackage>(CommitResponseRpc, OnClientCommitResponse);
            peer.m_rpc.Register<ZPackage>(YardNoticeRpc, OnClientYardNotice);
            peer.m_rpc.Register<ZPackage>(YardHandOverRpc, OnClientYardHandOver);
            peer.m_rpc.Register<ZPackage>(PlayerUndoLastResultRpc, OnClientPlayerUndoLastResult);
            peer.m_rpc.Register<ZPackage>(AdminUndoResponseRpc, OnClientAdminUndoResponse);
        }
    }

    /// <summary>A client's server, where it builds players' roads (<see cref="PeerFormat.PlayerRoads"/>); null for any other.</summary>
    private static ZRpc? Server => PeerFormat.OfTheServer.PlayerRoads ? ZNet.instance?.GetServerRPC() : null;

    /// <summary>Per-peer character PlayerID for which an authenticated <see cref="PolicySyncRpc"/> (with standing yard + self-undo state) has been sent.</summary>
    private static readonly Dictionary<long, long> s_policySyncedForChar = new();

    /// <summary>Maximum horizontal distance (metres) a remote peer may stand from Road Supplies when triggering build or validation.</summary>
    internal const float MaxYardInteractDistance = 24f;

    /// <summary>Immediately flushes a Road Supplies yard ZDO to all ready peers (client to server, or server to clients).</summary>
    internal static void FlushYardZdoNow(ZDOID yardId)
    {
        ZDOMan? zdoMan = ZDOMan.instance;
        if (zdoMan == null || yardId.IsNone()) return;
        zdoMan.ForceSendZDO(yardId);
        if (zdoMan.m_peers == null) return;
        for (int i = 0; i < zdoMan.m_peers.Count; i++)
        {
            ZDOMan.ZDOPeer peer = zdoMan.m_peers[i];
            if (peer?.m_peer == null || !peer.m_peer.IsReady() || peer.m_peer.m_socket == null) continue;
            zdoMan.SendZDOs(peer, flush: true);
        }
    }

    /// <summary>Cleans up per-peer rate-limiter and policy sync entries when a peer disconnects.</summary>
    internal static void PeerLeft(long peerUid)
    {
        s_snapshotRateLimiter.RemovePeer(peerUid);
        s_commitRateLimiter.RemovePeer(peerUid);
        s_undoRateLimiter.RemovePeer(peerUid);
        s_validateRateLimiter.RemovePeer(peerUid);
        s_policySyncedForChar.Remove(peerUid);
        s_deferredAfterIslandWarm.Remove(peerUid);
    }

    /// <summary>Sends the server's active <see cref="PlayerRoadSettings"/>, <see cref="PlayerRoadSettings.Weathered"/> flag, and any standing Road Yard location to one peer whose build has player roads.</summary>
    internal static void SendPolicyToPeer(ZNetPeer peer)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || peer?.m_rpc == null || !peer.IsReady()) return;
        if (!PeerFormat.Of(peer.m_rpc).PlayerRoads) return;
        var pkg = new ZPackage();
        pkg.Write(PlayerRoadSettings.SerializePolicyRecord());
        bool hasPlayerState = TryAuthenticatePeer(peer.m_rpc, out _, out PlayerRoadPeerIdentity identity) && identity.CreatorUid != 0L;
        pkg.Write(hasPlayerState);
        if (hasPlayerState)
        {
            s_policySyncedForChar[peer.m_uid] = identity.CreatorUid;
            PlayerRoadYardRecord? ownYard = PlayerRoadLedger.YardOfPlayer(identity.PlayerId, identity.CreatorUid);
            long lastBuiltUnix = PlayerRoadLedger.LatestEligibleSelfUndoUnixUtc(
                identity.PlayerId, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), PlayerRoadSettings.Current.Sanitized().PlayerUndoWindowSeconds);
            pkg.Write(ownYard != null);
            if (ownYard != null) { pkg.Write(ownYard.X); pkg.Write(ownYard.Z); }
            pkg.Write(lastBuiltUnix);
        }
        peer.m_rpc.Invoke(PolicySyncRpc, pkg);
    }

    /// <summary>Re-sends <see cref="PolicySyncRpc"/> as soon as a joining peer's character ZDO arrives with a valid PlayerID so standing yard pins and self-undo state sync reliably across logout/rejoin.</summary>
    private static void SyncPeerPoliciesOnceAuthenticated()
    {
        if (ZNet.instance == null || ZDOMan.instance == null) return;
        foreach (ZNetPeer peer in ZNet.instance.GetPeers())
        {
            if (peer?.m_rpc == null || !peer.IsReady()) continue;
            if (!PeerFormat.Of(peer.m_rpc).PlayerRoads) continue;
            ZDO? charZdo = OwnedCharacterZdo(peer);
            if (charZdo == null) continue;
            long charPlayerId = charZdo.GetLong(ZDOVars.s_playerID, 0L);
            if (charPlayerId == 0L) continue;
            if (s_policySyncedForChar.TryGetValue(peer.m_uid, out long syncedPid) && syncedPid == charPlayerId) continue;
            SendPolicyToPeer(peer);
        }
    }

    /// <summary>Broadcasts updated server <c>[PlayerRoadExtensions]</c> policy to all connected peers whose build has player roads.</summary>
    internal static void BroadcastPolicyToPeers()
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || ZNet.instance == null) return;
        byte[] bytes = PlayerRoadSettings.SerializePolicyRecord();
        foreach (ZNetPeer peer in ZNet.instance.GetPeers())
        {
            if (peer?.m_rpc == null || !peer.IsReady() || !PeerFormat.Of(peer.m_rpc).PlayerRoads) continue;
            var pkg = new ZPackage();
            pkg.Write(bytes);
            pkg.Write(false);
            peer.m_rpc.Invoke(PolicySyncRpc, pkg);
        }
    }

    /// <summary>Called once a frame from <see cref="ProceduralRoadsPlugin.Update"/>.</summary>
    internal static void Tick()
    {
        if (ZNet.instance == null)
        {
            if (s_session != null) Reset();
            return;
        }
        if (!ReferenceEquals(s_session, ZNet.instance))
        {
            Reset();
            s_session = ZNet.instance;
            RoadSupplies.World = s_yardWorld;
            if (ZDOMan.instance != null) { ZDOMan.instance.m_onZDODestroyed -= ObjectGone; ZDOMan.instance.m_onZDODestroyed += ObjectGone; }
            ManualRoadCommands.SendRemoteUndo = SendAdminUndoRequest;
        }

        // Fast zero-allocation early exit when PlayerRoadExtensions is disabled and no rollout/queue work is pending.
        if (!PlayerRoadSettings.IsEnabledFast
            && s_queue.Count == 0
            && s_mainThreadCallbacks.IsEmpty
            && !RoadSupplies.Waits
            && !ManualRoadApplication.Active)
        {
            return;
        }

        while (s_mainThreadCallbacks.TryDequeue(out Action? cb))
        {
            try { cb(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Main-thread callback failed: {ex.Message}");
            }
        }

        if (RoadLifecycleManager.HoldsTheNetwork)
        {
            if (RoadLifecycleManager.HasNetwork && WorldGenerator.instance != null)
            {
                RoadRules netRules = RoadRules.OfNetwork;
                if (s_deferredAfterIslandWarm.Count > 0 && ManualRoads.IslandsKnown(netRules))
                {
                    var ready = new List<Action>(s_deferredAfterIslandWarm.Values);
                    s_deferredAfterIslandWarm.Clear();
                    for (int i = 0; i < ready.Count; i++) ready[i]();
                }
            }
            s_queue.Tick();
            RoadSupplies.Tick(Time.realtimeSinceStartup);
            SyncPeerPoliciesOnceAuthenticated();
        }
    }

    /// <summary>Abandons any in-flight client commit callback (called on client timeout or world unload so late replies cannot overwrite state).</summary>
    internal static void AbandonPendingCommit()
    {
        s_activeCommitRequestId = 0;
        s_pendingCommitCallback = null;
    }

    private static readonly YardWorld s_yardWorld = new();
    internal static void Reset()
    {
        s_session = null;
        s_queue.Reset();
        s_replanSessionGen++;
        try { s_replanSessionCts.Cancel(); } catch { }
        try { s_replanSessionCts.Dispose(); } catch { }
        s_replanSessionCts = new CancellationTokenSource();
        s_replanActive = false;
        s_validatingYards.Clear();
        s_lastValidatedYard.Clear();
        while (s_mainThreadCallbacks.TryDequeue(out _)) { }
        s_snapshotRateLimiter.Clear();
        s_commitRateLimiter.Clear();
        s_undoRateLimiter.Clear();
        s_validateRateLimiter.Clear();
        s_policySyncedForChar.Clear();
        RoadSupplies.Reset();
        s_pendingSnapshotCallback = null;
        s_pendingCommitCallback = null;
        s_pendingPlayerUndoCallback = null;
        RoadSuppliesComponent.ClearPreviewCache();
        s_activeSnapshotRequestId = 0;
        s_activeCommitRequestId = 0;
        s_deferredAfterIslandWarm.Clear();
        s_wardReach.Clear();
        ManualRoadCommands.SendRemoteUndo = null;
    }

    // ---- Client-side entry points (transparently local when hosting) ----

    public static void RequestSnapshot(Vector2 center, float radius, Action<PlayerRoadSnapshot> onReceived)
    {
        int reqId = ++s_nextSnapshotRequestId;
        if (RoadLifecycleManager.HoldsTheNetwork)
        {
            string playerId = LocalPlayerId();
            long creatorUid = LocalPlayerCreatorUid();
            if (WorldGenerator.instance != null && !ManualRoads.IslandsKnown(RoadRules.OfNetwork))
            {
                ManualRoads.FindIslandsAhead(RoadRules.OfNetwork);
                s_deferredAfterIslandWarm[0L] = () =>
                {
                    PlayerRoadSnapshot deferred = BuildServerSnapshot(center, radius, playerId, creatorUid, isLocalHost: true, isAdmin: true, requestId: reqId);
                    onReceived(deferred);
                };
                return;
            }
            PlayerRoadSnapshot snap = BuildServerSnapshot(center, radius, playerId, creatorUid, isLocalHost: true, isAdmin: true, requestId: reqId);
            onReceived(snap);
            return;
        }

        ZRpc? serverRpc = Server;
        if (serverRpc == null) return;
        s_activeSnapshotRequestId = reqId;
        s_pendingSnapshotCallback = onReceived;
        var pkg = new ZPackage();
        pkg.Write(reqId);
        pkg.Write(center.x);
        pkg.Write(center.y);
        pkg.Write(radius);
        serverRpc.Invoke(SnapshotRequestRpc, pkg);
    }

    public static void SubmitCommit(PlayerRoadCommitRequest request, Action<PlayerRoadCommitResponse> onResponse)
    {
        int reqId = ++s_nextCommitRequestId;
        var tagged = new PlayerRoadCommitRequest
        {
            PlayerId = request.PlayerId,
            PeerId = request.PeerId,
            RequestId = reqId,
            NetworkVersion = request.NetworkVersion,
            Mode = request.Mode,
            AnchorPoint = request.AnchorPoint,
            GuideMarks = request.GuideMarks,
            CoarsePath = request.CoarsePath,
            StairSteps = request.StairSteps,
            UseConstructionYard = request.UseConstructionYard,
            ConfirmOwnZones = request.ConfirmOwnZones,
            YardPosition = request.YardPosition,
            YardZdoId = request.YardZdoId,
        };

        if (RoadLifecycleManager.HoldsTheNetwork)
        {
            HandleServerCommit(tagged, LocalPlayerCreatorUid(), peer: null, isLocalHost: true, isAdmin: true, onResponse, waits => Waits(Player.m_localPlayer, waits));
            return;
        }

        ZRpc? serverRpc = Server;
        if (serverRpc == null)
        {
            onResponse(PlayerRoadCommitResponse.Refused(RoadExtensionMessages.NetworkNotReady(), reqId));
            return;
        }
        s_activeCommitRequestId = reqId;
        s_pendingCommitCallback = onResponse;
        var pkg = new ZPackage();
        pkg.Write(tagged.Serialize());
        serverRpc.Invoke(CommitRequestRpc, pkg);
    }

    /// <summary>Asks the server to build the road of a yard whose chest holds its materials (the server reads the chest).</summary>
    internal static void SendYardBuild(ZDOID yardId)
    {
        ZRpc? serverRpc = Server;
        if (serverRpc == null) return;
        var pkg = new ZPackage();
        pkg.Write(yardId);
        serverRpc.Invoke(YardBuildRpc, pkg);
    }

    /// <summary>Asks the server (non-blocking) to re-confirm a yard's planned route and replan or clear its ropes if blocked.</summary>
    internal static void SendYardValidate(ZDOID yardId)
    {
        if (RoadLifecycleManager.HoldsTheNetwork)
        {
            if (ZDOMan.instance?.GetZDO(yardId) is { } zdo)
                HandleYardValidateOnServer(zdo, Player.m_localPlayer, triggerPeer: null);
            return;
        }
        ZRpc? serverRpc = Server;
        if (serverRpc == null) return;
        var pkg = new ZPackage();
        pkg.Write(yardId);
        serverRpc.Invoke(YardValidateRpc, pkg);
    }

    /// <summary>Requests the server to self-undo the local player's single most recently built road within the configured grace window.</summary>
    public static void RequestPlayerUndoLast(Action<bool, string> onResult) =>
        RequestPlayerUndoLast((ok, msg, _) => onResult(ok, msg));

    internal static void RequestPlayerUndoLast(Action<bool, string, bool> onResult)
    {
        if (RoadLifecycleManager.HoldsTheNetwork)
        {
            HandlePlayerUndoLastOnServer(LocalPlayerId(), peer: null, onResult);
            return;
        }

        ZRpc? serverRpc = Server;
        if (serverRpc == null)
        {
            onResult(false, "Cannot undo: not connected to server.", false);
            return;
        }
        s_pendingPlayerUndoCallback = onResult;
        serverRpc.Invoke(PlayerUndoLastRpc, new ZPackage());
    }

    // ---- Server RPC handlers (direct ZRpc -> transport-authenticated ZNetPeer) ----

    private static bool TryAuthenticatePeer(ZRpc rpc, out ZNetPeer peer, out PlayerRoadPeerIdentity identity)
    {
        peer = null!;
        identity = default;
        if (ZNet.instance == null || !ZNet.instance.IsServer()) return false;
        ZNetPeer? found = ZNet.instance.GetPeer(rpc);
        if (found == null || !found.IsReady()) return false;

        bool validated = PeerFormat.Of(rpc).PlayerRoads;
        string host = found.m_socket?.GetHostName() ?? string.Empty;
        bool isAdmin = !string.IsNullOrEmpty(host) && ZNet.instance.ListContainsId(ZNet.instance.m_adminList, host);

        bool hasCharZdo = false;
        long charUserId = 0L;
        long charOwner = 0L;
        long charPlayerId = 0L;
        if (!found.m_characterID.IsNone() && ZDOMan.instance != null)
        {
            ZDO? charZdo = ZDOMan.instance.GetZDO(found.m_characterID);
            if (charZdo != null)
            {
                hasCharZdo = true;
                charUserId = found.m_characterID.UserID;
                charOwner = charZdo.GetOwner();
                charPlayerId = charZdo.GetLong(ZDOVars.s_playerID, 0L);
            }
        }

        if (!PlayerRoadPeerIdentity.TryAuthenticate(
                validated, found.m_uid, host, hasCharZdo, charUserId, charOwner, charPlayerId, isAdmin, out identity))
            return false;

        peer = found;
        return true;
    }

    /// <summary>Returns <paramref name="peer"/>'s character ZDO only when it exists and belongs to <paramref name="peer"/> (<see cref="PlayerRoadPeerIdentity.IsOwnCharacterZdo"/>).</summary>
    private static ZDO? OwnedCharacterZdo(ZNetPeer peer)
    {
        if (peer == null || peer.m_characterID.IsNone() || ZDOMan.instance == null) return null;
        ZDO? charZdo = ZDOMan.instance.GetZDO(peer.m_characterID);
        return charZdo != null && PlayerRoadPeerIdentity.IsOwnCharacterZdo(peer.m_uid, peer.m_characterID.UserID, charZdo.GetOwner())
            ? charZdo
            : null;
    }

    private static Vector2 PeerPosition2D(ZNetPeer peer)
    {
        Vector3 p = PeerPosition3D(peer);
        return new Vector2(p.x, p.z);
    }

    private static Vector3 PeerPosition3D(ZNetPeer peer) =>
        OwnedCharacterZdo(peer)?.GetPosition() ?? peer.GetRefPos();

    private static void OnServerSnapshotRequest(ZRpc rpc, ZPackage package)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || !PlayerRoadSettings.IsEnabledFast) return;
        if (!TryAuthenticatePeer(rpc, out ZNetPeer peer, out PlayerRoadPeerIdentity identity)) return;
        if (!s_snapshotRateLimiter.TryAllow(peer.m_uid, Time.realtimeSinceStartup)) return;

        try
        {
            int requestId = package.ReadInt();
            float cx = package.ReadSingle();
            float cz = package.ReadSingle();
            float reqRadius = package.ReadSingle();
            if (!ManualRoadDraft.IsFinite(cx) || !ManualRoadDraft.IsFinite(cz)) return;

            PlayerRoadSettings settings = PlayerRoadSettings.Current;
            PlayerRoadSettings effectiveSettings = LimitsOf(settings, isLocalHost: false, out _);

            // Clamp snapshot center to the requesting peer's server-verified character position so remote clients
            // cannot sweep arbitrary coordinates across the 10 km world for POIs or wards.
            Vector2 playerPos = PeerPosition2D(peer);
            Vector2 clampedCenter = PlayerRoadSnapshot.ClampCenterToPlayer(new Vector2(cx, cz), playerPos, effectiveSettings);

            void Reply()
            {
                if (ZNet.instance?.GetPeer(rpc) == null) return;
                PlayerRoadSnapshot snap = BuildServerSnapshot(
                    clampedCenter, reqRadius, identity.PlayerId, identity.CreatorUid,
                    isLocalHost: false, isAdmin: identity.IsAdmin, requestId: requestId);
                var resp = new ZPackage();
                resp.Write(snap.Serialize());
                rpc.Invoke(SnapshotResponseRpc, resp);
            }
            if (ManualRoads.IslandsKnown(RoadRules.OfNetwork)) Reply();
            else s_deferredAfterIslandWarm[peer.m_uid] = Reply;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Snapshot request from {peer.m_uid} failed: {ex.Message}");
        }
    }

    private static void OnServerCommitRequest(ZRpc rpc, ZPackage package)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork) return;
        if (!TryAuthenticatePeer(rpc, out ZNetPeer peer, out PlayerRoadPeerIdentity identity)) return;

        void SendReply(PlayerRoadCommitResponse response)
        {
            if (ZNet.instance?.GetPeer(rpc) == null) return;
            var respPkg = new ZPackage();
            respPkg.Write(response.Serialize());
            rpc.Invoke(CommitResponseRpc, respPkg);
        }

        if (!PlayerRoadSettings.IsEnabledFast)
        {
            SendReply(RefusalResponse(RoadExtensionMessages.Disabled(), 0));
            return;
        }

        if (!s_commitRateLimiter.TryAllow(peer.m_uid, Time.realtimeSinceStartup))
        {
            SendReply(RefusalResponse(RoadExtensionMessages.TooManyRequests(), 0));
            return;
        }

        PlayerRoadCommitRequest req;
        try
        {
            byte[] bytes = package.ReadByteArray();
            req = PlayerRoadCommitRequest.Deserialize(bytes, identity.PlayerId, peer.m_uid);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Malformed commit request from {peer.m_uid}: {ex.Message}");
            return;
        }

        try
        {
            HandleServerCommit(req, identity.CreatorUid, peer, isLocalHost: false, isAdmin: identity.IsAdmin, SendReply, waits => SendYardNotice(peer, waits, waits: true));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Commit request from {peer.m_uid} failed: {ex.Message}");
        }
    }

    private static void HandleServerCommit(
        PlayerRoadCommitRequest request,
        long creatorUid,
        ZNetPeer? peer,
        bool isLocalHost,
        bool isAdmin,
        Action<PlayerRoadCommitResponse> reply,
        Action<string> meanwhile,
        Action<PlayerRoadCostBreakdown, Action<string?>>? yardPays = null,
        bool yardIsFree = false,
        RoadSupplies.SuppliesUndoSource? yardUndo = null)
    {
        bool isFundedYard = yardPays != null;
        int reqId = request.RequestId;
        bool answered = false;
        Action<PlayerRoadCommitResponse> send = reply;
        reply = response =>
        {
            if (answered) return;
            answered = true;
            send(response);
        };
        // A step that throws refuses the road: whoever asked waits for an answer, and a yard is held until it has one.
        void Answered(Action step)
        {
            try { step(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Player road commit failed: {ex}");
                reply(RefusalResponse(RoadExtensionMessages.BuildingFailed(), reqId));
            }
        }
        Answered(Ask);

        void Ask()
        {
            PlayerRoadSettings settings = PlayerRoadSettings.Current;
            if (!settings.Enabled)
            {
                reply(RefusalResponse(RoadExtensionMessages.Disabled(), reqId));
                return;
            }
            if (WorldGenerator.instance == null || !RoadLifecycleManager.HasNetwork || RoadNetworkGenerator.IsGenerating || ManualRoads.Busy)
            {
                reply(RefusalResponse(RoadNetworkGenerator.IsGenerating || ManualRoads.Busy
                    ? RoadExtensionMessages.ServerBusy()
                    : RoadExtensionMessages.NetworkNotReady(), reqId));
                return;
            }

            PlayerRoadSettings verifySettings = LimitsOf(settings, isLocalHost, out bool freeBuild);
            // One who builds free may place a yard all the same: it says what the road costs others.
            if (freeBuild && request.UseConstructionYard) verifySettings = verifySettings with { CostMultiplier = settings.CostMultiplier };

            // O(1) pre-validation BEFORE any bounding-box zone scan or queue admission (blocks forged +/-600k paths).
            if (!PlayerRoadVerifier.PreValidateRequestBounds(request, verifySettings, out RoadExtensionRefusal? preRefusal))
            {
                reply(RefusalResponse(preRefusal ?? RoadExtensionMessages.InvalidPath(), reqId));
                return;
            }

            // A client asks about land near its player only, as its snapshots do: a refusal elsewhere would tell what is there.
            if (peer != null)
            {
                Vector2 peerPos = PeerPosition2D(peer);
                if (Vector2.Distance(request.AnchorPoint, peerPos) > PlayerRoadSnapshot.MaxAllowedRadius(verifySettings))
                {
                    reply(RefusalResponse(RoadExtensionMessages.InvalidPath(), reqId));
                    return;
                }
                if (request.UseConstructionYard && request.GuideMarks.Count > 0
                    && Vector2.Distance(request.GuideMarks[request.GuideMarks.Count - 1], peerPos) > MaxYardInteractDistance)
                {
                    reply(RefusalResponse(RoadExtensionMessages.YardNotPlaced("Move closer to the last survey stake."), reqId));
                    return;
                }
            }

            // The islands are found once a world, off the main thread: never here.
            if (!ManualRoads.IslandsKnown(RoadRules.OfNetwork))
            {
                ManualRoads.FindIslandsAhead(RoadRules.OfNetwork);
                reply(RefusalResponse(RoadExtensionMessages.ServerBusy(), reqId));
                return;
            }

            if (StagedIslands.ManualRoadRefusalOn(request.AnchorPoint) != null || StagedIslands.ManualRoadNonPausableRefusal != null)
            {
                reply(RefusalResponse(RoadExtensionMessages.IslandStaging(request.AnchorPoint), reqId));
                return;
            }

            // Prime location footprint index on main thread if needed (fast no-op when already primed).
            RoadLocationProtection.Prime();

            RoadRules networkRules = RoadRules.OfNetwork;
            Island? island = PlayerRoadPolicy.FindIslandNear(networkRules, request.AnchorPoint);
            bool hasNetwork = PlayerRoadPolicy.HasReachableNetworkNear(networkRules, island, request.AnchorPoint, verifySettings);
            string islandKey = PlayerRoadLedger.IslandKeyOf(island);

            ComputeRequestBounds(request, verifySettings, out Vector2 minBound, out Vector2 maxBound);
            CollectPlayerZonesAndWardsInBounds(
                creatorUid,
                minBound,
                maxBound,
                out HashSet<Vector2s> foreignZones,
                out HashSet<Vector2s> protectedTerrainZones,
                out HashSet<Vector2s> ownZones,
                out List<Vector2> ownStructurePositions,
                out List<AnonymousWardCircle> foreignWards);

            var input = new PlayerRoadVerificationInput
            {
                World = WorldGenerator.instance,
                Rules = networkRules,
                Settings = verifySettings,
                Island = island,
                IslandKey = islandKey,
                IslandHasNetwork = hasNetwork,
                IslandIsStaging = StagedIslands.ManualRoadRefusalOn(request.AnchorPoint) != null,
                ForeignAvoidedZones = foreignZones,
                ProtectedTerrainZones = protectedTerrainZones,
                OwnChangedZones = ownZones,
                OwnStructurePositions = ownStructurePositions,
                ForeignWards = foreignWards,
                ExpectedNetworkVersion = RoadSpatialGrid.RoadNetworkVersion,
                NowUnixUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            };

            void Verified(PlayerRoadVerificationResult verified)
            {
                if (!verified.Accepted || verified.Plan == null || verified.Cost == null)
                {
                    reply(RefusalResponse(verified.Refusal ?? RoadExtensionMessages.PathVerificationFailed(request.AnchorPoint, null), reqId));
                    return;
                }

                // Re-check live network version and staged reach BEFORE either yard spawn or commit.
                if (RoadSpatialGrid.RoadNetworkVersion != verified.Plan.Version)
                {
                    reply(RefusalResponse(RoadExtensionMessages.NetworkChanged(), reqId));
                    return;
                }

                HashSet<Vector2s> planZones = ManualRoads.ZonesReached(verified.Plan.Append!, verified.Plan.Crossings, networkRules);
                if (StagedIslands.ManualRoadRefusalReaching(planZones) != null)
                {
                    reply(RefusalResponse(RoadExtensionMessages.IslandStaging(verified.Plan.End), reqId));
                    return;
                }

                // Re-check live protection footprint: both reached zones AND overlapping neighboring wards (loaded & unloaded).
                if (RecheckLiveProtection(verified.Plan, planZones, creatorUid, out Vector2? protectionHit, out RoadExtensionRefusalCode protectionCode))
                {
                    reply(RefusalResponse(RoadExtensionMessages.Blocked(protectionCode, request.AnchorPoint, protectionHit), reqId));
                    return;
                }

                // Slim last-stake Road Yard mode: spawn crane + parked cart at the verified last stake (unlocked until the first material is deposited).
                if (request.UseConstructionYard && request.YardPosition is Vector2 yardPos && !verified.Cost.IsFree)
                {
                    Vector2 finalYardPos = request.GuideMarks != null && request.GuideMarks.Count > 0
                        ? request.GuideMarks[request.GuideMarks.Count - 1]
                        : yardPos;
                    if (RecheckLiveProtection(verified.Plan, planZones, creatorUid, out _, out RoadExtensionRefusalCode yardBlockCode, extraPoint: finalYardPos))
                    {
                        string yardWhy = yardBlockCode == RoadExtensionRefusalCode.ProtectedZone
                            ? RoadExtensionMessages.YardOnProtectedLand
                            : RoadExtensionMessages.YardOnOthersLand;
                        reply(RefusalResponse(RoadExtensionMessages.YardNotPlaced(yardWhy), reqId));
                        return;
                    }
                    if (RoadSuppliesSite.TryFinalizePlacedYard(request, finalYardPos, verified, creatorUid, out string yardMsg, CheckYardSpotBlocked))
                    {
                        reply(new PlayerRoadCommitResponse
                        {
                            RequestId = reqId,
                            Accepted = true,
                            ConstructionYardPlaced = true,
                            Message = yardMsg,
                            CostSummary = verified.Cost.FormatSummary(),
                            LengthMeters = verified.LengthMeters,
                            BridgeCount = verified.BridgeCount,
                            StairCount = verified.StairCount,
                        });
                        return;
                    }
                    reply(RefusalResponse(RoadExtensionMessages.YardNotPlaced(yardMsg), reqId));
                    return;
                }

                RoadExtensionRefusal? fundingRefusal = PlayerRoadPolicy.CheckPaidFor(verified.Cost, freeBuild, isFundedYard);
                if (fundingRefusal != null)
                {
                    reply(RefusalResponse(fundingRefusal, reqId));
                    return;
                }

                void ExecuteAdmittedCommit()
                {
                    // Revalidate live network version and protection after any staged-island pause wait.
                    if (RoadSpatialGrid.RoadNetworkVersion != verified.Plan.Version)
                    {
                        reply(RefusalResponse(RoadExtensionMessages.NetworkChanged(), reqId));
                        return;
                    }
                    if (RecheckLiveProtection(verified.Plan, planZones, creatorUid, out Vector2? lateHit, out RoadExtensionRefusalCode lateCode))
                    {
                        reply(RefusalResponse(RoadExtensionMessages.Blocked(lateCode, request.AnchorPoint, lateHit), reqId));
                        return;
                    }

                    long commitBegan = DevBuild.Began;
                    long commitNow = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    string paidMaterials = isFundedYard && !yardIsFree ? RoadSupplies.EncodePaidForRoad(verified.Cost) : string.Empty;
                    PlayerRoadUndoSnapshot? undoSnapshot = null;
                    if (isFundedYard && !yardIsFree && yardUndo != null)
                    {
                        byte[] dotsBytes = verified.Dots != null && verified.Dots.Count > 0 ? RouteDots.Write(verified.Dots) : Array.Empty<byte>();
                        if (dotsBytes.Length > PlayerRoadLedger.MaxUndoDotsBytes)
                            dotsBytes = Array.Empty<byte>();
                        byte[] reqBytes = yardUndo.ReqBytes.Length > 0 ? yardUndo.ReqBytes : request.Serialize();
                        undoSnapshot = new PlayerRoadUndoSnapshot(
                            new List<Vector2>(request.GuideMarks),
                            HasYard: true,
                            YardX: yardUndo.Position.x,
                            YardZ: yardUndo.Position.z,
                            YardYaw: yardUndo.Yaw,
                            YardCreatorUid: creatorUid,
                            YardCartMaterials: PlayerRoadCost.EncodeMaterials(verified.Cost),
                            YardReqBytes: reqBytes,
                            YardDotsBytes: dotsBytes);
                    }
                    else if (request.GuideMarks.Count > 0)
                    {
                        undoSnapshot = new PlayerRoadUndoSnapshot(
                            new List<Vector2>(request.GuideMarks),
                            HasYard: false,
                            YardX: 0f,
                            YardZ: 0f,
                            YardYaw: 0f,
                            YardCreatorUid: creatorUid,
                            YardCartMaterials: string.Empty,
                            YardReqBytes: Array.Empty<byte>(),
                            YardDotsBytes: Array.Empty<byte>());
                    }
                    if (!PlayerRoadVerifier.CommitVerifiedPlan(
                            verified, request.PlayerId, islandKey, commitNow, networkRules,
                            out PlayerExtensionRecord? rec, out RoadExtensionRefusal? commitRefusal, out HashSet<Vector2s> affectedZones,
                            paidMaterials, undoSnapshot))
                    {
                        reply(RefusalResponse(commitRefusal ?? RoadExtensionMessages.NetworkChanged(), reqId));
                        return;
                    }

                    // Told as soon as it is built, before anything else can fail: whoever pays for it does so on the answer.
                    reply(new PlayerRoadCommitResponse
                    {
                        RequestId = reqId,
                        Accepted = true,
                        ConstructionYardPlaced = false,
                        Message = $"The road is built ({verified.LengthMeters:F0} m).",
                        ExtensionId = rec?.ExtensionId ?? string.Empty,
                        CostSummary = verified.Cost.FormatSummary(),
                        LengthMeters = verified.LengthMeters,
                        BridgeCount = verified.BridgeCount,
                        StairCount = verified.StairCount,
                    });

                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                        $"[PlayerRoadSync] Committed player road {rec?.ExtensionId} by {request.PlayerId}: " +
                        $"{verified.LengthMeters:F0} m, {verified.BridgeCount} bridge(s), {verified.StairCount} stair(s) " +
                        $"(cost: {verified.Cost.FormatSummary()})");
                    if (DevBuild.Built)
                    {
                        long commitMs = (long)((System.Diagnostics.Stopwatch.GetTimestamp() - commitBegan) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                        DevBuild.Say(
                            $"[PlayerRoadSync] Commit timing for {rec?.ExtensionId}: verified in {verified.ElapsedMs} ms, committed in {commitMs} ms");
                    }
                }

                PlayerRoadAdmission.Build(verified.Plan.End, ExecuteAdmittedCommit, refused => reply(RefusalResponse(refused, reqId)), meanwhile, yardPays == null ? null : goes => yardPays(verified.Cost, notPaid =>
                {
                    goes(notPaid == null);
                    if (notPaid != null) reply(RefusalResponse(RoadExtensionMessages.AuthorizerRefused(notPaid), reqId));
                }));
            }

            if (!s_queue.TryEnqueue(request, input, verified => Answered(() => Verified(verified))))
                reply(RefusalResponse(RoadExtensionMessages.ServerBusy(), reqId));
        }
    }

    // ---- Server-authoritative Construction Yard handlers ----

    /// <summary>A yard request taken from a peer known and not asking too often (told so where it is).</summary>
    private static bool TryTakeYardRequest(ZRpc rpc, out ZNetPeer peer, out PlayerRoadPeerIdentity identity)
    {
        if (!TryAuthenticatePeer(rpc, out peer, out identity)) return false;
        if (s_commitRateLimiter.TryAllow(peer.m_uid, Time.realtimeSinceStartup)) return ZDOMan.instance != null;
        SendYardNotice(peer, RoadExtensionMessages.TooManyRequests().Message);
        return false;
    }

    private static bool IsPointBlockedByForeignWard(Vector2 point, long requesterCreatorUid, float buffer = 0f)
    {
        Vector2s zone = ZoneSystem.GetZone(new Vector3(point.x, 0f, point.y));
        List<AnonymousWardCircle> wards = ForeignWardsAround(new HashSet<Vector2s> { zone }, requesterCreatorUid, buffer);
        return wards.Count > 0 && PlayerRoadSnapshot.HitsWard(point, point, wards, out _);
    }

    private static string? CheckYardSpotBlocked(Vector2 point, long requesterCreatorUid)
    {
        Vector2s zone = ZoneSystem.GetZone(new Vector3(point.x, 0f, point.y));
        var zones = new HashSet<Vector2s> { zone };
        if (FindBlockedZoneIn(zones, requesterCreatorUid, out _, out RoadExtensionRefusalCode zoneCode))
            return zoneCode == RoadExtensionRefusalCode.ProtectedZone
                ? RoadExtensionMessages.YardOnProtectedLand
                : RoadExtensionMessages.YardOnOthersLand;
        if (IsPointBlockedByForeignWard(point, requesterCreatorUid, PlayerRoadPolicy.ForeignWardBuffer))
            return RoadExtensionMessages.YardOnOthersLand;
        return null;
    }

    private static void OnServerYardBuild(ZRpc rpc, ZPackage package)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || !PlayerRoadSettings.IsEnabledFast) return;
        if (!TryTakeYardRequest(rpc, out ZNetPeer peer, out PlayerRoadPeerIdentity identity)) return;

        try
        {
            ZDOID yardId = package.ReadZDOID();
            ZDO? zdo = ZDOMan.instance.GetZDO(yardId);
            if (zdo == null || !RoadSupplies.IsYard(zdo))
            {
                SendYardNotice(peer, "Road Supplies are unavailable.");
                return;
            }
            Vector3 yardPos = zdo.GetPosition();
            Vector2 yardPos2D = new(yardPos.x, yardPos.z);
            if (Vector2.Distance(PeerPosition2D(peer), yardPos2D) > MaxYardInteractDistance)
            {
                SendYardNotice(peer, "Move closer to Road Supplies.");
                return;
            }
            if (IsPointBlockedByForeignWard(yardPos2D, identity.CreatorUid))
            {
                SendYardNotice(peer, RoadExtensionMessages.YardBlockedByWard);
                return;
            }
            HandleYardBuildOnServer(zdo, localPlayer: null, triggerPeer: peer);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Yard build from {peer.m_uid} failed: {ex.Message}");
        }
    }

    internal static bool IsTransientRefusal(RoadExtensionRefusalCode code) =>
        code == RoadExtensionRefusalCode.NetworkChanged
        || code == RoadExtensionRefusalCode.ServerBusy
        || code == RoadExtensionRefusalCode.IslandStaging
        || code == RoadExtensionRefusalCode.NetworkNotReady
        || code == RoadExtensionRefusalCode.Disabled;

    /// <summary>Builds the road of a Construction Yard from what its chest holds (<see cref="RoadSupplies.Build"/>), or for nothing where whoever asks builds free, and tells them and
    /// whoever placed it. A road built for nothing gives nothing back as it is torn up.</summary>
    internal static void HandleYardBuildOnServer(ZDO zdo, Player? localPlayer, ZNetPeer? triggerPeer = null, Action? onRefused = null)
    {
        void Notify(string msg)
        {
            if (triggerPeer != null) SendYardNotice(triggerPeer, msg);
            else localPlayer?.Message(MessageHud.MessageType.Center, msg);
        }
        ZNetPeer? Placer(PlayerRoadYardRecord? yard) => yard != null && FindPeerByPlayerUid(yard.CreatorUid) is { } peer && !ReferenceEquals(peer, triggerPeer) ? peer : null;
        bool free = PlayerRoadFunding.IsFreeBuild(localPlayer);
        PlayerRoadYardRecord? ledgerYard = PlayerRoadLedger.YardOf(zdo.GetString(RoadSupplies.TokenHash, string.Empty), zdo.GetPosition());
        var yardUndo = new RoadSupplies.SuppliesUndoSource(
            zdo.GetPosition(),
            zdo.GetRotation().eulerAngles.y,
            ledgerYard?.RouteBytes ?? Array.Empty<byte>());
        RoadSupplies.Build(zdo, () => Time.realtimeSinceStartup,
            (request, creatorUid, pays, reply) => HandleServerCommit(request, creatorUid, peer: null, isLocalHost: false, isAdmin: false, reply, Notify, pays, free, yardUndo),
            Notify,
            (why, yard, refusalCode) =>
            {
                onRefused?.Invoke();
                Notify(why);
                if (Placer(yard) is { } peer) SendYardNotice(peer, why);
                // If building failed because the saved route is no longer valid (not transient or insufficient materials), attempt automatic background replan.
                if (yard != null
                    && refusalCode != RoadExtensionRefusalCode.None
                    && refusalCode != RoadExtensionRefusalCode.InsufficientMaterials
                    && !IsTransientRefusal(refusalCode)
                    && ZDOMan.instance?.GetZDO(zdo.m_uid) is { } liveZdo && liveZdo.IsValid())
                {
                    HandleYardValidateOnServer(liveZdo, localPlayer, triggerPeer, force: true);
                }
            },
            (response, yard) =>
            {
                bool localHostIsCreator = Player.m_localPlayer != null && string.Equals(yard.CreatorId, LocalPlayerId(), StringComparison.Ordinal);
                if (localHostIsCreator)
                {
                    PlayerRoadClientPlanner.NotifyRoadBuilt();
                    PlayerRoadClientPlanner.SetSyncedOwnYard(null);
                    RoadSuppliesSite.InvalidateActivePlayerYardCache();
                    if (triggerPeer != null)
                        Player.m_localPlayer!.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(response.Message));
                }
                if (triggerPeer != null) SendYardNotice(triggerPeer, response.Message, markRoadBuilt: ReferenceEquals(triggerPeer, FindPeerByPlayerUid(yard.CreatorUid)));
                else Notify(response.Message);
                if (Placer(yard) is { } peer) SendYardNotice(peer, response.Message, markRoadBuilt: true);
            }, free, triggerPeer?.m_uid ?? 0L);
    }

    private static void OnServerYardValidate(ZRpc rpc, ZPackage package)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || !PlayerRoadSettings.IsEnabledFast) return;
        if (!TryAuthenticatePeer(rpc, out ZNetPeer peer, out PlayerRoadPeerIdentity identity)) return;
        if (ZDOMan.instance == null) return;
        if (!s_validateRateLimiter.TryAllow(peer.m_uid, Time.realtimeSinceStartup)) return;
        try
        {
            ZDOID yardId = package.ReadZDOID();
            ZDO? zdo = ZDOMan.instance.GetZDO(yardId);
            if (zdo == null || !RoadSupplies.IsYard(zdo)) return;
            Vector3 yardPos = zdo.GetPosition();
            Vector2 yardPos2D = new(yardPos.x, yardPos.z);
            if (Vector2.Distance(PeerPosition2D(peer), yardPos2D) > MaxYardInteractDistance) return;
            if (IsPointBlockedByForeignWard(yardPos2D, identity.CreatorUid))
            {
                if (s_validatingYards.Contains(yardId)) return;
                s_validatingYards.Add(yardId);
                RoadSupplies.TryHandleWardBlockedValidate(
                    zdo,
                    identity.CreatorUid,
                    Time.realtimeSinceStartup,
                    (pt, uid) => IsPointBlockedByForeignWard(pt, uid),
                    msg => SendYardNotice(peer, msg),
                    peer.m_uid,
                    onDone: () => s_validatingYards.Remove(yardId));
                return;
            }
            HandleYardValidateOnServer(zdo, localPlayer: null, triggerPeer: peer);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Yard validate from {peer.m_uid} failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Fast non-A* server verification of a standing Road Yard's saved route (using the yard owner's <see cref="PlayerRoadYardRecord.CreatorUid"/>
    /// so friends interacting with the yard never invalidate the owner's builds). Only if the saved route fails verification does it run a bounded
    /// background replan from the saved guide marks—updating ropes/bill on success, or stripping ropes and stamping <see cref="RoadSupplies.InvalidReasonHash"/> on failure.
    /// </summary>
    internal static void HandleYardValidateOnServer(ZDO zdo, Player? localPlayer, ZNetPeer? triggerPeer, bool force = false)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || WorldGenerator.instance == null || !RoadLifecycleManager.HasNetwork) return;
        if (RoadNetworkGenerator.IsGenerating || ManualRoads.Busy) return;
        ZDOID yardId = zdo.m_uid;
        if (RoadSupplies.IsSettling(yardId) || s_validatingYards.Contains(yardId)) return;
        if (!string.IsNullOrEmpty(RoadSupplies.InvalidReason(zdo))) return;

        int netVer = RoadSpatialGrid.RoadNetworkVersion;
        float now = Time.unscaledTime;
        if (!force && s_lastValidatedYard.TryGetValue(yardId, out var prev) && prev.netVer == netVer && now - prev.checkedAt < ValidateCooldownSeconds)
            return;

        if (PlayerRoadLedger.YardOf(zdo.GetString(RoadSupplies.TokenHash, string.Empty), zdo.GetPosition()) is not { } record)
            return;

        Vector3 yardPos = zdo.GetPosition();
        if (IsPointBlockedByForeignWard(new Vector2(yardPos.x, yardPos.z), record.CreatorUid))
        {
            s_validatingYards.Add(yardId);
            RoadSupplies.TryHandleWardBlockedValidate(
                zdo,
                record.CreatorUid,
                Time.realtimeSinceStartup,
                (pt, uid) => IsPointBlockedByForeignWard(pt, uid),
                msg =>
                {
                    if (triggerPeer != null) SendYardNotice(triggerPeer, msg);
                    else localPlayer?.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(msg));
                },
                triggerPeer?.m_uid ?? 0L,
                onDone: () => s_validatingYards.Remove(yardId));
            return;
        }

        PlayerRoadCommitRequest route;
        try
        {
            byte[] ledgerRoute = record.RouteBytes ?? Array.Empty<byte>();
            if (ledgerRoute.Length == 0) return;
            route = PlayerRoadCommitRequest.Deserialize(ledgerRoute, record.CreatorId, 0L);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Could not decode yard {yardId} route for validation: {ex.Message}");
            return;
        }

        RoadRules netRules = RoadRules.OfNetwork;
        if (!ManualRoads.IslandsKnown(netRules)) { ManualRoads.FindIslandsAhead(netRules); return; }

        PlayerRoadSettings settings = PlayerRoadSettings.Current.Sanitized();
        if (!settings.Enabled) return;

        long preferredPeer = triggerPeer?.m_uid ?? 0L;
        void Notify(string msg)
        {
            if (triggerPeer != null) SendYardNotice(triggerPeer, msg);
            else localPlayer?.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(msg));
        }

        RoadLocationProtection.Prime();
        Island? island = PlayerRoadPolicy.FindIslandNear(netRules, route.AnchorPoint);
        bool hasNetwork = PlayerRoadPolicy.HasReachableNetworkNear(netRules, island, route.AnchorPoint, settings);
        string islandKey = PlayerRoadLedger.IslandKeyOf(island);

        var verifyReq = new PlayerRoadCommitRequest
        {
            PlayerId = record.CreatorId,
            NetworkVersion = netVer,
            Mode = route.Mode,
            AnchorPoint = route.AnchorPoint,
            GuideMarks = route.GuideMarks,
            CoarsePath = route.CoarsePath,
            StairSteps = route.StairSteps,
            UseConstructionYard = false,
            ConfirmOwnZones = true,
        };
        ComputeRequestBounds(verifyReq, settings, out Vector2 minBound, out Vector2 maxBound);
        CollectPlayerZonesAndWardsInBounds(
            record.CreatorUid,
            minBound,
            maxBound,
            out HashSet<Vector2s> foreignZones,
            out HashSet<Vector2s> protectedTerrainZones,
            out HashSet<Vector2s> ownZones,
            out List<Vector2> ownStructurePositions,
            out List<AnonymousWardCircle> foreignWards);

        var input = new PlayerRoadVerificationInput
        {
            World = WorldGenerator.instance,
            Rules = netRules,
            Settings = settings,
            Island = island,
            IslandKey = islandKey,
            IslandHasNetwork = hasNetwork,
            IslandIsStaging = StagedIslands.ManualRoadRefusalOn(route.AnchorPoint) != null,
            ForeignAvoidedZones = foreignZones,
            ProtectedTerrainZones = protectedTerrainZones,
            OwnChangedZones = ownZones,
            OwnStructurePositions = ownStructurePositions,
            ForeignWards = foreignWards,
            ExpectedNetworkVersion = netVer,
            NowUnixUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        };

        int sessionGen = s_replanSessionGen;
        CancellationToken sessionToken = s_replanSessionCts.Token;
        s_validatingYards.Add(yardId);
        s_lastValidatedYard[yardId] = (netVer, now);

        bool enqueued = s_queue.TryEnqueue(verifyReq, input, verified =>
        {
            if (sessionGen != s_replanSessionGen) return;
            ZDO? liveZdo = ZDOMan.instance?.GetZDO(yardId);
            if (liveZdo == null || !liveZdo.IsValid() || RoadSupplies.IsSettling(yardId))
            {
                s_validatingYards.Remove(yardId);
                return;
            }
            if (verified.Accepted && verified.Plan != null && verified.Cost != null)
            {
                // Saved route is still completely valid; refresh bill only if server cost rules changed (never stealing an open chest).
                var reqDict = verified.Cost.Items.ToDictionary(i => i.PrefabName, i => i.Count, StringComparer.Ordinal);
                string newReq = RoadSupplies.Encode(reqDict);
                if (!string.Equals(liveZdo.GetString(RoadSupplies.RequiredHash, string.Empty), newReq, StringComparison.Ordinal))
                {
                    RoadSupplies.MutateMetadata(liveZdo, Time.realtimeSinceStartup,
                        ownedZdo => RoadSupplies.SetPrice(ownedZdo, reqDict),
                        preferredPeer,
                        onDone: () => s_validatingYards.Remove(yardId));
                    return;
                }
                s_validatingYards.Remove(yardId);
                return;
            }

            // Transient failure (e.g. another road just finished or island staging): never invalidate a good yard.
            RoadExtensionRefusalCode firstCode = verified.Refusal?.Code ?? RoadExtensionRefusalCode.None;
            if (IsTransientRefusal(firstCode))
            {
                s_validatingYards.Remove(yardId);
                return;
            }

            // Saved route is no longer valid: run one bounded background A* replan through the saved guide marks.
            if (WorldGenerator.instance == null || route.GuideMarks.Count == 0 || !hasNetwork)
            {
                string why = verified.Refusal?.Message ?? "The way is blocked.";
                RoadSupplies.MutateMetadata(liveZdo, Time.realtimeSinceStartup,
                    ownedZdo =>
                    {
                        RoadSupplies.MarkInvalid(ownedZdo, why);
                        Notify(RoadExtensionMessages.YardInvalidNotice(why));
                    },
                    preferredPeer,
                    onDone: () => s_validatingYards.Remove(yardId));
                return;
            }

            if (s_replanActive)
            {
                // Another server replan is already running; retry on next interact instead of spawning overlapping worker pools.
                s_validatingYards.Remove(yardId);
                return;
            }

            float snapRadius = PlayerRoadSnapshot.MaxAllowedRadius(settings);
            PlayerRoadSnapshot snap = BuildServerSnapshot(route.AnchorPoint, snapRadius, record.CreatorId, record.CreatorUid, isLocalHost: false, isAdmin: false, requestId: 0);
            WorldGenerator world = WorldGenerator.instance;
            var marksCopy = new List<Vector2>(route.GuideMarks);
            int curNetVer = RoadSpatialGrid.RoadNetworkVersion;
            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string firstFailReason = verified.Refusal?.Message ?? "The way is blocked.";

            s_replanActive = true;
            _ = RoadParallel.BehindTheGame(() =>
            {
                PlayerRoadClientPlanner.ClientPlanOutcome? outcome = null;
                bool sessionCancelled = false;
                try
                {
                    if (sessionToken.IsCancellationRequested)
                    {
                        sessionCancelled = true;
                    }
                    else
                    {
                        using var cts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
                        cts.CancelAfter(TimeSpan.FromSeconds(YardReplanBudgetSeconds));
                        outcome = PlayerRoadClientPlanner.RunClientPlan(
                            world, netRules, snap, island, marksCopy, route.Mode, curNetVer,
                            record.CreatorId, nowUnix, cts.Token,
                            freeBuild: false, search: PlayerRoadTry.Full, learnsAlone: true, serverReplan: true);
                    }
                }
                catch (OperationCanceledException)
                {
                    sessionCancelled = sessionToken.IsCancellationRequested;
                }
                catch (ObjectDisposedException)
                {
                    sessionCancelled = true;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Background replan for yard {yardId} failed: {ex.Message}");
                }
                finally
                {
                    s_mainThreadCallbacks.Enqueue(() =>
                    {
                        if (sessionGen != s_replanSessionGen) return;
                        s_replanActive = false;
                        if (sessionCancelled)
                        {
                            s_validatingYards.Remove(yardId);
                            return;
                        }
                        ZDO? targetZdo = ZDOMan.instance?.GetZDO(yardId);
                        if (targetZdo == null || !targetZdo.IsValid() || RoadSupplies.IsSettling(yardId))
                        {
                            s_validatingYards.Remove(yardId);
                            return;
                        }
                        if (outcome == null || !outcome.Success || outcome.CoarsePath.Count < 2 || WorldGenerator.instance == null)
                        {
                            string reason = outcome?.Refusal?.Message ?? firstFailReason;
                            RoadSupplies.MutateMetadata(targetZdo, Time.realtimeSinceStartup,
                                ownedZdo =>
                                {
                                    RoadSupplies.MarkInvalid(ownedZdo, reason);
                                    Notify(RoadExtensionMessages.YardInvalidNotice(reason));
                                },
                                preferredPeer,
                                onDone: () => s_validatingYards.Remove(yardId));
                            return;
                        }

                        var replanReq = new PlayerRoadCommitRequest
                        {
                            PlayerId = record.CreatorId,
                            NetworkVersion = RoadSpatialGrid.RoadNetworkVersion,
                            Mode = route.Mode,
                            AnchorPoint = marksCopy[0],
                            GuideMarks = marksCopy,
                            CoarsePath = new List<Vector2>(outcome.CoarsePath),
                            StairSteps = new List<(Vector2 from, Vector2 to)>(outcome.StairSteps),
                            UseConstructionYard = false,
                            BuildDots = true,
                            ConfirmOwnZones = true,
                        };
                        ComputeRequestBounds(replanReq, settings, out Vector2 rMin, out Vector2 rMax);
                        CollectPlayerZonesAndWardsInBounds(
                            record.CreatorUid, rMin, rMax,
                            out HashSet<Vector2s> rForeign, out HashSet<Vector2s> rProtectedTerrain,
                            out HashSet<Vector2s> rOwn,
                            out List<Vector2> rOwnPos, out List<AnonymousWardCircle> rWards);
                        var replanInput = new PlayerRoadVerificationInput
                        {
                            World = WorldGenerator.instance,
                            Rules = netRules,
                            Settings = settings,
                            Island = island,
                            IslandKey = islandKey,
                            IslandHasNetwork = hasNetwork,
                            IslandIsStaging = StagedIslands.ManualRoadRefusalOn(replanReq.AnchorPoint) != null,
                            ForeignAvoidedZones = rForeign,
                            ProtectedTerrainZones = rProtectedTerrain,
                            OwnChangedZones = rOwn,
                            OwnStructurePositions = rOwnPos,
                            ForeignWards = rWards,
                            ExpectedNetworkVersion = RoadSpatialGrid.RoadNetworkVersion,
                            NowUnixUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                        };

                        if (!s_queue.TryEnqueue(replanReq, replanInput, replanVerified =>
                        {
                            if (sessionGen != s_replanSessionGen) return;
                            ZDO? finalZdo = ZDOMan.instance?.GetZDO(yardId);
                            if (finalZdo == null || !finalZdo.IsValid() || RoadSupplies.IsSettling(yardId))
                            {
                                s_validatingYards.Remove(yardId);
                                return;
                            }
                            if (replanVerified.Accepted && replanVerified.Plan != null && replanVerified.Cost != null)
                            {
                                RoadSupplies.MutateMetadata(finalZdo, Time.realtimeSinceStartup,
                                    ownedZdo =>
                                    {
                                        RoadSupplies.ApplyReplannedRoute(ownedZdo, replanReq, replanVerified);
                                        Notify($"The old road was blocked; rerouted around it ({replanVerified.Cost.FormatSummary()}).");
                                    },
                                    preferredPeer,
                                    onDone: () => s_validatingYards.Remove(yardId));
                            }
                            else if (IsTransientRefusal(replanVerified.Refusal?.Code ?? RoadExtensionRefusalCode.None))
                            {
                                s_validatingYards.Remove(yardId);
                            }
                            else
                            {
                                string reason = replanVerified.Refusal?.Message ?? firstFailReason;
                                RoadSupplies.MutateMetadata(finalZdo, Time.realtimeSinceStartup,
                                    ownedZdo =>
                                    {
                                        RoadSupplies.MarkInvalid(ownedZdo, reason);
                                        Notify(RoadExtensionMessages.YardInvalidNotice(reason));
                                    },
                                    preferredPeer,
                                    onDone: () => s_validatingYards.Remove(yardId));
                            }
                        }))
                        {
                            s_validatingYards.Remove(yardId);
                        }
                    });
                }
                return true;
            }, sessionToken);
        });

        if (!enqueued) s_validatingYards.Remove(yardId);
    }

    private static void ObjectGone(ZDO zdo)
    {
        if (RoadSupplies.IsYard(zdo))
        {
            s_lastValidatedYard.Remove(zdo.m_uid);
            PlayerRoadClientPlanner.YardIsGone(new Vector2(zdo.GetPosition().x, zdo.GetPosition().z));
        }
        PlayerRoadYardRecord? goneRecord = RoadSupplies.Gone(zdo);
        if (goneRecord != null && FindPeerByPlayerUid(goneRecord.CreatorUid) is { } creatorPeer)
            SendPolicyToPeer(creatorPeer);
    }

    /// <summary>The network and the game's objects, for the yards (<see cref="RoadSupplies.World"/>).</summary>
    private sealed class YardWorld : RoadSupplies.IWorld
    {
        public bool IsPeer(long peer) => ZNet.instance != null && ZNet.instance.GetPeer(peer) is { } there && there.IsReady() && PeerFormat.Of(there.m_rpc).PlayerRoads;
        public void AskFor(ZDO yard, long owner)
        {
            var pkg = new ZPackage();
            pkg.Write(yard.m_uid);
            ZNet.instance.GetPeer(owner)?.m_rpc.Invoke(YardHandOverRpc, pkg);
        }
        public void Close(ZDO yard)
        {
            if (InventoryGui.instance != null && ZNetScene.instance != null && InventoryGui.instance.m_currentContainer is { } open && open != null
                && ZNetScene.instance.FindInstance(yard) is { } view && view != null && open.transform.IsChildOf(view.transform)) InventoryGui.instance.Hide();
        }
    }

    private static void OnClientYardHandOver(ZRpc rpc, ZPackage package)
    {
        if (!IsFromServer(rpc)) return;
        if (ZDOMan.instance?.GetZDO(package.ReadZDOID()) is { } yard && ZNet.instance.GetServerPeer() is { } server) RoadSupplies.HandOver(yard, server.m_uid);
    }

    /// <summary>What this game's own player asked for is on its way.</summary>
    private static void Waits(Player? localPlayer, string waits)
    {
        PlayerRoadClientPlanner.ServerWaits();
        localPlayer?.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(waits));
    }

    private static ZNetPeer? FindPeerByPlayerUid(long playerUid)
    {
        if (playerUid == 0L || ZNet.instance == null || ZDOMan.instance == null) return null;
        foreach (ZNetPeer peer in ZNet.instance.GetPeers())
        {
            if (peer == null || !peer.IsReady()) continue;
            ZDO? charZdo = OwnedCharacterZdo(peer);
            if (charZdo != null && charZdo.GetLong(ZDOVars.s_playerID, 0L) == playerUid)
                return peer;
        }
        return null;
    }

    /// <summary>Tells a player something; <paramref name="waits"/>: what they asked for is on its way, and its answer comes when it comes.</summary>
    private static void SendYardNotice(ZNetPeer peer, string message, bool markRoadBuilt = false, bool waits = false)
    {
        if (peer?.m_rpc == null || !peer.IsReady()) return;
        var pkg = new ZPackage();
        pkg.Write(message);
        pkg.Write(markRoadBuilt);
        pkg.Write(waits);
        peer.m_rpc.Invoke(YardNoticeRpc, pkg);
    }

    // ---- Client RPC handlers (strictly authenticated against server ZRpc) ----

    private static bool IsFromServer(ZRpc rpc) =>
        !RoadLifecycleManager.HoldsTheNetwork && ZNet.instance != null && ReferenceEquals(rpc, ZNet.instance.GetServerRPC());

    private static void OnClientPolicySync(ZRpc rpc, ZPackage package)
    {
        if (!IsFromServer(rpc)) return;
        try
        {
            PlayerRoadSettings.ApplyPolicyRecord(package.ReadByteArray());
            if (package.ReadBool())
            {
                bool hasYard = package.ReadBool();
                Vector2? ownYard = hasYard ? new Vector2(package.ReadSingle(), package.ReadSingle()) : null;
                PlayerRoadClientPlanner.SetSyncedOwnYard(ownYard);
                long lastBuiltUnix = package.ReadLong();
                if (lastBuiltUnix > 0L) PlayerRoadClientPlanner.NotifyRoadBuilt(lastBuiltUnix);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Failed to read server policy: {ex.Message}");
        }
    }

    private static void OnClientSnapshotResponse(ZRpc rpc, ZPackage package)
    {
        if (!IsFromServer(rpc)) return;
        try
        {
            PlayerRoadSnapshot snap = PlayerRoadSnapshot.Deserialize(package.ReadByteArray());
            PlayerRoadSettings.SetSyncedFromServer(snap.Policy);
            PlayerRoadClientPlanner.SetSyncedOwnYard(snap.OwnYard);
            if (snap.RequestId != 0 && s_activeSnapshotRequestId != 0 && snap.RequestId != s_activeSnapshotRequestId)
                return;
            Action<PlayerRoadSnapshot>? cb = s_pendingSnapshotCallback;
            s_pendingSnapshotCallback = null;
            cb?.Invoke(snap);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Failed to read snapshot: {ex.Message}");
        }
    }

    private static void OnClientCommitResponse(ZRpc rpc, ZPackage package)
    {
        if (!IsFromServer(rpc)) return;
        try
        {
            PlayerRoadCommitResponse resp = PlayerRoadCommitResponse.Deserialize(package.ReadByteArray());
            if (resp.RequestId != 0 && s_activeCommitRequestId != 0 && resp.RequestId != s_activeCommitRequestId)
                return;
            Action<PlayerRoadCommitResponse>? cb = s_pendingCommitCallback;
            s_pendingCommitCallback = null;
            cb?.Invoke(resp);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Failed to read commit response: {ex.Message}");
        }
    }

    private static void OnClientYardNotice(ZRpc rpc, ZPackage package)
    {
        if (!IsFromServer(rpc)) return;
        try
        {
            string msg = package.ReadString();
            bool markRoadBuilt = package.ReadBool();
            if (package.ReadBool()) PlayerRoadClientPlanner.ServerWaits();
            if (markRoadBuilt)
            {
                PlayerRoadClientPlanner.NotifyRoadBuilt();
                PlayerRoadClientPlanner.SetSyncedOwnYard(null);
                RoadSuppliesSite.InvalidateActivePlayerYardCache();
            }
            if (!string.IsNullOrEmpty(msg))
                Player.m_localPlayer?.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(msg));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Ignored malformed yard notice: {ex.Message}");
        }
    }

    // ---- Server-authoritative Player Self-Undo RPC ----

    private static void OnServerPlayerUndoLast(ZRpc rpc, ZPackage package)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork) return;
        if (!TryAuthenticatePeer(rpc, out ZNetPeer peer, out PlayerRoadPeerIdentity identity)) return;

        void SendReply(bool ok, string msg, PlayerRoadAdmission.UndoRestoreOutcome outcome)
        {
            if (ZNet.instance?.GetPeer(rpc) == null) return;
            var pkg = new ZPackage();
            pkg.Write(ok);
            pkg.Write(msg ?? string.Empty);
            pkg.Write(outcome.ClearEligible);
            pkg.Write(outcome.RestoredYardAt.HasValue);
            if (outcome.RestoredYardAt is Vector2 yardAt)
            {
                pkg.Write(yardAt.x);
                pkg.Write(yardAt.y);
            }
            int markCount = !outcome.RestoredYardAt.HasValue && outcome.RestoredMarks != null ? outcome.RestoredMarks.Count : 0;
            pkg.Write(markCount);
            for (int i = 0; i < markCount; i++)
            {
                pkg.Write(outcome.RestoredMarks![i].x);
                pkg.Write(outcome.RestoredMarks[i].y);
            }
            rpc.Invoke(PlayerUndoLastResultRpc, pkg);
        }

        if (!PlayerRoadSettings.IsEnabledFast)
        {
            SendReply(false, RoadExtensionMessages.Disabled().Message, new PlayerRoadAdmission.UndoRestoreOutcome(false, false, false, ClearEligible: true));
            return;
        }
        if (!s_undoRateLimiter.TryAllow(peer.m_uid, Time.realtimeSinceStartup))
        {
            SendReply(false, "Please wait a moment before trying to undo again.", default);
            return;
        }

        HandlePlayerUndoLastOnServer(identity.PlayerId, peer, SendReply);
    }

    private static void HandlePlayerUndoLastOnServer(
        string creatorId,
        ZNetPeer? peer,
        Action<bool, string, bool> reply) =>
        HandlePlayerUndoLastOnServer(creatorId, peer, (ok, msg, outcome) =>
        {
            reply(ok, msg, outcome.ClearEligible);
            if (!ok) return;
            if (outcome.RestoredYardAt is Vector2 yardAt)
            {
                PlayerRoadClientPlanner.SetSyncedOwnYard(yardAt);
                RoadSuppliesSite.InvalidateActivePlayerYardCache();
            }
            else if (outcome.RestoredMarks != null && outcome.RestoredMarks.Count > 0)
            {
                PlayerRoadClientPlanner.RestoreStakesFromUndo(outcome.RestoredMarks);
            }
        });

    private static void HandlePlayerUndoLastOnServer(
        string creatorId,
        ZNetPeer? peer,
        Action<bool, string, PlayerRoadAdmission.UndoRestoreOutcome> reply)
    {
        // Said beside the one answer.
        void Meanwhile(string waits)
        {
            if (peer != null) SendYardNotice(peer, waits, waits: true);
            else Waits(Player.m_localPlayer, waits);
        }
        PlayerRoadAdmission.UndoRestoreOutcome Restore(PlayerExtensionRecord rec)
        {
            if (rec.UndoSnapshot is { HasYard: true } snap
                && RoadSupplies.TryRestoreYardFromUndo(rec, out ZDO? restoredZdo, peer?.m_uid ?? 0L, CheckYardSpotBlocked)
                && restoredZdo != null)
            {
                return new PlayerRoadAdmission.UndoRestoreOutcome(
                    YardRestored: true,
                    StakesRestored: snap.GuideMarks.Count > 0,
                    MaterialsDropped: false,
                    RestoredYardAt: new Vector2(snap.YardX, snap.YardZ),
                    RestoredMarks: snap.GuideMarks);
            }
            // Fallback when no yard is restored (free-built roads or blocked yard spot): refund paid materials if any, and restore stakes.
            bool dropped;
            if (peer != null) dropped = PlayerRoadFunding.GiveBack(rec, null, ZNet.instance?.GetPeer(peer.m_uid) == peer ? PeerPosition3D(peer) : null);
            else
            {
                Player? host = Player.m_localPlayer;
                dropped = host == null || host.IsDead()
                    ? PlayerRoadFunding.GiveBack(rec, null, null)
                    : PlayerRoadFunding.GiveBack(rec, host.GetInventory(), host.transform.position);
            }
            IReadOnlyList<Vector2>? marks = rec.UndoSnapshot?.GuideMarks;
            bool hasMarks = marks != null && marks.Count > 0;
            return new PlayerRoadAdmission.UndoRestoreOutcome(
                YardRestored: false,
                StakesRestored: hasMarks,
                MaterialsDropped: dropped,
                RestoredYardAt: null,
                RestoredMarks: hasMarks ? marks : null);
        }
        PlayerRoadAdmission.UndoLast(creatorId, Meanwhile, Restore, reply);
    }

    private static void OnClientPlayerUndoLastResult(ZRpc rpc, ZPackage package)
    {
        if (!IsFromServer(rpc)) return;
        try
        {
            bool ok = package.ReadBool();
            string msg = package.ReadString();
            bool clearEligible = package.ReadBool();
            Vector2? restoredYardAt = package.ReadBool()
                ? new Vector2(package.ReadSingle(), package.ReadSingle())
                : null;
            List<Vector2>? restoredMarks = null;
            int markCount = package.ReadInt();
            if (markCount > 0 && markCount <= PlayerRoadCommitRequest.MaxGuideMarksPayload)
            {
                restoredMarks = new List<Vector2>(markCount);
                for (int i = 0; i < markCount; i++)
                    restoredMarks.Add(new Vector2(package.ReadSingle(), package.ReadSingle()));
            }
            Action<bool, string, bool>? cb = s_pendingPlayerUndoCallback;
            s_pendingPlayerUndoCallback = null;
            if (cb != null)
                cb(ok, msg, clearEligible);
            else if (!string.IsNullOrEmpty(msg))
                Player.m_localPlayer?.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(msg));
            if (ok)
            {
                if (restoredYardAt is Vector2 yardAt)
                {
                    PlayerRoadClientPlanner.SetSyncedOwnYard(yardAt);
                    RoadSuppliesSite.InvalidateActivePlayerYardCache();
                }
                else if (restoredMarks != null && restoredMarks.Count > 0)
                {
                    PlayerRoadClientPlanner.RestoreStakesFromUndo(restoredMarks);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Failed to read self-undo result: {ex.Message}");
        }
    }

    // ---- Server data collection & protection helpers ----

    /// <summary>The settings one who asks is held to: the server's, or with cost waived where Free Build (<c>NoBuildCost</c>) is active.</summary>
    private static PlayerRoadSettings LimitsOf(PlayerRoadSettings settings, bool isLocalHost, out bool freeBuild)
    {
        freeBuild = PlayerRoadFunding.IsFreeBuild(isLocalHost ? Player.m_localPlayer : null);
        return freeBuild ? settings.ForFreeBuild() : settings;
    }

    internal static PlayerRoadSnapshot BuildServerSnapshot(
        Vector2 center,
        float requestedRadius,
        string playerId,
        long creatorUid,
        bool isLocalHost = true,
        bool isAdmin = false,
        int requestId = 0)
    {
        PlayerRoadSettings settings = PlayerRoadSettings.Current;
        PlayerRoadSettings effectiveSettings = LimitsOf(settings, isLocalHost, out _);
        float radius = PlayerRoadSnapshot.ClampRadius(requestedRadius, effectiveSettings);
        RoadRules rules = RoadRules.OfNetwork;

        RoadLocationProtection.Prime();
        List<RoadLocationProtection.Footprint> footprints = RoadLocationProtection.FootprintsNear(center, radius + 64f);
        RoadCrossing[] crossings = RoadNetworkGenerator.CopyRoadCrossings();
        IReadOnlyList<StairRun> stairs = StairStructures.Runs;
        var walkOns = new List<SnapshotSpan>();
        foreach (WalkOn.Corridor c in WalkOn.All)
            walkOns.Add(new SnapshotSpan(c.From.x, c.From.y, c.To.x, c.To.y, c.Width));

        Island? island = WorldGenerator.instance != null
            ? PlayerRoadPolicy.FindIslandNear(rules, center)
            : null;
        bool hasNetwork = PlayerRoadPolicy.HasReachableNetworkNear(rules, island, center, effectiveSettings);
        bool isStaging = StagedIslands.ManualRoadRefusalOn(center) != null;
        string islandKey = PlayerRoadLedger.IslandKeyOf(island);

        float margin = radius + 128f;
        CollectPlayerZonesAndWardsInBounds(
            creatorUid,
            new Vector2(center.x - margin, center.y - margin),
            new Vector2(center.x + margin, center.y + margin),
            out HashSet<Vector2s> foreignZones,
            out HashSet<Vector2s> protectedTerrainZones,
            out _,
            out _,
            out List<AnonymousWardCircle> foreignWards);

        PlayerRoadSnapshot snap = PlayerRoadSnapshot.Build(
            settings,
            RoadSpatialGrid.RoadNetworkVersion,
            islandKey,
            hasNetwork,
            isStaging,
            center,
            radius,
            footprints,
            crossings,
            stairs,
            walkOns,
            foreignZones,
            foreignWards,
            protectedTerrainZones);

        snap.RequestId = requestId;
        if (PlayerRoadLedger.YardOfPlayer(playerId, creatorUid) is { } yard) snap.OwnYard = new Vector2(yard.X, yard.Z);
        return snap;
    }

    private static void ComputeRequestBounds(PlayerRoadCommitRequest request, PlayerRoadSettings settings, out Vector2 min, out Vector2 max)
    {
        float minX = request.AnchorPoint.x, maxX = request.AnchorPoint.x;
        float minZ = request.AnchorPoint.y, maxZ = request.AnchorPoint.y;
        float maxRadius = PlayerRoadSnapshot.MaxAllowedRadius(settings);
        if (request.CoarsePath != null)
        {
            for (int i = 0; i < request.CoarsePath.Count; i++)
            {
                Vector2 p = request.CoarsePath[i];
                if (!ManualRoadDraft.IsFinite(p.x) || !ManualRoadDraft.IsFinite(p.y)) continue;
                float cx = Mathf.Clamp(p.x, request.AnchorPoint.x - maxRadius, request.AnchorPoint.x + maxRadius);
                float cz = Mathf.Clamp(p.y, request.AnchorPoint.y - maxRadius, request.AnchorPoint.y + maxRadius);
                if (cx < minX) minX = cx;
                if (cx > maxX) maxX = cx;
                if (cz < minZ) minZ = cz;
                if (cz > maxZ) maxZ = cz;
            }
        }
        float pad = Math.Max(192f, RoadConstants.MaxBridgeSpan + 128f);
        min = new Vector2(minX - pad, minZ - pad);
        max = new Vector2(maxX + pad, maxZ + pad);
    }

    /// <summary>
    /// Live pre-commit / pre-yard protection recheck covering BOTH foreign builds in <paramref name="planZones"/>
    /// (plus any <paramref name="extraPoint"/>'s zone) AND overlapping live or unloaded wards across those zones plus a 1-zone halo.
    /// </summary>
    private static bool RecheckLiveProtection(
        ManualRoads.Plan plan,
        HashSet<Vector2s> planZones,
        long requesterCreatorUid,
        out Vector2? hitPoint,
        out RoadExtensionRefusalCode refusalCode,
        Vector2? extraPoint = null)
    {
        hitPoint = null;
        refusalCode = RoadExtensionRefusalCode.None;
        HashSet<Vector2s> zonesToCheck = planZones;
        if (extraPoint is Vector2 ep)
        {
            Vector2s extraZone = ZoneSystem.GetZone(new Vector3(ep.x, 0f, ep.y));
            if (!planZones.Contains(extraZone))
            {
                zonesToCheck = new HashSet<Vector2s>(planZones) { extraZone };
            }
        }
        if (FindBlockedZoneIn(zonesToCheck, requesterCreatorUid, out Vector2s blockedZone, out RoadExtensionRefusalCode zoneCode))
        {
            Vector3 zp = ZoneSystem.GetZonePos(blockedZone);
            hitPoint = new Vector2(zp.x, zp.z);
            refusalCode = zoneCode;
            return true;
        }

        List<AnonymousWardCircle> wards = ForeignWardsAround(zonesToCheck, requesterCreatorUid);
        if (wards.Count == 0) return false;
        for (int p = 0; p < plan.Paths.Count; p++)
        {
            List<Vector2> pts = plan.Paths[p].Points;
            for (int i = 1; i < pts.Count; i++)
            {
                if (PlayerRoadSnapshot.HitsWard(pts[i - 1], pts[i], wards, out Vector2 wardHit))
                {
                    hitPoint = wardHit;
                    refusalCode = RoadExtensionRefusalCode.ForeignBuildOrWard;
                    return true;
                }
            }
        }
        foreach (RoadCrossing c in plan.Crossings)
            if (!c.Invalid && PlayerRoadSnapshot.HitsWard(c.FromBank, c.ToBank, wards, out Vector2 deckHit)) { hitPoint = deckHit; refusalCode = RoadExtensionRefusalCode.ForeignBuildOrWard; return true; }
        foreach (RoadStairSpan stair in plan.Stairs)
            if (!stair.Existing && PlayerRoadSnapshot.HitsWard(stair.FromPoint, stair.ToPoint, wards, out Vector2 stairHit)) { hitPoint = stairHit; refusalCode = RoadExtensionRefusalCode.ForeignBuildOrWard; return true; }
        if (extraPoint is Vector2 checkPt && PlayerRoadSnapshot.HitsWard(checkPt, checkPt, wards, out Vector2 extraWardHit))
        {
            hitPoint = extraWardHit;
            refusalCode = RoadExtensionRefusalCode.ForeignBuildOrWard;
            return true;
        }
        return false;
    }

    /// <summary>The wards of others, loaded or not, in <paramref name="zones"/> and those beside them.</summary>
    private static List<AnonymousWardCircle> ForeignWardsAround(HashSet<Vector2s> zones, long requesterCreatorUid, float buffer = PlayerRoadPolicy.ForeignWardBuffer)
    {
        var wards = new List<AnonymousWardCircle>();
        CollectLoadedForeignWards(requesterCreatorUid, wards, buffer);
        if (ZDOMan.instance == null) return wards;
        var halo = new HashSet<Vector2s>();
        foreach (Vector2s z in zones)
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                    halo.Add(new Vector2s((short)(z.x + dx), (short)(z.y + dz)));

        var zdos = new List<ZDO>();
        var seen = new HashSet<ZoneSystem.SectorIndex>();
        foreach (Vector2s z in halo)
        {
            zdos.Clear();
            seen.Clear();
            ZDOMan.instance.FindObjects(z, zdos, seen);
            for (int i = 0; i < zdos.Count; i++)
                TryAddUnloadedForeignWard(zdos[i], requesterCreatorUid, wards, buffer);
        }
        return wards;
    }

    private static bool FindBlockedZoneIn(HashSet<Vector2s> zones, long requesterCreatorUid, out Vector2s blockedZone, out RoadExtensionRefusalCode blockCode)
    {
        blockedZone = default;
        blockCode = RoadExtensionRefusalCode.None;
        if (ZDOMan.instance == null || zones.Count == 0) return false;
        var zdos = new List<ZDO>();
        var seen = new HashSet<ZoneSystem.SectorIndex>();
        Vector2s? protectedTerrainZone = null;
        foreach (Vector2s zone in zones)
        {
            zdos.Clear();
            seen.Clear();
            ZDOMan.instance.FindObjects(zone, zdos, seen);
            for (int i = 0; i < zdos.Count; i++)
            {
                WhoseBuild(zdos[i], zone, requesterCreatorUid, out _, out bool isForeignBuild, out bool isProtectedTerrain);
                if (isForeignBuild)
                {
                    blockedZone = zone;
                    blockCode = RoadExtensionRefusalCode.ForeignBuildOrWard;
                    return true;
                }
                if (isProtectedTerrain && !protectedTerrainZone.HasValue)
                    protectedTerrainZone = zone;
            }
        }
        if (protectedTerrainZone.HasValue)
        {
            blockedZone = protectedTerrainZone.Value;
            blockCode = RoadExtensionRefusalCode.ProtectedZone;
            return true;
        }
        return false;
    }

    /// <summary>Whether an object saved in <paramref name="zone"/> is a build of the player asking, of someone else, or a
    /// pre-network untouched terrain compiler (<see cref="PlayerRoadVerifier.ClassifyPlayerBuildZdo"/> + <see cref="PlayerChanges.IsPlayersTerrain"/>):
    /// asked as a road is checked, and again right before it is built.</summary>
    private static void WhoseBuild(ZDO zdo, Vector2s zone, long requesterCreatorUid, out bool isOwnStructure, out bool isForeignBuild, out bool isProtectedTerrain) =>
        PlayerRoadVerifier.ClassifyPlayerBuildZdo(zdo, requesterCreatorUid, RoadSupplies.PrefabHash, RoadTerrainModifier.TerrainCompilerPrefabHash,
            () => PlayerChanges.IsPlayersTerrain(zdo, zone),
            out isOwnStructure, out isForeignBuild, out isProtectedTerrain);

    internal static void CollectPlayerZonesAndWardsInBounds(
        long requesterCreatorUid,
        Vector2 minWorld,
        Vector2 maxWorld,
        out HashSet<Vector2s> foreignZones,
        out HashSet<Vector2s> protectedTerrainZones,
        out HashSet<Vector2s> ownZones,
        out List<Vector2> ownStructurePositions,
        out List<AnonymousWardCircle> foreignWards)
    {
        foreignZones = new HashSet<Vector2s>();
        protectedTerrainZones = new HashSet<Vector2s>();
        ownZones = new HashSet<Vector2s>();
        ownStructurePositions = new List<Vector2>();
        foreignWards = new List<AnonymousWardCircle>();
        var ownPosCells = new HashSet<(int x, int z)>();

        if (ZDOMan.instance != null)
        {
            Vector2s low = ZoneSystem.GetZone(new Vector3(minWorld.x, 0f, minWorld.y));
            Vector2s high = ZoneSystem.GetZone(new Vector3(maxWorld.x, 0f, maxWorld.y));
            var zdos = new List<ZDO>();
            var seen = new HashSet<ZoneSystem.SectorIndex>();
            for (int zy = low.y; zy <= high.y; zy++)
            {
                for (int zx = low.x; zx <= high.x; zx++)
                {
                    var zone = new Vector2s((short)zx, (short)zy);
                    zdos.Clear();
                    seen.Clear();
                    ZDOMan.instance.FindObjects(zone, zdos, seen);
                    for (int i = 0; i < zdos.Count; i++)
                    {
                        ZDO zdo = zdos[i];
                        int prefab = zdo.GetPrefab();
                        if (RoadSupplies.IsYard(zdo)) continue;
                        TryAddUnloadedForeignWard(zdo, requesterCreatorUid, foreignWards);

                        WhoseBuild(zdo, zone, requesterCreatorUid, out bool isOwnStructure, out bool isForeignBuild, out bool isProtectedTerrain);

                        if (isOwnStructure)
                        {
                            ownZones.Add(zone);
                            if (!PlayerRoadVerifier.IsOwnWarningIgnoredPrefab(prefab))
                            {
                                Vector3 p = zdo.GetPosition();
                                if (ownPosCells.Add((Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.z))))
                                    ownStructurePositions.Add(new Vector2(p.x, p.z));
                            }
                        }
                        else if (isForeignBuild)
                        {
                            foreignZones.Add(zone);
                        }
                        else if (isProtectedTerrain)
                        {
                            protectedTerrainZones.Add(zone);
                        }
                    }
                }
            }
            // Precedence: foreign player builds > pre-network untouched terrain > own zones.
            protectedTerrainZones.ExceptWith(foreignZones);
            ownZones.ExceptWith(foreignZones);
            ownZones.ExceptWith(protectedTerrainZones);
        }

        CollectLoadedForeignWards(requesterCreatorUid, foreignWards);
    }

    private static void CollectLoadedForeignWards(long requesterCreatorUid, List<AnonymousWardCircle> into, float buffer = PlayerRoadPolicy.ForeignWardBuffer)
    {
        if (PrivateArea.m_allAreas == null) return;
        foreach (PrivateArea area in PrivateArea.m_allAreas)
        {
            if (area == null || !area.IsEnabled()) continue;
            bool permitted = requesterCreatorUid != 0L && (area.IsPermitted(requesterCreatorUid)
                || (area.m_piece != null && area.m_piece.GetCreator() == requesterCreatorUid));
            if (permitted) continue;
            AddWard(into, area.transform.position, area.m_radius, buffer);
        }
    }

    private static void AddWard(List<AnonymousWardCircle> into, Vector3 at, float radius, float buffer = PlayerRoadPolicy.ForeignWardBuffer)
    {
        foreach (AnonymousWardCircle known in into)
            if ((known.X - at.x) * (known.X - at.x) + (known.Z - at.z) * (known.Z - at.z) < 0.25f) return;
        into.Add(new AnonymousWardCircle(at.x, at.z, radius + buffer));
    }

    private static readonly List<AnonymousWardCircle> s_loadedWardsScratch = new();

    /// <summary><paramref name="snapshot"/> reconciled with the live wards loaded here (adding newly loaded foreign wards and
    /// dropping any ward in a loaded zone that has since been destroyed, disabled, or permitted): a survey keeps out of what
    /// the building of its road is refused for without retaining stale wards. Main thread.</summary>
    internal static void WithLoadedWards(PlayerRoadSnapshot snapshot, long requesterCreatorUid)
    {
        bool anyLoadedAreas = PrivateArea.m_allAreas != null && PrivateArea.m_allAreas.Count > 0;
        if (!anyLoadedAreas && !snapshot.HasAnyWards) return;
        s_loadedWardsScratch.Clear();
        if (anyLoadedAreas) CollectLoadedForeignWards(requesterCreatorUid, s_loadedWardsScratch);
        snapshot.ApplyLoadedWards(zone => ZoneSystem.instance != null && ZoneSystem.instance.IsZoneLoaded(zone), s_loadedWardsScratch);
    }

    /// <summary>Checks whether <paramref name="point"/> falls inside any currently loaded foreign ward (usable even when no fresh server snapshot is held).</summary>
    internal static bool HitsLoadedForeignWard(Vector2 point, long requesterCreatorUid, out Vector2 hit)
    {
        hit = default;
        if (PrivateArea.m_allAreas == null || PrivateArea.m_allAreas.Count == 0) return false;
        s_loadedWardsScratch.Clear();
        CollectLoadedForeignWards(requesterCreatorUid, s_loadedWardsScratch);
        return s_loadedWardsScratch.Count > 0 && PlayerRoadSnapshot.HitsWard(point, point, s_loadedWardsScratch, out hit);
    }

    /// <summary>How far a ward of this prefab reaches, null where it is none.</summary>
    private static float? WardReach(int prefab)
    {
        if (s_wardReach.Count == 0 && ZNetScene.instance != null)
            foreach (var known in ZNetScene.instance.m_namedPrefabs)
                if (known.Value != null && known.Value.TryGetComponent(out PrivateArea area)) s_wardReach[known.Key] = area.m_radius;
        return s_wardReach.TryGetValue(prefab, out float reach) ? reach : null;
    }

    /// <summary>Inspects a ward's ZDO directly so active wards in unloaded server zones are enforced too.</summary>
    private static void TryAddUnloadedForeignWard(ZDO zdo, long requesterCreatorUid, List<AnonymousWardCircle> into, float buffer = PlayerRoadPolicy.ForeignWardBuffer)
    {
        if (WardReach(zdo.GetPrefab()) is not float reach) return;
        if (!zdo.GetBool(ZDOVars.s_enabled, false)) return;
        long creator = zdo.GetLong(ZDOVars.s_creator, 0L);
        if (requesterCreatorUid != 0L && creator == requesterCreatorUid) return;
        if (requesterCreatorUid != 0L)
        {
            int permittedCount = zdo.GetInt(ZDOVars.s_permitted, 0);
            for (int i = 0; i < permittedCount; i++)
            {
                if (zdo.GetLong("pu_id" + i, 0L) == requesterCreatorUid)
                    return;
            }
        }
        AddWard(into, zdo.GetPosition(), reach, buffer);
    }

    internal static string LocalPlayerId()
    {
        if (Player.m_localPlayer != null)
            return "player:" + Player.m_localPlayer.GetPlayerID();
        return "host";
    }

    internal static long LocalPlayerCreatorUid() =>
        Player.m_localPlayer != null ? Player.m_localPlayer.GetPlayerID() : 0L;

    // ---- Remote Server-Admin road_undo RPC (direct authenticated ZRpc) ----

    private static void SendAdminUndoRequest(string[] words, Vector2? callerPos)
    {
        ZRpc? serverRpc = Server;
        if (serverRpc == null)
        {
            Console.instance?.AddString(ZNet.instance?.GetServerRPC() == null ? "Undo failed: not connected to server." : "This server's version of Procedural Roads takes no undo from here. Run it on the server.");
            return;
        }
        var pkg = new ZPackage();
        int count = Math.Min(words?.Length ?? 0, 16);
        pkg.Write(count);
        for (int i = 0; i < count; i++) pkg.Write(words![i] ?? string.Empty);
        pkg.Write(callerPos.HasValue);
        if (callerPos.HasValue)
        {
            pkg.Write(callerPos.Value.x);
            pkg.Write(callerPos.Value.y);
        }
        serverRpc.Invoke(AdminUndoRequestRpc, pkg);
    }

    private static void OnServerAdminUndoRequest(ZRpc rpc, ZPackage package)
    {
        if (!TryAuthenticatePeer(rpc, out ZNetPeer peer, out PlayerRoadPeerIdentity identity)) return;

        if (!identity.IsAdmin)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[UNDO] Rejected non-admin road_undo RPC from peer {peer.m_uid} ({identity.SocketHostName}).");
            SendAdminUndoResponse(rpc, new List<string> { "Undo refused: server admin permission required." });
            return;
        }

        var lines = new List<string>();
        bool answered = false;
        // What is said once the islands have paused goes by itself.
        void Say(string line)
        {
            if (answered) SendAdminUndoResponse(rpc, new List<string> { line });
            else lines.Add(line);
        }
        try
        {
            int count = package.ReadInt();
            if (count < 0 || count > 16) throw new ArgumentException("Invalid road_undo argument count.");
            var words = new string[count];
            for (int i = 0; i < count; i++) words[i] = package.ReadString();
            bool hasClientPos = package.ReadBool();
            Vector2? callerPos = hasClientPos ? new Vector2(package.ReadSingle(), package.ReadSingle()) : null;

            // Prefer authoritative server-side character position when available.
            Vector2 serverPos = PeerPosition2D(peer);
            if (serverPos != Vector2.zero || !callerPos.HasValue)
                callerPos = serverPos;

            ManualRoadCommands.RunUndoOnServer(words, callerPos, Say);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lines.Add($"Undo failed: {ex.Message}");
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[UNDO] Remote admin request from {identity.SocketHostName} failed: {ex.Message}");
        }
        answered = true;
        SendAdminUndoResponse(rpc, lines);
    }

    private static void SendAdminUndoResponse(ZRpc rpc, List<string> lines)
    {
        if (ZNet.instance?.GetPeer(rpc) == null) return;
        var pkg = new ZPackage();
        pkg.Write(lines.Count);
        for (int i = 0; i < lines.Count; i++) pkg.Write(lines[i] ?? string.Empty);
        rpc.Invoke(AdminUndoResponseRpc, pkg);
    }

    private static void OnClientAdminUndoResponse(ZRpc rpc, ZPackage package)
    {
        if (!IsFromServer(rpc)) return;
        try
        {
            int count = package.ReadInt();
            if (count < 0 || count > 512) return;
            for (int i = 0; i < count; i++)
            {
                string line = package.ReadString();
                Console.instance?.AddString(line);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[UNDO] Failed to read server undo response: {ex.Message}");
        }
    }

    private static PlayerRoadCommitResponse RefusalResponse(RoadExtensionRefusal refusal, int requestId)
    {
        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
            $"[PlayerRoadSync] Refused player road commit: [{refusal.Code}] {refusal.Message}");
        return PlayerRoadCommitResponse.Refused(refusal, requestId);
    }
}
