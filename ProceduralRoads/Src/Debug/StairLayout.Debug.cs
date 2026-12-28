using System.Linq;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

public static partial class StairLayout
{

    /// <summary>Rows the search did not fit for the ridge (<see cref="RoadRidges.Kind.Ridge"/>) or the trench their walk builds.</summary>
    internal static int RidgeRows => s_ridgeRows;

    internal static string SearchCost()
    {
        string One(int d) => FormattableString.Invariant(
            $"{(d == 0 ? "up" : "down")} {SearchCount[d]} searches, {SearchExpansions[d]} expanded, {SearchRows[d]} rows tried ({Search180Rows[d]} in a 180's rows off a taken state, {SearchSkipped[d]} not fitted into an expanded state, {SearchAgain[d]} searches run again), {SearchTicks[d] * 1.0 / System.Diagnostics.Stopwatch.Frequency:F1} s");
        return One(0) + "; " + One(1);
    }

    /// <summary>Search counters (the roads log's search tally, log only): every layout search by tier, cause, retry and kit: searches,
    /// reached, stalled ("no nearer the goal"), out of budget, no piece fits, other; kept (at least half its walked pieces stand in
    /// <paramref name="built"/>, the network's staircases as built), expansions, time summed over threads and its kept share, searches
    /// run again (S5); then the totals, the time on layouts never kept, the kept layouts' cuts, the trust catches by kit and class,
    /// and the shaped face's refusals by cause.</summary>
    internal static IEnumerable<string> SearchTally(IReadOnlyList<StairRun> built)
    {
        var walked = new HashSet<long>();
        foreach (StairRun run in built)
            foreach (StructurePiece p in run.Pieces)
                if (p.Kind is StructurePieceKind.StairStep or StructurePieceKind.StairFloor) walked.Add(PointKey(p.Position));
        var rows = new SortedDictionary<string, long[]>(StringComparer.Ordinal);
        long all = 0, keptTicks = 0, n = 0, kept = 0, keptShaped = 0, over4 = 0, over6 = 0, over8 = 0;
        float deepest = 0f;
        double f = System.Diagnostics.Stopwatch.Frequency;
        foreach (SearchRecord s in s_searches)
        {
            bool isKept = false;
            if (s.Walk is { Length: > 0 } w)
            {
                int on = 0;
                foreach (long k in w) if (walked.Contains(k)) on++;
                isKept = 2 * on >= w.Length;
            }
            if (!rows.TryGetValue(s.Key, out long[]? row)) rows[s.Key] = row = new long[11];
            row[0]++; row[1 + s.Outcome]++;
            if (isKept) { row[6]++; row[9] += s.Ticks; }
            row[7] += s.Expansions; row[8] += s.Ticks; row[10] += s.Again;
            n++; all += s.Ticks;
            if (!isKept) continue;
            kept++; keptTicks += s.Ticks;
            if (s.ShapedRows > 0) keptShaped++;
            deepest = Mathf.Max(deepest, s.MaxCut);
            if (s.MaxCut > 4f) over4++;
            if (s.MaxCut > 6f) over6++;
            if (s.MaxCut > RoadRules.OfNetwork.ShapedLimit) over8++;
        }
        foreach (var kv in rows)
        {
            long[] r = kv.Value;
            yield return FormattableString.Invariant(
                $"[STAIRS] search tally {kv.Key}: {r[0]} searches, reached {r[1]}, stalled {r[2]}, budget {r[3]}, nofit {r[4]}, other {r[5]}, kept {r[6]}, expanded {r[7]}, {r[8] / f:F2} s, kept {r[9] / f:F2} s, again {r[10]}");
        }
        yield return FormattableString.Invariant(
            $"[STAIRS] search tally totals: {n} searches, {kept} kept, {all / f:F1} s summed over threads, {(all - keptTicks) / f:F1} s on searches never kept ({(all == 0 ? 0 : 100.0 * (all - keptTicks) / all):F1} %); kept layouts shaped {keptShaped}, deepest cut {deepest:F2} m, cuts over 4 m {over4}, over 6 m {over6}, over the cap {over8}; built walked pieces {walked.Count}");
        yield return "[STAIRS] search tally trust catches (kittrust, by kit and class): "
            + (s_trustCatches.IsEmpty ? "none" : string.Join("; ", System.Linq.Enumerable.Select(System.Linq.Enumerable.OrderByDescending(s_trustCatches, kv => kv.Value), kv => $"{kv.Value} {kv.Key}")));
        yield return FormattableString.Invariant(
            $"[STAIRS] search tally shaped face refusals: row terrace past the cap {ShapedTerraceCapped}, row batter never meets the slope {ShapedNeverMet}, row face past the cap {ShapedFaceCapped}; wedge batter never meets {WedgeNeverMet}, wedge face past the cap {WedgeFaceCapped}; TrustRejects {TrustRejects}, RelaxedRetries {RelaxedRetries}, SearchAgain {SearchAgain[0] + SearchAgain[1]}");
    }

    /// <summary>
    /// Log only (a count): the staircases of the network whose top a mirror of the foot's
    /// first-flight rule (<see cref="FootStep"/>: no turn back within <see cref="FirstFlightStairs"/> stairs of the foot) would
    /// change: a turn back (a stair row heading 90 degrees or more off the row above it, floors between read through) with
    /// fewer than <see cref="FirstFlightStairs"/> stair rows above it. The same reading from the foot, the rule as it stands, is
    /// counted beside it. Read off the stored runs, their stair rows by height; decides nothing.
    /// </summary>
    internal static IEnumerable<string> TopLastFlightCount(IReadOnlyList<StairRun> runs)
    {
        int tops = 0, feet = 0, read = 0;
        var lines = new List<string>();
        foreach (StairRun run in runs)
        {
            var rows = new List<(float height, float heading, Vector3 at)>();
            foreach (StructurePiece p in run.Pieces.Where(p => p.Kind == StructurePieceKind.StairStep).OrderBy(p => p.Position.y))
                if (rows.Count == 0 || p.Position.y - rows[rows.Count - 1].height > 0.05f) rows.Add((p.Position.y, Wrap(p.YawDegrees + 180f), p.Position));
            if (rows.Count < 2) continue;
            read++;
            static bool Back(float a, float b) => Geometry2D.YawApart(a, b) >= 90f - 0.01f;
            int fromFoot = rows.Count, fromTop = rows.Count;
            for (int i = 1; i < rows.Count; i++) if (Back(rows[i].heading, rows[i - 1].heading)) { fromFoot = i; break; }
            for (int i = rows.Count - 2; i >= 0; i--) if (Back(rows[i].heading, rows[i + 1].heading)) { fromTop = rows.Count - 1 - i; break; }
            if (fromFoot < FirstFlightStairs && fromFoot < rows.Count) feet++;
            if (fromTop < FirstFlightStairs && fromTop < rows.Count)
            {
                tops++;
                Vector3 top = rows[rows.Count - 1].at;
                lines.Add(FormattableString.Invariant($"[STAIRS] last flight: top at ({top.x:F1}, {top.z:F1}, {top.y:F1}) turns back {fromTop} stair row(s) under it ({run.KitName}, {run.From} -> {run.To})"));
            }
        }
        yield return FormattableString.Invariant($"[STAIRS] last flight (count only): {tops} of {read} staircases turn back within {FirstFlightStairs} stair rows of their top; by the same reading {feet} within {FirstFlightStairs} of their foot");
        foreach (string line in lines) yield return line;
    }

    internal static int TrenchRows => s_trenchRows;
}
