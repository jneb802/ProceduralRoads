using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// The road's trench and ridge judge on a staircase's walk, in its search (every staircase
/// gets the road's trench judge, the search reading the trench owner as the build does; a ridge stair, a flight laid down a
/// spur's fall line on supports with the ground falling away on both sides, is refused, and the search turns, cuts or lays the
/// shaped side-cut rows instead). One owner, <see cref="RoadRidges.OnAWalk"/>, with the direction (trench or ridge) a
/// parameter; a flight off a structure's deck (<see cref="OffADeck"/>) is judged for trenches only, its sides falling away by
/// nature. Each row the search tries is judged with the walk it ends, read back <see cref="RoadRidges.WalkWindow"/> along the
/// rows below it; a row that ends or carries a stretch that counts is not fitted.
/// </summary>
public static partial class StairLayout
{
    private static int s_ridgeRows, s_trenchRows;
    [ThreadStatic] private static int t_ridgeRows, t_trenchRows;
    /// <summary>Rows the search did not fit for the ridge (<see cref="RoadRidges.Kind.Ridge"/>) or the trench their walk builds.</summary>
    internal static int RidgeRows => s_ridgeRows;
    internal static int TrenchRows => s_trenchRows;
    private static readonly int s_ridgeReadings = Mathf.Max(1, Mathf.RoundToInt(PieceRun / RoadRidges.WalkReading));
    private static readonly int s_ridgeRowSlots = s_ridgeReadings + 1;
#if ROADS_TESTS
    /// <summary>A test's search laid without the judge, to show the layout it refuses.</summary>
    [ThreadStatic] internal static bool RidgeJudgeOffForTests;
#endif
#if ROADS_TESTS
    /// <summary>A test's search judged twice, with each row's readings kept and read afresh, the verdicts compared
    /// (<see cref="RidgeMemoChecked"/>, <see cref="RidgeMemoDiffered"/>).</summary>
    [ThreadStatic] internal static bool RidgeMemoCheckForTests;
    internal static int RidgeMemoChecked, RidgeMemoDiffered, RidgeShortChecked;
#endif

    /// <summary>
    /// The trench or ridge a row set off from <paramref name="start"/> to <paramref name="edge"/>, from <paramref name="node"/>'s
    /// height climbing <paramref name="rise"/>, builds with the rows below it (<see cref="RoadRidges.OnAWalk"/>, on the ground the
    /// search fits it on); null where it builds none that counts. Read only where one of the row's own readings is a trench or a
    /// ridge (<see cref="RoadRidges.BuiltKind"/> at <see cref="RoadRidges.Depth"/>, the shallowest any rule judges): a stretch with
    /// none of its points is not the row's. Each row below keeps its readings in <see cref="NodePool"/>'s flat
    /// <see cref="RoadRidges.Reading"/> slab (<see cref="Node.ReadingSlot"/>, a memo of the same verdict with zero per-node heap
    /// allocation), so the walk under the rows tried above it is read from the ground once, not again for every row tried; and a
    /// walk whose stretch through the row cannot reach <see cref="RoadRidges.MinLength"/> (<see cref="Walk.MayCount"/>) is not
    /// judged, the judge finding none on it.
    /// </summary>
    private static RoadRidges.Kind? RidgeOnItsWalk(Node node, Vector2 start, Vector2 edge, float rise, Func<float, float, float> ground)
    {
#if ROADS_TESTS
        if (RidgeJudgeOffForTests) return null;
#endif
        // At most two rows (<= 6.83 m even across an OffSide corner) can never reach RoadRidges.MinLength.
        bool tooFewRows = node.Parent == null || node.Placed || node.Parent.Parent == null || node.Parent.Placed;
#if ROADS_TESTS
        if (tooFewRows && !RidgeMemoCheckForTests) return null;
#else
        if (tooFewRows) return null;
#endif
        float height = node.Height;
        int readings = s_ridgeReadings;
        // Exact pre-screen for the standard 2-reading row (mid at t=0.5, edge at t=1.0): RoadRidges.Reading.Judge returns null
        // whenever |ground - height| <= RoadRidges.Depth at both points (so neither can be a trench or ridge regardless of side
        // slopes). Reading both via LatticeGround directly avoids GetReadingSlab, OverADip, and slab.Set/Judge on hugging rows.
        bool checkMemo = false;
#if ROADS_TESTS
        checkMemo = RidgeMemoCheckForTests;
#endif
        if (readings == 2 && !checkMemo)
        {
            Vector2 p1 = Vector2.Lerp(start, edge, 0.5f);
            var lattice = ground.Target as RoadStairRuns.LatticeGround;
            RoadStairRuns.GroundScratch? scratch = lattice != null ? RoadStairRuns.FreshVertexReader(lattice.World) : null;
            float g1 = lattice != null ? RoadStairRuns.GroundAt(scratch!, p1.x, p1.y, lattice.World) : ground(p1.x, p1.y);
            float h1 = height + rise * 0.5f;
            float t1 = g1 - h1, r1 = h1 - g1;
            Vector2 p2 = Vector2.Lerp(start, edge, 1f);
            float g2 = lattice != null ? RoadStairRuns.GroundAt(scratch!, p2.x, p2.y, lattice.World) : ground(p2.x, p2.y);
            float h2 = height + rise;
            float t2 = g2 - h2, r2 = h2 - g2;
            if (t1 <= RoadRidges.Depth && t2 <= RoadRidges.Depth)
            {
                if (r1 <= RoadRidges.Depth && r2 <= RoadRidges.Depth) return null;
                if (OffADeck) return null;
                if (rise == 0f)
                {
                    Vector2 midPt = (start + edge) * 0.5f;
                    float gMid = midPt == p1 ? g1 : (lattice != null ? RoadStairRuns.GroundAt(scratch!, midPt.x, midPt.y, lattice.World) : ground(midPt.x, midPt.y));
                    if (StairChain.OverADip(gMid, height, height)) return null;
                }
            }
        }
        // Flights off a deck (OffADeck) and level walkways spanning a dip within StairKit.WalkwayCap (the walkways'
        // exemption, StairChain.OverADip) stand over lower ground on both sides by nature: judge them for trenches only.
        Vector2 mid = (start + edge) * 0.5f;
        bool ridges = !OffADeck && !(rise == 0f && StairChain.OverADip(ground(mid.x, mid.y), height, height));
        RoadRidges.Reading[] slab = NodePool.GetReadingSlab(ground, out int groundId);
        bool any = false;
        Vector2 prev = start;
        for (int k = 1; k <= readings && !any; k++)
        {
            float t = (float)k / readings;
            Vector2 p = Vector2.Lerp(start, edge, t);
            // Use the exact same heading vector that Walk.MayCount and RoadRidges.OnAWalk compute so Across hits its memo.
            Vector2 heading = k < readings ? Vector2.Lerp(start, edge, (float)(k + 1) / readings) - prev : p - prev;
            slab[k].Set(p, height + rise * t, groundId);
            any = slab[k].Judge(heading, ground, out _, out _, RoadRidges.Depth, null, ridges) is RoadRidges.Kind kind && (ridges || kind == RoadRidges.Kind.Trench);
            prev = p;
        }
        if (!any) return null;
        Walk w = t_walk is { Released: false } cur ? cur : t_walk = new Walk();
        w.Count = 0;
        int rows = 0;
        float back = 0f;
        for (Node? n = node; n != null && n.Parent != null && !n.Placed && back < RoadRidges.WalkWindow; n = n.Parent)
        {
            if (w.Below.Length == rows) Array.Resize(ref w.Below, rows * 2);
            w.Below[rows++] = n;
            back += PieceRun;
        }
        for (int i = rows - 1; i >= 0; i--)
        {
            Node b = w.Below[i];
            if (b.ReadingSlot < 0) slab = NodePool.AllocReadings(s_ridgeRowSlots, out b.ReadingSlot);
            w.Row(b.Start, b.Edge, b.Parent!.Height, b.Height, slab, b.ReadingSlot, readings, groundId);
        }
        int first = w.Count;
        w.Row(start, edge, height, height + rise, slab, 0, readings, groundId);
        bool may = w.MayCount(first, start, slab, ground);
#if ROADS_TESTS
        if (!may && !RidgeMemoCheckForTests) return null;
#else
        if (!may) return null;
#endif
        RoadRidges.Kind? found = may ? RoadRidges.OnAWalk(w.Points, w.Along, w.Count, slab, w.ReadingIndices, ground, RoadRules.OfNetwork, BiomeAt, ridges, first, start) : null;
#if ROADS_TESTS
        if (RidgeMemoCheckForTests && CheckRidgeMemo(w, first, start, ground, ridges, may, found))
            return null;
#endif
        if (found == null) return null;
        if (found == RoadRidges.Kind.Ridge) t_ridgeRows++;
        else t_trenchRows++;
        return found;
    }

#if ROADS_TESTS
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static bool CheckRidgeMemo(Walk w, int first, Vector2 start, Func<float, float, float> ground, bool ridges, bool may, RoadRidges.Kind? found)
    {
        var walk = new List<Vector2>(w.Count);
        var heights = new List<float>(w.Count);
        for (int i = 0; i < w.Count; i++) { walk.Add(w.Points[i]); heights.Add(w.Heights[i]); }
        var own = new HashSet<Vector2>();
        for (int i = first; i < walk.Count; i++) if ((walk[i] - start).sqrMagnitude >= 1e-6f) own.Add(walk[i]);
        RoadRidges.Stretch? fresh = RoadRidges.OnAWalk(walk, heights, p => ground(p.x, p.y), RoadRules.OfNetwork, BiomeAt, ridges, own.Contains);
        System.Threading.Interlocked.Increment(ref RidgeMemoChecked);
        if (!may)
        {
            if (fresh != null) System.Threading.Interlocked.Increment(ref RidgeMemoDiffered);
            System.Threading.Interlocked.Increment(ref RidgeShortChecked);
            return true;
        }
        if (fresh?.Kind != found
            || (fresh != null && (fresh.From != RoadRidges.LastWalkFrom || fresh.To != RoadRidges.LastWalkTo
                || fresh.Worst != RoadRidges.LastWalkWorst || fresh.Points.Count != RoadRidges.LastWalkPoints)))
            System.Threading.Interlocked.Increment(ref RidgeMemoDiffered);
        return false;
    }
#endif

    [ThreadStatic] private static Walk? t_walk;

    /// <summary>A row's walk, as <see cref="RoadRidges.OnAWalk"/> reads it (its points, heights and slab reading indices, a point
    /// the row before ends on read once), kept per thread.</summary>
    private sealed class Walk : RoadNetworkGenerator.GenerationScratch
    {
        public Node[] Below = new Node[16];
        public Vector2[] Points = new Vector2[64];
        public float[] Heights = new float[64];
        public float[] Along = new float[64];
        public int[] ReadingIndices = new int[64];
        public int Count;

        internal override void Clear()
        {
            Array.Clear(Below, 0, Below.Length);
            Count = 0;
        }

        public void Row(Vector2 from, Vector2 to, float h0, float h1, RoadRidges.Reading[] slab, int slot, int readings, int groundId)
        {
            for (int k = 0; k <= readings; k++)
            {
                Vector2 p = Vector2.Lerp(from, to, (float)k / readings);
                if (Count > 0 && (Points[Count - 1] - p).sqrMagnitude < 1e-6f) continue;
                if (Count == Points.Length)
                {
                    Array.Resize(ref Points, Count * 2); Array.Resize(ref Heights, Count * 2);
                    Array.Resize(ref Along, Count * 2); Array.Resize(ref ReadingIndices, Count * 2);
                }
                float h = Mathf.Lerp(h0, h1, (float)k / readings);
                Points[Count] = p;
                Heights[Count] = h;
                Along[Count] = Count == 0 ? 0f : Along[Count - 1] + Vector2.Distance(Points[Count - 1], p);
                int idx = slot + k;
                slab[idx].Set(p, h, groundId);
                ReadingIndices[Count++] = idx;
            }
        }

        /// <summary>
        /// Whether a stretch holding one of the row's own points (from <paramref name="first"/>, not at <paramref name="start"/>)
        /// may reach <see cref="RoadRidges.MinLength"/> on this walk: false only where it cannot, so the walk need not be judged
        /// (<see cref="RoadRidges.OnAWalk"/> would find none). Each point is read as <see cref="RoadRidges.Find(IReadOnlyList{Vector2}, IReadOnlyList{float}, Func{Vector2, float}, float, float, bool, float?)"/>
        /// reads it (its heading from the points either side, the kept readings); the stretch ending on the row's last trench or
        /// ridge point is followed back while the next one back lies within <see cref="RoadRidges.Link"/> of it, and the points
        /// beside each, as Find and the join carry a stretch on, of either kind; its length is held to the points beside its
        /// ends, never shorter than the judge measures it.
        /// </summary>
        public bool MayCount(int first, Vector2 start, RoadRidges.Reading[] slab, Func<float, float, float> ground)
        {
            if (Count < 2 || Along[Count - 1] < RoadRidges.MinLength) return false;
            int last = -1;
            for (int j = Count - 1; j >= first && last < 0; j--)
            {
                if ((Points[j] - start).sqrMagnitude < 1e-6f) break;
                bool? proud = Proud(j, slab, ground);
                if (proud == null) return true;
                if (proud.Value) last = j;
            }
            if (last < 0) return false;
            int from = last;
            for (int j = last - 1; j >= 0; j--)
            {
                if (Along[Mathf.Min(Count - 1, last + 1)] - Along[Mathf.Max(0, from - 1)] >= RoadRidges.MinLength) return true;
                // Once the gap from the previous reading before `from` to the reading after `j` already exceeds Link, no reading
                // at or before `j` can join the stretch ending at `last` (and for j < first none belongs to the candidate row).
                if (j < first && Along[from - 1] - Along[j + 1] > RoadRidges.Link + 0.001f) break;
                bool? proud = Proud(j, slab, ground);
                if (proud == null) return true;
                if (!proud.Value) continue;
                float gap = Along[from] - Along[j];
                if (gap > RoadRidges.Link + (Along[from] - Along[from - 1]) + (Along[j + 1] - Along[j]))
                {
                    if (j >= first) return true;
                    break;
                }
                from = j;
            }
            return Along[Mathf.Min(Count - 1, last + 1)] - Along[Mathf.Max(0, from - 1)] >= RoadRidges.MinLength;
        }

        /// <summary>Whether point <paramref name="j"/> is read as a trench or a ridge; null where Find reads no heading there.</summary>
        private bool? Proud(int j, RoadRidges.Reading[] slab, Func<float, float, float> ground)
        {
            Vector2 heading = Points[Mathf.Min(Count - 1, j + 1)] - Points[Mathf.Max(0, j - 1)];
            if (heading.sqrMagnitude < 1e-6f) return null;
            return slab[ReadingIndices[j]].Judge(heading, ground, out _, out _, RoadRidges.Depth, null) != null;
        }
    }
}
