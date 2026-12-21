using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Projection of an optional Bridge Job site used by RoadClutter indexing and corridor exclusion
/// without taking a compile-time dependency on Bridge Jobs.
/// </summary>
public sealed class ClutterBridgeJobInfo
{
    public string JobId { get; }
    public Vector3 FromBank { get; }
    public Vector3 ToBank { get; }
    public Vector2 FromBank2D => new(FromBank.x, FromBank.z);
    public Vector2 ToBank2D => new(ToBank.x, ToBank.z);
    public bool IsUncompleted { get; }

    public ClutterBridgeJobInfo(string jobId, Vector3 fromBank, Vector3 toBank, bool isUncompleted = true)
    {
        JobId = jobId ?? "";
        FromBank = fromBank;
        ToBank = toBank;
        IsUncompleted = isUncompleted;
    }
}

/// <summary>
/// Optional runtime binding to the public <c>ProceduralRoads.RoadBridgeJobsApi</c> contract.
/// When <c>RoadBridgeJobsApi</c> is absent, queries return empty/false/0 cleanly; when present, RoadClutter binds
/// strictly to its public members (<c>Ready</c>, <c>Revision</c>, <c>JobsChanged</c>,
/// <c>IsPointInUncompletedJobCorridor</c>, <c>GetJobIds</c>, <c>TryGetJob</c>, <c>TryGetJobStatus</c>) so uncompleted
/// bridge-job corridors are delegated to the single Bridge Jobs owner and temporary warning clutter retires on job close.
/// </summary>
internal static class RoadClutterBridgeJobs
{
    private static ManualLogSource Log => ProceduralRoadsPlugin.ProceduralRoadsLogger;

    /// <summary>Fallback corridor bank margin (metres) used only when <c>RoadBridgeJobsApi</c> is absent.</summary>
    public const float FallbackCorridorBankMargin = 2f;

    /// <summary>Fallback corridor half-width (metres) used only when <c>RoadBridgeJobsApi</c> is absent.</summary>
    public const float FallbackCorridorHalfWidth = 4f;

    private static readonly object s_gate = new();
    private static bool s_resolved;
    private static bool s_subscribed;
    private static bool s_apiPresent;

    private static PropertyInfo? s_readyProp;
    private static PropertyInfo? s_revisionProp;
    private static EventInfo? s_jobsChangedEvent;
    private static Action? s_jobsChangedHandler;
    private static MethodInfo? s_isPointInCorridorMethod;
    private static MethodInfo? s_getJobIdsMethod;
    private static MethodInfo? s_tryGetJobMethod;
    private static MethodInfo? s_tryGetJobStatusMethod;

#if ROADS_TESTS
    /// <summary>Test hook supplying a public API type matching <c>RoadBridgeJobsApi</c> for live reflection-binding tests.</summary>
    internal static Type? ApiTypeOverride { get; set; }

    /// <summary>Resets cached reflection bindings and unsubscribes any bound handler (tests only).</summary>
    internal static void ResetBindingForTests()
    {
        lock (s_gate)
        {
            if (s_subscribed && s_jobsChangedEvent != null && s_jobsChangedHandler != null)
            {
                try { s_jobsChangedEvent.RemoveEventHandler(null, s_jobsChangedHandler); }
                catch { /* ignore test teardown issues */ }
            }
            s_resolved = false;
            s_subscribed = false;
            s_apiPresent = false;
            s_readyProp = null;
            s_revisionProp = null;
            s_jobsChangedEvent = null;
            s_jobsChangedHandler = null;
            s_isPointInCorridorMethod = null;
            s_getJobIdsMethod = null;
            s_tryGetJobMethod = null;
            s_tryGetJobStatusMethod = null;
        }
        ApiTypeOverride = null;
    }
#endif

    private static void EnsureResolved()
    {
        if (s_resolved) return;
        lock (s_gate)
        {
            if (s_resolved) return;
            try
            {
                Type? api =
#if ROADS_TESTS
                    ApiTypeOverride ??
#endif
                    RoadClutterCatalog.FindTypeByName("ProceduralRoads.RoadBridgeJobsApi");

                if (api != null)
                {
                    s_apiPresent = true;
                    const BindingFlags PublicStatic = BindingFlags.Public | BindingFlags.Static;
                    s_readyProp = api.GetProperty("Ready", PublicStatic);
                    s_revisionProp = api.GetProperty("Revision", PublicStatic);
                    s_jobsChangedEvent = api.GetEvent("JobsChanged", PublicStatic);
                    s_isPointInCorridorMethod = api.GetMethod("IsPointInUncompletedJobCorridor", PublicStatic, null,
                        new[] { typeof(Vector3), typeof(float) }, null);
                    s_getJobIdsMethod = api.GetMethod("GetJobIds", PublicStatic, null, Type.EmptyTypes, null);
                    s_tryGetJobMethod = api.GetMethod("TryGetJob", PublicStatic);
                    s_tryGetJobStatusMethod = api.GetMethod("TryGetJobStatus", PublicStatic);

                    if (s_jobsChangedEvent == null || s_isPointInCorridorMethod == null || s_tryGetJobStatusMethod == null)
                    {
                        Log.LogWarning(
                            $"[CLUTTER] RoadBridgeJobsApi is present but missing expected public members " +
                            $"(JobsChanged={s_jobsChangedEvent != null}, IsPointInUncompletedJobCorridor={s_isPointInCorridorMethod != null}, " +
                            $"TryGetJobStatus={s_tryGetJobStatusMethod != null})");
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.LogWarning($"[CLUTTER] Failed binding optional RoadBridgeJobsApi members: {ex.Message}");
            }
            finally
            {
                s_resolved = true;
            }
        }
    }

    /// <summary>Whether <c>RoadBridgeJobsApi</c> is present and reports <c>Ready == true</c>.</summary>
    public static bool Ready
    {
        get
        {
            EnsureResolved();
            if (!s_apiPresent || s_readyProp == null) return false;
            try
            {
                return s_readyProp.GetValue(null) is bool r && r;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.LogWarning($"[CLUTTER] RoadBridgeJobsApi.Ready read failed: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>Subscribes once to public <c>RoadBridgeJobsApi.JobsChanged</c> so closed jobs retire warning clutter automatically.</summary>
    public static void EnsureSubscribed()
    {
        EnsureResolved();
        if (s_subscribed || !s_apiPresent) return;
        lock (s_gate)
        {
            if (s_subscribed || !s_apiPresent) return;
            try
            {
                if (s_jobsChangedEvent == null)
                {
                    Log.LogWarning("[CLUTTER] RoadBridgeJobsApi.JobsChanged event not found; automatic warning retirement unavailable");
                }
                else if (s_jobsChangedEvent.EventHandlerType != typeof(Action))
                {
                    Log.LogWarning($"[CLUTTER] RoadBridgeJobsApi.JobsChanged has unexpected handler type '{s_jobsChangedEvent.EventHandlerType}' (expected Action)");
                }
                else
                {
                    Action handler = OnBridgeJobsChanged;
                    s_jobsChangedEvent.AddEventHandler(null, handler);
                    s_jobsChangedHandler = handler;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.LogWarning($"[CLUTTER] Failed subscribing to RoadBridgeJobsApi.JobsChanged: {ex.Message}");
            }
            finally
            {
                s_subscribed = true;
            }
        }
    }

    private static void OnBridgeJobsChanged()
    {
        List<ClutterGroupPlan> groups = RoadClutterState.SnapshotAllGroups();
        HashSet<string>? checkedJobs = null;
        for (int i = 0; i < groups.Count; i++)
        {
            ClutterGroupPlan g = groups[i];
            if (g.Retired || string.IsNullOrEmpty(g.BridgeJobId)) continue;
            checkedJobs ??= new HashSet<string>(StringComparer.Ordinal);
            if (!checkedJobs.Add(g.BridgeJobId)) continue;
            if (!IsJobUncompleted(g.BridgeJobId))
                RoadClutterManager.RetireBridgeJobClutter(g.BridgeJobId);
        }
        RoadClutterManager.InvalidateIndex();
    }

    /// <summary>Current Bridge Jobs revision when <c>RoadBridgeJobsApi</c> is present; 0 when absent.</summary>
    public static int LinkRevision
    {
        get
        {
            EnsureResolved();
            if (!s_apiPresent || s_revisionProp == null) return 0;
            try
            {
                if (s_revisionProp.GetValue(null) is int rev)
                    return rev;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.LogWarning($"[CLUTTER] RoadBridgeJobsApi.Revision read failed: {ex.Message}");
            }
            return 0;
        }
    }

    /// <summary>
    /// Checks whether <paramref name="position"/> lies inside any uncompleted bridge job's build corridor
    /// expanded by <paramref name="extraPadding"/> metres. Delegates to <c>RoadBridgeJobsApi.IsPointInUncompletedJobCorridor</c>
    /// when Bridge Jobs is active; falls back to <paramref name="fallbackJobs"/> only when the API is absent.
    /// </summary>
    public static bool IsPointInUncompletedJobCorridor(
        Vector3 position,
        float extraPadding,
        IReadOnlyList<ClutterBridgeJobInfo>? fallbackJobs = null)
    {
        EnsureResolved();
        if (s_apiPresent && s_isPointInCorridorMethod != null && Ready)
        {
            try
            {
                if (s_isPointInCorridorMethod.Invoke(null, new object[] { position, extraPadding }) is bool hit && hit)
                    return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.LogWarning($"[CLUTTER] RoadBridgeJobsApi.IsPointInUncompletedJobCorridor failed: {ex.Message}");
            }
        }

        if (fallbackJobs == null || fallbackJobs.Count == 0)
            return false;

        Vector2 p = new(position.x, position.z);
        for (int i = 0; i < fallbackJobs.Count; i++)
        {
            ClutterBridgeJobInfo job = fallbackJobs[i];
            if (!job.IsUncompleted) continue;
            Vector2 dir = job.ToBank2D - job.FromBank2D;
            float span = dir.magnitude;
            if (span < 0.1f) continue;
            dir = dir * (1f / span);
            Vector2 rel = p - job.FromBank2D;
            float along = Vector2.Dot(rel, dir);
            float across = Mathf.Abs(rel.x * (-dir.y) + rel.y * dir.x);
            if (along >= -(FallbackCorridorBankMargin + extraPadding)
                && along <= span + FallbackCorridorBankMargin + extraPadding
                && across <= FallbackCorridorHalfWidth + extraPadding)
                return true;
        }
        return false;
    }

    /// <summary>True when <c>RoadBridgeJobsApi</c> is active and <paramref name="crossing"/> matches an uncompleted bridge job.</summary>
    public static bool BlocksTopologyLink(RoadCrossing? crossing)
    {
        if (crossing == null) return false;
        if (!Ready) return false;

        List<ClutterBridgeJobInfo> openJobs = UncompletedSnapshot();
        if (openJobs.Count == 0) return false;
        float r2 = BridgeLayout.SameSiteRadius * BridgeLayout.SameSiteRadius;
        for (int i = 0; i < openJobs.Count; i++)
        {
            ClutterBridgeJobInfo job = openJobs[i];
            if (((crossing.FromBank - job.FromBank2D).sqrMagnitude <= r2 && (crossing.ToBank - job.ToBank2D).sqrMagnitude <= r2)
                || ((crossing.FromBank - job.ToBank2D).sqrMagnitude <= r2 && (crossing.ToBank - job.FromBank2D).sqrMagnitude <= r2))
                return true;
        }
        return false;
    }

    /// <summary>Snapshot of currently uncompleted bridge jobs via public <c>RoadBridgeJobsApi</c>; empty list when absent or off.</summary>
    public static List<ClutterBridgeJobInfo> UncompletedSnapshot()
    {
        var result = new List<ClutterBridgeJobInfo>();
        EnsureResolved();
        if (!s_apiPresent || !Ready || s_getJobIdsMethod == null || s_tryGetJobMethod == null || s_tryGetJobStatusMethod == null)
            return result;

        try
        {
            if (s_getJobIdsMethod.Invoke(null, null) is not IList<string> ids)
                return result;

            for (int i = 0; i < ids.Count; i++)
            {
                string id = ids[i];
                if (string.IsNullOrEmpty(id) || !IsJobUncompleted(id))
                    continue;
                object?[] jobArgs = { id, null, null, null, null, null, null, null, null, null };
                if (s_tryGetJobMethod.Invoke(null, jobArgs) is bool ok && ok
                    && jobArgs[2] is Vector3 fromBank && jobArgs[3] is Vector3 toBank)
                {
                    result.Add(new ClutterBridgeJobInfo(id, fromBank, toBank, isUncompleted: true));
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.LogWarning($"[CLUTTER] Failed reading uncompleted bridge jobs from RoadBridgeJobsApi: {ex.Message}");
            result.Clear();
        }
        return result;
    }

    /// <summary>True when <c>RoadBridgeJobsApi</c> is active and <paramref name="jobId"/> has status <c>open</c> or <c>claimed</c>.</summary>
    public static bool IsJobUncompleted(string jobId)
    {
        if (string.IsNullOrEmpty(jobId)) return false;
        EnsureResolved();
        if (!s_apiPresent || s_tryGetJobStatusMethod == null) return false;
        try
        {
            object?[] args = { jobId, null, null, null, null };
            if (s_tryGetJobStatusMethod.Invoke(null, args) is not bool found || !found)
                return false;
            string status = args[1] as string ?? "";
            return string.Equals(status, "open", StringComparison.OrdinalIgnoreCase)
                || string.Equals(status, "claimed", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.LogWarning($"[CLUTTER] RoadBridgeJobsApi.TryGetJobStatus('{jobId}') failed: {ex.Message}");
            return false;
        }
    }
}
