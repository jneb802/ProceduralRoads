using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The wedge-filler solver: the exact search that chooses the fillers of a turn's wedge, behind the table. It is
/// the generator of StairFiller.Table.cs and its proof, not part of the mod: the mod reads the table alone. The test project's
/// StairFillerTableTests asks it for every table row (a row must equal a fresh solve to the bit) and for every wedge the shipped
/// kits can be asked (none may be missing), and its generator test writes the table file from it.
/// </summary>
internal static class StairFillerSolver
{
    public const int MaxPieces = 4;
    /// <summary>Pieces a wider staircase's corner (its whole clean corner, StairLanes) is filled with at most before the
    /// closest cover is taken piece by piece.</summary>
    public const int WideMostPieces = 6;
    /// <summary>Most a piece of a whole corner asked for shows past it (square metres).</summary>
    public const float MostShownOneWide = 0.1f;
    /// <summary>The wedge is cut into small triangles this many per metre of its
    /// side, and checked at their centres (16 across a 4 m wedge left 5 cm holes).</summary>
    private const int DivisionsPerMetre = 8;
    private const float Cell = 0.125f;
    private const float Tolerance = 0.02f;
    /// <summary>Square metres one more piece is worth: fewer pieces only break near ties.</summary>
    private const float PieceWeight = 0.05f;

    public static List<FillerPiece> Solve(Vector2 pivot, float oldHeading, int turnSteps, float width, bool belowIsFloor, FillerKind[] kinds, bool whole)
    {
        var wedge = new Wedge(pivot, oldHeading, turnSteps, width, belowIsFloor, whole || StairLayout.IsRow(width),
            whole && !StairLayout.IsRow(width));
        int most = wedge.Corner ? WideMostPieces : MaxPieces;
        var pool = new List<(FillerPiece piece, ulong[] covers, float shows)>();
        foreach (FillerPiece piece in Candidates(wedge, kinds))
        {
            ulong[] covers = wedge.Covers(piece);
            if (!System.Array.Exists(covers, w => w != 0)) continue;
            float shows = wedge.Shows(piece);
            // One stair wide, a corner filled whole (a stair turned off a floor's side) takes no piece showing much past it: its
            // railing runs on the corner's lines (StairRailing.CloseWedges).
            if (wedge.Fine && shows > MostShownOneWide) continue;
            pool.Add((piece, covers, shows));
        }

        // Exact cover, cheapest first: branch only on the pieces that cover the
        // first point still open, and stop a branch once it costs more than the best.
        List<int>? best = null;
        float bestCost = float.MaxValue;
        var picks = new List<int>();
        void Search(ulong[] covered, float cost)
        {
            if (cost >= bestCost - 1e-4f) return;
            int open = wedge.FirstOpen(covered);
            if (open < 0)
            {
                bestCost = cost;
                best = new List<int>(picks);
                return;
            }
            if (picks.Count == most) return;
            ulong bit = 1UL << (open & 63);
            for (int p = 0; p < pool.Count; p++)
            {
                if ((pool[p].covers[open >> 6] & bit) == 0) continue;
                var next = (ulong[])covered.Clone();
                for (int w = 0; w < next.Length; w++) next[w] |= pool[p].covers[w];
                picks.Add(p);
                Search(next, cost + pool[p].shows + PieceWeight);
                picks.RemoveAt(picks.Count - 1);
            }
        }
        Search(new ulong[wedge.Words], 0f);
        return best?.ConvertAll(p => pool[p].piece) ?? Greedy(wedge, pool);
    }

    /// <summary>When no set of <see cref="MaxPieces"/> covers the wedge: the piece
    /// that closes most of what is still open, again and again.</summary>
    private static List<FillerPiece> Greedy(Wedge wedge, List<(FillerPiece piece, ulong[] covers, float shows)> pool)
    {
        var chosen = new List<FillerPiece>();
        var covered = new ulong[wedge.Words];
        while (wedge.FirstOpen(covered) >= 0)
        {
            int best = -1, bestGain = 0;
            for (int p = 0; p < pool.Count; p++)
            {
                int gain = 0;
                for (int w = 0; w < covered.Length; w++) gain += PopCount(pool[p].covers[w] & ~covered[w]);
                if (gain > bestGain) { best = p; bestGain = gain; }
            }
            if (best < 0) break;
            chosen.Add(pool[best].piece);
            for (int w = 0; w < covered.Length; w++) covered[w] |= pool[best].covers[w];
        }
        return chosen;
    }

    private static int PopCount(ulong v)
    {
        int n = 0;
        for (; v != 0; v &= v - 1) n++;
        return n;
    }

    private static IEnumerable<FillerPiece> Candidates(Wedge w, FillerKind[] kinds)
    {
        for (int i = 0; i <= w.Steps; i++)
        {
            float heading = StairLayout.Wrap(w.OldHeading + w.Side * i * StairLayout.HeadingStep);
            foreach (FillerKind kind in kinds)
                for (float offset = 0f; offset + kind.Across <= w.Width + 1e-3f; offset += w.Fine ? 0.5f : 1f)
                {
                    // Reaching forward from a line through the pivot (across the old edge
                    // at i = 0), or back from one (behind the new edge at i = Steps).
                    if (i < w.Steps) yield return Hinged(w, kind, heading, offset, behind: false);
                    if (i > 0) yield return Hinged(w, kind, heading, offset, behind: true);
                    // A wider staircase's corner reaches past a piece's run from the pivot's lines: rows on from the old edge
                    // and back from the new one, a metre at a time, out to the corner.
                    if (w.Corner && (i == 0 || i == w.Steps))
                        for (float on = w.Fine ? 0.5f : 1f; on <= Mathf.Max(w.Fine ? 1.5f : 0f, w.Width - kind.Depth) + 1e-3f; on += w.Fine ? 0.5f : 1f)
                        {
                            FillerPiece h = Hinged(w, kind, heading, offset, behind: i > 0);
                            Vector2 shift = StairLayout.Forward(heading) * (i > 0 ? -on : on);
                            yield return new FillerPiece(h.Prefab, h.Back + shift, h.Heading, h.Across, h.Depth);
                        }
                }
        }
    }

    /// <summary>A piece whose back (or front, <paramref name="behind"/>) edge lies on
    /// the line through the pivot across <paramref name="heading"/>, starting
    /// <paramref name="offset"/> metres out from the pivot.</summary>
    private static FillerPiece Hinged(Wedge w, FillerKind kind, float heading, float offset, bool behind)
    {
        Vector2 back = w.Pivot - StairLayout.Right(heading) * (w.Side * (offset + kind.Across / 2f));
        if (behind) back -= StairLayout.Forward(heading) * kind.Depth;
        return new FillerPiece(kind.Prefab, back, heading, kind.Across, kind.Depth);
    }

    private sealed class Wedge
    {
        public readonly Vector2 Pivot;
        public readonly float OldHeading;
        public readonly float NewHeading;
        public readonly float Side;
        public readonly int Steps;
        public readonly float Width;
        public readonly int Words;
        /// <summary>The whole clean corner is filled, the mitre past the chord too (a wide staircase's, or a stair turned off a
        /// floor's side, wholeCorner).</summary>
        public readonly bool Corner;
        /// <summary>A whole corner asked for one stair wide (wholeCorner: a stair turned off a floor's side): its pieces on a half-metre grid,
        /// out to its corner, none showing much past it.</summary>
        public readonly bool Fine;
        private readonly Vector2 _outerOld, _outerNew, _corner;
        private readonly FillerPiece _below, _above;
        private readonly bool _belowIsFloor;
        private readonly List<Vector2> _samples = new();

        public Wedge(Vector2 pivot, float oldHeading, int turnSteps, float width, bool belowIsFloor, bool corner, bool fine = false)
        {
            Pivot = pivot;
            OldHeading = oldHeading;
            Side = turnSteps > 0 ? 1f : -1f;
            Steps = System.Math.Abs(turnSteps);
            NewHeading = StairLayout.Wrap(oldHeading + turnSteps * StairLayout.HeadingStep);
            Width = width;
            _belowIsFloor = belowIsFloor;
            _outerOld = pivot - StairLayout.Right(oldHeading) * (Side * width);
            _outerNew = pivot - StairLayout.Right(NewHeading) * (Side * width);
            // Where the outer sides of the two pieces, carried on, meet.
            Vector2 dOld = StairLayout.Forward(oldHeading), dNew = StairLayout.Forward(NewHeading);
            float t = Cross(_outerNew - _outerOld, dNew) / Cross(dOld, dNew);
            _corner = _outerOld + dOld * t;
            _below = new FillerPiece("", pivot - StairLayout.Right(oldHeading) * (Side * width / 2f) - StairLayout.Forward(oldHeading) * StairLayout.PieceRun,
                oldHeading, width, StairLayout.PieceRun);
            _above = new FillerPiece("", pivot - StairLayout.Right(NewHeading) * (Side * width / 2f), NewHeading, width, StairLayout.PieceRun);

            // Centres of the small triangles of the wedge, n to a side.
            int n = Mathf.CeilToInt(width * DivisionsPerMetre);
            for (int i = 0; i < n; i++)
                for (int j = 0; i + j < n; j++)
                {
                    _samples.Add(Point((i + 1f / 3f) / n, (j + 1f / 3f) / n));
                    if (i + j < n - 1) _samples.Add(Point((i + 2f / 3f) / n, (j + 2f / 3f) / n));
                }
            // A staircase wider than a stair (one wider stair, StairLanes): the whole clean corner is filled, the mitre out past
            // the wedge's chord to where the outer sides meet too, so its railing's run to that corner (StairRailing) walls a
            // walked corner and not a hole (in game, at 4 m, a 67.5 degree turn's corner stood open).
            Corner = corner;
            Fine = fine;
            if (corner)
                for (int i = 0; i < n; i++)
                    for (int j = 0; i + j < n; j++)
                    {
                        _samples.Add(Mitre((i + 1f / 3f) / n, (j + 1f / 3f) / n));
                        if (i + j < n - 1) _samples.Add(Mitre((i + 2f / 3f) / n, (j + 2f / 3f) / n));
                    }
            Words = (_samples.Count + 63) / 64;
        }

        private Vector2 Point(float a, float b) => Pivot + (_outerOld - Pivot) * a + (_outerNew - Pivot) * b;

        /// <summary>A point of the mitre past the chord: the triangle of the two outer corners and the corner their sides meet at.</summary>
        private Vector2 Mitre(float a, float b) => _corner + (_outerOld - _corner) * a + (_outerNew - _corner) * b;

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        private static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            Vector2 e0 = b - a, e1 = c - a, d = p - a;
            float det = Cross(e0, e1);
            float u = Cross(d, e1) / det, v = Cross(e0, d) / det;
            return u >= -Tolerance && v >= -Tolerance && u + v <= 1f + Tolerance;
        }

        /// <summary>Inside the clean corner: the wedge and the mitre beyond it out to where the outer sides meet.</summary>
        public bool InCorner(Vector2 p) => InTriangle(p, Pivot, _outerOld, _corner) || InTriangle(p, Pivot, _corner, _outerNew);

        public ulong[] Covers(FillerPiece piece)
        {
            var mask = new ulong[Words];
            for (int s = 0; s < _samples.Count; s++)
                if (piece.Contains(_samples[s], Tolerance)) mask[s >> 6] |= 1UL << (s & 63);
            return mask;
        }

        /// <summary>The first wedge point no piece covers yet, or -1.</summary>
        public int FirstOpen(ulong[] covered)
        {
            for (int s = 0; s < _samples.Count; s++)
                if ((covered[s >> 6] & (1UL << (s & 63))) == 0) return s;
            return -1;
        }

        /// <summary>Square metres of the piece seen outside the clean corner, the
        /// stair above (it hides under the treads) and a floor below (level with it).</summary>
        public float Shows(FillerPiece piece)
        {
            int seen = 0;
            Vector2 f = StairLayout.Forward(piece.Heading), r = StairLayout.Right(piece.Heading);
            for (float along = Cell / 2f; along < piece.Depth; along += Cell)
                for (float across = -piece.Across / 2f + Cell / 2f; across < piece.Across / 2f; across += Cell)
                {
                    Vector2 p = piece.Back + f * along + r * across;
                    if (InCorner(p) || _above.Contains(p, Tolerance) || (_belowIsFloor && _below.Contains(p, Tolerance))) continue;
                    seen++;
                }
            return seen * Cell * Cell;
        }
    }
}
