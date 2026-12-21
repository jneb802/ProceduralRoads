using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Server-authoritative runtime monitor for Bridge Jobs:
/// <list type="bullet">
/// <item>Auto-completes <c>open</c>/<c>claimed</c> jobs when <see cref="BridgeJobConfig.AutoComplete"/> is enabled and
/// player-placed pieces satisfy <see cref="BridgeJobEvaluator"/> (works on singleplayer, listen servers, and dedicated servers).</item>
/// <item>Re-checks <c>completed</c>/<c>restored</c> sites on zone regeneration (<see cref="ZoneSystem.SpawnMode.Full"/> /
/// <see cref="ZoneSystem.SpawnMode.Ghost"/>, e.g. Upgrade World <c>zones_reset</c>) and while all corridor zones are loaded,
/// reopening broken sites back to <c>open</c>, re-laying ruin pieces without touching surviving player pieces, and dropping
/// the topology link.</item>
/// </list>
/// The one owner of bridge-job auto-completion and completed-site re-check (docs/OWNERS.md).
/// </summary>
public static class BridgeJobMonitor
{
    /// <summary>Debounce delay after a piece placement/removal inside a bridge job corridor so rapid edits coalesce
    /// and dying ZDOs finish removing before evaluation.</summary>
    internal const float DirtyDebounceSeconds = 0.25f;

    /// <summary>Grace delay before reopening a completed player bridge that still covers at least
    /// <see cref="ReopenImmediateBelowCoverage"/> of its span (prevents reopening during a single-plank edit).</summary>
    internal const float CompletedReopenGraceSeconds = 10f;

    /// <summary>Coverage threshold below which a demolished player bridge reopens immediately without waiting for
    /// <see cref="CompletedReopenGraceSeconds"/> and allows ruin re-lay.</summary>
    internal const float ReopenImmediateBelowCoverage = 0.5f;

    /// <summary>Periodic sweep cadence (seconds) for active/loaded job corridors, covering dedicated-server remote builds.</summary>
    internal const float PeriodicSweepInterval = 2f;

    private static readonly object s_gate = new();
    private static readonly Dictionary<string, float> s_dirtyJobs = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, float> s_pendingReopenAt = new(StringComparer.Ordinal);
    private static readonly HashSet<string> s_verifiedFinishedJobs = new(StringComparer.Ordinal);
    private static float s_nextPeriodicSweep;

#if ROADS_TESTS
    internal static int CompletedEvaluationsForTests { get; private set; }
#endif

    /// <summary>Clears pending notifications, verified cache, and timers on world unload or registry reset.</summary>
    internal static void Reset()
    {
        lock (s_gate)
        {
            s_dirtyJobs.Clear();
            s_pendingReopenAt.Clear();
            s_verifiedFinishedJobs.Clear();
            s_nextPeriodicSweep = 0f;
#if ROADS_TESTS
            CompletedEvaluationsForTests = 0;
#endif
        }
    }

    /// <summary>Clears cached verification and pending reopen state for a single job whose status transitioned.</summary>
    internal static void NotifyJobStatusChanged(string jobId)
    {
        if (string.IsNullOrEmpty(jobId)) return;
        lock (s_gate)
        {
            s_verifiedFinishedJobs.Remove(jobId);
            s_pendingReopenAt.Remove(jobId);
        }
    }

    /// <summary>
    /// Fast event notification from piece placement or removal (<c>Piece.OnPlaced</c> / <c>WearNTear.OnDestroy</c>).
    /// Lock-free and allocation-free outside active job corridor zones.
    /// </summary>
    internal static bool NotifyPieceChange(Vector3 worldPos, float currentTime = -1f)
    {
        if (!BridgeJobRegistry.HasActiveJobs) return false;
        Vector2s zone = ZoneSystem.GetZone(worldPos);
        BridgeJobRecord[]? zoneJobs = BridgeJobRegistry.JobsInZone(zone);
        if (zoneJobs == null) return false;

        Vector2 pos2 = new(worldPos.x, worldPos.z);
        string? firstMatch = null;
        List<string>? extraMatches = null;
        for (int i = 0; i < zoneJobs.Length; i++)
        {
            BridgeJobRecord job = zoneJobs[i];
            if (!BridgeJobEvaluator.InCorridor(job.FromBank2D, job.ToBank2D, pos2))
                continue;
            if (firstMatch == null) firstMatch = job.JobId;
            else
            {
                extraMatches ??= new List<string>(2) { firstMatch };
                extraMatches.Add(job.JobId);
            }
        }
        if (firstMatch == null) return false;

        float readyAt = (currentTime >= 0f ? currentTime : CurrentTime()) + DirtyDebounceSeconds;
        lock (s_gate)
        {
            if (extraMatches == null)
            {
                s_dirtyJobs[firstMatch] = readyAt;
                s_verifiedFinishedJobs.Remove(firstMatch);
            }
            else
            {
                for (int i = 0; i < extraMatches.Count; i++)
                {
                    s_dirtyJobs[extraMatches[i]] = readyAt;
                    s_verifiedFinishedJobs.Remove(extraMatches[i]);
                }
            }
        }
        return true;
    }

    /// <summary>
    /// Server tick called from <c>ProceduralRoadsPlugin.Update</c>: processes debounced corridor notifications,
    /// pending reopen grace timers, and periodically checks active uncompleted/unverified loaded jobs.
    /// </summary>
    internal static void Tick(
        float currentTime,
        RoadRules rules,
        bool autoCompleteEnabled,
        Func<Vector2s, bool>? isZoneLoaded = null,
        bool requireServer = true)
    {
        if (!BridgeJobRegistry.HasActiveJobs) return;
        if (requireServer && !RoadLifecycleManager.WritesTheNetwork) return;

        Func<Vector2s, bool> loadedCheck = isZoneLoaded ?? BridgeJobEvaluator.IsZoneLoadedLive;

        List<string>? dirtyToRun = null;
        bool runPeriodic = false;
        lock (s_gate)
        {
            if (s_dirtyJobs.Count > 0)
            {
                foreach (var kv in s_dirtyJobs)
                {
                    if (currentTime >= kv.Value)
                    {
                        dirtyToRun ??= new List<string>();
                        dirtyToRun.Add(kv.Key);
                    }
                }
                if (dirtyToRun != null)
                {
                    for (int i = 0; i < dirtyToRun.Count; i++)
                        s_dirtyJobs.Remove(dirtyToRun[i]);
                }
            }
            if (s_pendingReopenAt.Count > 0)
            {
                foreach (var kv in s_pendingReopenAt)
                {
                    if (currentTime >= kv.Value)
                    {
                        dirtyToRun ??= new List<string>();
                        if (!dirtyToRun.Contains(kv.Key))
                            dirtyToRun.Add(kv.Key);
                    }
                }
            }
            if (currentTime >= s_nextPeriodicSweep)
            {
                s_nextPeriodicSweep = currentTime + PeriodicSweepInterval;
                runPeriodic = true;
            }
        }

        if (dirtyToRun != null)
        {
            for (int i = 0; i < dirtyToRun.Count; i++)
            {
                if (!BridgeJobRegistry.TryGet(dirtyToRun[i], out BridgeJobRecord? job) || job == null)
                    continue;
                EvaluateTrackedJob(job, rules, autoCompleteEnabled, loadedCheck, requireServer, currentTime);
            }
        }

        if (!runPeriodic) return;

        BridgeJobRecord[] all = BridgeJobRegistry.SnapshotArray();
        for (int i = 0; i < all.Length; i++)
        {
            BridgeJobRecord job = all[i];
            if (dirtyToRun != null && dirtyToRun.Contains(job.JobId))
                continue;
            if (job.IsUncompleted)
            {
                if (!autoCompleteEnabled) continue;
            }
            else
            {
                if (job.Status == BridgeJobStatus.Completed && !job.CompletedByPlayerPieces)
                    continue;
                bool skipVerified;
                lock (s_gate)
                    skipVerified = s_verifiedFinishedJobs.Contains(job.JobId) && !s_pendingReopenAt.ContainsKey(job.JobId);
                if (skipVerified)
                    continue;
            }
            if (!AllCorridorZonesLoaded(job, loadedCheck))
                continue;
            EvaluateTrackedJob(job, rules, autoCompleteEnabled, loadedCheck, requireServer, currentTime);
        }
    }

    private static void EvaluateTrackedJob(
        BridgeJobRecord job,
        RoadRules rules,
        bool autoCompleteEnabled,
        Func<Vector2s, bool> loadedCheck,
        bool requireServer,
        float currentTime)
    {
        if (job.IsUncompleted)
        {
            if (autoCompleteEnabled && TryAutoCompleteJob(job, true, out _, isZoneLoaded: loadedCheck, requireServer: requireServer))
            {
                lock (s_gate) s_verifiedFinishedJobs.Add(job.JobId);
            }
        }
        else
        {
            TryRecheckCompletedJob(job, rules, out _, zoneJustReset: false, isZoneLoaded: loadedCheck,
                requireServer: requireServer, currentTime: currentTime);
        }
    }

    /// <summary>
    /// Evaluates an <c>open</c> or <c>claimed</c> bridge job for automatic completion when <paramref name="autoCompleteEnabled"/>
    /// is true. Preserves claiming mod metadata on claimed jobs; records Procedural Roads as owner on unclaimed jobs.
    /// </summary>
    internal static bool TryAutoCompleteJob(
        BridgeJobRecord job,
        bool autoCompleteEnabled,
        out string reason,
        Func<Vector2s, bool>? isZoneLoaded = null,
        Func<BridgeJobRecord, BridgeEvaluationResult>? evaluateOverride = null,
        bool requireServer = true)
    {
        reason = "";
        if (!autoCompleteEnabled)
        {
            reason = "bridge job auto-complete is disabled";
            return false;
        }
        if (requireServer && !RoadLifecycleManager.HoldsTheNetwork)
        {
            reason = "bridge job auto-complete is server-only";
            return false;
        }
        if (!job.IsUncompleted)
        {
            reason = $"bridge job '{job.JobId}' is already {BridgeJobRegistry.StatusToken(job.Status)}";
            return false;
        }

        BridgeEvaluationResult eval;
        if (evaluateOverride != null)
        {
            eval = evaluateOverride(job);
        }
        else if (!BridgeJobEvaluator.TryEvaluateLive(job, out eval, isZoneLoaded))
        {
            reason = eval.Summary;
            return false;
        }

        if (!eval.MeetsDefaultSpec)
        {
            reason = eval.Summary;
            return false;
        }

        string owner = job.Status == BridgeJobStatus.Claimed ? "" : ProceduralRoadsPlugin.ModGUID;
        string completer = job.Status == BridgeJobStatus.Claimed && job.AssigneeId.Length > 0
            ? ""
            : BridgeJobEvaluator.ResolveAutoCompleterId(job);

        if (!BridgeJobRegistry.TryComplete(job.JobId, owner, completer, out reason, requireServer: requireServer, completedByPlayerPieces: true))
            return false;

        lock (s_gate)
        {
            s_verifiedFinishedJobs.Add(job.JobId);
            s_pendingReopenAt.Remove(job.JobId);
        }

        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
            $"[BRIDGEJOBS] Auto-completed bridge job '{job.JobId}': {eval.Summary}");
        return true;
    }

    /// <summary>
    /// Called from <see cref="StructurePlacement.OnZoneSpawned"/> when a zone regenerates fresh
    /// (<see cref="ZoneSystem.SpawnMode.Full"/> or <see cref="ZoneSystem.SpawnMode.Ghost"/>, e.g. Upgrade World <c>zones_reset</c>).
    /// Re-checks every <c>completed</c> or <c>restored</c> job intersecting <paramref name="zoneID"/> and reopens any whose
    /// bridge is missing, before <see cref="StructurePlacement"/> spawns the zone's ruin pieces.
    /// Skips API/console-completed jobs on first-ever zone generation so pre-generation completions stay closed.
    /// Returns how many jobs were reopened.
    /// </summary>
    internal static int OnZoneRegenerated(
        Vector2s zoneID,
        RoadRules rules,
        Func<BridgeJobRecord, BridgeEvaluationResult>? evaluateOverride = null,
        Func<BridgeJobRecord, bool>? hasLiveModPiecesOverride = null,
        bool requireServer = true)
    {
        if (!BridgeJobRegistry.HasActiveJobs) return 0;
        if (requireServer && !RoadLifecycleManager.HoldsTheNetwork) return 0;

        BridgeJobRecord[]? zoneJobs = BridgeJobRegistry.JobsInZone(zoneID);
        if (zoneJobs == null) return 0;

        bool zoneWasPreviouslySpawned = StructurePlans.IsSpawned(zoneID);
        int reopened = 0;
        for (int i = 0; i < zoneJobs.Length; i++)
        {
            BridgeJobRecord job = zoneJobs[i];
            if (job.IsUncompleted) continue;
            lock (s_gate)
            {
                s_verifiedFinishedJobs.Remove(job.JobId);
                s_pendingReopenAt.Remove(job.JobId);
            }
            if (TryRecheckCompletedJob(
                job,
                rules,
                out _,
                zoneJustReset: true,
                resetZone: zoneID,
                evaluateOverride: evaluateOverride,
                hasLiveModPiecesOverride: hasLiveModPiecesOverride,
                requireServer: requireServer,
                zoneWasPreviouslySpawned: zoneWasPreviouslySpawned))
            {
                reopened++;
            }
        }
        return reopened;
    }

    /// <summary>
    /// Re-checks a <c>completed</c> or <c>restored</c> bridge job to ensure its bridge still stands.
    /// Never reopens a job when any corridor zone is unloaded unless <paramref name="zoneJustReset"/> is true
    /// (fresh <see cref="ZoneSystem.SpawnMode.Full"/>/<see cref="ZoneSystem.SpawnMode.Ghost"/> regeneration).
    /// Applies reopen grace (<see cref="CompletedReopenGraceSeconds"/>) for minor edits on a standing player bridge
    /// and never smashes ruin pieces into a standing player bridge.
    /// </summary>
    internal static bool TryRecheckCompletedJob(
        BridgeJobRecord job,
        RoadRules rules,
        out string reason,
        bool zoneJustReset = false,
        Vector2s? resetZone = null,
        Func<Vector2s, bool>? isZoneLoaded = null,
        Func<BridgeJobRecord, BridgeEvaluationResult>? evaluateOverride = null,
        Func<BridgeJobRecord, bool>? hasLiveModPiecesOverride = null,
        bool requireServer = true,
        float currentTime = -1f,
        bool zoneWasPreviouslySpawned = true)
    {
        reason = "";
        if (requireServer && !RoadLifecycleManager.HoldsTheNetwork)
        {
            reason = "bridge job re-check is server-only";
            return false;
        }
        if (job.IsUncompleted)
        {
            reason = $"bridge job '{job.JobId}' is already {BridgeJobRegistry.StatusToken(job.Status)}";
            return false;
        }

        Func<Vector2s, bool> loadedCheck = isZoneLoaded ?? BridgeJobEvaluator.IsZoneLoadedLive;
        if (!zoneJustReset && !AllCorridorZonesLoaded(job, loadedCheck))
        {
            reason = "crossing zone not loaded";
            return false;
        }

        // API/console-completed jobs without player pieces do not reopen on first-ever zone generation or live sweeps.
        if (job.Status == BridgeJobStatus.Completed && !job.CompletedByPlayerPieces && (!zoneJustReset || !zoneWasPreviouslySpawned))
        {
            lock (s_gate)
            {
                s_verifiedFinishedJobs.Add(job.JobId);
                s_pendingReopenAt.Remove(job.JobId);
            }
            reason = "completed without player pieces";
            return false;
        }

#if ROADS_TESTS
        CompletedEvaluationsForTests++;
#endif

        HashSet<Vector2s> corridorZones = BridgeJobEvaluator.CorridorZones(job.FromBank2D, job.ToBank2D);
        bool stillPasses;
        bool shouldRelayRuins = true;
        string reopenNote;

        if (job.Status == BridgeJobStatus.Restored)
        {
            bool hasModPieces = hasLiveModPiecesOverride != null
                ? hasLiveModPiecesOverride(job)
                : BridgeJobEvaluator.HasLiveModBridgePiecesInSpan(job);
            if (hasModPieces)
            {
                lock (s_gate)
                {
                    s_verifiedFinishedJobs.Add(job.JobId);
                    s_pendingReopenAt.Remove(job.JobId);
                }
                reason = "restored procedural bridge still stands";
                return false;
            }
            BridgeEvaluationResult playerFallback = evaluateOverride != null
                ? evaluateOverride(job)
                : BridgeJobEvaluator.Evaluate(job, BridgeJobEvaluator.ScanLivePlayerPieces(job, corridorZones));
            stillPasses = playerFallback.MeetsDefaultSpec;
            if (playerFallback.SpanCoverage >= ReopenImmediateBelowCoverage && !zoneJustReset)
                shouldRelayRuins = false;
            reopenNote = zoneJustReset ? "zone reset wiped restored bridge" : "restored procedural bridge missing";
        }
        else
        {
            BridgeEvaluationResult eval;
            if (evaluateOverride != null)
            {
                eval = evaluateOverride(job);
            }
            else if (zoneJustReset)
            {
                eval = BridgeJobEvaluator.Evaluate(job, BridgeJobEvaluator.ScanLivePlayerPieces(job, corridorZones));
            }
            else if (!BridgeJobEvaluator.TryEvaluateLive(job, out eval, loadedCheck))
            {
                reason = eval.Summary;
                return false;
            }
            stillPasses = eval.MeetsDefaultSpec;

            if (!stillPasses && !zoneJustReset && eval.SpanCoverage >= ReopenImmediateBelowCoverage)
            {
                // Minor edit while player bridge mostly stands: apply grace window and never smash ruins through it.
                shouldRelayRuins = false;
                if (currentTime >= 0f)
                {
                    bool waiting;
                    lock (s_gate)
                    {
                        if (!s_pendingReopenAt.TryGetValue(job.JobId, out float dueAt))
                        {
                            s_pendingReopenAt[job.JobId] = currentTime + CompletedReopenGraceSeconds;
                            waiting = true;
                        }
                        else if (currentTime < dueAt)
                        {
                            waiting = true;
                        }
                        else
                        {
                            s_pendingReopenAt.Remove(job.JobId);
                            waiting = false;
                        }
                    }
                    if (waiting)
                    {
                        reason = "completed bridge reopen grace window active";
                        return false;
                    }
                }
            }
            reopenNote = zoneJustReset ? "zone reset wiped player bridge" : $"player bridge failed re-check ({eval.Summary})";
        }

        if (stillPasses)
        {
            lock (s_gate)
            {
                s_verifiedFinishedJobs.Add(job.JobId);
                s_pendingReopenAt.Remove(job.JobId);
            }
            reason = "bridge still passes evaluation";
            return false;
        }

        lock (s_gate)
        {
            s_verifiedFinishedJobs.Remove(job.JobId);
            s_pendingReopenAt.Remove(job.JobId);
        }

        if (!BridgeJobRegistry.TryReopen(job.JobId, reopenNote, out reason, requireServer: requireServer))
            return false;

        if (shouldRelayRuins && BridgeJobRegistry.TryGet(job.JobId, out BridgeJobRecord? reopened) && reopened != null)
            BridgeJobEvaluator.RelayRuinPiecesLive(reopened, rules, skipZone: resetZone);

        return true;
    }

    internal static bool AllCorridorZonesLoaded(BridgeJobRecord job, Func<Vector2s, bool> isZoneLoaded)
    {
        Vector2s[] zones = BridgeJobRegistry.GetCorridorZones(job);
        for (int i = 0; i < zones.Length; i++)
            if (!isZoneLoaded(zones[i]))
                return false;
        return true;
    }

    private static float CurrentTime()
    {
#if ROADS_TESTS
        return 0f;
#else
        return Time.unscaledTime;
#endif
    }
}
