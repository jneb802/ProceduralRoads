using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

public static partial class RoadNetworkGenerator
{
    /// <summary>Seams rounded this generation (the pieces either side planned again on the line shaped across them, plans and
    /// trials included), and groups of pieces whose seams were left as they met: no stage of the shaped line planned.</summary>
    private static int m_seamGroupsRounded, m_seamsRounded, m_seamGroupsLeft;

    /// <summary>
    /// A road's line shaped once across its pieces (PlanPieces): where pieces of road surface (road, raised ford, wade) meet end to
    /// end and the line turns at one of their seams (RoadSwitchbacks.Bends), the bend owner (RoadSwitchbacks.Shape) is given the
    /// whole run of meeting pieces' lines as one (each as the piece was shaped from: <see cref="RoadSpatialGrid.PlannedPath.ShapedFrom"/>,
    /// after its pull, sway and snap), its seams held (never dropped by a fillet, rounded as any bend), and each piece is planned
    /// again on its stretch of the shaped line (RoadSpatialGrid.Preshaped), cut where the line passes its seam. Its stages are the
    /// line's arc stages: full arcs, then without fillets (where any), then the least arcs (RoadSwitchbacks.SuppressFillets,
    /// LeastBends), the first at which every piece plans. Where none does, the pieces stay as they were planned on their own, the
    /// seam as they met (a line laid on its legs would keep the seam a corner and cost the pieces their own arcs). A seam on a
    /// held waypoint (a structure's end, RoadSpatialGrid.HeldPoints) stays where it is. A piece that continues the last piece of a
    /// group (its start held at that piece's end) is planned again after it.
    /// </summary>
    private static void RoundSeams(RoadRules rules, List<RoadSpatialGrid.PlannedPath> plans, int count, Func<int, bool> wades,
        Func<int, (bool start, bool end)> stairStarts, Func<int, RoadSpatialGrid.PlannedPath?, List<Vector2>?, RoadSpatialGrid.PlannedPath?> planPiece,
        Func<Vector2, float>? ground, float width, ICollection<int> continues)
    {
        if (plans.Count != count || count < 2 || GenerationWorld == null) return;
        WorldGenerator world = GenerationWorld;
        List<Vector2>? held = RoadSpatialGrid.HeldPoints;
        bool OnHeld(Vector2 p) => held != null && held.Exists(h => (h - p).sqrMagnitude < 0.25f);
        static Vector2? Other(List<Vector2> line, int from, int step, Vector2 at)
        {
            for (int k = from; k >= 0 && k < line.Count; k += step)
                if ((line[k] - at).sqrMagnitude > 1e-6f) return line[k];
            return null;
        }
        // Where piece i meets the piece before it end to end, off a held waypoint (the road's line runs on through the seam), and
        // whether it turns there.
        var meets = new bool[count];
        var bendsAt = new bool[count];
        for (int i = 1; i < count; i++)
        {
            List<Vector2>? a = plans[i - 1].ShapedFrom, b = plans[i].ShapedFrom;
            if (a == null || b == null || a.Count < 2 || b.Count < 2) continue;
            Vector2 seam = a[a.Count - 1];
            if ((b[0] - seam).sqrMagnitude > 1e-4f || OnHeld(seam)) continue;
            if (Other(a, a.Count - 2, -1, seam) is not Vector2 from || Other(b, 1, 1, seam) is not Vector2 to) continue;
            meets[i] = true;
            bendsAt[i] = RoadSwitchbacks.Bends(from, seam, to);
        }
        float Ground(Vector2 q) => RoadSpatialGrid.SearchGround(q, ground, world);
        for (int first = 0; first < count;)
        {
            // The whole run of pieces meeting end to end is the road's line between its held points or ends: its legs, and so
            // its ends, are the road's own (a line cut at its straight seams would end on a short leg the owner reads as a spur).
            int last = first;
            bool turning = false;
            while (last + 1 < count && meets[last + 1]) turning |= bendsAt[++last];
            if (turning) RoundGroup(first, last);
            first = last + 1;
        }

        void RoundGroup(int first, int last)
        {
            var joined = new List<Vector2>(plans[first].ShapedFrom!);
            var seams = new List<Vector2>();
            bool wade = wades(first);
            for (int k = first + 1; k <= last; k++)
            {
                seams.Add(joined[joined.Count - 1]);
                List<Vector2> line = plans[k].ShapedFrom!;
                for (int q = 1; q < line.Count; q++) joined.Add(line[q]);
                wade |= wades(k);
            }
            bool Held(Vector2 p) => OnHeld(p) || seams.Exists(s => (s - p).sqrMagnitude < 0.25f);
            bool tight = rules.TightSwitchbacks && !wade;
            (bool start, bool end) starts = (stairStarts(first).start, stairStarts(last).end);
            int filleted = 0;
            bool fillets = RoadSwitchbacks.SuppressFillets, least = RoadSwitchbacks.LeastBends, bends = RoadSwitchbacks.SuppressBends,
                switchbacks = RoadSwitchbacks.SuppressSwitchbacks;
            try
            {
                // No corners stage: a line laid on its legs keeps the seam a corner and costs its pieces their own arcs, so where
                // no arc stage plans the pieces keep their own plans.
                for (int stage = 0; stage < 3; stage++)
                {
                    if (stage == 1 && filleted == 0) continue;
                    RoadSwitchbacks.SuppressFillets = fillets || stage == 1;
                    RoadSwitchbacks.LeastBends = least || stage == 2;
                    RoadSwitchbacks.SuppressBends = bends;
                    // A waded ford's bed is shaped with no switchbacks, as on its own (RoadSpatialGrid.PlanRoadPathCore).
                    RoadSwitchbacks.SuppressSwitchbacks = switchbacks || wade;
                    bool shaped = RoadSwitchbacks.Shape(joined, width, out List<Vector2>? turns, out List<bool>? landings, rules, Ground, tight: tight,
                        held: Held, onRoad: rules.RoadSnap > 0f ? p => RoadSpatialGrid.TryGetRoadWithin(p, 0.5f, out _) : null, stairStarts: starts);
                    if (stage == 0) filleted = RoadSwitchbacks.LastFilleted;
                    // A line given no turns is its legs: its seams stay corners, as they met.
                    if (!shaped || turns == null) continue;
                    List<bool>? curve = RoadSwitchbacks.LastCurve;
                    List<float>? widths = RoadSwitchbacks.LastWidths;
                    List<Vector2> dense = turns;
                    // Each piece's stretch: cut where the shaped line passes nearest its seam, in order along it.
                    var cuts = new List<int> { 0 };
                    foreach (Vector2 seam in seams)
                    {
                        int from = cuts[cuts.Count - 1] + 1, best = -1;
                        for (int q = from; q < dense.Count - 1; q++)
                            if (best < 0 || (dense[q] - seam).sqrMagnitude < (dense[best] - seam).sqrMagnitude) best = q;
                        if (best < 0) break;
                        cuts.Add(best);
                    }
                    if (cuts.Count != seams.Count + 1) continue;
                    cuts.Add(dense.Count - 1);
                    var again = new List<RoadSpatialGrid.PlannedPath>();
                    bool all = true;
                    for (int k = first; k <= last && all; k++)
                    {
                        int a = cuts[k - first], n = cuts[k - first + 1] - a + 1;
                        static List<T>? Part<T>(List<T>? list, int count, int at, int n) => list != null && list.Count == count ? list.GetRange(at, n) : null;
                        RoadSpatialGrid.Preshaped = new RoadSpatialGrid.ShapedLine
                        {
                            Points = dense.GetRange(a, n), Landings = Part(landings, dense.Count, a, n), Curve = Part(curve, dense.Count, a, n),
                            Widths = Part(widths, dense.Count, a, n), Tight = tight,
                        };
                        RoadSpatialGrid.PlannedPath? plan;
                        try { plan = planPiece(k, k == first ? (first > 0 ? plans[first - 1] : null) : again[again.Count - 1], RoadSpatialGrid.Preshaped.Points); }
                        finally { RoadSpatialGrid.Preshaped = null; }
                        if (plan == null) all = false;
                        else again.Add(plan);
                    }
                    // A piece held at the last one's end planned again after it, on its own line as before.
                    RoadSpatialGrid.PlannedPath? next = null;
                    if (all && last + 1 < count && continues.Contains(last + 1))
                    {
                        next = planPiece(last + 1, again[again.Count - 1], null);
                        all = next != null;
                    }
                    if (!all) continue;
                    for (int k = first; k <= last; k++) plans[k] = again[k - first];
                    if (next != null) plans[last + 1] = next;
                    System.Threading.Interlocked.Increment(ref m_seamGroupsRounded);
                    System.Threading.Interlocked.Add(ref m_seamsRounded, seams.Count);
                    return;
                }
                System.Threading.Interlocked.Increment(ref m_seamGroupsLeft);
            }
            finally
            {
                (RoadSwitchbacks.SuppressFillets, RoadSwitchbacks.LeastBends, RoadSwitchbacks.SuppressBends, RoadSwitchbacks.SuppressSwitchbacks)
                    = (fillets, least, bends, switchbacks);
            }
        }
    }
}
