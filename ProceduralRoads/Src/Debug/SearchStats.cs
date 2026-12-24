using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Where generation time goes, by kind of search: how many, how many found
/// a road, how many spent their whole iteration budget, and the wall time of
/// each group summed over threads. Thread-safe; reset per generation. Kept only with
/// PROCEDURALROADS_TIMINGS on: off, no search reads the clock or counts.
/// </summary>
public static class SearchStats
{
    /// <summary>By <see cref="SearchKind"/>.</summary>
    private static readonly string[] Names = { "pricing searches", "build searches", "join searches", "stair layouts", "landing entries" };
    private static readonly long[] s_count = new long[Names.Length], s_found = new long[Names.Length], s_maxed = new long[Names.Length], s_iterations = new long[Names.Length];
    private static readonly long[] s_ticks = new long[Names.Length], s_maxedTicks = new long[Names.Length];

    public static void Reset()
    {
        foreach (long[] a in new[] { s_count, s_found, s_maxed, s_iterations, s_ticks, s_maxedTicks }) System.Array.Clear(a, 0, a.Length);
        System.Threading.Interlocked.Exchange(ref s_meanderRows, 0);
        System.Threading.Interlocked.Exchange(ref s_cellRows, 0);
        RoadPathfinder.ResetResumedCounts();
    }

    /// <summary>The meander rows the generation's pathfinders kept (RoadPathfinder.MeanderCost), each held until the
    /// pathfinders are let go: one a cell a finder priced a step from, per finder.</summary>
    private static long s_meanderRows;

    /// <summary>A pathfinder kept a new meander row.</summary>
    internal static void MeanderRowKept() => System.Threading.Interlocked.Increment(ref s_meanderRows);

    /// <summary>The cell rows the generation's pathfinders kept (RoadPathfinder.RowOf: the interior water bits and the
    /// meander fields of a cell's steps), each held until the pathfinders are let go.</summary>
    private static long s_cellRows;

    /// <summary>A pathfinder kept a new cell row.</summary>
    internal static void CellRowKept() => System.Threading.Interlocked.Increment(ref s_cellRows);

    /// <summary>The estimated bytes a meander row adds to its cell row: a float a direction, inline.</summary>
    internal static long MeanderRowBytes => 4L * RoadPathfinder.Directions.Length;

    // The same, for the thread's own island: an island is built on one worker, so these say
    // where ONE island's time went (searches lent to other threads are not in them).
    [System.ThreadStatic] private static long[]? t_count, t_maxed, t_ticks;

    /// <summary>Start this thread's island tally.</summary>
    public static void ResetThread()
    {
        t_count = new long[Names.Length]; t_maxed = new long[Names.Length]; t_ticks = new long[Names.Length];
    }

    /// <summary>This thread's island so far: seconds/searches (spent their budget) per kind.</summary>
    public static string BriefThread()
    {
        if (t_count == null) return "nothing timed";
        var parts = new List<string>();
        for (int k = 0; k < Names.Length; k++)
            if (t_count[k] > 0) parts.Add($"{Names[k]} {Seconds(t_ticks![k]):F0}s/{t_count[k]} ({t_maxed![k]} spent the budget)");
        return parts.Count == 0 ? "nothing timed" : string.Join(", ", parts);
    }

    internal static void Record(SearchKind search, bool found, bool maxed, long iterations, long beganTimestamp)
    {
        int kind = (int)search;
        long ticks = System.Diagnostics.Stopwatch.GetTimestamp() - beganTimestamp;
        if (t_count != null)
        {
            t_count[kind]++; t_ticks![kind] += ticks;
            if (maxed) t_maxed![kind]++;
        }
        System.Threading.Interlocked.Increment(ref s_count[kind]);
        if (found) System.Threading.Interlocked.Increment(ref s_found[kind]);
        System.Threading.Interlocked.Add(ref s_iterations[kind], iterations);
        System.Threading.Interlocked.Add(ref s_ticks[kind], ticks);
        if (!maxed) return;
        System.Threading.Interlocked.Increment(ref s_maxed[kind]);
        System.Threading.Interlocked.Add(ref s_maxedTicks[kind], ticks);
    }

    private static double Seconds(long ticks) => ticks / (double)System.Diagnostics.Stopwatch.Frequency;

    /// <summary>Thread time so far by kind, on one line: for the per-island
    /// progress lines, so a run still loading says where its time goes.</summary>
    public static string Brief()
    {
        var parts = new List<string>();
        for (int k = 0; k < Names.Length; k++)
            if (s_count[k] > 0) parts.Add($"{Names[k]} {Seconds(System.Threading.Interlocked.Read(ref s_ticks[k])):F0}s/{System.Threading.Interlocked.Read(ref s_count[k])}");
        return parts.Count == 0 ? "nothing timed" : string.Join(", ", parts);
    }

    /// <summary>One line per kind that ran, and the meander rows kept.</summary>
    public static IEnumerable<string> Describe()
    {
        long rows = System.Threading.Interlocked.Read(ref s_meanderRows), cells = System.Threading.Interlocked.Read(ref s_cellRows);
        if (rows > 0)
            yield return System.FormattableString.Invariant(
                $"meander rows kept (RoadPathfinder.MeanderCost, all finders): {rows}, about {rows * MeanderRowBytes / (1024.0 * 1024.0):F1} MB ({MeanderRowBytes} B a row, inline in the cell rows: {cells} cell rows with their water bits, about {cells * (long)RoadPathfinder.CellRowBytes / (1024.0 * 1024.0):F1} MB, {RoadPathfinder.CellRowBytes} B a row)");
        long resumed = System.Threading.Interlocked.Read(ref RoadPathfinder.SearchesResumed);
        if (resumed > 0) yield return $"searches gone on from an earlier one: {resumed}, {System.Threading.Interlocked.Read(ref RoadPathfinder.StepsResumed)} iterations not made again; journals at most {RoadPathfinder.MostBytes / (1024.0 * 1024.0):F0} MB a worker";
        for (int k = 0; k < Names.Length; k++)
        {
            if (s_count[k] == 0) continue;
            yield return $"{Names[k]}: {s_count[k]}, {s_found[k]} succeeded, {s_maxed[k]} spent the whole budget " +
                         $"({Seconds(s_maxedTicks[k]):F0} s of {Seconds(s_ticks[k]):F0} s summed over threads), " +
                         $"{s_iterations[k] / (double)s_count[k]:F0} iterations each";
        }
    }
}

/// <summary>
/// The wall time of every whole-site solve (BridgeStructures.Solve), by kind: viaduct, stone bridge, wood bridge (the railed
/// and Dvergr wood kits), ford span; a crossing laid as road is not counted. Recorded only with PROCEDURALROADS_TIMINGS
/// (<see cref="DevBuild.Timings"/>).
/// </summary>
public static class SolveTimes
{
    private static readonly Dictionary<string, List<double>> s_ms = new();

    internal static void Record(RoadCrossing crossing, BridgeStructures.Kit? kit, long ticks)
    {
        string kind = crossing.Kind == CrossingKind.Ford ? "ford span"
            : kit == BridgeStructures.Kit.DvergrViaduct ? "viaduct" : kit == BridgeStructures.Kit.Stone ? "stone bridge" : "wood bridge";
        lock (s_ms)
        {
            if (!s_ms.TryGetValue(kind, out List<double>? times)) s_ms[kind] = times = new List<double>();
            times.Add(ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        }
    }

    public static void Reset() { lock (s_ms) s_ms.Clear(); }

    /// <summary>Per kind: solves, total, p95 and max, milliseconds; "none timed" for none.</summary>
    public static string Summary()
    {
        var parts = new List<string>();
        lock (s_ms)
            foreach (var kv in s_ms)
            {
                var sorted = new List<double>(kv.Value);
                sorted.Sort();
                double total = 0;
                foreach (double t in sorted) total += t;
                double p95 = sorted[Mathf.Clamp(Mathf.CeilToInt(sorted.Count * 0.95f) - 1, 0, sorted.Count - 1)];
                parts.Add(System.FormattableString.Invariant(
                    $"{kv.Key} {sorted.Count} solves, total {total:F0} ms, p95 {p95:F1} ms, max {sorted[sorted.Count - 1]:F1} ms"));
            }
        parts.Sort(System.StringComparer.Ordinal);
        return parts.Count == 0 ? "none timed" : string.Join("; ", parts);
    }
}
