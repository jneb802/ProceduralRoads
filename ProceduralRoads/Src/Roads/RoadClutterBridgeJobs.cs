using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Standalone projection of an optional Bridge Job site used by RoadClutter indexing and corridor exclusion
/// without taking a compile-time dependency on Bridge Jobs (PR #60).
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
/// Optional runtime reflection bridge to Bridge Jobs (<c>ProceduralRoads.BridgeJobRegistry</c> /
/// <c>ProceduralRoads.RoadBridgeJobsApi</c>). When Bridge Jobs is not compiled or installed, every query safely
/// returns empty/false/0 so RoadClutter runs 100% standalone on Procedural Roads 2.0; when Bridge Jobs IS present
/// at runtime, RoadClutter automatically avoids uncompleted bridge-job build corridors, omits blocked crossings
/// from sign distances, and retires temporary BridgeJob warning posts when jobs close.
/// </summary>
internal static class RoadClutterBridgeJobs
{
    /// <summary>Bank margin along the crossing matching BridgeJobEvaluator's build corridor (metres).</summary>
    public const float CorridorBankMargin = 2f;

    /// <summary>Half-width across the crossing matching BridgeJobEvaluator's build corridor (metres).</summary>
    public const float CorridorHalfWidth = 4f;

    private static readonly object s_gate = new();
    private static bool s_resolved;
    private static bool s_subscribed;

    private static PropertyInfo? s_linkRevisionProp;
    private static PropertyInfo? s_apiRevisionProp;
    private static MethodInfo? s_blocksTopologyLinkMethod;
    private static MethodInfo? s_uncompletedSnapshotMethod;
    private static MethodInfo? s_tryGetMethod;
    private static EventInfo? s_changedEvent;

    private static PropertyInfo? s_recJobIdProp;
    private static PropertyInfo? s_recFromBankProp;
    private static PropertyInfo? s_recToBankProp;
    private static PropertyInfo? s_recIsUncompletedProp;

    private static void EnsureResolved()
    {
        if (s_resolved) return;
        lock (s_gate)
        {
            if (s_resolved) return;
            try
            {
                Type? registry = RoadClutterCatalog.FindTypeByName("ProceduralRoads.BridgeJobRegistry");
                if (registry != null)
                {
                    const BindingFlags StaticAny = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                    s_linkRevisionProp = registry.GetProperty("LinkRevision", StaticAny);
                    s_blocksTopologyLinkMethod = registry.GetMethod("BlocksTopologyLink", StaticAny, null, new[] { typeof(RoadCrossing) }, null);
                    s_uncompletedSnapshotMethod = registry.GetMethod("UncompletedSnapshot", StaticAny, null, Type.EmptyTypes, null);
                    s_changedEvent = registry.GetEvent("Changed", StaticAny);

                    foreach (MethodInfo m in registry.GetMethods(StaticAny))
                    {
                        if (m.Name != "TryGet") continue;
                        ParameterInfo[] ps = m.GetParameters();
                        if (ps.Length == 2 && ps[0].ParameterType == typeof(string) && ps[1].IsOut)
                        {
                            s_tryGetMethod = m;
                            Type? recType = ps[1].ParameterType.GetElementType();
                            if (recType != null) BindRecordProperties(recType);
                            break;
                        }
                    }

                    if (s_recJobIdProp == null && s_uncompletedSnapshotMethod != null)
                    {
                        Type ret = s_uncompletedSnapshotMethod.ReturnType;
                        if (ret.IsGenericType)
                            BindRecordProperties(ret.GetGenericArguments()[0]);
                    }
                }

                Type? api = RoadClutterCatalog.FindTypeByName("ProceduralRoads.RoadBridgeJobsApi");
                if (api != null)
                    s_apiRevisionProp = api.GetProperty("Revision", BindingFlags.Public | BindingFlags.Static);
            }
            catch
            {
                // Optional integration: never fail clutter if reflection lookup encounters an incompatible build.
            }
            finally
            {
                s_resolved = true;
            }
        }
    }

    private static void BindRecordProperties(Type recType)
    {
        const BindingFlags InstAny = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        s_recJobIdProp = recType.GetProperty("JobId", InstAny);
        s_recFromBankProp = recType.GetProperty("FromBank", InstAny);
        s_recToBankProp = recType.GetProperty("ToBank", InstAny);
        s_recIsUncompletedProp = recType.GetProperty("IsUncompleted", InstAny);
    }

    /// <summary>Subscribes once to optional BridgeJobRegistry.Changed so closed jobs retire warning clutter automatically.</summary>
    public static void EnsureSubscribed()
    {
        EnsureResolved();
        if (s_subscribed || s_changedEvent == null) return;
        lock (s_gate)
        {
            if (s_subscribed || s_changedEvent == null) return;
            try
            {
                Action<bool, string?> handler = OnBridgeJobsChanged;
                if (s_changedEvent.EventHandlerType == typeof(Action<bool, string?>))
                    s_changedEvent.AddEventHandler(null, handler);
            }
            catch
            {
                // Ignore if an incompatible event signature is present.
            }
            finally
            {
                s_subscribed = true;
            }
        }
    }

    private static void OnBridgeJobsChanged(bool fullSnapshot, string? changedJobId)
    {
        if (!string.IsNullOrEmpty(changedJobId) && !IsJobUncompleted(changedJobId!))
            RoadClutterManager.RetireBridgeJobClutter(changedJobId!);
        RoadClutterManager.InvalidateIndex();
    }

    /// <summary>Current Bridge Jobs link revision when installed; 0 when standalone.</summary>
    public static int LinkRevision
    {
        get
        {
            EnsureResolved();
            try
            {
                if (s_linkRevisionProp != null && s_linkRevisionProp.GetValue(null) is int lr)
                    return lr;
                if (s_apiRevisionProp != null && s_apiRevisionProp.GetValue(null) is int ar)
                    return ar;
            }
            catch
            {
                // Fallback to standalone 0.
            }
            return 0;
        }
    }

    /// <summary>True when Bridge Jobs is installed and <paramref name="crossing"/> is blocked by an uncompleted bridge job.</summary>
    public static bool BlocksTopologyLink(RoadCrossing? crossing)
    {
        if (crossing == null) return false;
        EnsureResolved();
        if (s_blocksTopologyLinkMethod == null) return false;
        try
        {
            return s_blocksTopologyLinkMethod.Invoke(null, new object[] { crossing }) is bool b && b;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Snapshot of currently uncompleted bridge jobs when Bridge Jobs is installed; empty list when standalone.</summary>
    public static List<ClutterBridgeJobInfo> UncompletedSnapshot()
    {
        var result = new List<ClutterBridgeJobInfo>();
        EnsureResolved();
        if (s_uncompletedSnapshotMethod == null) return result;
        try
        {
            if (s_uncompletedSnapshotMethod.Invoke(null, null) is not IEnumerable list)
                return result;
            foreach (object? item in list)
            {
                if (item == null) continue;
                if (s_recJobIdProp == null) BindRecordProperties(item.GetType());
                if (s_recJobIdProp == null || s_recFromBankProp == null || s_recToBankProp == null)
                    continue;
                string id = s_recJobIdProp.GetValue(item) as string ?? "";
                if (s_recFromBankProp.GetValue(item) is not Vector3 fromBank) continue;
                if (s_recToBankProp.GetValue(item) is not Vector3 toBank) continue;
                bool uncompleted = s_recIsUncompletedProp == null
                    || (s_recIsUncompletedProp.GetValue(item) is bool u && u);
                if (uncompleted)
                    result.Add(new ClutterBridgeJobInfo(id, fromBank, toBank, isUncompleted: true));
            }
        }
        catch
        {
            result.Clear();
        }
        return result;
    }

    /// <summary>True when Bridge Jobs is installed and <paramref name="jobId"/> still exists as an uncompleted job.</summary>
    public static bool IsJobUncompleted(string jobId)
    {
        if (string.IsNullOrEmpty(jobId)) return false;
        EnsureResolved();
        if (s_tryGetMethod == null) return false;
        try
        {
            object?[] args = { jobId, null };
            if (s_tryGetMethod.Invoke(null, args) is not bool found || !found || args[1] == null)
                return false;
            object record = args[1]!;
            if (s_recIsUncompletedProp == null) BindRecordProperties(record.GetType());
            return s_recIsUncompletedProp != null && s_recIsUncompletedProp.GetValue(record) is bool u && u;
        }
        catch
        {
            return false;
        }
    }
}
