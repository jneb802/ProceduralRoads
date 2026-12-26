using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// One owner of "this route rides an existing road" (a second road laid 1.2 m beside the
/// first under a ford's footbridge is one road, and bridges/fords/stairs
/// along the way must not trip it up).
///
/// The network's line here is what a road stored (its road points, a wade's painted points included, a staircase's cuts
/// not) and what a structure carries in a road's place: a crossing's line from bank to bank (a bridge's or a spanned
/// ford's deck, a wade, a raise) and a staircase's flight: a structure's gap in a road is still road.
///
/// A route rides the network where its centreline lies within a road's width of the network's line, heading the same
/// way (<see cref="Angle"/>) and at its height (<see cref="Height"/>; along a structure's line at any height: a road under
/// a deck or on a flight is in its place), over <see cref="MinRun"/> or more: there the two are one road, the one laid
/// first. A riding route stores nothing there (<see cref="Own"/>): not its points, not its crossings
/// (<see cref="RidesCrossing"/>), not its staircases; the commit path refuses to store a ridden stretch
/// (RoadSpatialGrid.CommitRoad). Asked by the snap onto the network, the meeting refusals (RoadBeside, CrossesNetwork),
/// and the commit.
/// </summary>
public static class RoadRide
{
    /// <summary>Centrelines within this of each other are one road: the road's width (<see cref="RoadConstants.RoadWidth"/>; two
    /// roads nearer than it overlap). Every rule that follows the road's width reads it there (docs/OWNERS.md).</summary>
    public static float Reach => RoadConstants.RoadWidth;
    /// <summary>Headings within this many degrees (either way along) are the same corridor.</summary>
    public const float Angle = 25f;
    /// <summary>Within this of the other road's surface the two are at one height (RoadBeside's height).</summary>
    public const float Height = RoadBeside.Height;
    /// <summary>Along a structure, within this of the road it carries at its ends (a footbridge's deck stands about a metre
    /// over its banks' road, a ford's water under them).</summary>
    public const float StructureHeight = 3f;
    /// <summary>A ride this long or longer is the other road's; shorter, the route only touches it (a junction's mouth).</summary>
    public const float MinRun = 4f;

    /// <summary>The network's line nearest a point: where, its surface height there, its heading (unit; zero where it cannot
    /// be told), and whether a structure carries it there.</summary>
    public readonly struct Hit
    {
        public readonly Vector2 At;
        public readonly float Height;
        public readonly Vector2 Dir;
        public readonly bool Structure;
        public readonly float Distance;
        public Hit(Vector2 at, float height, Vector2 dir, bool structure, float distance)
        { At = at; Height = height; Dir = dir; Structure = structure; Distance = distance; }
        public bool HasHeading => Dir.sqrMagnitude > 0.5f;
    }

    /// <summary>A structure's line in a road's place, from end to end, at the road's height at each end (a deck from bank to
    /// bank, a staircase's step to the next).</summary>
    public readonly struct Segment
    {
        public readonly Vector2 A, B;
        public readonly float Ha, Hb;
        public Segment(Vector2 a, Vector2 b, float ha, float hb) { A = a; B = b; Ha = ha; Hb = hb; }
    }

    private const float Cell = 4f;
    /// <summary>How many cells either way of a point's own hold every point within <paramref name="reach"/> of it.</summary>
    private static int CellRadius(float reach) => Mathf.CeilToInt(reach / Cell);
    /// <summary>Road abreast of a point lies within this along its heading: a stored road's points are about a metre apart.</summary>
    private const float Abreast = 1f;

    /// <summary>The network's lines near a set of points, read once (the road points of the 64 m grid cells they reach, the
    /// crossings and staircases near them), then asked point by point without a lock.</summary>
    public sealed class Lines
    {
        /// <summary>What is read of a stored road point here: its whole record is three times this, and a planned road reads every
        /// point of the grid cells round it.</summary>
        private readonly struct Point
        {
            internal readonly Vector2 p;
            internal readonly float h;
            internal readonly bool paintOnly, IsRoad;
            internal Point(in RoadSpatialGrid.RoadPoint of) { p = of.p; h = of.h; paintOnly = of.paintOnly; IsRoad = of.IsRoad; }
        }

        private Point[] m_points = System.Array.Empty<Point>();
        private int[] m_next = System.Array.Empty<int>();
        private int m_count;

        // Stamped open-addressed hash table mapping 4 m cell key -> (head, tail) intrusive linked list into m_points/m_next,
        // preserving exact FIFO insertion order while allowing O(1) Reset() when pooled.
        private long[] m_cellKeys = System.Array.Empty<long>();
        private int[] m_cellHead = System.Array.Empty<int>();
        private int[] m_cellTail = System.Array.Empty<int>();
        private int[] m_cellStamp = System.Array.Empty<int>();
        private int m_stamp = 1;
        private int m_cellMask;
        private int m_cellCount;

        private readonly List<Segment> m_segments = new();
        private Vector2[]? m_dirs;
        private int m_dirsClearLen;

        internal Lines() { }

        internal Lines(IReadOnlyList<Vector2> around, float reach, RoadNetworkGenerator.Proposed? proposed = null) =>
            Populate(around, reach, proposed);

        internal void Reset()
        {
            m_count = 0;
            m_segments.Clear();
            m_cellCount = 0;
            if (++m_stamp == 0)
            {
                if (m_cellStamp.Length > 0) System.Array.Clear(m_cellStamp, 0, m_cellStamp.Length);
                m_stamp = 1;
            }
            if (m_dirs != null && m_dirsClearLen > 0)
            {
                System.Array.Clear(m_dirs, 0, m_dirsClearLen);
                m_dirsClearLen = 0;
            }
        }

        internal bool TooLargeToPool => m_points.Length > 65536 || m_cellKeys.Length > 32768;

        private void EnsurePointsCapacity(int need)
        {
            if (m_points.Length >= need) return;
            int cap = m_points.Length == 0 ? 64 : m_points.Length * 2;
            while (cap < need) cap *= 2;
            System.Array.Resize(ref m_points, cap);
            System.Array.Resize(ref m_next, cap);
        }

        private void EnsureCellTable(int expectedCells)
        {
            int need = 16;
            while (need * 3 < expectedCells * 4) need *= 2;
            if (m_cellKeys.Length >= need) return;
            m_cellKeys = new long[need];
            m_cellHead = new int[need];
            m_cellTail = new int[need];
            m_cellStamp = new int[need];
            m_cellMask = need - 1;
            m_stamp = 1;
        }

        private void GrowCellTable()
        {
            int oldLen = m_cellKeys.Length;
            int newLen = oldLen == 0 ? 64 : oldLen * 2;
            int newMask = newLen - 1;
            var newKeys = new long[newLen];
            var newHead = new int[newLen];
            var newTail = new int[newLen];
            var newStamp = new int[newLen];
            int stamp = m_stamp;
            for (int i = 0; i < oldLen; i++)
            {
                if (m_cellStamp[i] != stamp) continue;
                long key = m_cellKeys[i];
                int slot = HashSlot(key, newMask);
                while (newStamp[slot] == stamp) slot = (slot + 1) & newMask;
                newStamp[slot] = stamp;
                newKeys[slot] = key;
                newHead[slot] = m_cellHead[i];
                newTail[slot] = m_cellTail[i];
            }
            m_cellKeys = newKeys;
            m_cellHead = newHead;
            m_cellTail = newTail;
            m_cellStamp = newStamp;
            m_cellMask = newMask;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static int HashSlot(long key, int mask) => (int)((ulong)key * 0x9E3779B97F4A7C15UL >> 32) & mask;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private void AppendPoint(in Point pt)
        {
            if (m_count == m_points.Length) EnsurePointsCapacity(m_count + 1);
            int idx = m_count++;
            m_points[idx] = pt;
            m_next[idx] = -1;
            if ((m_cellCount + 1) * 4 >= m_cellKeys.Length * 3) GrowCellTable();
            long key = Geometry2D.CellKey(Mathf.FloorToInt(pt.p.x / Cell), Mathf.FloorToInt(pt.p.y / Cell));
            int mask = m_cellMask, stamp = m_stamp;
            int slot = HashSlot(key, mask);
            while (m_cellStamp[slot] == stamp)
            {
                if (m_cellKeys[slot] == key)
                {
                    m_next[m_cellTail[slot]] = idx;
                    m_cellTail[slot] = idx;
                    return;
                }
                slot = (slot + 1) & mask;
            }
            m_cellStamp[slot] = stamp;
            m_cellKeys[slot] = key;
            m_cellHead[slot] = idx;
            m_cellTail[slot] = idx;
            m_cellCount++;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private bool TryGetCellHead(int cx, int cz, out int head)
        {
            if (m_cellCount == 0) { head = -1; return false; }
            long key = Geometry2D.CellKey(cx, cz);
            int mask = m_cellMask, stamp = m_stamp;
            int slot = HashSlot(key, mask);
            while (m_cellStamp[slot] == stamp)
            {
                if (m_cellKeys[slot] == key) { head = m_cellHead[slot]; return true; }
                slot = (slot + 1) & mask;
            }
            head = -1;
            return false;
        }

        internal void Populate(Vector2 singlePoint, float reach, RoadNetworkGenerator.Proposed? proposed = null)
        {
            Reset();
            if (!RoadSpatialGrid.IsInitialized) return;
            LinesScratch scratch = LinesScratchMine();
            HashSet<Vector2i> gridCells = scratch.AcquireGridCells();
            try
            {
                float margin = reach + 4f;
                Vector2i lo = RoadSpatialGrid.GetRoadGrid(singlePoint.x - margin, singlePoint.y - margin);
                Vector2i hi = RoadSpatialGrid.GetRoadGrid(singlePoint.x + margin, singlePoint.y + margin);
                for (int x = lo.x; x <= hi.x; x++)
                    for (int y = lo.y; y <= hi.y; y++)
                        gridCells.Add(new Vector2i(x, y));
                PopulateFromGridCells(gridCells, singlePoint, proposed);
            }
            finally
            {
                scratch.ReleaseGridCells(gridCells);
            }
        }

        internal void Populate(IReadOnlyList<Vector2> around, float reach, RoadNetworkGenerator.Proposed? proposed = null)
        {
            Reset();
            if (!RoadSpatialGrid.IsInitialized || around.Count == 0) return;
            LinesScratch scratch = LinesScratchMine();
            HashSet<Vector2i> gridCells = scratch.AcquireGridCells();
            try
            {
                // Road points: every 64 m grid cell within reach (and the heading's 4 m) of a point.
                float margin = reach + 4f;
                for (int i = 0; i < around.Count; i++)
                {
                    Vector2 p = around[i];
                    Vector2i lo = RoadSpatialGrid.GetRoadGrid(p.x - margin, p.y - margin), hi = RoadSpatialGrid.GetRoadGrid(p.x + margin, p.y + margin);
                    for (int x = lo.x; x <= hi.x; x++)
                        for (int y = lo.y; y <= hi.y; y++)
                            gridCells.Add(new Vector2i(x, y));
                }
                PopulateFromGridCells(gridCells, around[0], proposed);
            }
            finally
            {
                scratch.ReleaseGridCells(gridCells);
            }
        }

        private void PopulateFromGridCells(HashSet<Vector2i> gridCells, Vector2 firstPoint, RoadNetworkGenerator.Proposed? proposed)
        {
            // The cells' world box (a metre wider for rounding at a cell's border): a crossing or a staircase piece outside
            // it is in none of them, and is passed over without reading the cells.
            int loX = int.MaxValue, loY = int.MaxValue, hiX = int.MinValue, hiY = int.MinValue;
            foreach (Vector2i c in gridCells) { loX = Mathf.Min(loX, c.x); loY = Mathf.Min(loY, c.y); hiX = Mathf.Max(hiX, c.x); hiY = Mathf.Max(hiY, c.y); }
            float half = RoadSpatialGrid.GridSize / 2f + 1f;
            float minX = loX * RoadSpatialGrid.GridSize - half, maxX = hiX * RoadSpatialGrid.GridSize + half;
            float minY = loY * RoadSpatialGrid.GridSize - half, maxY = hiY * RoadSpatialGrid.GridSize + half;
            // Another island's road is not this island's network (CrossIslandReads); the crossings and staircases below are
            // read through their owners, which pass over another island's already.
            int me = CrossIslandReads.Me;
            int skipped = 0, most = 0;
            foreach (Vector2i c in gridCells) most += RoadSpatialGrid.CellPoints(c)?.Length ?? 0;
            if (most > 0)
            {
                EnsurePointsCapacity(most);
                EnsureCellTable(System.Math.Max(16, most / 3));
            }
            foreach (Vector2i c in gridCells)
                if (RoadSpatialGrid.CellPoints(c) is RoadSpatialGrid.RoadPoint[] pts)
                    for (int pi = 0; pi < pts.Length; pi++)
                    {
                        RoadSpatialGrid.RoadPoint q = pts[pi];
                        if (!q.Walked) continue;
                        if (!CrossIslandReads.Sees(me, q.island)) { skipped = q.island; continue; }
                        Point pt = new(proposed != null ? proposed.AsRaised(q, me) : q);
                        AppendPoint(in pt);
                    }
            if (skipped != 0) CrossIslandReads.Skipped(CrossIslandReads.Kind.Lines, skipped, firstPoint);
            // A crossing's line, bank to bank, near the points (a grid cell along it read above), at the height of the road
            // stored at its banks (the water's where none is).
            static bool Near(RoadCrossing c, HashSet<Vector2i> cells, float minX, float maxX, float minY, float maxY)
            {
                if (Mathf.Max(c.FromBank.x, c.ToBank.x) < minX || Mathf.Min(c.FromBank.x, c.ToBank.x) > maxX
                    || Mathf.Max(c.FromBank.y, c.ToBank.y) < minY || Mathf.Min(c.FromBank.y, c.ToBank.y) > maxY) return false;
                float len = Vector2.Distance(c.FromBank, c.ToBank);
                int n = Mathf.Max(1, Mathf.CeilToInt(len / 8f));
                for (int k = 0; k <= n; k++)
                {
                    Vector2 q = Vector2.Lerp(c.FromBank, c.ToBank, (float)k / n);
                    if (cells.Contains(RoadSpatialGrid.GetRoadGrid(q.x, q.y))) return true;
                }
                return false;
            }
            static float BankHeight(Vector2 bank, float otherwise, RoadNetworkGenerator.Proposed? prop) =>
                RoadSpatialGrid.TryGetRoadHeightWithin(bank, Reach, out float met, prop) ? met : otherwise;
            var crossings = RoadNetworkGenerator.CrossingsSnapshot();
            for (int ci = 0; ci < crossings.Count; ci++)
            {
                RoadCrossing c = crossings[ci];
                if (Near(c, gridCells, minX, maxX, minY, maxY))
                    m_segments.Add(new Segment(c.FromBank, c.ToBank, BankHeight(c.FromBank, c.WaterLevel, proposed), BankHeight(c.ToBank, c.WaterLevel, proposed)));
            }
            // A staircase's flight: its walked pieces in order.
            // Only flights in the grid cells read above (no lock held per piece, no scan per point).
            foreach (StairRun run in proposed != null ? proposed.Runs(StairStructuresRuns()) : StairStructuresRuns())
            {
                StructurePiece? last = null;
                IReadOnlyList<StructurePiece> pieces = run.Pieces;
                for (int pi = 0; pi < pieces.Count; pi++)
                {
                    StructurePiece p = pieces[pi];
                    if (p.Kind != StructurePieceKind.StairStep && p.Kind != StructurePieceKind.StairFloor) continue;
                    if (last is StructurePiece l
                        && ((l.Position.x >= minX && l.Position.x <= maxX && l.Position.z >= minY && l.Position.z <= maxY)
                            || (p.Position.x >= minX && p.Position.x <= maxX && p.Position.z >= minY && p.Position.z <= maxY))
                        && (gridCells.Contains(RoadSpatialGrid.GetRoadGrid(l.Position.x, l.Position.z))
                            || gridCells.Contains(RoadSpatialGrid.GetRoadGrid(p.Position.x, p.Position.z))))
                        m_segments.Add(new Segment(new Vector2(l.Position.x, l.Position.z), new Vector2(p.Position.x, p.Position.z), RoadStairRuns.Surface(l), RoadStairRuns.Surface(p)));
                    last = p;
                }
            }
        }

        /// <summary>Whether every road point read within <paramref name="reach"/> of <paramref name="p"/> meets a point there at
        /// <paramref name="height"/> as two pieces of road meet (RoadNetworkGenerator.PiecesMeet, the one verdict).</summary>
        internal bool MeetsEvery(Vector2 p, float height, float reach)
        {
            int r = CellRadius(reach);
            int cx = Mathf.FloorToInt(p.x / Cell), cz = Mathf.FloorToInt(p.y / Cell);
            for (int dx = -r; dx <= r; dx++)
                for (int dz = -r; dz <= r; dz++)
                    if (TryGetCellHead(cx + dx, cz + dz, out int head))
                        for (int i = head; i >= 0; i = m_next[i])
                        {
                            Point q = m_points[i];
                            if (!q.IsRoad) continue;
                            float d = Vector2.Distance(q.p, p);
                            if (d <= reach && !RoadNetworkGenerator.PiecesMeet(FloatBits.Abs(q.h - height), d)) return false;
                        }
            return true;
        }

        /// <summary>A road's own piece, kept: its later pieces ride it as they ride the network.</summary>
        internal void AddRoad(IReadOnlyList<Vector2> points, IReadOnlyList<float> heights)
        {
            if (points.Count == 0) return;
            EnsurePointsCapacity(m_count + points.Count);
            for (int i = 0; i < points.Count; i++)
            {
                var q = new RoadSpatialGrid.RoadPoint(points[i], RoadConstants.RoadWidth, heights[i]);
                Point pt = new(q);
                AppendPoint(in pt);
            }
            if (m_dirs != null && m_dirsClearLen > 0)
            {
                System.Array.Clear(m_dirs, 0, m_dirsClearLen);
                m_dirsClearLen = 0;
            }
        }

        /// <summary>A structure's line in a road's place (a deck from bank to bank).</summary>
        internal void AddSegment(Segment s) => m_segments.Add(s);

        private static IReadOnlyList<StairRun> StairStructuresRuns() => StairStructures.Runs;

        /// <summary>The stored road's heading at its point <paramref name="i"/>: from its points 1.5-4 m away.</summary>
        private Vector2 DirAt(int i)
        {
            if (m_dirs == null || m_dirs.Length < m_count)
            {
                int cap = System.Math.Max(64, m_points.Length);
                if (m_dirs == null) m_dirs = new Vector2[cap];
                else System.Array.Resize(ref m_dirs, cap);
            }
            if (i + 1 > m_dirsClearLen) m_dirsClearLen = m_count;
            if (m_dirs[i].sqrMagnitude > 0f) return m_dirs[i];
            Vector2 q = m_points[i].p, dir = new(0f, 0f);
            int cx = Mathf.FloorToInt(q.x / Cell), cz = Mathf.FloorToInt(q.y / Cell);
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                    if (TryGetCellHead(cx + dx, cz + dz, out int head))
                        for (int j = head; j >= 0; j = m_next[j])
                        {
                            float d = Vector2.Distance(m_points[j].p, q);
                            if (d < 1.5f || d > 4f) continue;
                            Vector2 v = m_points[j].p - q;
                            if (Vector2.Dot(v, dir) < 0f) v = -v;
                            dir += v;
                        }
            // Cached as found; a point with no neighbours keeps a tiny non-zero mark so it is not worked out again.
            m_dirs[i] = dir.sqrMagnitude < 1e-4f ? new Vector2(1e-4f, 0f) : dir.normalized;
            return m_dirs[i];
        }

        /// <summary>The nearest point of the network's line within <paramref name="reach"/> of <paramref name="p"/>; with a
        /// <paramref name="heading"/>, only line heading that way (<see cref="Angle"/>); with a <paramref name="height"/>,
        /// only road within <paramref name="heightTolerance"/> of it (a structure's line at any height).</summary>
        /// <param name="walk">With a <paramref name="height"/>, only road and structure line a player walks onto from it
        /// (<see cref="StairLayout.Walkable"/>, the walker's step) in place of <paramref name="heightTolerance"/>.</param>
        /// <param name="abreast">Only road abreast of the point along <paramref name="heading"/> (within a point's spacing
        /// along it): beside it, not ahead of it or behind it (a road carrying on from where another ends rides nothing).</param>
        public bool Nearest(Vector2 p, float reach, out Hit hit, Vector2? heading = null, float? height = null, float heightTolerance = Height,
            bool paintOnly = true, bool abreast = false, bool roads = true, bool structures = true, bool walk = false)
        {
            hit = default;
            float best = reach * reach;
            bool found = false;
            float cosLimit = Mathf.Cos(Angle * Mathf.Deg2Rad);
            Vector2 head = heading is Vector2 hv && hv.sqrMagnitude > 1e-6f ? hv.normalized : new Vector2(0f, 0f);
            bool wantHeading = head.sqrMagnitude > 0.5f;
            int bestPoint = -1;
            int r = CellRadius(reach);
            int cx = Mathf.FloorToInt(p.x / Cell), cz = Mathf.FloorToInt(p.y / Cell);
            for (int dx = -r; dx <= r && roads; dx++)
                for (int dz = -r; dz <= r; dz++)
                    if (TryGetCellHead(cx + dx, cz + dz, out int headIdx))
                        for (int i = headIdx; i >= 0; i = m_next[i])
                        {
                            Point q = m_points[i];
                            if (!paintOnly && q.paintOnly) continue;
                            float d = (q.p - p).sqrMagnitude;
                            if (d > best) continue;
                            if (height is float h && (walk ? !StairLayout.Walkable(q.h, h) : FloatBits.Abs(q.h - h) > heightTolerance)) continue;
                            if (abreast && wantHeading && FloatBits.Abs(Vector2.Dot(q.p - p, head)) > Abreast) continue;
                            Vector2 dir = new(0f, 0f);
                            if (wantHeading)
                            {
                                dir = DirAt(i);
                                if (dir.sqrMagnitude < 0.5f || FloatBits.Abs(Vector2.Dot(dir, head)) < cosLimit) continue;
                            }
                            best = d; found = true; bestPoint = i;
                            hit = new Hit(q.p, q.h, dir, false, Mathf.Sqrt(d));
                        }
            for (int si = 0; si < m_segments.Count && structures; si++)
            {
                Segment s = m_segments[si];
                Vector2 ab = s.B - s.A;
                float len2 = ab.sqrMagnitude;
                if (len2 < 1e-6f) continue;
                // Over its gap only: past its ends the road it carries is stored as road.
                float t = Vector2.Dot(p - s.A, ab) / len2;
                if (t <= 0f || t >= 1f) continue;
                Vector2 at = s.A + ab * t;
                float d = (at - p).sqrMagnitude;
                if (d > best) continue;
                Vector2 dir = ab * (1f / Mathf.Sqrt(len2));
                if (wantHeading && (dir.sqrMagnitude < 0.5f || FloatBits.Abs(Vector2.Dot(dir, head)) < cosLimit)) continue;
                if (height is float hs && (walk ? !StairLayout.Walkable(Mathf.Lerp(s.Ha, s.Hb, t), hs) : FloatBits.Abs(Mathf.Lerp(s.Ha, s.Hb, t) - hs) > heightTolerance)) continue;
                best = d; found = true; bestPoint = -1;
                hit = new Hit(at, Mathf.Lerp(s.Ha, s.Hb, t), dir, true, Mathf.Sqrt(d));
            }
            // The road's heading where it was found, asked for or not (CrossesNetwork judges a crossing by it).
            if (bestPoint >= 0 && !hit.HasHeading)
            {
                Vector2 dir = DirAt(bestPoint);
                hit = new Hit(hit.At, hit.Height, dir.sqrMagnitude > 0.5f ? dir : new Vector2(0f, 0f), false, hit.Distance);
            }
            return found;
        }
    }

    internal sealed class LinesScratch : RoadNetworkGenerator.GenerationScratch
    {
        private readonly List<Lines> m_pool = new(4);
        private HashSet<Vector2i>? m_gridCells;
        private bool m_gridCellsInUse;

        public Lines Rent()
        {
            int n = m_pool.Count;
            if (n > 0)
            {
                Lines item = m_pool[n - 1];
                m_pool.RemoveAt(n - 1);
                return item;
            }
            return new Lines();
        }

        public void Return(Lines lines)
        {
            lines.Reset();
            if (m_pool.Count < 4 && !lines.TooLargeToPool) m_pool.Add(lines);
        }

        public HashSet<Vector2i> AcquireGridCells()
        {
            if (!m_gridCellsInUse)
            {
                m_gridCellsInUse = true;
                m_gridCells ??= new HashSet<Vector2i>();
                m_gridCells.Clear();
                return m_gridCells;
            }
            return new HashSet<Vector2i>();
        }

        public void ReleaseGridCells(HashSet<Vector2i> set)
        {
            set.Clear();
            if (ReferenceEquals(set, m_gridCells)) m_gridCellsInUse = false;
        }

        internal override void Clear()
        {
            m_pool.Clear();
            m_gridCells = null;
            m_gridCellsInUse = false;
        }
    }

    [System.ThreadStatic] private static LinesScratch? t_linesScratch;

    private static LinesScratch LinesScratchMine()
    {
        LinesScratch? s = t_linesScratch;
        if (s == null || s.Released) t_linesScratch = s = new LinesScratch();
        return s;
    }

    internal readonly ref struct Lease
    {
        public readonly Lines Lines;
        private readonly LinesScratch m_owner;
        internal Lease(Lines lines, LinesScratch owner) { Lines = lines; m_owner = owner; }
        public void Dispose() => m_owner.Return(Lines);
    }

    internal static Lease RentAround(IReadOnlyList<Vector2> points, float reach, RoadNetworkGenerator.Proposed? proposed = null)
    {
        LinesScratch owner = LinesScratchMine();
        Lines lines = owner.Rent();
        lines.Populate(points, reach, proposed);
        return new Lease(lines, owner);
    }

    internal static Lease RentAround(Vector2 point, float reach, RoadNetworkGenerator.Proposed? proposed = null)
    {
        LinesScratch owner = LinesScratchMine();
        Lines lines = owner.Rent();
        lines.Populate(point, reach, proposed);
        return new Lease(lines, owner);
    }

    /// <summary>The network's lines near <paramref name="points"/>, within <paramref name="reach"/> of any. The one owner of A road riding or lying beside another (docs/OWNERS.md).</summary>
    public static Lines Around(IReadOnlyList<Vector2> points, float reach) => new(points, reach);

    /// <summary><see cref="Around"/> on the network as it will stand once a road's proposed changes are made
    /// (RoadNetworkGenerator.Proposed: the other roads it raises at their new heights, a staircase it lands on cut back), as
    /// its checks read it before they are (RoadNetworkGenerator.Written).</summary>
    internal static Lines Around(IReadOnlyList<Vector2> points, float reach, RoadNetworkGenerator.Proposed? proposed) => new(points, reach, proposed);

    /// <summary>A route's own heading at its point <paramref name="i"/>, from its points either side.</summary>
    private static Vector2 Heading(IReadOnlyList<Vector2> points, int i)
    {
        Vector2 d = points[Mathf.Min(i + 2, points.Count - 1)] - points[Mathf.Max(i - 2, 0)];
        return d.sqrMagnitude < 1e-6f ? new Vector2(0f, 0f) : d.normalized;
    }

    /// <summary>Which points of a route ride the network (<paramref name="lines"/>): within <paramref name="reach"/> of its
    /// line, heading its way, at its height (along a structure, at any height), in runs of <see cref="MinRun"/> or more.</summary>
    public static bool[] Rides(Lines lines, IReadOnlyList<Vector2> points, IReadOnlyList<float> heights, float? reach = null)
    {
        float near = reach ?? Reach;
        var on = new bool[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            Vector2 head = Heading(points, i);
            if (head.sqrMagnitude < 0.5f) continue;
            // On road at its height, or on a structure's line about the height of the road it carries (a road under a
            // deck, through the water below a footbridge, or beside a flight); never one far under a viaduct.
            on[i] = lines.Nearest(points[i], near, out _, head, heights[i], abreast: true)
                || lines.Nearest(points[i], near, out _, head, heights[i], StructureHeight, abreast: true, roads: false);
        }
        // Runs shorter than MinRun only touch the network.
        int a = 0;
        while (a < on.Length)
        {
            if (!on[a]) { a++; continue; }
            int b = a;
            while (b + 1 < on.Length && on[b + 1]) b++;
            float run = 0f;
            for (int k = a; k < b; k++) run += Vector2.Distance(points[k], points[k + 1]);
            if (run < MinRun) for (int k = a; k <= b; k++) on[k] = false;
            a = b + 1;
        }
        return on;
    }

    /// <summary>The lines of a road's own <paramref name="decks"/>, bank to bank, at the height of its planned pieces at each
    /// bank (the water's where none comes near). Read once from the road as planned, before <see cref="Own"/> leaves anything
    /// out, so <see cref="Own"/> and the commit's guard (<see cref="Doubled"/>) judge against the same lines.</summary>
    public static List<Segment> DeckLines(IReadOnlyList<RoadSpatialGrid.PlannedPath> plans, IReadOnlyList<RoadCrossing> decks)
    {
        var result = new List<Segment>(decks.Count);
        for (int di = 0; di < decks.Count; di++)
        {
            RoadCrossing c = decks[di];
            result.Add(new Segment(c.FromBank, c.ToBank, BankAt(plans, c.FromBank, c.WaterLevel), BankAt(plans, c.ToBank, c.WaterLevel)));
        }
        return result;
    }

    private static float BankAt(IReadOnlyList<RoadSpatialGrid.PlannedPath> plans, Vector2 bank, float otherwise)
    {
        float best = Reach * Reach, h = otherwise;
        for (int p = 0; p < plans.Count; p++)
        {
            List<Vector2> pts = plans[p].Points;
            List<float> hs = plans[p].Heights;
            for (int i = 0; i < pts.Count; i++)
            {
                float d = (pts[i] - bank).sqrMagnitude;
                if (d < best) { best = d; h = hs[i]; }
            }
        }
        return h;
    }

    /// <summary>Of a road's planned pieces, what is its own: each piece with the stretches riding the network left out (the
    /// road ends on the other road where it comes onto it, and starts again where it leaves); pieces wholly ridden are gone.
    /// Ridden: the network as stored before this road, the road's own <paramref name="decks"/> (<see cref="DeckLines"/>: a
    /// structure replaces the road over its gap, no piece of the road runs on under it), and the road's earlier pieces (a
    /// piece laid again along one before it, a ford's over a neighbour's in a pool chain). Every piece it keeps passes
    /// <see cref="Doubled"/>: the two read a ride and a junction's mouth by one rule.</summary>
    public static List<RoadSpatialGrid.PlannedPath> Own(List<RoadSpatialGrid.PlannedPath> plans, out float riddenMetres,
        IReadOnlyList<Segment>? decks = null) => Ride(plans, decks, trim: true, out riddenMetres, out _);

    /// <summary>Where <paramref name="pieces"/> ride the network or themselves (as <see cref="Own"/> judges): the first ridden
    /// point inside a piece, or null. What the commit path refuses to store.</summary>
    public static Vector2? Doubled(List<RoadSpatialGrid.PlannedPath> pieces, IReadOnlyList<Segment>? decks = null)
    {
        Ride(pieces, decks, trim: false, out _, out Vector2? at);
        return at;
    }

    /// <summary>A ridden point inside a piece: one with a ridden point either side (a piece's own two ends meet the network
    /// at a junction's mouth, <see cref="Mouths"/>; only a ride inside it counts). -1 where there is none.</summary>
    private static int RiddenInside(bool[] on)
    {
        for (int i = 1; i + 1 < on.Length; i++)
            if (on[i] && on[i - 1] && on[i + 1]) return i;
        return -1;
    }

    private static List<RoadSpatialGrid.PlannedPath> Ride(List<RoadSpatialGrid.PlannedPath> plans, IReadOnlyList<Segment>? decks,
        bool trim, out float riddenMetres, out Vector2? doubledAt)
    {
        riddenMetres = 0f;
        doubledAt = null;
        if (!RoadSpatialGrid.IsInitialized || plans.Count == 0) return plans;
        var own = new List<RoadSpatialGrid.PlannedPath>(plans.Count);
        int totalPts = 0;
        for (int i = 0; i < plans.Count; i++) totalPts += plans[i].Points.Count;
        var all = new List<Vector2>(totalPts);
        for (int i = 0; i < plans.Count; i++) all.AddRange(plans[i].Points);
        using Lease lease = RentAround(all, Reach);
        Lines lines = lease.Lines;
        if (decks != null)
            for (int i = 0; i < decks.Count; i++) lines.AddSegment(decks[i]);
        // Pieces in order; a piece split by a ride is judged again slice by slice against what is kept before it (a slice
        // that runs back along an earlier one of its own piece is that one's), as the commit's guard judges them.
        // Stored as a LIFO stack (plans pushed in reverse so plans[0] pops first; slices pushed in reverse so slices[0] pops first).
        var stack = new List<RoadSpatialGrid.PlannedPath>(plans.Count + 4);
        for (int i = plans.Count - 1; i >= 0; i--) stack.Add(plans[i]);
        List<RoadSpatialGrid.PlannedPath>? slices = trim ? new List<RoadSpatialGrid.PlannedPath>(4) : null;
        while (stack.Count > 0)
        {
            int top = stack.Count - 1;
            RoadSpatialGrid.PlannedPath plan = stack[top];
            stack.RemoveAt(top);
            bool[] on = Rides(lines, plan.Points, plan.Heights, Mathf.Max(plan.Width, Reach));
            Mouths(on, lines, plan.Points);
            if (!trim)
            {
                int inside = RiddenInside(on);
                if (inside >= 0 && doubledAt == null) doubledAt = plan.Points[inside];
                lines.AddRoad(plan.Points, plan.Heights);
                continue;
            }
            if (System.Array.IndexOf(on, true) < 0) { own.Add(plan); lines.AddRoad(plan.Points, plan.Heights); continue; }
            for (int k = 1; k < on.Length; k++)
                if (on[k] && on[k - 1]) riddenMetres += Vector2.Distance(plan.Points[k - 1], plan.Points[k]);
            // Into the ride as far as it comes closer to the other road (Tail): the road meets the road it joins rather than
            // stopping at the edge of its reach. That tail is the junction's mouth, as the commit's guard reads it (Mouths).
            slices!.Clear();
            int a = 0;
            while (a < on.Length)
            {
                if (on[a]) { a++; continue; }
                int b = a;
                while (b + 1 < on.Length && !on[b + 1]) b++;
                // Onto the other road at each side: the first ridden point either side, where the two meet.
                int from = a > 0 ? a - 1 : a, to = b < on.Length - 1 ? b + 1 : b;
                // A short bit left between rides, or at a piece's end, that never leaves the network's reach is the other
                // road's too (the turn onto a crossing's bank): kept only where it goes somewhere of its own.
                if (!(to > from && (Leaves(lines, plan.Points, from, to) || Length(plan.Points, from, to) >= 2f * MinRun))) { a = b + 1; continue; }
                if (from < a) from = Tail(on, lines, plan.Points, from, -1);
                if (to > b) to = Tail(on, lines, plan.Points, to, +1);
                slices.Add(plan.Slice(from, to));
                a = b + 1;
            }
            // Judged once more only where it changed. A slice the same as its piece is kept as it is only where the commit's
            // guard keeps it too; else the piece keeps no point that rides (no tails), so every round leaves points out.
            if (slices.Count == 1 && slices[0].Points.Count == plan.Points.Count)
            {
                if (RiddenInside(on) < 0) { own.Add(plan); lines.AddRoad(plan.Points, plan.Heights); continue; }
                slices.Clear();
                for (int s = 0; s < on.Length; s++)
                {
                    if (on[s]) continue;
                    int e = s;
                    while (e + 1 < on.Length && !on[e + 1]) e++;
                    if (e > s) slices.Add(plan.Slice(s, e));
                    s = e;
                }
            }
            for (int k = slices.Count - 1; k >= 0; k--) stack.Add(slices[k]);
        }
        return own;
    }

    /// <summary>How far a point lies from the network's road (structures' gaps not: a mouth never runs into one); infinite
    /// beyond a road's width.</summary>
    private static float OffRoad(Lines lines, Vector2 p) =>
        lines.Nearest(p, Reach, out Hit h, structures: false) ? h.Distance : float.PositiveInfinity;

    /// <summary>A junction's mouth: from the ridden point <paramref name="start"/> on into the ride (<paramref name="step"/>
    /// -1 or +1) as long as it still comes closer to the other road (5 cm or more a point) and is not yet on its surface
    /// (RoadBeside.OnRoad); never a stretch beside it, which stays the other road's. The last point of the mouth. The one
    /// rule both <see cref="Own"/> (the tail it keeps into a ride) and <see cref="Mouths"/> (the tail the guard lets be)
    /// read.</summary>
    private static int Tail(bool[] on, Lines lines, List<Vector2> points, int start, int step)
    {
        int k = start;
        while (k + step >= 0 && k + step < on.Length && on[k + step])
        {
            float here = OffRoad(lines, points[k]), next = OffRoad(lines, points[k + step]);
            if (float.IsPositiveInfinity(next) || here <= RoadBeside.OnRoad || next >= here - 0.05f) break;
            k += step;
        }
        return k;
    }

    /// <summary>Clears in <paramref name="on"/> the junctions' mouths a kept piece ends with: a ride touching one end of it
    /// (not both: that is a piece riding the whole way) that is all mouth (<see cref="Tail"/> from its inner end reaches the
    /// piece's end: it came in to the other road the whole way; a piece lying along the other road is no mouth).</summary>
    private static void Mouths(bool[] on, Lines lines, List<Vector2> points)
    {
        int a = 0;
        while (a < on.Length)
        {
            if (!on[a]) { a++; continue; }
            int b = a;
            while (b + 1 < on.Length && on[b + 1]) b++;
            bool atStart = a == 0, atEnd = b == on.Length - 1;
            if (atStart != atEnd && (atStart ? Tail(on, lines, points, b, -1) == 0 : Tail(on, lines, points, a, +1) == on.Length - 1))
                for (int k = a; k <= b; k++) on[k] = false;
            a = b + 1;
        }
    }

    private static bool Leaves(Lines lines, List<Vector2> points, int from, int to)
    {
        for (int k = from; k <= to; k++)
            if (!lines.Nearest(points[k], Reach, out _)) return true;
        return false;
    }

    private static float Length(List<Vector2> points, int from, int to)
    {
        float length = 0f;
        for (int k = from; k < to; k++) length += Vector2.Distance(points[k], points[k + 1]);
        return length;
    }

    /// <summary>Whether a crossing lies on the network's line (its banks and middle ride it): the other road's crossing, or
    /// the other road through the same water. A road riding there builds none of its own.</summary>
    public static bool RidesCrossing(Lines lines, RoadCrossing c)
    {
        if (c.Shared) return true;
        Vector2 dir = c.ToBank - c.FromBank;
        if (dir.sqrMagnitude < 1e-4f) return false;
        return lines.Nearest(c.FromBank, Reach, out _, dir)
            && lines.Nearest(c.Center, Reach, out _, dir)
            && lines.Nearest(c.ToBank, Reach, out _, dir);
    }

    /// <summary>Ridden stretches the commit path caught and left out (none, unless a route reached it without
    /// <see cref="Own"/>); counted per generation.</summary>
    public static int CaughtAtCommit => m_caught;
    internal static int m_caught;
    /// <summary>Metres of planned road left out as riding the network, and crossings left to the road that built them.</summary>
    public static float RiddenMetres => m_riddenCentimetres / 100f;
    internal static long m_riddenCentimetres;
    public static int CrossingsRidden => m_crossingsRidden;
    internal static int m_crossingsRidden;
    internal static void Reset() { m_caught = 0; m_riddenCentimetres = 0; m_crossingsRidden = 0; }
#if ROADS_TESTS
    /// <summary>The unit suite throws where the commit path catches a ridden stretch, so a route that slips past
    /// <see cref="Own"/> fails its test. Settable for a test of the release behaviour.</summary>
    internal static bool ThrowWhenCaught = true;
#endif
}
