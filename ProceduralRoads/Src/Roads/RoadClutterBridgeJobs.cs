using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>An uncompleted bridge job's site as road clutter reads it: its id and its two banks.</summary>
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
/// What road clutter asks of the bridge jobs: the owner of bridge jobs answers, given to
/// <see cref="RoadClutterBridgeJobs.Use"/> once at its start.
/// </summary>
internal interface IClutterBridgeJobs
{
    /// <summary>Changes whenever a job opens, is claimed or closes.</summary>
    int Revision { get; }

    /// <summary>The jobs still open or claimed.</summary>
    IReadOnlyList<ClutterBridgeJobInfo> Uncompleted();

    /// <summary>Whether <paramref name="position"/>, grown by <paramref name="padding"/> metres, is inside an uncompleted
    /// job's build corridor (the owner's corridor rule).</summary>
    bool InUncompletedCorridor(Vector3 position, float padding);

    /// <summary>Raised after <see cref="Revision"/> changes.</summary>
    event Action Changed;
}

/// <summary>
/// Road clutter's one link to the bridge jobs (docs/OWNERS.md): every question clutter has of them goes through here, to the
/// owner given by <see cref="Use"/>. With none given no job is open: no warning clutter is planned, no corridor is held, no
/// crossing is blocked.
/// </summary>
internal static class RoadClutterBridgeJobs
{
    private static IClutterBridgeJobs? s_jobs;

    /// <summary>Links clutter to the bridge jobs owner (null unlinks): its <see cref="IClutterBridgeJobs.Changed"/> retires
    /// the warning clutter of the jobs that closed and drops the cached clutter index.</summary>
    internal static void Use(IClutterBridgeJobs? jobs)
    {
        if (s_jobs != null) s_jobs.Changed -= OnBridgeJobsChanged;
        s_jobs = jobs;
        if (jobs != null) jobs.Changed += OnBridgeJobsChanged;
    }

    private static void OnBridgeJobsChanged()
    {
        if (RoadLifecycleManager.WorkersOwnWorld || !RoadLifecycleManager.HoldsTheNetwork)
            return;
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

    /// <summary>The bridge jobs' revision; 0 with no owner linked.</summary>
    public static int LinkRevision => s_jobs?.Revision ?? 0;

    /// <summary>Whether <paramref name="position"/>, grown by <paramref name="padding"/> metres, is inside an uncompleted bridge
    /// job's build corridor, by the bridge jobs owner's rule.</summary>
    public static bool IsPointInUncompletedJobCorridor(Vector3 position, float padding) =>
        s_jobs != null && s_jobs.InUncompletedCorridor(position, padding);

    /// <summary>Whether <paramref name="crossing"/> is the site of one of <paramref name="jobs"/> still uncompleted: both its
    /// banks within <see cref="BridgeLayout.SameSiteRadius"/> of the job's, either way round.</summary>
    public static bool BlocksTopologyLink(RoadCrossing? crossing, IReadOnlyList<ClutterBridgeJobInfo>? jobs)
    {
        if (crossing == null || jobs == null) return false;
        float r2 = BridgeLayout.SameSiteRadius * BridgeLayout.SameSiteRadius;
        for (int i = 0; i < jobs.Count; i++)
        {
            ClutterBridgeJobInfo job = jobs[i];
            if (!job.IsUncompleted) continue;
            if (((crossing.FromBank - job.FromBank2D).sqrMagnitude <= r2 && (crossing.ToBank - job.ToBank2D).sqrMagnitude <= r2)
                || ((crossing.FromBank - job.ToBank2D).sqrMagnitude <= r2 && (crossing.ToBank - job.FromBank2D).sqrMagnitude <= r2))
                return true;
        }
        return false;
    }

    /// <summary>The uncompleted bridge jobs now; empty with no owner linked.</summary>
    public static List<ClutterBridgeJobInfo> UncompletedSnapshot() =>
        s_jobs == null ? new List<ClutterBridgeJobInfo>() : new List<ClutterBridgeJobInfo>(s_jobs.Uncompleted());

    /// <summary>Whether <paramref name="jobId"/> is a bridge job still open or claimed.</summary>
    public static bool IsJobUncompleted(string jobId)
    {
        if (string.IsNullOrEmpty(jobId) || s_jobs == null) return false;
        IReadOnlyList<ClutterBridgeJobInfo> open = s_jobs.Uncompleted();
        for (int i = 0; i < open.Count; i++)
            if (open[i].IsUncompleted && string.Equals(open[i].JobId, jobId, StringComparison.Ordinal))
                return true;
        return false;
    }
}
