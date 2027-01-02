using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The supported "Bridges to Be Built" API for quest, bounty and companion mods.
/// Read queries answer on both server and synced clients from the same read-only copy, on any thread; mutations and
/// player-bridge evaluation are server/host-only and main thread only, and return false with an actionable <c>reason</c>
/// (<c>summary</c> for evaluation) on a client or off the main thread. A mutation names a non-empty owner mod GUID and is
/// refused on a job another owner claimed.
/// Bind by reflection and check <see cref="ApiVersion"/>: any change to a member's meaning or signature changes the version.
/// </summary>
public static class RoadBridgeJobsApi
{
    /// <summary>1: initial bridge jobs contract. Changes on any change of member meaning or signature.</summary>
    public const int ApiVersion = 1;

    /// <summary>The longest owner, assignee or completer id a mutation takes; a longer one is refused with a reason.</summary>
    public const int MaxTextLength = BridgeJobRegistry.MaxStringLength;

    /// <summary>The road network version (<see cref="RoadSpatialGrid.RoadNetworkVersion"/>) currently in hand.</summary>
    public static int NetworkVersion => RoadSpatialGrid.RoadNetworkVersion;

    /// <summary>True when the network in hand on this peer has bridge jobs enabled or keeps any bridge job (a completed or
    /// restored bridge is still answered for when the setting is off); false with no network, or with jobs off and none kept.</summary>
    public static bool Ready => BridgeJobRegistry.Ready;

    /// <summary>Changes whenever any answer here changes: network load, regeneration, staged publication, or a status change.</summary>
    public static int Revision => BridgeJobRegistry.Revision;

    /// <summary>
    /// Raised whenever the bridge job registry changes (generation, staged publish, load, reset, status transition, or client sync).
    /// Safe to bind via reflection (<c>EventInfo.AddEventHandler(null, handler)</c>) or direct reference.
    /// </summary>
    public static event Action? JobsChanged;

    internal static void NotifyJobsChanged()
    {
        Action? handlers = JobsChanged;
        if (handlers == null) return;
        foreach (Delegate d in handlers.GetInvocationList())
        {
            try { ((Action)d)(); }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogError("[BRIDGEJOBS] RoadBridgeJobsApi.JobsChanged listener failed: " + e);
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="position"/> lies inside any uncompleted (<c>open</c> or <c>claimed</c>) bridge job's
    /// crossing corridor expanded by <paramref name="extraPadding"/> metres.
    /// Uses the one <see cref="BridgeJobEvaluator.IsInCorridor"/> owner.
    /// </summary>
    public static bool IsPointInUncompletedJobCorridor(Vector3 position, float extraPadding)
    {
        if (!BridgeJobRegistry.HasActiveJobs || !BridgeJobRegistry.HasUncompletedJobs) return false;
        BridgeJobRecord[] records = BridgeJobRegistry.SnapshotArray();
        Vector2 pos2 = new(position.x, position.z);
        for (int i = 0; i < records.Length; i++)
        {
            BridgeJobRecord rec = records[i];
            if (!rec.IsUncompleted) continue;
            if (BridgeJobEvaluator.IsInCorridor(rec.FromBank2D, rec.ToBank2D, pos2, extraPadding))
                return true;
        }
        return false;
    }

    /// <summary>Job ids in a stable world order; empty when not ready.</summary>
    public static IList<string> GetJobIds() => BridgeJobRegistry.GetJobIds();

    /// <summary>Geometry and classification of one job.</summary>
    public static bool TryGetJob(
        string jobId,
        out Vector3 center,
        out Vector3 fromBank,
        out Vector3 toBank,
        out float spanMeters,
        out float deckHeight,
        out int biome,
        out string crossingType,
        out string kit,
        out int priority)
    {
        if (BridgeJobRegistry.TryGet(jobId, out BridgeJobRecord? rec) && rec != null)
        {
            center = rec.Center;
            fromBank = rec.FromBank;
            toBank = rec.ToBank;
            spanMeters = rec.SpanMeters;
            deckHeight = rec.DeckHeight;
            biome = rec.Biome;
            crossingType = rec.CrossingType;
            kit = rec.Kit;
            priority = rec.Priority;
            return true;
        }
        center = fromBank = toBank = default;
        spanMeters = deckHeight = 0f;
        biome = 0;
        crossingType = kit = "";
        priority = 0;
        return false;
    }

    /// <summary>Flat-scalar geometry and classification of one job (no Unity struct parameters).</summary>
    public static bool TryGetJobDetails(
        string jobId,
        out float centerX,
        out float centerY,
        out float centerZ,
        out float fromX,
        out float fromY,
        out float fromZ,
        out float toX,
        out float toY,
        out float toZ,
        out float spanMeters,
        out float deckHeight,
        out int biome,
        out string crossingType,
        out string kit,
        out int priority)
    {
        if (TryGetJob(jobId, out Vector3 c, out Vector3 f, out Vector3 t, out spanMeters, out deckHeight,
                out biome, out crossingType, out kit, out priority))
        {
            centerX = c.x; centerY = c.y; centerZ = c.z;
            fromX = f.x; fromY = f.y; fromZ = f.z;
            toX = t.x; toY = t.y; toZ = t.z;
            return true;
        }
        centerX = centerY = centerZ = fromX = fromY = fromZ = toX = toY = toZ = 0f;
        return false;
    }

    /// <summary>Lifecycle state and the claiming mod's opaque data.</summary>
    public static bool TryGetJobStatus(
        string jobId,
        out string status,
        out string ownerModGuid,
        out string assigneeId,
        out double changedWorldTime)
    {
        if (BridgeJobRegistry.TryGet(jobId, out BridgeJobRecord? rec) && rec != null)
        {
            status = BridgeJobRegistry.StatusToken(rec.Status);
            ownerModGuid = rec.OwnerModGuid;
            assigneeId = rec.AssigneeId;
            changedWorldTime = rec.ChangedWorldTime;
            return true;
        }
        status = ownerModGuid = assigneeId = "";
        changedWorldTime = 0.0;
        return false;
    }

    /// <summary>Nearest job within <paramref name="radiusMeters"/> across; <paramref name="statusFilter"/> empty/null for any status.</summary>
    public static bool TryFindNearestJob(
        Vector3 position,
        float radiusMeters,
        string statusFilter,
        out string jobId,
        out Vector3 center,
        out float distanceMeters)
    {
        jobId = "";
        center = default;
        distanceMeters = 0f;
        if (!Ready || !(radiusMeters > 0f)) return false;

        bool filterStatus = !string.IsNullOrWhiteSpace(statusFilter);
        BridgeJobStatus wantedStatus = BridgeJobStatus.Open;
        if (filterStatus && !BridgeJobRegistry.TryParseStatus(statusFilter, out wantedStatus))
            return false;

        List<BridgeJobRecord> records = BridgeJobRegistry.Snapshot();
        Vector2 pos2 = new(position.x, position.z);
        float bestSq = radiusMeters * radiusMeters;
        BridgeJobRecord? best = null;
        for (int i = 0; i < records.Count; i++)
        {
            BridgeJobRecord rec = records[i];
            if (filterStatus && rec.Status != wantedStatus) continue;
            float dSq = (rec.Center2D - pos2).sqrMagnitude;
            if (dSq <= bestSq && (best == null || dSq < bestSq))
            {
                bestSq = dSq;
                best = rec;
            }
        }
        if (best == null) return false;
        jobId = best.JobId;
        center = best.Center;
        distanceMeters = Mathf.Sqrt(bestSq);
        return true;
    }

    /// <summary>
    /// Open or claimed bridge jobs whose restoration/completion would join the two routes' connected components
    /// (shortest-path BFS over component adjacency induced by uncompleted bridge jobs).
    /// Returns false if not ready, topology is unavailable, either route is invalid/stale, or no bridge jobs connect them.
    /// Returns true with an empty list when the two routes are already connected.
    /// </summary>
    public static bool TryGetBlockingJobs(string firstRouteId, string secondRouteId, out IList<string> blockingJobIds)
    {
        blockingJobIds = Array.Empty<string>();
        RoadTopology? topology = RoadTopologyService.Current;
        if (topology == null) return false;
        return TryGetBlockingJobsOn(topology, BridgeJobRegistry.UncompletedSnapshot(), firstRouteId, secondRouteId, out blockingJobIds);
    }

    /// <summary>Pure BFS core of <see cref="TryGetBlockingJobs"/> over a supplied topology and uncompleted job list.</summary>
    internal static bool TryGetBlockingJobsOn(
        RoadTopology topology,
        IReadOnlyList<BridgeJobRecord> uncompletedJobs,
        string firstRouteId,
        string secondRouteId,
        out IList<string> blockingJobIds)
    {
        blockingJobIds = Array.Empty<string>();
        if (topology == null
            || !topology.TryGetComponent(firstRouteId, out int startComp)
            || !topology.TryGetComponent(secondRouteId, out int goalComp))
            return false;

        if (startComp == goalComp)
            return true;

        if (uncompletedJobs.Count == 0)
            return false;

        float searchRadius = Mathf.Max(topology.Reach, RoadRide.Reach);
        float fallbackRadius = searchRadius + 2f;
        var adj = new Dictionary<int, List<(int nextComp, string jobId)>>();

        // Sort deterministically so BFS tie-breaking is identical on server and every client.
        var ordered = new List<BridgeJobRecord>(uncompletedJobs);
        ordered.Sort(BridgeJobRecord.CompareCanonical);

        for (int i = 0; i < ordered.Count; i++)
        {
            BridgeJobRecord job = ordered[i];
            if (!job.IsUncompleted) continue;
            int compA = topology.ComponentNear(job.FromBank2D, searchRadius);
            if (compA < 0) compA = topology.ComponentNear(job.FromBank2D, fallbackRadius);
            int compB = topology.ComponentNear(job.ToBank2D, searchRadius);
            if (compB < 0) compB = topology.ComponentNear(job.ToBank2D, fallbackRadius);
            if (compA < 0 || compB < 0 || compA == compB) continue;

            if (!adj.TryGetValue(compA, out var listA)) adj[compA] = listA = new List<(int, string)>();
            listA.Add((compB, job.JobId));
            if (!adj.TryGetValue(compB, out var listB)) adj[compB] = listB = new List<(int, string)>();
            listB.Add((compA, job.JobId));
        }

        if (!adj.ContainsKey(startComp))
            return false;

        var queue = new Queue<int>();
        var parent = new Dictionary<int, (int prevComp, string jobId)>();
        var visited = new HashSet<int> { startComp };
        queue.Enqueue(startComp);

        while (queue.Count > 0)
        {
            int current = queue.Dequeue();
            if (!adj.TryGetValue(current, out var edges)) continue;
            for (int i = 0; i < edges.Count; i++)
            {
                (int next, string jobId) = edges[i];
                if (!visited.Add(next)) continue;
                parent[next] = (current, jobId);
                if (next == goalComp)
                {
                    var path = new List<string>();
                    int cursor = goalComp;
                    while (cursor != startComp)
                    {
                        var step = parent[cursor];
                        path.Add(step.jobId);
                        cursor = step.prevComp;
                    }
                    path.Reverse();
                    blockingJobIds = path;
                    return true;
                }
                queue.Enqueue(next);
            }
        }

        return false;
    }

    /// <summary>Why a main-thread-only member refuses here: null on the main thread.</summary>
    private static string? OffMainThread(string member) =>
        AnyThreadLog.OnMainThread ? null : $"RoadBridgeJobsApi.{member} is main thread only";

    /// <summary>open -&gt; claimed. Idempotent for the same owner and assignee. <paramref name="ownerModGuid"/> and
    /// <paramref name="assigneeId"/> are required, each at most <see cref="MaxTextLength"/> characters. A claimed job is its
    /// claimer's to complete (<see cref="TryCompleteJob"/>): with <c>BridgeJobsAutoComplete</c> on, Procedural Roads completes
    /// only open jobs, so a claimed job waits for its claimer, or for the claim to be released (<see cref="TryAbandonJob"/>),
    /// after which a finished bridge completes on its own. Server/host only; main thread only (false with a reason elsewhere).</summary>
    public static bool TryClaimJob(string jobId, string ownerModGuid, string assigneeId, out string reason)
    {
        if (OffMainThread(nameof(TryClaimJob)) is string off) { reason = off; return false; }
        return BridgeJobRegistry.TryClaim(jobId, ownerModGuid, assigneeId, out reason);
    }

    /// <summary>claimed -&gt; open (abandoned or expired), by the owner that claimed it (<paramref name="ownerModGuid"/> required).
    /// Server/host only; main thread only (false with a reason elsewhere).</summary>
    public static bool TryAbandonJob(string jobId, string ownerModGuid, out string reason)
    {
        if (OffMainThread(nameof(TryAbandonJob)) is string off) { reason = off; return false; }
        return BridgeJobRegistry.TryAbandon(jobId, ownerModGuid, out reason);
    }

    /// <summary>open|claimed -&gt; completed (player-built): the crossing links in the road topology and no ruin is laid there.
    /// <paramref name="ownerModGuid"/> is required, and a job another owner claimed is refused. The server's monitor reopens a
    /// completed job whose player bridge is later destroyed. Server/host only; main thread only (false with a reason elsewhere).</summary>
    public static bool TryCompleteJob(string jobId, string ownerModGuid, string completedById, out string reason)
    {
        if (OffMainThread(nameof(TryCompleteJob)) is string off) { reason = off; return false; }
        return BridgeJobRegistry.TryComplete(jobId, ownerModGuid, completedById, out reason);
    }

    /// <summary>
    /// open|claimed -&gt; restored: lays the pieces the ruin lacks from the complete bridge plan.
    /// Refuses where player pieces stand in the span unless <paramref name="forceClear"/> is true, which still removes
    /// only Procedural Roads' own pieces and never touches player pieces. <paramref name="ownerModGuid"/> is required, and a job
    /// another owner claimed is refused before any piece is laid. Server/host only; main thread only (false with a reason elsewhere).
    /// </summary>
    public static bool TryRestoreBridge(string jobId, string ownerModGuid, bool forceClear, out string reason)
    {
        if (OffMainThread(nameof(TryRestoreBridge)) is string off) { reason = off; return false; }
        return BridgeJobEvaluator.TryRestoreBridgeLive(jobId, ownerModGuid, forceClear, out reason);
    }

    /// <summary>
    /// Checks the player pieces across the job's span. Needs the crossing's zones loaded. Server/host only; main thread only.
    /// </summary>
    public static bool TryEvaluatePlayerBridge(
        string jobId,
        out bool meetsDefaultSpec,
        out float spanCoverage,
        out int playerPieceCount,
        out float minDeckAboveWater,
        out string summary) =>
        TryInspectBridge(jobId, out meetsDefaultSpec, out spanCoverage, out playerPieceCount, out minDeckAboveWater,
            out summary, out _, out _, out _);

    /// <summary>
    /// Checks the player pieces across the job's span and returns world-space midpoints of failed slices.
    /// Needs the crossing's zones loaded. Server/host only; main thread only (false with the reason in <c>summary</c> elsewhere).
    /// </summary>
    public static bool TryEvaluatePlayerBridgeWithPoints(
        string jobId,
        out bool meetsDefaultSpec,
        out float spanCoverage,
        out int playerPieceCount,
        out float minDeckAboveWater,
        out string summary,
        out Vector3[] failedPoints) =>
        TryInspectBridge(jobId, out meetsDefaultSpec, out spanCoverage, out playerPieceCount, out minDeckAboveWater,
            out summary, out failedPoints, out _, out _);

    /// <summary>
    /// Checks the player pieces across the job's span and returns detailed inspection data for companion UIs:
    /// failed slice midpoints, contiguous failed-section endpoint pairs <c>[start0, end0, ...]</c> (a hole's ends on the
    /// edges of the deck standing either side of it, so the distance between them is the hole's length), and a failed-rule
    /// bitmask (bit 0: gap/step, bit 1: narrow width, bit 2: below water, bit 3: low headroom, bit 4: buried in the ground,
    /// bit 5: not where the job expects its deck: to the side, in height, or turned). Needs the crossing's zones loaded, and
    /// returns false while the pieces pass but the ground over the crossing cannot be read yet (asked again later).
    /// Server/host only; main thread only (false with the reason in <c>summary</c> elsewhere).
    /// </summary>
    public static bool TryInspectBridge(
        string jobId,
        out bool meetsDefaultSpec,
        out float spanCoverage,
        out int playerPieceCount,
        out float minDeckAboveWater,
        out string summary,
        out Vector3[] failedPoints,
        out Vector3[] missingEndpoints,
        out int failedRules)
    {
        meetsDefaultSpec = false;
        spanCoverage = 0f;
        playerPieceCount = 0;
        minDeckAboveWater = 0f;
        summary = "";
        failedPoints = Array.Empty<Vector3>();
        missingEndpoints = Array.Empty<Vector3>();
        failedRules = 0;

        if (OffMainThread(nameof(TryInspectBridge)) is string off)
        {
            summary = off;
            return false;
        }
        if (!RoadLifecycleManager.HoldsTheNetwork)
        {
            summary = "bridge evaluation is server-only";
            return false;
        }
        if (!BridgeJobRegistry.TryGet(jobId, out BridgeJobRecord? job) || job == null)
        {
            summary = $"unknown bridge job '{jobId}'";
            return false;
        }
        if (!BridgeJobEvaluator.TryEvaluateLive(job, out BridgeEvaluationResult eval))
        {
            summary = eval.Summary;
            return false;
        }

        meetsDefaultSpec = eval.MeetsDefaultSpec;
        spanCoverage = eval.SpanCoverage;
        playerPieceCount = eval.PlayerPieceCount;
        minDeckAboveWater = eval.MinDeckAboveWater;
        summary = eval.Summary;
        failedPoints = eval.FailedPoints;
        missingEndpoints = eval.MissingEndpoints;
        failedRules = eval.FailedRules;
        return true;
    }
}
