using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Server-authoritative runtime monitor for Bridge Jobs:
/// <list type="bullet">
/// <item>Auto-completes <c>open</c> jobs when <see cref="ProceduralRoadsPlugin.BridgeJobsAutoCompleteEnabled"/> is enabled and
/// player-placed pieces satisfy <see cref="BridgeJobEvaluator"/> (works on singleplayer, listen servers, and dedicated servers).
/// A <c>claimed</c> job is its claimer's to complete (the mod that pays the player): it is never completed here, and is
/// evaluated again once the claim is released.</item>
/// <item>Re-checks <c>completed</c>/<c>restored</c> sites on zone regeneration (<see cref="ZoneSystem.SpawnMode.Full"/> /
/// <see cref="ZoneSystem.SpawnMode.Ghost"/>, e.g. Upgrade World <c>zones_reset</c>) and while all corridor zones are loaded,
/// reopening broken sites back to <c>open</c>, re-laying ruin pieces without touching surviving player pieces, and dropping
/// the topology link.</item>
/// </list>
/// The server hears of every object made or removed in a corridor, wherever it happens (BridgeJob_Patch: the game's ZDO
/// creation and destruction), and of every change to the ground of a corridor's zone (BridgeJob_Patch: the zone's terrain
/// applied to its heightmap), so a job is evaluated again only after its corridor changed (<see cref="NotifyPieceChange"/>,
/// <see cref="NotifyGroundChange"/>). A job whose ground could not be read stays unsettled, and the sweep asks again.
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

    /// <summary>Periodic sweep cadence (seconds) for jobs whose corridor changed but could not be evaluated yet (a corridor zone
    /// not loaded) and jobs not evaluated since the world loaded.</summary>
    internal const float PeriodicSweepInterval = 2f;

    private static readonly object s_gate = new();
    private static readonly Dictionary<string, float> s_dirtyJobs = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, float> s_pendingReopenAt = new(StringComparer.Ordinal);
    /// <summary>Jobs evaluated with no piece made or removed in their corridor since: nothing to evaluate again.</summary>
    private static readonly HashSet<string> s_settledJobs = new(StringComparer.Ordinal);
    private static float s_nextPeriodicSweep;

#if ROADS_TESTS
    internal static int CompletedEvaluationsForTests { get; private set; }
    internal static int UncompletedEvaluationsForTests { get; private set; }
    internal static int PendingReopenCountForTests { get { lock (s_gate) return s_pendingReopenAt.Count; } }
#endif

    /// <summary>Clears pending notifications, settled jobs, timers and the evaluator's cached sites on world unload or
    /// registry reset.</summary>
    internal static void Reset()
    {
        lock (s_gate)
        {
            s_dirtyJobs.Clear();
            s_pendingReopenAt.Clear();
            s_settledJobs.Clear();
            s_nextPeriodicSweep = 0f;
#if ROADS_TESTS
            CompletedEvaluationsForTests = 0;
            UncompletedEvaluationsForTests = 0;
#endif
        }
        BridgeJobEvaluator.ForgetCaches();
    }

    /// <summary>Clears settled and pending reopen state for a single job whose status transitioned.</summary>
    internal static void NotifyJobStatusChanged(string jobId)
    {
        if (string.IsNullOrEmpty(jobId)) return;
        lock (s_gate)
        {
            s_settledJobs.Remove(jobId);
            s_pendingReopenAt.Remove(jobId);
        }
    }

    /// <summary>
    /// The server's notice that an object was removed (the game's <c>ZDOMan.HandleDestroyedZDO</c>, run on the server for
    /// every removal, whichever peer made it): a player's piece or one of Procedural Roads' own in a job corridor marks the
    /// job changed (<see cref="NotifyPieceChange"/>). One zone lookup and nothing else outside every corridor.
    /// </summary>
    internal static bool NotifyZdoDestroyed(ZDO zdo, float currentTime = -1f)
    {
        if (!BridgeJobRegistry.HasActiveJobs) return false;
        Vector3 pos = zdo.GetPosition();
        if (BridgeJobRegistry.JobsInZone(ZoneSystem.GetZone(pos)) == null) return false;
        if (!BridgeJobEvaluator.IsPlayerPieceZdo(zdo) && zdo.GetInt(StructurePlans.MarkerHash) != 1) return false;
        return NotifyPieceChange(pos, currentTime);
    }

    /// <summary>
    /// Fast event notification from an object made or removed at <paramref name="worldPos"/> (BridgeJob_Patch: the game's
    /// ZDO creation, and <see cref="NotifyZdoDestroyed"/>): marks every job whose corridor holds it changed, to evaluate after
    /// <see cref="DirtyDebounceSeconds"/>. Lock-free and allocation-free outside active job corridor zones.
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
                s_settledJobs.Remove(firstMatch);
            }
            else
            {
                for (int i = 0; i < extraMatches.Count; i++)
                {
                    s_dirtyJobs[extraMatches[i]] = readyAt;
                    s_settledJobs.Remove(extraMatches[i]);
                }
            }
        }
        return true;
    }

    /// <summary>
    /// The server's notice that the ground of the zone holding <paramref name="worldPos"/> changed (BridgeJob_Patch: the zone's
    /// terrain compiler applied to its heightmap, after a player raised or dug ground there, or its saved terrain loaded):
    /// marks every job whose corridor reaches the zone changed, to evaluate after <see cref="DirtyDebounceSeconds"/>. One zone
    /// lookup and nothing else outside every corridor zone.
    /// </summary>
    internal static bool NotifyGroundChange(Vector3 worldPos, float currentTime = -1f)
    {
        if (!BridgeJobRegistry.HasActiveJobs) return false;
        BridgeJobRecord[]? zoneJobs = BridgeJobRegistry.JobsInZone(ZoneSystem.GetZone(worldPos));
        if (zoneJobs == null) return false;
        float readyAt = (currentTime >= 0f ? currentTime : CurrentTime()) + DirtyDebounceSeconds;
        lock (s_gate)
        {
            for (int i = 0; i < zoneJobs.Length; i++)
            {
                s_dirtyJobs[zoneJobs[i].JobId] = readyAt;
                s_settledJobs.Remove(zoneJobs[i].JobId);
            }
        }
        return true;
    }

    /// <summary>
    /// Server tick called from <c>ProceduralRoadsPlugin.Update</c>: processes debounced corridor notifications,
    /// pending reopen grace timers, and periodically checks loaded jobs not settled since their corridor last changed.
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
        List<string>? overdue = null;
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
                    if (currentTime >= kv.Value && (dirtyToRun == null || !dirtyToRun.Contains(kv.Key)))
                        (overdue ??= new List<string>()).Add(kv.Key);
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

        if (overdue != null)
        {
            for (int i = 0; i < overdue.Count; i++)
            {
                string id = overdue[i];
                // A grace timer whose job is gone or whose corridor is not loaded at its due time is retired: the job stays unsettled, so
                // the periodic sweep re-checks it once its corridor is loaded again.
                if (BridgeJobRegistry.TryGet(id, out BridgeJobRecord? job) && job != null && AllCorridorZonesLoaded(job, loadedCheck))
                    EvaluateTrackedJob(job, rules, autoCompleteEnabled, loadedCheck, requireServer, currentTime);
                lock (s_gate)
                {
                    if (s_pendingReopenAt.TryGetValue(id, out float dueAt) && currentTime >= dueAt)
                        s_pendingReopenAt.Remove(id);
                }
            }
        }

        if (!runPeriodic) return;

        BridgeJobRecord[] all = BridgeJobRegistry.SnapshotArray();
        for (int i = 0; i < all.Length; i++)
        {
            BridgeJobRecord job = all[i];
            if (dirtyToRun != null && dirtyToRun.Contains(job.JobId))
                continue;
            if (job.IsUncompleted
                    ? !autoCompleteEnabled || BridgeJobRegistry.HeldByLoadedClaimer(job)
                    : job.Status == BridgeJobStatus.Completed && !job.CompletedByPlayerPieces)
                continue;
            bool skip;
            lock (s_gate)
                skip = s_settledJobs.Contains(job.JobId) || s_pendingReopenAt.ContainsKey(job.JobId);
            if (skip || !AllCorridorZonesLoaded(job, loadedCheck))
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
            if (!autoCompleteEnabled) return;
            AutoComplete(job, out _, loadedCheck, null, requireServer, out bool evaluated);
            if (evaluated)
                lock (s_gate) s_settledJobs.Add(job.JobId);
        }
        else
        {
            TryRecheckCompletedJob(job, rules, out _, zoneJustReset: false, isZoneLoaded: loadedCheck,
                requireServer: requireServer, currentTime: currentTime);
        }
    }

    /// <summary>
    /// Evaluates an <c>open</c> bridge job for automatic completion when <paramref name="autoCompleteEnabled"/> is true, and
    /// completes it as Procedural Roads' own, with the player who placed most of its pieces as its completer. A
    /// <c>claimed</c> job is refused unevaluated: the mod that claimed it completes it (and pays its player), or releases it.
    /// A job whose ground could not be read is left for later (<see cref="BridgeEvaluationResult.Decided"/>).
    /// </summary>
    internal static bool TryAutoCompleteJob(
        BridgeJobRecord job,
        bool autoCompleteEnabled,
        out string reason,
        Func<Vector2s, bool>? isZoneLoaded = null,
        Func<BridgeJobRecord, BridgeEvaluationResult>? evaluateOverride = null,
        bool requireServer = true)
    {
        if (!autoCompleteEnabled)
        {
            reason = "bridge job auto-complete is disabled";
            return false;
        }
        return AutoComplete(job, out reason, isZoneLoaded, evaluateOverride, requireServer, out _);
    }

    /// <summary><see cref="TryAutoCompleteJob"/>'s body; <paramref name="evaluated"/> says whether the job's pieces were read
    /// (every corridor zone loaded), so the job is settled until its corridor changes.</summary>
    private static bool AutoComplete(
        BridgeJobRecord job,
        out string reason,
        Func<Vector2s, bool>? isZoneLoaded,
        Func<BridgeJobRecord, BridgeEvaluationResult>? evaluateOverride,
        bool requireServer,
        out bool evaluated)
    {
        reason = "";
        evaluated = false;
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
        if (BridgeJobRegistry.HeldByLoadedClaimer(job))
        {
            reason = $"bridge job '{job.JobId}' is claimed by '{job.OwnerModGuid}': its claimer completes it";
            return false;
        }

#if ROADS_TESTS
        UncompletedEvaluationsForTests++;
#endif
        BridgeEvaluationResult eval;
        if (evaluateOverride != null)
            eval = evaluateOverride(job);
        else
            BridgeJobEvaluator.TryEvaluateLive(job, out eval, isZoneLoaded);
        if (!eval.Decided)
        {
            reason = eval.Summary;
            return false;
        }
        evaluated = true;

        if (!eval.MeetsDefaultSpec)
        {
            reason = eval.Summary;
            return false;
        }

        // As Procedural Roads' own owner, under the one ownership rule: a job another mod claimed meanwhile is refused.
        if (!BridgeJobRegistry.TryComplete(job.JobId, ProceduralRoadsPlugin.ModGUID, BridgeJobEvaluator.ResolveAutoCompleterId(job),
                out reason, requireServer: requireServer, completedByPlayerPieces: true))
            return false;

        Settle(job.JobId);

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
                s_settledJobs.Remove(job.JobId);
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
    /// and never smashes ruin pieces into a standing player bridge. A bridge whose pieces pass but whose ground could not be
    /// read (<see cref="BridgeEvaluationResult.Decided"/>) is neither settled nor reopened: it is checked again later.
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
            Settle(job.JobId);
            reason = "completed without player pieces";
            return false;
        }

#if ROADS_TESTS
        CompletedEvaluationsForTests++;
#endif

        Vector2s[] corridorZones = BridgeJobRegistry.GetCorridorZones(job);
        bool stillPasses;
        bool shouldRelayRuins = true;
        string reopenNote;

        if (job.Status == BridgeJobStatus.Restored)
        {
            if (zoneJustReset)
            {
                // A restored bridge is a procedural bridge owned by StructurePlacement: during a fresh zone reset
                // (e.g. Upgrade World zones_reset), StructurePlacement.OnZoneSpawned is about to regenerate the full
                // restored bridge in this zone, so never reopen Restored -> Open here.
                reason = "restored procedural bridge regenerates on zone reset";
                return false;
            }
            bool hasModPieces = hasLiveModPiecesOverride != null
                ? hasLiveModPiecesOverride(job)
                : BridgeJobEvaluator.HasLiveModBridgePiecesInSpan(job);
            if (hasModPieces)
            {
                Settle(job.JobId);
                reason = "restored procedural bridge still stands";
                return false;
            }
            BridgeEvaluationResult playerFallback = evaluateOverride != null
                ? evaluateOverride(job)
                : BridgeJobEvaluator.EvaluateLivePieces(job, corridorZones);
            if (!playerFallback.Decided)
            {
                reason = playerFallback.Summary;
                return false;
            }
            stillPasses = playerFallback.MeetsDefaultSpec;
            if (playerFallback.SpanCoverage >= ReopenImmediateBelowCoverage)
                shouldRelayRuins = false;
            reopenNote = "restored procedural bridge missing";
        }
        else
        {
            BridgeEvaluationResult eval;
            if (evaluateOverride != null)
                eval = evaluateOverride(job);
            else if (zoneJustReset)
                eval = BridgeJobEvaluator.EvaluateLivePieces(job, corridorZones);
            else
                BridgeJobEvaluator.TryEvaluateLive(job, out eval, loadedCheck);
            if (!eval.Decided)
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
            Settle(job.JobId);
            reason = "bridge still passes evaluation";
            return false;
        }

        lock (s_gate)
        {
            s_settledJobs.Remove(job.JobId);
            s_pendingReopenAt.Remove(job.JobId);
        }

        if (!BridgeJobRegistry.TryReopen(job.JobId, reopenNote, out reason, requireServer: requireServer))
            return false;

        if (shouldRelayRuins && BridgeJobRegistry.TryGet(job.JobId, out BridgeJobRecord? reopened) && reopened != null)
            BridgeJobEvaluator.RelayRuinPiecesLive(reopened, rules, skipZone: resetZone);

        return true;
    }

    /// <summary>The job was evaluated and nothing is pending: settled until its corridor changes.</summary>
    private static void Settle(string jobId)
    {
        lock (s_gate)
        {
            s_settledJobs.Add(jobId);
            s_pendingReopenAt.Remove(jobId);
        }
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
