using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The saved road data read back as a table (dev command road_laid_dump, LaidDumpCommands): each laid road's pieces in travel
/// order (RoadSpatialGrid.LaidRoadAt), and per point the surface height the network stores for it now
/// (RoadSpatialGrid.StoredAt: the height the terrain writer levels to, an append's raise included), its stored kind
/// (RoadSpatialGrid.RoadPoint.Kind) and, where it lies on a staircase (StairStructures.Runs) or a crossing
/// (RoadNetworkGenerator.GetRoadCrossings: bridge, viaduct, a ford's style), that structure. Nothing here keeps a copy of road
/// data: every row is read through the owners when asked.
/// </summary>
public static class LaidDump
{
    /// <summary>One point of a laid road.</summary>
    public readonly struct Row
    {
        public readonly int Road, Piece, Point;
        public readonly string Label, Kind;
        public readonly float X, Y, Z;
        public Row(int road, string label, int piece, int point, float x, float y, float z, string kind)
        { Road = road; Label = label; Piece = piece; Point = point; X = x; Y = y; Z = z; Kind = kind; }
    }

    /// <summary>The TSV header, one place for the writer and the tests.</summary>
    public const string Header = "road\tlabel\tpiece\tpoint\tx\ty\tz\tkind";

    /// <summary>How far a point may lie off a staircase's or a crossing's line and still be on it, metres.</summary>
    private const float OnStructure = 2f;

    /// <summary>Every point of every laid road with a point within <paramref name="radius"/> of <paramref name="centre"/>
    /// (all roads without a centre), roads in laid order, pieces and points in travel order.</summary>
    public static List<Row> Roads(Vector2? centre, float radius)
    {
        var rows = new List<Row>();
        var structures = new Structures();
        int count = RoadSpatialGrid.LaidCount;
        for (int r = 0; r < count; r++)
        {
            var (label, pieces) = RoadSpatialGrid.LaidRoadAt(r);
            if (centre is Vector2 c && !Within(pieces, c, radius)) continue;
            Add(rows, r, label, pieces, 0, int.MaxValue, structures);
        }
        return rows;
    }

    /// <summary>The stretch of the one laid road that lies nearest both <paramref name="a"/> and <paramref name="b"/> (the least
    /// sum of the distances to its nearest point of each), from its point nearest the one to its point nearest the other, in
    /// travel order. Empty where no road is laid.</summary>
    public static List<Row> Along(Vector2 a, Vector2 b)
    {
        int best = -1, bestFrom = 0, bestTo = 0;
        float bestScore = float.PositiveInfinity;
        int count = RoadSpatialGrid.LaidCount;
        for (int r = 0; r < count; r++)
        {
            var (_, pieces) = RoadSpatialGrid.LaidRoadAt(r);
            int n = 0, na = -1, nb = -1;
            float da = float.PositiveInfinity, db = float.PositiveInfinity;
            foreach (Vector2[] piece in pieces)
                foreach (Vector2 p in piece)
                {
                    float x = Vector2.Distance(p, a), y = Vector2.Distance(p, b);
                    if (x < da) { da = x; na = n; }
                    if (y < db) { db = y; nb = n; }
                    n++;
                }
            if (na < 0 || da + db >= bestScore) continue;
            bestScore = da + db; best = r; bestFrom = Math.Min(na, nb); bestTo = Math.Max(na, nb);
        }
        var rows = new List<Row>();
        if (best < 0) return rows;
        var (label, laid) = RoadSpatialGrid.LaidRoadAt(best);
        Add(rows, best, label, laid, bestFrom, bestTo, new Structures());
        return rows;
    }

    /// <summary>On a peer that holds no laid record (a client: RoadNetworkSync sends the stored points, not the roads' order): the
    /// stored points within <paramref name="radius"/> of <paramref name="centre"/> (all without one), unordered but sorted by
    /// position, road -1, piece -1.</summary>
    public static List<Row> StoredPoints(Vector2? centre, float radius)
    {
        var rows = new List<Row>();
        var structures = new Structures();
        foreach (RoadSpatialGrid.RoadPoint rp in RoadSpatialGrid.SnapshotAllRoadPoints())
        {
            if (centre is Vector2 c && Vector2.Distance(rp.p, c) > radius) continue;
            rows.Add(new Row(-1, "-", -1, 0, rp.p.x, rp.h, rp.p.y, structures.At(rp.p) ?? KindName(rp)));
        }
        rows.Sort((p, q) => p.X != q.X ? p.X.CompareTo(q.X) : p.Z.CompareTo(q.Z));
        return rows;
    }

    private static bool Within(IReadOnlyList<Vector2[]> pieces, Vector2 c, float radius)
    {
        foreach (Vector2[] piece in pieces)
            foreach (Vector2 p in piece)
                if (Vector2.Distance(p, c) <= radius) return true;
        return false;
    }

    /// <summary>Rows for points <paramref name="from"/>..<paramref name="to"/> (counted along the whole road across its pieces).</summary>
    private static void Add(List<Row> rows, int road, string? label, IReadOnlyList<Vector2[]> pieces, int from, int to, Structures structures)
    {
        int n = 0;
        for (int k = 0; k < pieces.Count; k++)
            for (int i = 0; i < pieces[k].Length; i++, n++)
            {
                if (n < from || n > to) continue;
                Vector2 p = pieces[k][i];
                RoadSpatialGrid.RoadPoint[]? stored = RoadSpatialGrid.StoredAt(new[] { p });
                float y = stored != null ? stored[0].h : float.NaN;
                string kind = structures.At(p) ?? (stored != null ? KindName(stored[0]) : "unstored");
                rows.Add(new Row(road, label ?? "", k, i, p.x, y, p.y, kind));
            }
    }

    /// <summary>The stored kind's name (RoadSpatialGrid.RoadPoint.Kind's numbering).</summary>
    internal static string KindName(RoadSpatialGrid.RoadPoint p) => p.Kind switch
    {
        0 => "road", 1 => "ford", 2 => "cut", 3 => "location", 4 => "unpainted", 5 => "mound", _ => "kind" + p.Kind,
    };

    /// <summary>The table as TSV text: <see cref="Header"/>, then a row each.</summary>
    public static string Tsv(IEnumerable<Row> rows)
    {
        var sb = new StringBuilder(Header).Append('\n');
        foreach (Row r in rows)
            sb.Append(r.Road.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(r.Label).Append('\t')
              .Append(r.Piece.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(r.Point.ToString(CultureInfo.InvariantCulture)).Append('\t')
              .Append(F(r.X)).Append('\t').Append(F(r.Y)).Append('\t').Append(F(r.Z)).Append('\t').Append(r.Kind).Append('\n');
        return sb.ToString();
    }

    private static string F(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>The staircases' and crossings' lines, read once from their owners and hashed by cell, to name the structure a
    /// point lies on.</summary>
    private sealed class Structures
    {
        private const float Cell = 16f;
        private readonly Dictionary<(int, int), List<(Vector2 a, Vector2 b, float reach, string name)>> _cells = new();

        public Structures()
        {
            foreach (StairRun run in StairStructures.Runs) Add(run.From, run.To, Mathf.Max(run.Width * 0.5f, 0f) + OnStructure, "stair");
            foreach (RoadCrossing c in RoadNetworkGenerator.CrossingsSnapshot())
            {
                string name = c.Kind == CrossingKind.Ford ? "ford-" + c.Style.ToString().ToLowerInvariant()
                    : c.Kit == BridgeStructures.Kit.DvergrViaduct ? "viaduct" : "bridge";
                Add(c.FromBank, c.ToBank, OnStructure, name);
            }
        }

        private static (int, int) CellOf(float x, float z) => (Mathf.FloorToInt(x / Cell), Mathf.FloorToInt(z / Cell));

        private void Add(Vector2 a, Vector2 b, float reach, string name)
        {
            var (x0, z0) = CellOf(Mathf.Min(a.x, b.x) - reach, Mathf.Min(a.y, b.y) - reach);
            var (x1, z1) = CellOf(Mathf.Max(a.x, b.x) + reach, Mathf.Max(a.y, b.y) + reach);
            for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++)
                {
                    if (!_cells.TryGetValue((x, z), out var list)) _cells[(x, z)] = list = new();
                    list.Add((a, b, reach, name));
                }
        }

        /// <summary>The name of the crossing (first) or staircase (else) whose line the point lies on; null for neither.</summary>
        public string? At(Vector2 p)
        {
            if (!_cells.TryGetValue(CellOf(p.x, p.y), out var list)) return null;
            string? found = null;
            foreach (var (a, b, reach, name) in list)
            {
                Vector2 ab = b - a;
                float len2 = ab.sqrMagnitude;
                float t = len2 > 0f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2) : 0f;
                if (Vector2.Distance(p, a + ab * t) > reach) continue;
                if (name != "stair") return name;
                found = name;
            }
            return found;
        }
    }
}
