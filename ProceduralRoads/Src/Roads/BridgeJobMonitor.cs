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

    /// <summary>Periodic sweep cadence (seconds) for active/loaded job corridors, covering dedicated-server remote builds.</summary>
    internal const float PeriodicSweepInterval = 2f;

    private static readonly object s_gate = new();
    private static readonly Dictionary<string, float> s_dirtyJobs = new(StringComparer.Ordinal);
    private static float s_nextPeriodicSweep;

    /// <summary>Clears pending notifications and timers on world unload or registry reset.</summary>
    internal static void Reset()
    {
        lock (s_gate)
        {
            s_dirtyJobs.Clear();
            s_nextPeriodicSweep = 0f;
        }
    }

    /// <summary>
    /// Fast event notification from piece placement or removal (<c>Piece.OnPlaced</c> / <c>WearNTear.OnDestroy</c>).
    /// Performs a pure bounding check against current jobs and returns immediately when the position is outside every corridor.
    /// </summary>
    internal static bool NotifyPieceChange(Vector3 worldPos, float currentTime = -1f)
    {
        if (!BridgeJobRegistry.Ready) return false;
        List<BridgeJobRecord> jobs = BridgeJobRegistry.Snapshot();
        if (jobs.Count == 0) return false;

        Vector2 pos2 = new(worldPos.x, worldPos.z);
        List<string>? matched = null;
        for (int i = 0; i < jobs.Count; i++)
        {
            BridgeJobRecord job = jobs[i];
            if (!BridgeJobEvaluator.InCorridor(job.FromBank2D, job.ToBank2D, pos2))
                continue;
            matched ??= new List<string>(1);
            matched.Add(job.JobId);
        }
        if (matched == null) return false;

        float readyAt = (currentTime >= 0f ? currentTime : CurrentTime()) + DirtyDebounceSeconds;
        lock (s_gate)
        {
            for (int i = 0; i < matched.Count; i++)
                s_dirtyJobs[matched[i]] = readyAt;
        }
        return true;
    }

    /// <summary>
    /// Server tick called from <c>ProceduralRoadsPlugin.Update</c>: processes debounced corridor notifications and
    /// periodically checks jobs whose corridor zones are all active/loaded.
    /// </summary>
    internal static void Tick(
        float currentTime,
        RoadRules rules,
        bool autoCompleteEnabled,
        Func<Vector2s, bool>? isZoneLoaded = null,
        bool requireServer = true)
    {
        if (!BridgeJobRegistry.Ready) return;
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
                EvaluateTrackedJob(job, rules, autoCompleteEnabled, loadedCheck, requireServer);
            }
        }

        if (!runPeriodic) return;

        List<BridgeJobRecord> all = BridgeJobRegistry.Snapshot();
        for (int i = 0; i < all.Count; i++)
        {
            BridgeJobRecord job = all[i];
            if (dirtyToRun != null && dirtyToRun.Contains(job.JobId))
                continue;
            if (!AllCorridorZonesLoaded(job, loadedCheck))
                continue;
            EvaluateTrackedJob(job, rules, autoCompleteEnabled, loadedCheck, requireServer);
        }
    }

    private static void EvaluateTrackedJob(
        BridgeJobRecord job,
        RoadRules rules,
        bool autoCompleteEnabled,
        Func<Vector2s, bool> loadedCheck,
        bool requireServer)
    {
        if (job.IsUncompleted)
        {
            if (autoCompleteEnabled)
                TryAutoCompleteJob(job, true, out _, isZoneLoaded: loadedCheck, requireServer: requireServer);
        }
        else
        {
            TryRecheckCompletedJob(job, rules, out _, zoneJustReset: false, isZoneLoaded: loadedCheck, requireServer: requireServer);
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

        if (!BridgeJobRegistry.TryComplete(job.JobId, owner, completer, out reason, requireServer: requireServer))
            return false;

        ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
            $"[BRIDGEJOBS] Auto-completed bridge job '{job.JobId}': {eval.Summary}");
        return true;
    }

    /// <summary>
    /// Called from <see cref="StructurePlacement.OnZoneSpawned"/> when a zone regenerates fresh
    /// (<see cref="ZoneSystem.SpawnMode.Full"/> or <see cref="ZoneSystem.SpawnMode.Ghost"/>, e.g. Upgrade World <c>zones_reset</c>).
    /// Re-checks every <c>completed</c> or <c>restored</c> job intersecting <paramref name="zoneID"/> and reopens any whose
    /// bridge was wiped, before <see cref="StructurePlacement"/> spawns the zone's ruin pieces.
    /// Returns how many jobs were reopened.
    /// </summary>
    internal static int OnZoneRegenerated(
        Vector2s zoneID,
        RoadRules rules,
        Func<BridgeJobRecord, BridgeEvaluationResult>? evaluateOverride = null,
        Func<BridgeJobRecord, bool>? hasLiveModPiecesOverride = null,
        bool requireServer = true)
    {
        if (!BridgeJobRegistry.Ready) return 0;
        if (requireServer && !RoadLifecycleManager.HoldsTheNetwork) return 0;

        List<BridgeJobRecord> finished = BridgeJobRegistry.CompletedOrRestoredSnapshot();
        if (finished.Count == 0) return 0;

        int reopened = 0;
        for (int i = 0; i < finished.Count; i++)
        {
            BridgeJobRecord job = finished[i];
            HashSet<Vector2s> zones = BridgeJobEvaluator.CorridorZones(job.FromBank2D, job.ToBank2D);
            if (!zones.Contains(zoneID)) continue;
            if (TryRecheckCompletedJob(
                job,
                rules,
                out _,
                zoneJustReset: true,
                resetZone: zoneID,
                evaluateOverride: evaluateOverride,
                hasLiveModPiecesOverride: hasLiveModPiecesOverride,
                requireServer: requireServer))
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
    /// When reopened, transitions status back to <see cref="BridgeJobStatus.Open"/>, drops the topology link,
    /// marks persistence dirty, and re-lays missing ruin pieces without disturbing surviving player pieces.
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
        bool requireServer = true)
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

        HashSet<Vector2s> corridorZones = BridgeJobEvaluator.CorridorZones(job.FromBank2D, job.ToBank2D);
        bool stillPasses;
        string reopenNote;

        if (job.Status == BridgeJobStatus.Restored)
        {
            bool hasModPieces = hasLiveModPiecesOverride != null
                ? hasLiveModPiecesOverride(job)
                : BridgeJobEvaluator.HasLiveModBridgePiecesInSpan(job);
            if (hasModPieces)
            {
                reason = "restored procedural bridge still stands";
                return false;
            }
            BridgeEvaluationResult playerFallback = evaluateOverride != null
                ? evaluateOverride(job)
                : BridgeJobEvaluator.Evaluate(job, BridgeJobEvaluator.ScanLivePlayerPieces(job, corridorZones));
            stillPasses = playerFallback.MeetsDefaultSpec;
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
            reopenNote = zoneJustReset ? "zone reset wiped player bridge" : $"player bridge failed re-check ({eval.Summary})";
        }

        if (stillPasses)
        {
            reason = "bridge still passes evaluation";
            return false;
        }

        if (!BridgeJobRegistry.TryReopen(job.JobId, reopenNote, out reason, requireServer: requireServer))
            return false;

        if (BridgeJobRegistry.TryGet(job.JobId, out BridgeJobRecord? reopened) && reopened != null)
            BridgeJobEvaluator.RelayRuinPiecesLive(reopened, rules, skipZone: resetZone);

        return true;
    }

    internal static bool AllCorridorZonesLoaded(BridgeJobRecord job, Func<Vector2s, bool> isZoneLoaded)
    {
        HashSet<Vector2s> zones = BridgeJobEvaluator.CorridorZones(job.FromBank2D, job.ToBank2D);
        foreach (Vector2s zone in zones)
            if (!isZoneLoaded(zone))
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
