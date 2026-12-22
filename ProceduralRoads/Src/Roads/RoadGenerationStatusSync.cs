using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Captures live local generation status on the server/host and serves on-demand status snapshots to modded clients
/// over <see cref="ZRoutedRpc"/> (only while a client opens the F2 menu or runs <c>road_status</c>/<c>road_staged</c>/<c>road_progress</c>;
/// zero network traffic while F2 is closed).
/// </summary>
internal static class RoadGenerationStatusSync
{
    private const string RequestRpc = "ProceduralRoads.GenStatus.Request1";
    private const string DataRpc = "ProceduralRoads.GenStatus.Data1";
    private const float ClientPollIntervalSeconds = 2.0f;
    private const float ServerPeerMinIntervalSeconds = 1.0f;

    private static ZNet? s_session;
    private static ZRoutedRpc? s_rpc;
    private static RoadGenerationStatusSnapshot? s_remoteSnapshot;
    private static float s_lastRequestTime = -10f;
    private static float s_lastReceivedTime = -10f;
    private static readonly Dictionary<long, float> s_peerLastServed = new();
    private static readonly List<Action<RoadGenerationStatusSnapshot>> s_pendingConsoleCallbacks = new();

    /// <summary>Latest remote snapshot received from the server (null on host or before first reply).</summary>
    internal static RoadGenerationStatusSnapshot? RemoteSnapshot => s_remoteSnapshot;

    /// <summary>Called once a frame from <see cref="ProceduralRoadsPlugin.Update"/> to register RPCs on session start and reset on unload.</summary>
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
        }
        if (ZRoutedRpc.instance == null) return;
        if (!ReferenceEquals(s_rpc, ZRoutedRpc.instance))
        {
            s_rpc = ZRoutedRpc.instance;
            s_rpc.Register<ZPackage>(RequestRpc, OnServerRequest);
            s_rpc.Register<ZPackage>(DataRpc, OnClientData);
        }
    }

    internal static void Reset()
    {
        s_session = null;
        s_rpc = null;
        s_remoteSnapshot = null;
        s_lastRequestTime = -10f;
        s_lastReceivedTime = -10f;
        s_peerLastServed.Clear();
        s_pendingConsoleCallbacks.Clear();
    }

    /// <summary>Returns the current local snapshot on host/server, or the cached server snapshot (triggering a rate-limited refresh) on a remote client.</summary>
    internal static RoadGenerationStatusSnapshot GetForF2Panel()
    {
        if (RoadLifecycleManager.HoldsTheNetwork)
            return CaptureLocal();

        if (Time.unscaledTime - s_lastRequestTime >= ClientPollIntervalSeconds)
            RequestFromServer(onReply: null);

        if (s_remoteSnapshot != null)
            return s_remoteSnapshot;

        return BuildClientFallbackSnapshot();
    }

    /// <summary>Fetches a fresh server snapshot for console commands on a remote client (or invokes immediately on host/server).</summary>
    internal static void RequestForConsole(Action<RoadGenerationStatusSnapshot> onReady)
    {
        if (RoadLifecycleManager.HoldsTheNetwork)
        {
            onReady(CaptureLocal());
            return;
        }
        if (s_rpc == null || ZNet.instance == null)
        {
            onReady(BuildClientFallbackSnapshot());
            return;
        }
        RequestFromServer(onReady);
    }

    private static void RequestFromServer(Action<RoadGenerationStatusSnapshot>? onReply)
    {
        if (onReply != null) s_pendingConsoleCallbacks.Add(onReply);
        if (s_rpc == null || ZNet.instance == null) return;
        s_lastRequestTime = Time.unscaledTime;
        long serverId = s_rpc.GetServerPeerID();
        s_rpc.InvokeRoutedRPC(serverId, RequestRpc, new ZPackage());
    }

    private static void OnServerRequest(long sender, ZPackage _)
    {
        if (!RoadLifecycleManager.HoldsTheNetwork || s_rpc == null) return;
        float now = Time.unscaledTime;
        if (s_peerLastServed.TryGetValue(sender, out float last) && (now - last) < ServerPeerMinIntervalSeconds)
            return;
        s_peerLastServed[sender] = now;
        try
        {
            byte[] bytes = CaptureLocal().Serialize();
            var pkg = new ZPackage();
            pkg.Write(bytes);
            s_rpc.InvokeRoutedRPC(sender, DataRpc, pkg);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug($"[RoadGenerationStatusSync] Failed to serialize status: {ex.Message}");
        }
    }

    private static void OnClientData(long sender, ZPackage pkg)
    {
        if (RoadLifecycleManager.HoldsTheNetwork || s_rpc == null) return;
        if (sender != s_rpc.GetServerPeerID()) return;
        try
        {
            byte[] bytes = pkg.ReadByteArray();
            RoadGenerationStatusSnapshot snap = RoadGenerationStatusSnapshot.Deserialize(bytes, markRemote: true);
            s_remoteSnapshot = snap;
            s_lastReceivedTime = Time.unscaledTime;
            if (s_pendingConsoleCallbacks.Count > 0)
            {
                var callbacks = new List<Action<RoadGenerationStatusSnapshot>>(s_pendingConsoleCallbacks);
                s_pendingConsoleCallbacks.Clear();
                for (int i = 0; i < callbacks.Count; i++)
                    callbacks[i](snap);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug($"[RoadGenerationStatusSync] Failed to read server status: {ex.Message}");
        }
    }

    private static RoadGenerationStatusSnapshot BuildClientFallbackSnapshot()
    {
        bool hasNet = RoadLifecycleManager.HasNetwork;
        double km = RoadSpatialGrid.SnapshotTotalKilometres() ?? 0;
        return new RoadGenerationStatusSnapshot
        {
            Kind = hasNet ? RoadGenerationStatusKind.Complete : RoadGenerationStatusKind.NoNetwork,
            Phase = hasNet ? "Complete" : "Idle",
            FromRemoteServer = true,
            NetworkKilometres = km,
            NetworkVersion = RoadSpatialGrid.RoadNetworkVersion,
            ProcessMemoryBytes = GenerationMemory.MachineMemory.Held(),
            AvailableMemoryBytes = GenerationMemory.AvailableBytes(),
        };
    }

    /// <summary>Captures an authoritative live status snapshot on the peer that owns the road network (host or dedicated server).</summary>
    internal static RoadGenerationStatusSnapshot CaptureLocal()
    {
        double km = RoadSpatialGrid.SnapshotTotalKilometres() ?? 0;
        int netVersion = RoadSpatialGrid.RoadNetworkVersion;
        long? procMem = GenerationMemory.MachineMemory.Held();
        long? availMem = GenerationMemory.AvailableBytes();
        var (bakeDone, bakeTotal, bakePending, bakePaused, _) = ServerTerrainBake.ProgressSummary();
        var (bgWorkers, bgMaxWorkers, _) = RoadParallel.BackgroundWorkerStats();

        // 1. Foreground initial or operator generation holding the world.
        if (RoadLifecycleManager.IsGenerating)
        {
            RoadGenerationProgress p = RoadLifecycleManager.Progress;
            var active = BuildActiveIslandsFromRows(p.ActiveIslands, pausingLookup: null);
            return new RoadGenerationStatusSnapshot
            {
                Kind = RoadGenerationStatusKind.Generating,
                Phase = p.Phase,
                TotalIslands = p.Total,
                CompletedIslands = p.Completed,
                LeftIslands = Math.Max(0, p.Total - p.Completed),
                FailedIslands = p.Failed,
                NetworkKilometres = p.TotalKilometres ?? km,
                NetworkVersion = netVersion,
                SessionElapsedSeconds = p.ElapsedSeconds,
                SessionCompletedIslands = p.Completed,
                SessionCompletedSecondsSum = p.ElapsedSeconds,
                ActiveWorkers = active.Count,
                MaxWorkers = RoadParallel.IslandWorkers,
                ProcessMemoryBytes = procMem,
                AvailableMemoryBytes = availMem,
                BakeDoneZones = bakeDone,
                BakeTotalZones = bakeTotal,
                BakePendingZones = bakePending,
                BakePaused = bakePaused,
                ActiveIslands = active,
            };
        }

        // 2. Saved staged queue preparing to resume.
        if (StagedIslands.ResumeStage is string resumeStage)
        {
            return new RoadGenerationStatusSnapshot
            {
                Kind = RoadGenerationStatusKind.StagedPreparing,
                Phase = "Preparing",
                LeftIslands = StagedIslands.ResumeLeft,
                NetworkKilometres = km,
                NetworkVersion = netVersion,
                SessionElapsedSeconds = StagedIslands.SessionElapsedSeconds,
                ActiveWorkers = bgWorkers,
                MaxWorkers = bgMaxWorkers,
                ProcessMemoryBytes = procMem,
                AvailableMemoryBytes = availMem,
                BakeDoneZones = bakeDone,
                BakeTotalZones = bakeTotal,
                BakePendingZones = bakePending,
                BakePaused = bakePaused,
                ResumeStage = resumeStage,
            };
        }

        // 3. Background staged generation actively running while players play.
        if (StagedIslands.Counts is { } counts)
        {
            List<(int Tag, double ElapsedSeconds, bool PausingForManual)> building = StagedIslands.BuildingSummary();
            var pausingByTag = new Dictionary<int, (double Elapsed, bool Pausing)>(building.Count);
            for (int i = 0; i < building.Count; i++)
                pausingByTag[building[i].Tag] = (building[i].ElapsedSeconds, building[i].PausingForManual);

            var activeRows = new List<RoadIslandProgress>();
            foreach (RoadIslandProgress row in StagedIslands.Rows)
                if (row.Active && row.Assignment > 0) activeRows.Add(row);

            List<ActiveIslandStatus> active = BuildActiveIslandsFromRows(activeRows, pausingByTag);
            // Include any running attempt that hasn't claimed an activity row yet.
            for (int i = 0; i < building.Count; i++)
            {
                int tag = building[i].Tag;
                bool seen = false;
                for (int j = 0; j < active.Count; j++)
                    if (active[j].IslandNumber == tag) { seen = true; break; }
                if (!seen)
                {
                    active.Add(new ActiveIslandStatus(
                        tag, "Starting", 0, 0, 0, 0, 0, 0, 0, 0,
                        building[i].ElapsedSeconds, null, 0, background: true,
                        pausingForManual: building[i].PausingForManual));
                }
            }
            active.Sort((a, b) => a.IslandNumber.CompareTo(b.IslandNumber));

            return new RoadGenerationStatusSnapshot
            {
                Kind = RoadGenerationStatusKind.StagedBackground,
                Phase = "Staged",
                TotalIslands = counts.Total,
                CompletedIslands = counts.Finished,
                LeftIslands = counts.Left,
                FailedIslands = counts.Failed,
                NetworkKilometres = km,
                NetworkVersion = netVersion,
                SessionElapsedSeconds = StagedIslands.SessionElapsedSeconds,
                SessionCompletedIslands = StagedIslands.SessionCompletedIslands,
                SessionCompletedSecondsSum = StagedIslands.SessionCompletedSecondsSum,
                ActiveWorkers = bgWorkers,
                MaxWorkers = bgMaxWorkers,
                PausedForFps = RoadParallel.Paused,
                HeldForMemory = StagedIslands.HeldForMemory,
                PausedForManualRoad = ManualRoads.Busy,
                CheckpointStalled = CheckpointWriter.Stalled != null,
                WaitingForPlayersCount = StagedIslands.HeldForPlayersCount,
                ProcessMemoryBytes = procMem,
                AvailableMemoryBytes = availMem,
                BakeDoneZones = bakeDone,
                BakeTotalZones = bakeTotal,
                BakePendingZones = bakePending,
                BakePaused = bakePaused,
                ActiveIslands = active,
            };
        }

        // 4. Complete or NoNetwork.
        bool hasNetwork = RoadLifecycleManager.HasNetwork;
        int lastTotal = StagedIslands.LastKnownTotalIslands;
        int lastFailed = StagedIslands.LastKnownFailedIslands;
        return new RoadGenerationStatusSnapshot
        {
            Kind = hasNetwork ? RoadGenerationStatusKind.Complete : RoadGenerationStatusKind.NoNetwork,
            Phase = hasNetwork ? "Complete" : "Idle",
            TotalIslands = lastTotal,
            CompletedIslands = lastTotal,
            LeftIslands = 0,
            FailedIslands = lastFailed,
            NetworkKilometres = km,
            NetworkVersion = netVersion,
            ProcessMemoryBytes = procMem,
            AvailableMemoryBytes = availMem,
            BakeDoneZones = bakeDone,
            BakeTotalZones = bakeTotal,
            BakePendingZones = bakePending,
            BakePaused = bakePaused,
        };
    }

    private static List<ActiveIslandStatus> BuildActiveIslandsFromRows(
        IReadOnlyList<RoadIslandProgress> rows,
        Dictionary<int, (double Elapsed, bool Pausing)>? pausingLookup)
    {
        var list = new List<ActiveIslandStatus>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            RoadIslandProgress r = rows[i];
            double elapsed = r.IslandSeconds;
            bool pausing = false;
            if (pausingLookup != null && pausingLookup.TryGetValue(r.Island, out var info))
            {
                if (info.Elapsed > elapsed) elapsed = info.Elapsed;
                pausing = info.Pausing;
            }
            list.Add(new ActiveIslandStatus(
                r.Island,
                r.Stage,
                r.Processed,
                r.Destinations,
                r.Reached,
                r.PricesCompleted,
                r.PricesTotal,
                r.Kilometres,
                r.Bridges,
                r.Staircases,
                elapsed,
                r.Destination,
                r.DestinationMetres,
                r.Background,
                pausing));
        }
        return list;
    }
}
