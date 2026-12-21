using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// A staircase wider than one stair is one wider stair, not stairs side by side (the one owner of a wide staircase's lanes):
/// its rows, each its lanes' pieces side by side (stairs or 2 x 2 floors of one heading and one underside, their back edges on
/// one line, each a lane's width from the next), walked as one walk with one inside (uphill) edge and one outside
/// (downhill) edge. Its dressing asks this owner for its rows and lays for each row as for one walk: its railing on the
/// row's two outer sides only (<see cref="StairRailing"/>), its supports and the vines on them on the outside lane, the
/// inside lanes walled down to them, hidden under the walk (<see cref="StairSupport"/>). A staircase one stair wide has
/// no rows: each piece is its own walk, as before. Pure logic.
/// </summary>
public static class StairLanes
{
    /// <summary>Whether two walks are lanes of one row side by side.</summary>
    internal static bool SideBySide(StairSupport.Walk a, StairSupport.Walk b)
    {
        if (a.Stair != b.Stair || (!a.Stair && (a.Across < StairLayout.PieceRun - 0.01f || a.Depth < StairLayout.PieceRun - 0.01f
                || b.Across < StairLayout.PieceRun - 0.01f || b.Depth < StairLayout.PieceRun - 0.01f))) return false;
        if (FloatBits.Abs(RailingCatalogue.Delta(a.Heading, b.Heading)) > 0.01f || FloatBits.Abs(a.Underside - b.Underside) > 0.01f) return false;
        Vector2 d = b.Back - a.Back;
        return FloatBits.Abs(Vector2.Dot(d, a.Dir)) < 0.01f && FloatBits.Abs(FloatBits.Abs(Vector2.Dot(d, a.Right)) - (a.Across + b.Across) / 2f) < 0.01f;
    }

    /// <summary>The rows of a staircase <paramref name="width"/> wide among <paramref name="walks"/> (only those
    /// <paramref name="among"/> says, all where null): each row the indices of its lanes, ordered from its left to its right
    /// (along the first lane's <see cref="StairSupport.Walk.Right"/>). A walk in no row is in none of them; none at a stair's width.</summary>
    internal static List<List<int>> Rows(IReadOnlyList<StairSupport.Walk> walks, float width, System.Func<int, bool>? among = null)
    {
        var rows = new List<List<int>>();
        if (!StairLayout.IsRow(width)) return rows;
        int n = walks.Count;
        var group = new int[n];
        for (int i = 0; i < n; i++) group[i] = i;
        int Root(int i) { while (group[i] != i) i = group[i] = group[group[i]]; return i; }
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
                if ((among == null || (among(i) && among(j))) && SideBySide(walks[i], walks[j])) group[Root(j)] = Root(i);
        var byRoot = new Dictionary<int, List<int>>();
        for (int i = 0; i < n; i++)
        {
            int r = Root(i);
            if (!byRoot.TryGetValue(r, out List<int>? row)) byRoot[r] = row = new List<int>();
            row.Add(i);
        }
        foreach (List<int> row in byRoot.Values)
        {
            if (row.Count < 2) continue;
            StairSupport.Walk first = walks[row[0]];
            row.Sort((a, b) => Vector2.Dot(walks[a].Back - first.Back, first.Right).CompareTo(Vector2.Dot(walks[b].Back - first.Back, first.Right)));
            rows.Add(row);
        }
        rows.Sort((a, b) => a[0].CompareTo(b[0]));
        return rows;
    }

    /// <summary>A row's lanes as one walk across them all: its sides the outer lanes' outer edges.</summary>
    internal static StairSupport.Walk Joined(IReadOnlyList<StairSupport.Walk> walks, IReadOnlyList<int> row)
    {
        StairSupport.Walk first = walks[row[0]];
        float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
        foreach (int i in row)
        {
            float at = Vector2.Dot(walks[i].Back - first.Back, first.Right);
            lo = Mathf.Min(lo, at - walks[i].Across / 2f);
            hi = Mathf.Max(hi, at + walks[i].Across / 2f);
        }
        return new StairSupport.Walk(first.Back + first.Right * ((lo + hi) / 2f), first.Heading, first.Depth, hi - lo, first.Underside,
            first.Stair, first.Thickness);
    }
}
