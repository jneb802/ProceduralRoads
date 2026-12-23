using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Authenticated direct-<see cref="ZRpc"/> multiplayer &amp; local-host coordination for player road extensions:
/// <list type="bullet">
/// <item><c>ProceduralRoads.Extend.Policy1</c>: server-to-client initial policy &amp; weathered sync on join / config change.</item>
/// <item><c>ProceduralRoads.Extend.Snapshot1</c>: player-scoped anti-spoiler bounding-box snapshot request/response.</item>
/// <item><c>ProceduralRoads.Extend.Commit1</c>: bounded client commit request -&gt; server verification -&gt; admitted commit &amp; response.</item>
/// <item><c>ProceduralRoads.Extend.YardBuild1</c> / <c>YardCancel1</c>: a Construction Yard built from its chest, or cancelled.</item>
/// <item><c>ProceduralRoads.Extend.TerrainSync1</c>: notifies connected peers of zones affected by a committed player extension.</item>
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
    internal const string TerrainSyncRpc = "ProceduralRoads.Extend.TerrainSync1";
    internal const string YardBuildRpc = "ProceduralRoads.Extend.YardBuild1";
    internal const string YardCancelRpc = "ProceduralRoads.Extend.YardCancel1";
    internal const string YardNoticeRpc = "ProceduralRoads.Extend.YardNotice1";
    internal const string PlayerUndoLastRpc = "ProceduralRoads.Extend.UndoLast1";
    internal const string PlayerUndoLastResultRpc = "ProceduralRoads.Extend.UndoLastResp1";
    internal const string AdminUndoRequestRpc = "ProceduralRoads.Admin.Undo1";
    internal const string AdminUndoResponseRpc = "ProceduralRoads.Admin.UndoResp1";

    private const float ServerCraftingStationReach = 24f;
    private const float DefaultWardRadius = 20f;
    private static readonly int GuardStonePrefabHash = "guard_stone".GetStableHashCode();

    private static ZNet? s_session;
    private static readonly PlayerRoadVerificationQueue s_queue = new();
    private static readonly SnapshotRateLimiter s_snapshotRateLimiter = new();
    private static readonly SnapshotRateLimiter s_commitRateLimiter = new();
    private static readonly SnapshotRateLimiter s_undoRateLimiter = new();
    private static readonly HashSet<ZDOID> s_settlingYards = new();

    private static int s_nextSnapshotRequestId;
    private static int s_activeSnapshotRequestId;
    private static Action<PlayerRoadSnapshot>? s_pendingSnapshotCallback;

    private static int s_nextCommitRequestId;
    private static int s_activeCommitRequestId;
    private static Action<PlayerRoadCommitResponse>? s_pendingCommitCallback;
    private static Action<bool, string>? s_pendingPlayerUndoCallback;

    /// <summary>Zones recently modified by a committed player extension on the local host/server, drained 1 zone/frame to avoid frame freezes.</summary>
    private static Queue<Vector2s>? s_pendingLocalTerrainZones;
    private static HashSet<Vector2s>? s_pendingLocalTerrainSet;
    private static int s_totalLocalZonesToApply;
    private static int s_appliedLocalZones;

    private static bool s_drainingLocalStructures;
    private static int s_totalLocalStructurePieces;
    private static int s_appliedLocalStructurePieces;
    /// <summary>Zones recently modified by a committed player extension on a remote server, awaiting terrain refresh once synced.</summary>
    private static readonly HashSet<Vector2s> s_pendingRemoteTerrainZones = new();
    private static int s_pendingRemoteTerrainVersion, s_remoteTerrainHeldVersion;
    private static bool s_pendingRemoteTerrainReady;
    private static readonly List<Action> s_deferredAfterIslandWarm = new();

    /// <summary>True while recently committed player road terrain or bridge/stair pieces are still rolling out across frames.</summary>
    internal static bool IsApplyingLocalRoad =>
        (s_pendingLocalTerrainZones != null && s_pendingLocalTerrainZones.Count > 0) || s_drainingLocalStructures;

    /// <summary>Live rollout progress counts (applied / total loaded terrain zones) for HUD status display.</summary>
    internal static (int Applied, int Total) LocalRolloutProgress => (s_appliedLocalZones, s_totalLocalZonesToApply);

    /// <summary>Live rollout progress for paced bridge/stair piece spawning (applied / total / active).</summary>
    internal static (int Applied, int Total, bool Active) LocalStructureRolloutProgress =>
        (s_appliedLocalStructurePieces, s_totalLocalStructurePieces, s_drainingLocalStructures);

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
            peer.m_rpc.Register<ZPackage>(YardCancelRpc, OnServerYardCancel);
            peer.m_rpc.Register<ZPackage>(PlayerUndoLastRpc, OnServerPlayerUndoLast);
            peer.m_rpc.Register<ZPackage>(AdminUndoRequestRpc, OnServerAdminUndoRequest);
        }
        else
        {
            peer.m_rpc.Register<ZPackage>(PolicySyncRpc, OnClientPolicySync);
            peer.m_rpc.Register<ZPackage>(SnapshotResponseRpc, OnClientSnapshotResponse);
            peer.m_rpc.Register<ZPackage>(CommitResponseRpc, OnClientCommitResponse);
            peer.m_rpc.Register<ZPackage>(TerrainSyncRpc, OnClientTerrainSync);
            peer.m_rpc.Register<ZPackage>(YardNoticeRpc, OnClientYardNotice);
            peer.m_rpc.Register<ZPackage>(PlayerUndoLastResultRpc, OnClientPlayerUndoLastResult);
            peer.m_rpc.Register<ZPackage>(AdminUndoResponseRpc, OnClientAdminUndoResponse);
        }
    }

    /// <summary>Cleans up per-peer rate-limiter entries when a peer disconnects.</summary>
    internal static void PeerLeft(long peerUid)
    {
        s_snapshotRateLimiter.RemovePeer(peerUid);
        s_commitRateLimiter.RemovePeer(peerUid);
        s_undoRateLimiter.RemovePeer(peerUid);
    }

    /// <summary>Sends the server's active <see cref="PlayerRoadSettings"/> and <see cref="PlayerRoadSettings.Weathered"/> flag to one validated peer.</summary>
    internal static void SendPolicyToPeer(ZNetPeer peer)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || peer?.m_rpc == null || !peer.IsReady()) return;
        if (!RpcHandlers.ValidatedPeers.Contains(peer.m_rpc)) return;
        var pkg = new ZPackage();
        pkg.Write(PlayerRoadSettings.SerializePolicyRecord());
        peer.m_rpc.Invoke(PolicySyncRpc, pkg);
    }

    /// <summary>Broadcasts updated server <c>[PlayerRoadExtensions]</c> policy to all validated connected peers.</summary>
    internal static void BroadcastPolicyToPeers()
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || ZNet.instance == null) return;
        byte[] bytes = PlayerRoadSettings.SerializePolicyRecord();
        foreach (ZNetPeer peer in ZNet.instance.GetPeers())
        {
            if (peer?.m_rpc == null || !peer.IsReady() || !RpcHandlers.ValidatedPeers.Contains(peer.m_rpc)) continue;
            var pkg = new ZPackage();
            pkg.Write(bytes);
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
            ManualRoadCommands.SendRemoteUndo = SendAdminUndoRequest;
        }

        // Fast zero-allocation early exit when PlayerRoadExtensions is disabled and no rollout/queue work is pending.
        if (!PlayerRoadSettings.IsEnabledFast
            && s_queue.Count == 0
            && !IsApplyingLocalRoad
            && s_pendingRemoteTerrainZones.Count == 0)
        {
            return;
        }

        if (RoadLifecycleManager.HoldsTheNetwork)
        {
            if (RoadLifecycleManager.HasNetwork && WorldGenerator.instance != null)
            {
                RoadRules netRules = RoadRules.OfNetwork;
                if (!ManualRoads.HasCachedIslands(netRules))
                {
                    ManualRoads.WarmIslandsInBackground(netRules);
                }
                else if (s_deferredAfterIslandWarm.Count > 0)
                {
                    var ready = new List<Action>(s_deferredAfterIslandWarm);
                    s_deferredAfterIslandWarm.Clear();
                    for (int i = 0; i < ready.Count; i++) ready[i]();
                }
            }
            s_queue.Tick();
            DrainLocalTerrainZones();
            SweepExpiredConstructionYards();
        }
        else
        {
            TryApplyPendingRemoteTerrain();
        }
    }

    private static float s_nextExpirySweepTime;

    /// <summary>Whether a yard's road is being verified and built now. The flag on its ZDO shows that to clients; one left by a
    /// session that ended meanwhile is taken off.</summary>
    private static bool IsSettling(ZDO zdo)
    {
        if (s_settlingYards.Contains(zdo.m_uid)) return true;
        if (zdo.GetBool(PlayerRoadConstructionYard.SettledHash, false)) SetSettling(zdo, false);
        return false;
    }

    private static void SetSettling(ZDO zdo, bool settling)
    {
        if (settling) s_settlingYards.Add(zdo.m_uid); else s_settlingYards.Remove(zdo.m_uid);
        zdo.SetOwner(ZDOMan.GetSessionID());
        zdo.Set(PlayerRoadConstructionYard.SettledHash, settling);
    }

    /// <summary>The sweep's place in the world's ZDOs (one slice a frame) and the yards it has found.</summary>
    private static int s_sweepIndex;
    private static readonly List<ZDO> s_sweptYards = new();

    /// <summary>Every yard of the world, loaded or not, looked at about twice a minute: a settling flag left behind taken off, one
    /// past its time cancelled.</summary>
    private static void SweepExpiredConstructionYards()
    {
        if (!RoadLifecycleManager.HoldsTheNetwork) return;
        if (ZDOMan.instance == null || Time.unscaledTime < s_nextExpirySweepTime) return;
        if (!ZDOMan.instance.GetAllZDOsWithPrefabIterative(PlayerRoadConstructionYard.PrefabName, s_sweptYards, ref s_sweepIndex)) return;
        s_nextExpirySweepTime = Time.unscaledTime + 35f;
        s_sweepIndex = 0;

        PlayerRoadSettings settings = PlayerRoadSettings.Current.Sanitized();
        var expiredZdos = new List<ZDO>();
        foreach (ZDO zdo in s_sweptYards)
            if (!IsSettling(zdo) && PlayerRoadConstructionYard.IsExpired(zdo, settings, out _))
                expiredZdos.Add(zdo);
        s_sweptYards.Clear();

        for (int i = 0; i < expiredZdos.Count; i++)
        {
            ZDO zdo = expiredZdos[i];
            HandleYardCancelOnServer(zdo, requesterUid: 0L, isAdmin: true,
                msg => ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"[PlayerRoadSync] {msg}"));
        }
    }

    internal static void ForceExpirySweepNow()
    {
        s_nextExpirySweepTime = 0f;
        s_sweepIndex = 0;
        s_sweptYards.Clear();
        do SweepExpiredConstructionYards(); while (s_sweepIndex != 0);
    }

    internal static void Reset()
    {
        s_session = null;
        s_queue.Reset();
        s_snapshotRateLimiter.Clear();
        s_commitRateLimiter.Clear();
        s_undoRateLimiter.Clear();
        s_settlingYards.Clear();
        s_nextExpirySweepTime = 0f;
        s_sweepIndex = 0;
        s_sweptYards.Clear();
        s_pendingSnapshotCallback = null;
        s_pendingCommitCallback = null;
        s_pendingPlayerUndoCallback = null;
        PlayerRoadConstructionYardComponent.ClearPreviewCache();
        s_activeSnapshotRequestId = 0;
        s_activeCommitRequestId = 0;
        s_pendingLocalTerrainZones?.Clear();
        s_pendingLocalTerrainSet?.Clear();
        s_totalLocalZonesToApply = 0;
        s_appliedLocalZones = 0;
        s_drainingLocalStructures = false;
        s_totalLocalStructurePieces = 0;
        s_appliedLocalStructurePieces = 0;
        s_pendingRemoteTerrainZones.Clear();
        s_pendingRemoteTerrainVersion = 0;
        s_pendingRemoteTerrainReady = false;
        s_deferredAfterIslandWarm.Clear();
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
            if (WorldGenerator.instance != null && !ManualRoads.HasCachedIslands(RoadRules.OfNetwork))
            {
                ManualRoads.WarmIslandsInBackground(RoadRules.OfNetwork);
                s_deferredAfterIslandWarm.Add(() =>
                {
                    PlayerRoadSnapshot deferred = BuildServerSnapshot(center, radius, playerId, creatorUid, isLocalHost: true, isAdmin: true, requestId: reqId);
                    onReceived(deferred);
                });
                return;
            }
            PlayerRoadSnapshot snap = BuildServerSnapshot(center, radius, playerId, creatorUid, isLocalHost: true, isAdmin: true, requestId: reqId);
            onReceived(snap);
            return;
        }

        ZRpc? serverRpc = ZNet.instance?.GetServerRPC();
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
            UseConstructionYard = request.UseConstructionYard,
            ConfirmOwnZones = request.ConfirmOwnZones,
            YardPosition = request.YardPosition,
        };

        if (RoadLifecycleManager.HoldsTheNetwork)
        {
            HandleServerCommit(tagged, LocalPlayerCreatorUid(), peer: null, isLocalHost: true, isAdmin: true, onResponse);
            return;
        }

        ZRpc? serverRpc = ZNet.instance?.GetServerRPC();
        if (serverRpc == null)
        {
            onResponse(new PlayerRoadCommitResponse
            {
                RequestId = reqId,
                Accepted = false,
                RefusalCode = RoadExtensionRefusalCode.NetworkNotReady,
                Message = RoadExtensionMessages.NetworkNotReady().Message,
            });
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
        ZRpc? serverRpc = ZNet.instance?.GetServerRPC();
        if (serverRpc == null) return;
        var pkg = new ZPackage();
        pkg.Write(yardId);
        serverRpc.Invoke(YardBuildRpc, pkg);
    }

    internal static void SendYardCancel(ZDOID yardId)
    {
        ZRpc? serverRpc = ZNet.instance?.GetServerRPC();
        if (serverRpc == null) return;
        var pkg = new ZPackage();
        pkg.Write(yardId);
        serverRpc.Invoke(YardCancelRpc, pkg);
    }

    /// <summary>Requests the server to self-undo the local player's single most recently built road within the configured grace window.</summary>
    public static void RequestPlayerUndoLast(Action<bool, string> onResult)
    {
        if (RoadLifecycleManager.HoldsTheNetwork)
        {
            HandlePlayerUndoLastOnServer(LocalPlayerId(), localPlayer: Player.m_localPlayer, peer: null, onResult);
            return;
        }

        ZRpc? serverRpc = ZNet.instance?.GetServerRPC();
        if (serverRpc == null)
        {
            onResult(false, "Cannot undo: not connected to server.");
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

        bool validated = RpcHandlers.ValidatedPeers.Contains(rpc);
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

    private static Vector2 PeerPosition2D(ZNetPeer peer)
    {
        if (!peer.m_characterID.IsNone() && ZDOMan.instance != null)
        {
            ZDO? charZdo = ZDOMan.instance.GetZDO(peer.m_characterID);
            if (charZdo != null && (peer.m_characterID.UserID == peer.m_uid || charZdo.GetOwner() == peer.m_uid))
            {
                Vector3 p = charZdo.GetPosition();
                return new Vector2(p.x, p.z);
            }
        }
        Vector3 refPos = peer.GetRefPos();
        return new Vector2(refPos.x, refPos.z);
    }

    private static Vector3 PeerPosition3D(ZNetPeer peer)
    {
        if (!peer.m_characterID.IsNone() && ZDOMan.instance != null)
        {
            ZDO? charZdo = ZDOMan.instance.GetZDO(peer.m_characterID);
            if (charZdo != null && (peer.m_characterID.UserID == peer.m_uid || charZdo.GetOwner() == peer.m_uid))
                return charZdo.GetPosition();
        }
        return peer.GetRefPos();
    }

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
            bool freeBuild = PlayerRoadFunding.IsFreeBuild(null);
            PlayerRoadSettings effectiveSettings = freeBuild
                ? (identity.IsAdmin ? settings.ForFreeBuild() : settings.ForRemoteFreeBuild())
                : settings;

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
            if (ManualRoads.HasCachedIslands(RoadRules.OfNetwork)) Reply();
            else s_deferredAfterIslandWarm.Add(Reply);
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
            SendReply(RefusalResponse(RoadExtensionMessages.Disabled(), requestId: 0));
            return;
        }

        if (!s_commitRateLimiter.TryAllow(peer.m_uid, Time.realtimeSinceStartup))
        {
            SendReply(RefusalResponse(RoadExtensionMessages.ServerBusy(), requestId: 0));
            return;
        }

        try
        {
            byte[] bytes = package.ReadByteArray();
            PlayerRoadCommitRequest req = PlayerRoadCommitRequest.Deserialize(bytes, identity.PlayerId, peer.m_uid);
            HandleServerCommit(req, identity.CreatorUid, peer, isLocalHost: false, isAdmin: identity.IsAdmin, SendReply);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Malformed commit request from {peer.m_uid}: {ex.Message}");
        }
    }

    private static void HandleServerCommit(
        PlayerRoadCommitRequest request,
        long creatorUid,
        ZNetPeer? peer,
        bool isLocalHost,
        bool isAdmin,
        Action<PlayerRoadCommitResponse> reply,
        Func<PlayerRoadCostBreakdown, bool>? yardPays = null)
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
                reply(RefusalResponse(RoadExtensionMessages.PathVerificationFailed(request.AnchorPoint, null), reqId));
            }
        }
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

        bool freeBuild = isLocalHost
            ? PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer)
            : PlayerRoadFunding.IsFreeBuild(null);
        PlayerRoadSettings verifySettings = freeBuild
            ? (isLocalHost || isAdmin ? settings.ForFreeBuild() : settings.ForRemoteFreeBuild())
            : settings;

        // O(1) pre-validation BEFORE any bounding-box zone scan or queue admission (blocks forged +/-600k paths).
        if (!PlayerRoadVerifier.PreValidateRequestBounds(request, verifySettings, out RoadExtensionRefusal? preRefusal))
        {
            reply(RefusalResponse(preRefusal ?? RoadExtensionMessages.InvalidPath(), reqId));
            return;
        }

        // A client asks about land near its player only, as its snapshots do: a refusal elsewhere would tell what is there.
        if (peer != null && Vector2.Distance(request.AnchorPoint, PeerPosition2D(peer)) > PlayerRoadSnapshot.MaxAllowedRadius(verifySettings))
        {
            reply(RefusalResponse(RoadExtensionMessages.InvalidPath(), reqId));
            return;
        }

        // The islands are found once a world, off the main thread: never here.
        if (!ManualRoads.HasCachedIslands(RoadRules.OfNetwork))
        {
            ManualRoads.WarmIslandsInBackground(RoadRules.OfNetwork);
            reply(RefusalResponse(RoadExtensionMessages.ServerBusy(), reqId));
            return;
        }

        // Server-authoritative crafting station check at the Construction Yard position (or player position for instant builds).
        if (!isFundedYard && !HasRequiredCraftingStationOnServer(peer, verifySettings, isLocalHost, freeBuild, request.UseConstructionYard ? request.YardPosition : null))
        {
            reply(RefusalResponse(RoadExtensionMessages.CraftingStationRequired(), reqId));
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
            if (RecheckLiveProtection(verified.Plan, planZones, creatorUid, out Vector2? protectionHit))
            {
                reply(RefusalResponse(RoadExtensionMessages.ForeignBuildOrWard(request.AnchorPoint, protectionHit), reqId));
                return;
            }

            string effectiveIslandKey = !string.IsNullOrWhiteSpace(verified.VerifiedIslandKey)
                && !string.Equals(verified.VerifiedIslandKey, "island:none", StringComparison.Ordinal)
                ? verified.VerifiedIslandKey
                : islandKey;

            // Construction Yard deposit mode: spawn yard at player-chosen point (or road start) holding the verified plan + material bill.
            if (request.UseConstructionYard && !verified.Cost.IsFree)
            {
                if (request.YardPosition is Vector2 yardPos)
                {
                    float yardRadius = PlayerRoadYardLayout.Compute(
                        verified.Cost.Items.ToDictionary(i => i.PrefabName, i => i.Count),
                        null).Radius;
                    if (!IsValidYardPlacementOnPlan(yardPos, verified.Plan, WorldGenerator.instance, yardRadius))
                    {
                        reply(RefusalResponse(RoadExtensionMessages.AuthorizerRefused(
                            string.Format(CultureInfo.InvariantCulture,
                                "Construction Yard must be placed on dry land within {0:F0} m of the planned road.",
                                PlayerRoadPolicy.MaxYardDistanceFromRoad)), reqId));
                        return;
                    }
                    if (RecheckLiveProtection(verified.Plan, planZones, creatorUid, out Vector2? yardProtHit, extraPoint: yardPos))
                    {
                        reply(RefusalResponse(RoadExtensionMessages.ForeignBuildOrWard(request.AnchorPoint, yardProtHit), reqId));
                        return;
                    }
                }
                if (PlayerRoadConstructionYard.TrySpawnYard(request, verified, effectiveIslandKey, creatorUid, out string yardMsg))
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
                reply(RefusalResponse(RoadExtensionMessages.AuthorizerRefused(yardMsg), reqId));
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
                if (RecheckLiveProtection(verified.Plan, planZones, creatorUid, out Vector2? lateHit))
                {
                    reply(RefusalResponse(RoadExtensionMessages.ForeignBuildOrWard(request.AnchorPoint, lateHit), reqId));
                    return;
                }

                if (yardPays != null && !yardPays(verified.Cost))
                {
                    reply(RefusalResponse(RoadExtensionMessages.InsufficientMaterials(verified.Cost.FormatSummary()), reqId));
                    return;
                }

                var commitSw = System.Diagnostics.Stopwatch.StartNew();
                long commitNow = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                string paidMaterials = isFundedYard ? PlayerRoadCost.EncodeMaterials(verified.Cost) : string.Empty;
                if (!PlayerRoadVerifier.CommitVerifiedPlan(
                        verified, request.PlayerId, effectiveIslandKey, commitNow, networkRules,
                        out PlayerExtensionRecord? rec, out RoadExtensionRefusal? commitRefusal, out HashSet<Vector2s> affectedZones,
                        out long appendMs, out long publishMs, paidMaterials))
                {
                    reply(RefusalResponse(commitRefusal ?? RoadExtensionMessages.NetworkChanged(), reqId));
                    return;
                }

                var enqueueSw = System.Diagnostics.Stopwatch.StartNew();
                EnqueueLocalTerrainZones(affectedZones);
                TrackLocalStructureRollout();
                BroadcastTerrainSync(RoadSpatialGrid.RoadNetworkVersion, affectedZones);
                long enqueueMs = enqueueSw.ElapsedMilliseconds;
                commitSw.Stop();

                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                    $"[PlayerRoadSync] Committed player road {rec!.ExtensionId} by {request.PlayerId}: " +
                    $"{verified.LengthMeters:F0} m, {verified.BridgeCount} bridge(s), {verified.StairCount} stair(s) " +
                    $"(verified in {verified.ElapsedMs} ms, committed in {commitSw.ElapsedMilliseconds} ms " +
                    $"[append={appendMs} ms, publish={publishMs} ms, enqueue={enqueueMs} ms], cost: {verified.Cost.FormatSummary()})");

                reply(new PlayerRoadCommitResponse
                {
                    RequestId = reqId,
                    Accepted = true,
                    ConstructionYardPlaced = false,
                    Message = $"The road is built ({verified.LengthMeters:F0} m).",
                    ExtensionId = rec.ExtensionId,
                    CostSummary = verified.Cost.FormatSummary(),
                    LengthMeters = verified.LengthMeters,
                    BridgeCount = verified.BridgeCount,
                    StairCount = verified.StairCount,
                });
            }

            // Route through ManualRoads' admission owner: if a background staged island is currently building,
            // pause it cleanly at its checkpoint via StagedIslands.PauseForManualRoad + ManualRoads.WaitForStaged.
            if (!ManualRoads.Admits)
            {
                if (ManualRoads.Busy || RoadNetworkGenerator.IsGenerating || StagedIslands.ManualRoadNonPausableRefusal != null)
                {
                    reply(RefusalResponse(ManualRoads.Busy || RoadNetworkGenerator.IsGenerating
                        ? RoadExtensionMessages.ServerBusy()
                        : RoadExtensionMessages.IslandStaging(verified.Plan.End), reqId));
                    return;
                }
                string? pauseStatus = StagedIslands.PauseForManualRoad();
                if (pauseStatus != null)
                {
                    ManualRoads.WaitForStaged(
                        () => Answered(ExecuteAdmittedCommit),
                        ex => reply(RefusalResponse(RoadExtensionMessages.IslandStaging(verified.Plan.End), reqId)));
                    return;
                }
            }

            ExecuteAdmittedCommit();
        }

        if (!s_queue.TryEnqueue(request, input, verified => Answered(() => Verified(verified))))
            reply(RefusalResponse(RoadExtensionMessages.ServerBusy(), reqId));
    }

    // ---- Server-authoritative Construction Yard handlers ----

    private static void OnServerYardBuild(ZRpc rpc, ZPackage package)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || !PlayerRoadSettings.IsEnabledFast) return;
        if (!TryAuthenticatePeer(rpc, out ZNetPeer peer, out PlayerRoadPeerIdentity identity)) return;
        if (!s_commitRateLimiter.TryAllow(peer.m_uid, Time.realtimeSinceStartup))
        {
            SendYardNotice(peer, RoadExtensionMessages.ServerBusy().Message);
            return;
        }
        if (ZDOMan.instance == null) return;

        try
        {
            ZDOID yardId = package.ReadZDOID();
            ZDO? zdo = ZDOMan.instance.GetZDO(yardId);
            if (zdo == null || zdo.GetPrefab() != PlayerRoadConstructionYard.PrefabHash)
            {
                SendYardNotice(peer, "Construction Yard is unavailable.");
                return;
            }
            TrySettleFromContainerZdo(zdo, peer);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Yard build from {peer.m_uid} failed: {ex.Message}");
        }
    }

    private static void OnServerYardCancel(ZRpc rpc, ZPackage package)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork) return;
        if (!TryAuthenticatePeer(rpc, out ZNetPeer peer, out PlayerRoadPeerIdentity identity)) return;
        if (!s_commitRateLimiter.TryAllow(peer.m_uid, Time.realtimeSinceStartup))
        {
            SendYardNotice(peer, RoadExtensionMessages.ServerBusy().Message);
            return;
        }
        if (ZDOMan.instance == null) return;

        try
        {
            ZDOID yardId = package.ReadZDOID();
            ZDO? zdo = ZDOMan.instance.GetZDO(yardId);
            if (zdo == null || zdo.GetPrefab() != PlayerRoadConstructionYard.PrefabHash) return;
            HandleYardCancelOnServer(zdo, identity.CreatorUid, identity.IsAdmin, msg => SendYardNotice(peer, msg));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Yard cancel from {peer.m_uid} failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Builds the road of a Construction Yard from what its chest holds: verified again as it stands now, paid with the price that
    /// verification works out (never the bill written on the yard, which a client can write), the chest counted right before the
    /// road is built. The price is taken from the chest, what is left dropped at the yard, and the yard removed. Refused, the
    /// chest keeps everything and the yard shows the price as it is now.
    /// </summary>
    internal static void HandleContainerYardFundedOnServer(
        ZDO zdo,
        Container? container,
        Player? localPlayer,
        ZNetPeer? triggerPeer = null,
        Action? onRefused = null)
    {
        void Notify(string msg)
        {
            if (triggerPeer != null) SendYardNotice(triggerPeer, msg);
            else localPlayer?.Message(MessageHud.MessageType.Center, msg);
        }
        void Refuse(string msg)
        {
            Notify(msg);
            onRefused?.Invoke();
        }

        if (IsSettling(zdo)) return;
        byte[]? reqBytes = zdo.GetByteArray(PlayerRoadConstructionYard.ReqBytesHash, null);
        string yardCreatorId = zdo.GetString(PlayerRoadConstructionYard.CreatorIdHash, LocalPlayerId());
        long yardCreatorUid = zdo.GetLong(PlayerRoadConstructionYard.CreatorUidHash, 0L);
        PlayerRoadCommitRequest orig;
        try
        {
            orig = PlayerRoadCommitRequest.Deserialize(reqBytes ?? Array.Empty<byte>(), yardCreatorId, 0L);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Yard {zdo.m_uid} has no readable route: {ex.Message}");
            Refuse("This Construction Yard's route cannot be read. Take the yard down to get your materials back.");
            return;
        }

        bool ChestHolds(Dictionary<string, int> bill, out Inventory chest)
        {
            if (!PlayerRoadConstructionYard.TryReadChest(zdo, container, out chest)) return false;
            Inventory inv = chest;
            return PlayerRoadYardLedger.IsFullyFunded(bill, bill.ToDictionary(kv => kv.Key, kv => PlayerRoadFunding.CountInInventory(inv, kv.Key)));
        }
        if (!ChestHolds(PlayerRoadConstructionYard.DecodeDict(zdo.GetString(PlayerRoadConstructionYard.RequiredHash, string.Empty)), out _))
        {
            Refuse("The Construction Yard needs more materials.");
            return;
        }

        SetSettling(zdo, true);
        Notify("Measuring the ground and laying the road...");
        var fundedReq = new PlayerRoadCommitRequest
        {
            PlayerId = yardCreatorId,
            NetworkVersion = RoadSpatialGrid.RoadNetworkVersion,
            Mode = orig.Mode,
            AnchorPoint = orig.AnchorPoint,
            GuideMarks = orig.GuideMarks,
            CoarsePath = orig.CoarsePath,
            UseConstructionYard = false,
            ConfirmOwnZones = true,
        };

        var bill = new Dictionary<string, int>(StringComparer.Ordinal);
        bool YardPays(PlayerRoadCostBreakdown cost)
        {
            bill = cost.Items.ToDictionary(i => i.PrefabName, i => i.Count, StringComparer.Ordinal);
            if (ChestHolds(bill, out _)) return true;
            zdo.Set(PlayerRoadConstructionYard.RequiredHash, PlayerRoadConstructionYard.EncodeDict(bill));
            return false;
        }

        HandleServerCommit(fundedReq, yardCreatorUid, peer: null, isLocalHost: false, isAdmin: false, resp =>
        {
            ZNetPeer? creatorPeer = FindPeerByPlayerUid(yardCreatorUid);
            if (ReferenceEquals(creatorPeer, triggerPeer)) creatorPeer = null;
            if (!resp.Accepted)
            {
                SetSettling(zdo, false);
                string failMsg = $"The road could not be built. {resp.Message} The materials are still in the yard.";
                Refuse(failMsg);
                if (creatorPeer != null) SendYardNotice(creatorPeer, failMsg);
                return;
            }

            // The road stands: the yard goes, whatever becomes of its leftovers.
            try
            {
                if (PlayerRoadConstructionYard.TryReadChest(zdo, container, out Inventory chest))
                {
                    foreach (var kv in bill)
                        PlayerRoadFunding.RemoveFromInventory(chest, kv.Key, kv.Value);
                    foreach (ItemDrop.ItemData leftover in chest.GetAllItems())
                        PlayerRoadFunding.DropItem(zdo.GetPosition(), leftover);
                    chest.RemoveAll();
                }
            }
            finally
            {
                DestroyYardZdo(zdo);
                s_settlingYards.Remove(zdo.m_uid);
            }
            if (Player.m_localPlayer != null && string.Equals(yardCreatorId, LocalPlayerId(), StringComparison.Ordinal))
                PlayerRoadClientPlanner.NotifyRoadBuilt();
            if (triggerPeer != null) SendYardNotice(triggerPeer, resp.Message, markRoadBuilt: ReferenceEquals(triggerPeer, FindPeerByPlayerUid(yardCreatorUid)));
            else Notify(resp.Message);
            if (creatorPeer != null) SendYardNotice(creatorPeer, resp.Message, markRoadBuilt: true);
        }, YardPays);
    }

    private static void TrySettleFromContainerZdo(ZDO zdo, ZNetPeer peer)
    {
        Container? liveContainer = null;
        if (ZNetScene.instance != null)
        {
            ZNetView? inst = ZNetScene.instance.FindInstance(zdo);
            if (inst != null) liveContainer = inst.GetComponent<Container>();
        }
        HandleContainerYardFundedOnServer(zdo, liveContainer, localPlayer: null, triggerPeer: peer);
    }

    internal static void HandleYardCancelOnServer(ZDO zdo, long requesterUid, bool isAdmin, Action<string> notify)
    {
        if (IsSettling(zdo))
        {
            notify("The road is already being laid, so the yard cannot be taken down.");
            return;
        }

        bool expired = PlayerRoadConstructionYard.IsExpired(zdo, PlayerRoadSettings.Current, out _);
        long creatorUid = zdo.GetLong(PlayerRoadConstructionYard.CreatorUidHash, 0L);
        if (!expired && !isAdmin && creatorUid != 0L && creatorUid != requesterUid)
        {
            notify("Only its builder or a server admin can take this yard down.");
            return;
        }

        Container? liveContainer = null;
        if (ZNetScene.instance != null)
        {
            ZNetView? inst = ZNetScene.instance.FindInstance(zdo);
            if (inst != null) liveContainer = inst.GetComponent<Container>();
        }
        zdo.SetOwner(ZDOMan.GetSessionID());
        if (!PlayerRoadConstructionYard.TryReleaseYardMaterialsAsRealPiles(zdo, liveContainer, out int pilesPlaced, out int looseDropped))
        {
            notify("This Construction Yard's chest cannot be read, so it was not taken down.");
            return;
        }

        string verb = expired ? "Construction Yard expired" : "Construction Yard taken down";
        string detail = pilesPlaced > 0 && looseDropped > 0
            ? $"stacked {pilesPlaced} material pile(s) and dropped {looseDropped} leftover item(s) nearby."
            : pilesPlaced > 0
                ? $"stacked {pilesPlaced} material pile(s) nearby."
                : looseDropped > 0
                    ? $"dropped {looseDropped} material(s) at the yard."
                    : "site cleared.";
        string msg = $"{verb} — {detail}";
        ZNetPeer? creatorPeer = creatorUid != requesterUid ? FindPeerByPlayerUid(creatorUid) : null;
        if (creatorPeer != null) SendYardNotice(creatorPeer, msg);
        DestroyYardZdo(zdo);
        notify(msg);
    }

    private static ZNetPeer? FindPeerByPlayerUid(long playerUid)
    {
        if (playerUid == 0L || ZNet.instance == null || ZDOMan.instance == null) return null;
        foreach (ZNetPeer peer in ZNet.instance.GetPeers())
        {
            if (peer == null || !peer.IsReady() || peer.m_characterID.IsNone()) continue;
            ZDO? charZdo = ZDOMan.instance.GetZDO(peer.m_characterID);
            if (charZdo != null
                && (peer.m_characterID.UserID == peer.m_uid || charZdo.GetOwner() == peer.m_uid)
                && charZdo.GetLong(ZDOVars.s_playerID, 0L) == playerUid)
            {
                return peer;
            }
        }
        return null;
    }

    private static void SendYardNotice(ZNetPeer peer, string message, bool markRoadBuilt = false)
    {
        if (peer?.m_rpc == null || !peer.IsReady()) return;
        var pkg = new ZPackage();
        pkg.Write(message);
        pkg.Write(markRoadBuilt);
        peer.m_rpc.Invoke(YardNoticeRpc, pkg);
    }

    private static void DestroyYardZdo(ZDO zdo)
    {
        PlayerRoadConstructionYard.RestoreYardDirtPaint(zdo);
        // Only its owner removes a ZDO, and whoever last opened the chest owns it.
        zdo.SetOwner(ZDOMan.GetSessionID());
        if (ZNetScene.instance != null)
        {
            ZNetView? inst = ZNetScene.instance.FindInstance(zdo);
            if (inst != null)
            {
                ZNetScene.instance.Destroy(inst.gameObject);
                return;
            }
        }
        if (ZDOMan.instance != null)
        {
            ZDOMan.instance.DestroyZDO(zdo);
        }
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
            if (markRoadBuilt)
                PlayerRoadClientPlanner.NotifyRoadBuilt();
            if (!string.IsNullOrEmpty(msg))
                Player.m_localPlayer?.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(msg));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug($"[PlayerRoadSync] Ignored malformed yard notice: {ex.Message}");
        }
    }

    // ---- Server-authoritative Player Self-Undo RPC ----

    private static void OnServerPlayerUndoLast(ZRpc rpc, ZPackage package)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork) return;
        if (!TryAuthenticatePeer(rpc, out ZNetPeer peer, out PlayerRoadPeerIdentity identity)) return;

        void SendReply(bool ok, string msg)
        {
            if (ZNet.instance?.GetPeer(rpc) == null) return;
            var pkg = new ZPackage();
            pkg.Write(ok);
            pkg.Write(msg ?? string.Empty);
            rpc.Invoke(PlayerUndoLastResultRpc, pkg);
        }

        if (!PlayerRoadSettings.IsEnabledFast)
        {
            SendReply(false, RoadExtensionMessages.Disabled().Message);
            return;
        }
        if (!s_undoRateLimiter.TryAllow(peer.m_uid, Time.realtimeSinceStartup))
        {
            SendReply(false, "Please wait a moment before trying to undo again.");
            return;
        }

        HandlePlayerUndoLastOnServer(identity.PlayerId, localPlayer: null, peer: peer, SendReply);
    }

    private static void HandlePlayerUndoLastOnServer(
        string creatorId,
        Player? localPlayer,
        ZNetPeer? peer,
        Action<bool, string> reply)
    {
        PlayerRoadSettings settings = PlayerRoadSettings.Current.Sanitized();
        if (!settings.Enabled)
        {
            reply(false, RoadExtensionMessages.Disabled().Message);
            return;
        }
        if (RoadLifecycleManager.IsGenerating || ManualRoads.Busy)
        {
            reply(false, "Roads are being built right now. Try again in a moment.");
            return;
        }

        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!PlayerRoadLedger.TryGetEligibleSelfUndo(creatorId, nowUnix, settings.PlayerUndoWindowSeconds, out PlayerExtensionRecord rec, out string refusal))
        {
            reply(false, refusal);
            return;
        }

        if (!RoadNetworkCommitLog.TryRevertCommit(rec.CommitId, RoadRules.OfNetwork, out RevertResult reverted, out string err))
        {
            reply(false, $"Cannot undo your last road: {err}");
            return;
        }

        RoadNetworkSync.PublishAsync();

        bool isFreeBuild = localPlayer != null
            ? PlayerRoadFunding.IsFreeBuild(localPlayer)
            : PlayerRoadFunding.IsFreeBuild(null);
        bool refunded = false;
        if (!isFreeBuild && !string.IsNullOrWhiteSpace(rec.PaidMaterials))
        {
            Dictionary<string, int> items = PlayerRoadConstructionYard.DecodeDict(rec.PaidMaterials);
            if (items.Count > 0)
            {
                if (localPlayer != null)
                {
                    foreach (var kv in items)
                        PlayerRoadFunding.GiveOrDrop(localPlayer, kv.Key, kv.Value);
                    refunded = true;
                }
                else if (peer != null)
                {
                    Vector3 dropPos = PeerPosition3D(peer);
                    foreach (var kv in items)
                        PlayerRoadFunding.DropAtPosition(dropPos, kv.Key, kv.Value);
                    refunded = true;
                }
            }
        }

        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
            $"[PlayerRoadSync] Player self-undo reverted commit #{reverted.TargetCommitId} ({rec.ExtensionId}) by {creatorId} " +
            $"({rec.LengthMeters:F0} m, refunded={refunded}, v{reverted.ParentVersion} -> v{reverted.PostVersion}).");

        string replyMsg = refunded
            ? string.Format(CultureInfo.InvariantCulture, "Your last road is torn up ({0:F0} m). Its materials are returned.", rec.LengthMeters)
            : string.Format(CultureInfo.InvariantCulture, "Your last road is torn up ({0:F0} m).", rec.LengthMeters);
        reply(true, replyMsg);
    }

    private static void OnClientPlayerUndoLastResult(ZRpc rpc, ZPackage package)
    {
        if (!IsFromServer(rpc)) return;
        try
        {
            bool ok = package.ReadBool();
            string msg = package.ReadString();
            Action<bool, string>? cb = s_pendingPlayerUndoCallback;
            s_pendingPlayerUndoCallback = null;
            if (cb != null)
                cb(ok, msg);
            else if (!string.IsNullOrEmpty(msg))
                Player.m_localPlayer?.Message(MessageHud.MessageType.Center, PlayerRoadClientPlanner.WrapCenterMessage(msg));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[PlayerRoadSync] Failed to read self-undo result: {ex.Message}");
        }
    }

    private static void BroadcastTerrainSync(int networkVersion, HashSet<Vector2s> affectedZones)
    {
        if (ZNet.instance == null || affectedZones.Count == 0) return;
        var pkg = new ZPackage();
        pkg.Write(networkVersion);
        pkg.Write(affectedZones.Count);
        foreach (Vector2s z in affectedZones)
        {
            pkg.Write((int)z.x);
            pkg.Write((int)z.y);
        }
        foreach (ZNetPeer peer in ZNet.instance.GetPeers())
        {
            if (peer?.m_rpc == null || !peer.IsReady() || !RpcHandlers.ValidatedPeers.Contains(peer.m_rpc)) continue;
            peer.m_rpc.Invoke(TerrainSyncRpc, pkg);
        }
    }

    private static void OnClientTerrainSync(ZRpc rpc, ZPackage package)
    {
        if (!IsFromServer(rpc)) return;
        try
        {
            int version = package.ReadInt();
            int count = package.ReadInt();
            if (count <= 0 || count > 512) return;
            s_pendingRemoteTerrainVersion = version;
            s_remoteTerrainHeldVersion = RoadSpatialGrid.RoadNetworkVersion;
            s_pendingRemoteTerrainReady = true;
            for (int i = 0; i < count; i++)
                s_pendingRemoteTerrainZones.Add(new Vector2s((short)package.ReadInt(), (short)package.ReadInt()));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug($"[PlayerRoadSync] Ignored malformed terrain sync: {ex.Message}");
        }
    }

    private static void EnqueueLocalTerrainZones(HashSet<Vector2s> affectedZones)
    {
        if (affectedZones.Count == 0) return;
        s_pendingLocalTerrainZones ??= new Queue<Vector2s>();
        s_pendingLocalTerrainSet ??= new HashSet<Vector2s>();
        if (s_pendingLocalTerrainZones.Count == 0)
        {
            s_totalLocalZonesToApply = 0;
            s_appliedLocalZones = 0;
        }
        Vector3 refPos = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero;
        var loaded = new List<(Vector2s zone, float distSq)>();
        foreach (Heightmap hm in Heightmap.GetAllHeightmaps())
        {
            if (hm == null) continue;
            Vector2s zone = ZoneSystem.GetZone(hm.transform.position);
            if (!affectedZones.Contains(zone) || s_pendingLocalTerrainSet.Contains(zone)) continue;
            float dx = hm.transform.position.x - refPos.x;
            float dz = hm.transform.position.z - refPos.z;
            loaded.Add((zone, dx * dx + dz * dz));
        }
        loaded.Sort((a, b) => a.distSq.CompareTo(b.distSq));
        for (int i = 0; i < loaded.Count; i++)
        {
            if (s_pendingLocalTerrainSet.Add(loaded[i].zone))
            {
                s_pendingLocalTerrainZones.Enqueue(loaded[i].zone);
                s_totalLocalZonesToApply++;
            }
        }
    }

    private static void TrackLocalStructureRollout()
    {
        int pendingPieces = StructureAppendQueue.TotalPendingPieces();
        if (pendingPieces <= 0) return;
        if (!s_drainingLocalStructures)
        {
            s_totalLocalStructurePieces = pendingPieces;
            s_appliedLocalStructurePieces = 0;
        }
        else
        {
            s_totalLocalStructurePieces = Math.Max(s_totalLocalStructurePieces, s_appliedLocalStructurePieces + pendingPieces);
        }
        s_drainingLocalStructures = true;
    }

    private static void DrainLocalTerrainZones()
    {
        if (s_pendingLocalTerrainZones != null && s_pendingLocalTerrainZones.Count > 0)
        {
            Vector2s zone = s_pendingLocalTerrainZones.Dequeue();
            s_pendingLocalTerrainSet?.Remove(zone);
            s_appliedLocalZones++;
            List<RoadSpatialGrid.RoadPoint> points = RoadSpatialGrid.GetRoadPointsInZone(zone);
            if (points.Count > 0)
            {
                Vector3 zonePos = ZoneSystem.GetZonePos(zone);
                TerrainComp? compiler = TerrainComp.FindTerrainCompiler(zonePos);
                if (compiler != null)
                    RoadTerrainModifier.OnTerrainCompilerReady(compiler);
                else
                    RoadTerrainModifier.OnZoneSpawned(zone, points);
            }
            ServerTerrainBake.ClearLoadedZoneForPlayerRoad(zone);
            return;
        }

        if (!s_drainingLocalStructures) return;

        int before = StructureAppendQueue.TotalPendingPieces();
        if (before <= 0)
        {
            s_drainingLocalStructures = false;
            s_appliedLocalStructurePieces = s_totalLocalStructurePieces;
            return;
        }

        // ManualRoadApplication places them; this counts them for the player's progress line.
        s_appliedLocalStructurePieces = Math.Max(0, s_totalLocalStructurePieces - before);
    }

    /// <summary>
    /// On a remote client, once RoadNetworkSync has delivered the updated road version (or any newer version after
    /// rapid consecutive commits), refreshes any loaded heightmaps owned by this client in the affected zones.
    /// </summary>
    private static void TryApplyPendingRemoteTerrain()
    {
        if (!s_pendingRemoteTerrainReady || s_pendingRemoteTerrainZones.Count == 0) return;
        int curVer = RoadSpatialGrid.RoadNetworkVersion;
        if (curVer == 0) return;
        // Until the network it was announced for, or a newer one, has arrived.
        if (curVer != s_pendingRemoteTerrainVersion && curVer == s_remoteTerrainHeldVersion) return;

        foreach (Heightmap hm in Heightmap.GetAllHeightmaps())
        {
            if (hm == null) continue;
            Vector2s zone = ZoneSystem.GetZone(hm.transform.position);
            if (!s_pendingRemoteTerrainZones.Contains(zone)) continue;
            TerrainComp? comp = TerrainComp.FindTerrainCompiler(hm.transform.position);
            if (comp != null && comp.m_nview != null && comp.m_nview.IsOwner())
            {
                List<RoadSpatialGrid.RoadPoint> pts = RoadSpatialGrid.GetRoadPointsInZone(zone);
                if (pts.Count > 0)
                    RoadTerrainModifier.ApplyRoadTerrainModsWithContext(zone, pts, hm, comp);
            }
        }
        s_pendingRemoteTerrainZones.Clear();
        s_pendingRemoteTerrainReady = false;
    }

    // ---- Server data collection & protection helpers ----

    private static bool HasRequiredCraftingStationOnServer(ZNetPeer? peer, PlayerRoadSettings settings, bool isLocalHost, bool isFreeBuild, Vector2? yardPosition = null)
    {
        if (!settings.RequireCraftingStation || isFreeBuild) return true;
        string req = PlayerRoadSettings.RequiredCraftingStationPrefab;
        Vector3 checkPos;
        if (yardPosition is Vector2 yp)
        {
            float y = WorldGenerator.instance != null
                ? RoadNetworkGenerator.GroundBeforeRoads(yp.x, yp.y, WorldGenerator.instance)
                : (Player.m_localPlayer != null ? Player.m_localPlayer.transform.position.y : 0f);
            checkPos = new Vector3(yp.x, y, yp.y);
        }
        else if (isLocalHost)
        {
            return Player.m_localPlayer == null || HoeRoadSurveyor.HasRequiredCraftingStation(Player.m_localPlayer, settings);
        }
        else if (peer == null)
        {
            return true;
        }
        else
        {
            checkPos = PeerPosition3D(peer);
        }

        if (CraftingStation.HaveBuildStationInRange("$" + req, checkPos) != null
            || CraftingStation.HaveBuildStationInRange(req, checkPos) != null)
            return true;
        if (isLocalHost)
            return false;

        if (ZDOMan.instance == null) return false;
        int reqHash = req.GetStableHashCode();
        float reachSq = ServerCraftingStationReach * ServerCraftingStationReach;
        Vector2s centerZone = ZoneSystem.GetZone(checkPos);
        var zdos = new List<ZDO>();
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                zdos.Clear();
                ZDOMan.instance.FindObjects(new Vector2s((short)(centerZone.x + dx), (short)(centerZone.y + dz)), zdos, new HashSet<ZoneSystem.SectorIndex>());
                for (int i = 0; i < zdos.Count; i++)
                {
                    if (zdos[i].GetPrefab() != reqHash) continue;
                    Vector3 d = zdos[i].GetPosition() - checkPos;
                    if (d.x * d.x + d.y * d.y + d.z * d.z <= reachSq)
                        return true;
                }
            }
        }
        return false;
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
        bool freeBuild = isLocalHost
            ? PlayerRoadFunding.IsFreeBuild(Player.m_localPlayer)
            : PlayerRoadFunding.IsFreeBuild(null);
        PlayerRoadSettings effectiveSettings = freeBuild
            ? (isLocalHost || isAdmin ? settings.ForFreeBuild() : settings.ForRemoteFreeBuild())
            : settings;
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
            playerId,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            footprints,
            crossings,
            stairs,
            walkOns,
            foreignZones,
            foreignWards,
            freeBuild: freeBuild && (isLocalHost || isAdmin));

        if (requestId == 0) return snap;
        return new PlayerRoadSnapshot
        {
            RequestId = requestId,
            NetworkVersion = snap.NetworkVersion,
            IslandKey = snap.IslandKey,
            IslandHasNetwork = snap.IslandHasNetwork,
            IslandIsStaging = snap.IslandIsStaging,
            Center = snap.Center,
            Radius = snap.Radius,
            Policy = snap.Policy,
            RemainingPlayerMeters = snap.RemainingPlayerMeters,
            RemainingIslandMeters = snap.RemainingIslandMeters,
            CooldownSecondsRemaining = snap.CooldownSecondsRemaining,
            AnonymousPoiCircles = snap.AnonymousPoiCircles,
            ExistingCrossings = snap.ExistingCrossings,
            ExistingStairRuns = snap.ExistingStairRuns,
            ExistingWalkOns = snap.ExistingWalkOns,
            ForeignProtectedZones = snap.ForeignProtectedZones,
            ForeignWardCircles = snap.ForeignWardCircles,
        };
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

    private static bool IsValidYardPlacementOnPlan(Vector2 yardPos, ManualRoads.Plan plan, WorldGenerator? world, float yardRadius = 0f)
    {
        if (plan == null) return false;
        for (int p = 0; p < plan.Paths.Count; p++)
        {
            if (PlayerRoadPolicy.IsValidYardPlacement(yardPos, plan.Paths[p].Points, world, out _, yardRadius))
                return true;
        }
        var pair = new Vector2[2];
        for (int i = 0; i < plan.Crossings.Count; i++)
        {
            RoadCrossing c = plan.Crossings[i];
            if (c.Invalid) continue;
            pair[0] = c.FromBank;
            pair[1] = c.ToBank;
            if (PlayerRoadPolicy.IsValidYardPlacement(yardPos, pair, world, out _, yardRadius))
                return true;
        }
        for (int i = 0; i < plan.Stairs.Count; i++)
        {
            RoadStairSpan st = plan.Stairs[i];
            if (st.Existing) continue;
            pair[0] = st.FromPoint;
            pair[1] = st.ToPoint;
            if (PlayerRoadPolicy.IsValidYardPlacement(yardPos, pair, world, out _, yardRadius))
                return true;
        }
        return false;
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
        Vector2? extraPoint = null)
    {
        hitPoint = null;
        HashSet<Vector2s> zonesToCheck = planZones;
        if (extraPoint is Vector2 ep)
        {
            Vector2s extraZone = ZoneSystem.GetZone(new Vector3(ep.x, 0f, ep.y));
            if (!planZones.Contains(extraZone))
            {
                zonesToCheck = new HashSet<Vector2s>(planZones) { extraZone };
            }
        }
        if (FindForeignZoneIn(zonesToCheck, requesterCreatorUid, out Vector2s foreignZone))
        {
            Vector3 zp = ZoneSystem.GetZonePos(foreignZone);
            hitPoint = new Vector2(zp.x, zp.z);
            return true;
        }

        // Collect live PrivateArea instances AND unloaded guard_stone ZDOs in a 1-zone halo around zonesToCheck.
        var wards = new List<AnonymousWardCircle>();
        CollectLoadedForeignWards(requesterCreatorUid, wards);
        if (ZDOMan.instance != null && zonesToCheck.Count > 0)
        {
            var halo = new HashSet<Vector2s>();
            foreach (Vector2s z in zonesToCheck)
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                        halo.Add(new Vector2s((short)(z.x + dx), (short)(z.y + dz)));

            var zdos = new List<ZDO>();
            foreach (Vector2s z in halo)
            {
                zdos.Clear();
                ZDOMan.instance.FindObjects(z, zdos, new HashSet<ZoneSystem.SectorIndex>());
                for (int i = 0; i < zdos.Count; i++)
                    TryAddUnloadedForeignWard(zdos[i], requesterCreatorUid, wards);
            }
        }

        if (wards.Count == 0) return false;
        for (int p = 0; p < plan.Paths.Count; p++)
        {
            List<Vector2> pts = plan.Paths[p].Points;
            for (int i = 1; i < pts.Count; i++)
            {
                if (SegmentHitsWard(pts[i - 1], pts[i], wards, out Vector2 wardHit))
                {
                    hitPoint = wardHit;
                    return true;
                }
            }
        }
        foreach (RoadCrossing c in plan.Crossings)
            if (!c.Invalid && SegmentHitsWard(c.FromBank, c.ToBank, wards, out Vector2 deckHit)) { hitPoint = deckHit; return true; }
        foreach (RoadStairSpan stair in plan.Stairs)
            if (!stair.Existing && SegmentHitsWard(stair.FromPoint, stair.ToPoint, wards, out Vector2 stairHit)) { hitPoint = stairHit; return true; }
        if (extraPoint is Vector2 checkPt && SegmentHitsWard(checkPt, checkPt, wards, out Vector2 extraWardHit))
        {
            hitPoint = extraWardHit;
            return true;
        }
        return false;
    }

    private static bool SegmentHitsWard(Vector2 a, Vector2 b, List<AnonymousWardCircle> wards, out Vector2 hit)
    {
        hit = default;
        Vector2 ab = b - a;
        float lenSq = ab.sqrMagnitude;
        for (int i = 0; i < wards.Count; i++)
        {
            AnonymousWardCircle w = wards[i];
            Vector2 c = new(w.X, w.Z);
            float t = lenSq < 0.0001f ? 0f : Mathf.Clamp01(Vector2.Dot(c - a, ab) / lenSq);
            Vector2 nearest = a + ab * t;
            if ((c - nearest).sqrMagnitude <= w.Radius * w.Radius)
            {
                hit = nearest;
                return true;
            }
        }
        return false;
    }

    private static bool FindForeignZoneIn(HashSet<Vector2s> zones, long requesterCreatorUid, out Vector2s foreignZone)
    {
        foreignZone = default;
        if (ZDOMan.instance == null || zones.Count == 0) return false;
        var zdos = new List<ZDO>();
        foreach (Vector2s zone in zones)
        {
            zdos.Clear();
            ZDOMan.instance.FindObjects(zone, zdos, new HashSet<ZoneSystem.SectorIndex>());
            for (int i = 0; i < zdos.Count; i++)
            {
                ZDO zdo = zdos[i];
                if (zdo.GetPrefab() == PlayerRoadConstructionYard.PrefabHash) continue;
                long creator = zdo.GetLong(ZDOVars.s_creator, 0L);
                if (creator != 0L)
                {
                    if (requesterCreatorUid == 0L || creator != requesterCreatorUid)
                    {
                        foreignZone = zone;
                        return true;
                    }
                    continue;
                }
                if (zdo.GetPrefab() == RoadTerrainModifier.TerrainCompilerPrefabHash
                    && PlayerChanges.CompilerIsPlayers(zone)
                    && !PlayerRoadConstructionYard.IsYardOnlyOrEmptyTerrainComp(zdo))
                {
                    foreignZone = zone;
                    return true;
                }
            }
        }
        return false;
    }

    internal static void CollectPlayerZonesAndWardsInBounds(
        long requesterCreatorUid,
        Vector2 minWorld,
        Vector2 maxWorld,
        out HashSet<Vector2s> foreignZones,
        out HashSet<Vector2s> ownZones,
        out List<Vector2> ownStructurePositions,
        out List<AnonymousWardCircle> foreignWards)
    {
        foreignZones = new HashSet<Vector2s>();
        ownZones = new HashSet<Vector2s>();
        ownStructurePositions = new List<Vector2>();
        foreignWards = new List<AnonymousWardCircle>();
        var ownPosCells = new HashSet<(int x, int z)>();

        if (ZDOMan.instance != null)
        {
            Vector2s low = ZoneSystem.GetZone(new Vector3(minWorld.x, 0f, minWorld.y));
            Vector2s high = ZoneSystem.GetZone(new Vector3(maxWorld.x, 0f, maxWorld.y));
            var zdos = new List<ZDO>();
            for (int zy = low.y; zy <= high.y; zy++)
            {
                for (int zx = low.x; zx <= high.x; zx++)
                {
                    var zone = new Vector2s((short)zx, (short)zy);
                    zdos.Clear();
                    ZDOMan.instance.FindObjects(zone, zdos, new HashSet<ZoneSystem.SectorIndex>());
                    for (int i = 0; i < zdos.Count; i++)
                    {
                        ZDO zdo = zdos[i];
                        int prefab = zdo.GetPrefab();
                        if (prefab == PlayerRoadConstructionYard.PrefabHash) continue;
                        if (prefab == GuardStonePrefabHash)
                            TryAddUnloadedForeignWard(zdo, requesterCreatorUid, foreignWards);

                        PlayerRoadVerifier.ClassifyPlayerBuildZdo(
                            zdo,
                            requesterCreatorUid,
                            PlayerRoadConstructionYard.PrefabHash,
                            RoadTerrainModifier.TerrainCompilerPrefabHash,
                            () => PlayerChanges.CompilerIsPlayers(zone) && !PlayerRoadConstructionYard.IsYardOnlyOrEmptyTerrainComp(zdo),
                            out bool isOwnStructure,
                            out bool isForeignBuild);

                        if (isOwnStructure)
                        {
                            ownZones.Add(zone);
                            Vector3 p = zdo.GetPosition();
                            if (ownPosCells.Add((Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.z))))
                                ownStructurePositions.Add(new Vector2(p.x, p.z));
                        }
                        else if (isForeignBuild)
                        {
                            foreignZones.Add(zone);
                        }
                    }
                }
            }
            // If a zone has both own and foreign pieces, foreign protection wins.
            ownZones.ExceptWith(foreignZones);
        }

        CollectLoadedForeignWards(requesterCreatorUid, foreignWards);
    }

    private static void CollectLoadedForeignWards(long requesterCreatorUid, List<AnonymousWardCircle> into)
    {
        if (PrivateArea.m_allAreas == null) return;
        foreach (PrivateArea area in PrivateArea.m_allAreas)
        {
            if (area == null || !area.IsEnabled()) continue;
            bool permitted = requesterCreatorUid != 0L && (area.IsPermitted(requesterCreatorUid)
                || (area.m_piece != null && area.m_piece.GetCreator() == requesterCreatorUid));
            if (permitted) continue;
            Vector3 p = area.transform.position;
            into.Add(new AnonymousWardCircle(p.x, p.z, area.m_radius + PlayerRoadPolicy.ForeignWardBuffer));
        }
    }

    /// <summary>Inspects a <c>guard_stone</c> ZDO directly so active wards in unloaded server zones are enforced too.</summary>
    private static void TryAddUnloadedForeignWard(ZDO zdo, long requesterCreatorUid, List<AnonymousWardCircle> into)
    {
        if (zdo.GetPrefab() != GuardStonePrefabHash) return;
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
        Vector3 p = zdo.GetPosition();
        float radius = DefaultWardRadius + PlayerRoadPolicy.ForeignWardBuffer;
        // Avoid adding an exact duplicate if already collected from PrivateArea.m_allAreas.
        for (int i = 0; i < into.Count; i++)
        {
            float dx = into[i].X - p.x;
            float dz = into[i].Z - p.z;
            if (dx * dx + dz * dz < 0.25f) return;
        }
        into.Add(new AnonymousWardCircle(p.x, p.z, radius));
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
        ZRpc? serverRpc = ZNet.instance?.GetServerRPC();
        if (serverRpc == null)
        {
            Console.instance?.AddString("Undo failed: not connected to server.");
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

            ManualRoadCommands.RunUndoOnServer(words, callerPos, lines.Add);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lines.Add($"Undo failed: {ex.Message}");
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogWarning($"[UNDO] Remote admin request from {identity.SocketHostName} failed: {ex.Message}");
        }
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
        return new()
        {
            RequestId = requestId,
            Accepted = false,
            ConstructionYardPlaced = false,
            RefusalCode = refusal.Code,
            Message = refusal.Message,
            RefusalPoint = refusal.RefusalPoint,
        };
    }
}
