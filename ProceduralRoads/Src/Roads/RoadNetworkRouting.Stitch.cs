using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

public static partial class RoadNetworkGenerator
{
    /// <summary>Maximum road-to-road Euclidean gap (metres) between two disconnected same-island components considered for stitching.</summary>
    internal const float StitchMaxGap = 1200f;
    /// <summary>Iteration cap for each component-stitch MSMT-A* corridor discovery search (half of the normal join cap).</summary>
    internal const int StitchIterations = 15_000;
    /// <summary>Maximum well-spaced level departure seeds on the source component for one MSMT-A* stitch search.</summary>
    internal const int StitchFrontierCount = 12;
    /// <summary>Minimum spacing (metres) between departure seeds along the source component's facing frontier.</summary>
    internal const float StitchFrontierSpacing = 40f;
    /// <summary>Maximum component-pair stitch attempts per island.</summary>
    internal const int StitchMaxPairsPerIsland = 6;
    /// <summary>Maximum search+build attempts per candidate component pair (exploring distinct departure/arrival corridors).</summary>
    internal const int StitchMaxAttemptsPerPair = 4;
    /// <summary>Maximum distance beyond the minimum component gap included in the facing frontier band (metres).</summary>
    private const float StitchFacingBand = 250f;
    /// <summary>Cell size (metres) used to thin canonical component points before pairwise gap and frontier scans.</summary>
    private const float StitchSampleCell = 16f;
    /// <summary>Spacing (metres) between target hints on the destination component (matching networkHints density).</summary>
    private const float StitchHintSpacing = 64f;

    private static int m_componentsStitched, m_componentStitchAttempts;
    internal static int ComponentsStitched => m_componentsStitched;
    /// <summary>Component pairs the stitch searched (<see cref="StitchComponents"/>), stitched or not.</summary>
    internal static int ComponentStitchAttempts => m_componentStitchAttempts;

    /// <summary>The yard the roads arriving at a location meet in, for the network's components
    /// (<see cref="RoadTopology.BuildComponents"/>): as far out as the reached test looks (<see cref="ArrivalReach"/>) and at the
    /// level it reads (<see cref="ArrivalLevelFrom"/>, within <see cref="ReachRise"/>: <see cref="RoadTopology.SourceLocation.AtLevel"/>).
    /// A road kept at the location's ring off that level is no way through it.</summary>
    internal static RoadTopology.SourceLocation Yard(Vector2 centre, float radius, bool offered = false) =>
        new(centre, ArrivalReach(centre, radius), offered, ArrivalLevelFrom(centre, radius));

    /// <summary>A staircase's two ends for the network's components (<see cref="RoadTopology.SourceLink"/>): where the road
    /// meets each, and the walked height there (the walking surface of its walked piece nearest that end, within
    /// <see cref="RoadStairRuns.OnStairReach"/>), so a top standing on a location's landing meets the location's yard.</summary>
    internal static RoadTopology.SourceLink TopologyLink(StairRun run)
    {
        Vector2 a = run.FromMeet ?? run.From, b = run.ToMeet ?? run.To;
        float Walked(Vector2 end)
        {
            float best = RoadStairRuns.OnStairReach * RoadStairRuns.OnStairReach, height = float.NaN;
            foreach (StructurePiece p in run.Pieces)
            {
                if (p.Kind == StructurePieceKind.StairSupport) continue;
                float d = (new Vector2(p.Position.x, p.Position.z) - end).sqrMagnitude;
                if (d <= best) { best = d; height = RoadStairRuns.Surface(p); }
            }
            return height;
        }
        return new RoadTopology.SourceLink(a, b, Walked(a), Walked(b));
    }

    /// <summary>
    /// Run where the stitch commits a link (<see cref="StitchComponents"/>): no second way into a location
    /// is kept off its level. At each location of the island (<paramref name="yards"/>, the stitch's own: <see cref="Yard"/>) that
    /// network reaches at its level (<see cref="RoadTopology.ComponentMap.ComponentsAtLevel"/>, the yard rule the components were
    /// built by), a laid road's end standing in its yard off that level (kept at its ring: the Mistlands' any-height ring,
    /// <see cref="RingLevel"/>), whose network the stitch has now joined to the network at the location's level
    /// (<paramref name="rootOf"/>, the stitch's union of <paramref name="map"/>'s components), is trimmed back to the first junction
    /// along it (<see cref="RoadSpatialGrid.JoinAlong"/>: where the stitch's link, or another road or a structure meeting it first,
    /// joins it, so nothing is cut off and nothing runs on past the join; at a structure's end, a structure's landing of road
    /// short of it, RoadPitches.StructureLanding of <paramref name="rules"/>) with every record of that end
    /// (<see cref="RoadSpatialGrid.TrimLaidEnd"/>, <see cref="ForgetTrimmedEnd"/>: the junction fill's corners rounded onto the
    /// stretch with it). Where the road trimmed now meets another road end to end at the join, the two are laid as one road
    /// bending there (<see cref="LayBend"/>).
    /// An end with a structure between it and any junction is kept and logged. Reject, never protect. The island's join hints
    /// (<paramref name="hints"/>) are kept on road that is there (<see cref="ForgetStretch"/>). Returns how many ends went.
    /// </summary>
    internal static int TrimSecondWaysIn(RoadTopology.ComponentMap map, IReadOnlyList<RoadTopology.SourceLocation> yards,
        Func<int, int> rootOf, HashSet<(int road, bool atStart)> trimmed, int islandId, RoadRules rules, List<Vector2>? hints = null)
    {
        Func<Vector2, float> StructureGap = StructureEndsGap();
        int count = 0;
        foreach (RoadTopology.SourceLocation yard in yards)
        {
            if (yard.Level == null) continue;
            HashSet<int> atLevel = map.ComponentsAtLevel(yard);
            if (atLevel.Count == 0) continue;
            var levelRoots = new HashSet<int>();
            foreach (int c in atLevel) levelRoots.Add(rootOf(c));
            foreach (RoadSpatialGrid.LaidEnd listed in RoadSpatialGrid.LaidEndsNear(yard.Centre, yard.Reach))
            {
                if (trimmed.Contains((listed.Road, listed.AtStart))) continue;
                // The list was read before this pass trimmed anything: an end a trim or a bend has taken since is skipped, and an
                // end whose piece lost points at its other end is read at its index now.
                if (RoadSpatialGrid.StillEnds(listed) is not RoadSpatialGrid.LaidEnd end) continue;
                int i = map.IndexNear(end.Point, 0.5f);
                if (i < 0 || yard.AtLevel(end.Point, map.Height(i))) continue;
                int own = map.ComponentAt(i);
                if (atLevel.Contains(own) || !levelRoots.Contains(rootOf(own))) continue;
                float off = map.Height(i) - yard.Level(end.Point);
                if (RoadSpatialGrid.JoinAlong(end, RoadRide.Reach, StructureGap, RoadPitches.StructureLanding(rules)) is not int keep)
                {
                    Log.LogInfo(FormattableString.Invariant(
                        $"[STITCH] island {islandId}: {end.Label ?? "road"} end ({end.Point.x:F1}, {end.Point.y:F1}) at the location at ({yard.Centre.x:F1}, {yard.Centre.y:F1}), {off:+0.0;-0.0} m off its level, kept: a structure stands between it and any junction"));
                    continue;
                }
                List<Vector2> gone = RoadSpatialGrid.TrimLaidEnd(end, keep, out Vector2 junction, out List<Vector2> fill);
                if (gone.Count == 0) continue;
                trimmed.Add((end.Road, end.AtStart));
                ForgetTrimmedEnd(yard.Centre, end, junction, gone, hints);
                count++;
                Log.LogInfo(FormattableString.Invariant(
                    $"[STITCH] island {islandId}: {end.Label ?? "road"} end ({end.Point.x:F1}, {end.Point.y:F1}) at the location at ({yard.Centre.x:F1}, {yard.Centre.y:F1}), {off:+0.0;-0.0} m off its level, trimmed back to the junction ({junction.x:F1}, {junction.y:F1}): {gone.Count} point(s), a second way in; {fill.Count} junction fill point(s) rounded onto it with it"));
                // Where the road now meets another road end to end, the two are one road turning there.
                if (LayBend(junction, end.Road, StructureGap, islandId, rules, hints) is { } bent)
                    foreach (RoadSpatialGrid.BentEnd b in bent.Ends) trimmed.Add((b.End.Road, b.End.AtStart));
            }
        }
        return count;
    }

    /// <summary>How far the nearest structure's end stands from a point: every staircase's two ends and where its roads meet
    /// them, and every crossing's two banks, read once when first asked. What a trim (<see cref="RoadSpatialGrid.JoinAlong"/>) and
    /// a bend (<see cref="RoadSpatialGrid.BendJoin"/>) keep off.</summary>
    private static Func<Vector2, float> StructureEndsGap()
    {
        List<Vector2>? structureEnds = null;
        return p =>
        {
            if (structureEnds == null)
            {
                structureEnds = new List<Vector2>();
                foreach (StairRun run in StairStructures.Runs)
                    structureEnds.AddRange(new[] { run.From, run.To, run.FromMeet ?? run.From, run.ToMeet ?? run.To });
                foreach (RoadCrossing c in CrossingsSnapshot())
                    if (!c.Invalid) { structureEnds.Add(c.FromBank); structureEnds.Add(c.ToBank); }
            }
            float nearest = float.PositiveInfinity;
            foreach (Vector2 q in structureEnds) nearest = Mathf.Min(nearest, (q - p).sqrMagnitude);
            return Mathf.Sqrt(nearest);
        };
    }

    /// <summary>
    /// Two roads meeting end to end at <paramref name="junction"/> (the end of <paramref name="metRoad"/>) laid as one road bending
    /// there, where the one verdict allows (<see cref="RoadSpatialGrid.BendJoin"/>), with the records of both stretches it takes
    /// (<see cref="ForgetStretch"/>) and the bend's own line told as the met road's (<see cref="Committed"/>); logged. Asked where a
    /// trim leaves a road ending at a junction (<see cref="TrimSecondWaysIn"/>) and where a road is first laid with an end on
    /// another road's end (<see cref="BendJoinsAtEnds"/>). The island's join hints (<paramref name="hints"/>) on the stretches
    /// taken go and the met road's new end is one (<see cref="ForgetStretch"/>). Returns the bend, or null where none was laid.
    /// </summary>
    private static RoadSpatialGrid.LaidBend? LayBend(Vector2 junction, int metRoad, Func<Vector2, float> structureGap, int islandId, RoadRules rules,
        List<Vector2>? hints)
    {
        if (RoadSpatialGrid.BendJoin(junction, metRoad, structureGap, GenerationWorld, rules, out string? why) is not { } bend)
        {
            if (why != null) Log.LogInfo(FormattableString.Invariant($"[BEND] island {islandId}: road ends meet at ({junction.x:F1}, {junction.y:F1}), left as they are: {why}"));
            return null;
        }
        List<RoadSpatialGrid.BentEnd> bent = bend.Ends;
        foreach (RoadSpatialGrid.BentEnd b in bent) ForgetStretch(b.End, b.Now, b.Gone, hints);
        if (hints != null) { hints.Add(bent[0].Now); IslandNetworkChanged(); }
        if (bend.Line.Count > 0)
            Committed(bent[0].End.Label, "road")(new RoadSpatialGrid.PlannedPath(bend.Line, bend.Heights,
                bend.Line.ConvertAll(_ => default(RoadPointDebugInfo)), bend.Width, 0f, false));
        string on = bend.OnFillArc ? "on the junction fill's arc" : "on its own bend";
        Log.LogInfo(FormattableString.Invariant(
            $"[BEND] island {islandId}: {bent[0].End.Label ?? "road"} and {bent[1].End.Label ?? "road"} meet end to end at ({junction.x:F1}, {junction.y:F1}), laid as one bend {on} (radius {bend.Radius:F1} m): the first runs on round it to ({bent[0].Now.x:F1}, {bent[0].Now.y:F1}), the second's end is now at ({bent[1].Now.x:F1}, {bent[1].Now.y:F1}); {bent[0].Gone.Count} + {bent[1].Gone.Count} road point(s) inside it, {bend.Line.Count} laid, {bend.Fill.Count} junction fill point(s) taken out{(why != null ? "; " + why : "")}"));
        return bend;
    }

    /// <summary>A road just laid (<paramref name="road"/>, its number in the laid record) with an end on another road's end: at each
    /// of its ends where exactly one other road's end lies within RoadRide.Reach, the two are laid as one road bending there
    /// (<see cref="LayBend"/>, the met road the one laid before it). Generation's commit of a road (GenerateRoadCore), once
    /// everything of the road is stored, with the island's join hints (<paramref name="networkHints"/>).</summary>
    internal static void BendJoinsAtEnds(int road, int islandId, RoadRules rules, List<Vector2>? networkHints)
    {
        Func<Vector2, float>? structureGap = null;
        foreach (bool atStart in new[] { true, false })
        {
            if (RoadSpatialGrid.EndOf(road, atStart) is not RoadSpatialGrid.LaidEnd end) continue;
            List<RoadSpatialGrid.LaidEnd> near = RoadSpatialGrid.LaidEndsNear(end.Point, RoadRide.Reach).FindAll(e => e.Road != road);
            if (near.Count != 1) continue;
            LayBend(near[0].Point, near[0].Road, structureGap ??= StructureEndsGap(), islandId, rules, networkHints);
        }
    }

    /// <summary>The records a road's end trimmed back to <paramref name="junction"/> (<see cref="TrimSecondWaysIn"/>) leaves besides its
    /// points and laid record: its walk on to the location (WalkOn), its way in (LocationWaysIn), the ring rung logged there
    /// (EntranceArrivals), and what any stretch of road taken back leaves (<see cref="ForgetStretch"/>).</summary>
    private static void ForgetTrimmedEnd(Vector2 location, RoadSpatialGrid.LaidEnd end, Vector2 junction, List<Vector2> gone,
        List<Vector2>? hints)
    {
        WalkOn.ForgetFrom(location, end.Point, RoadConstants.RoadWidth);
        LocationWaysIn.ForgetEndingAt(location, end.Point, RoadConstants.RoadWidth);
        EntranceArrivals.ForgetRing(location);
        ForgetStretch(end, junction, gone, hints);
    }

    /// <summary>The records a stretch of road taken back from its end (<paramref name="end"/>) to <paramref name="junction"/> leaves
    /// besides its points and laid record (<see cref="RoadSpatialGrid.TrimLaidEnd"/>): the pitches on the stretch (RoadPitches),
    /// what its commit told of its pieces (<see cref="Trimmed"/>: the owners' debug record, <see cref="PieceTrimmed"/>), and, for a
    /// road's start, its start point, and the island's join hints on it (<paramref name="hints"/>, the points later joins aim
    /// at: one within half a road width of a point taken, with no stored road within that of it now). A second way in trimmed
    /// (<see cref="ForgetTrimmedEnd"/>) and the two roads' stretches inside a bend laid at the join (RoadSpatialGrid.BendJoin).</summary>
    private static void ForgetStretch(RoadSpatialGrid.LaidEnd end, Vector2 junction, List<Vector2> gone, List<Vector2>? hints)
    {
        if (gone.Count == 0) return;
        float half = RoadConstants.RoadWidth * 0.5f;
        if (hints != null && hints.RemoveAll(h => gone.Exists(g => (g - h).sqrMagnitude <= half * half)
                && !RoadSpatialGrid.TryGetRoadWithin(h, half, out _)) > 0)
            IslandNetworkChanged();
        var stretch = new HashSet<Vector2>(gone);
        Trimmed(end.Label, stretch);
        RoadPitches.ForgetOn(_ => false, p => gone.Exists(q => (q - p).sqrMagnitude <= 1f), null);
        if (!end.AtStart) return;
        lock (m_recordGate)
            for (int s = 0; s < m_roadStartPoints.Count; s++)
            {
                var (position, label) = m_roadStartPoints[s];
                if (!stretch.Contains(position)) continue;
                m_roadStartPoints[s] = (junction, label);
                if (m_startTags.TryGetValue((position, label), out int tag)) { m_startTags.Remove((position, label)); m_startTags[(junction, label)] = tag; }
            }
    }

    /// <summary>Whether <paramref name="p"/> lies on any crossing or staircase span (within half a road width of its segment):
    /// the one rule shared by <see cref="JoinTargets"/> and <see cref="StitchComponents"/>.</summary>
    internal static bool OnStructureSpan(Vector2 p, IReadOnlyList<(Vector2 a, Vector2 b)> spans)
    {
        float margin = RoadConstants.RoadWidth * 0.5f;
        float marginSq = margin * margin;
        for (int i = 0; i < spans.Count; i++)
        {
            Vector2 a = spans[i].a, b = spans[i].b;
            Vector2 ab = b - a;
            float t = ab.sqrMagnitude < 1e-6f ? 0f : Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
            if ((p - (a + ab * t)).sqrMagnitude <= marginSq) return true;
        }
        return false;
    }

    /// <summary>
    /// Component-stitching post-pass (<see cref="RouteIsland"/>): detects genuine disconnected same-island road components
    /// via <see cref="RoadTopology.BuildComponents"/> (sharing the exact point-proximity, structure-link and location-yard
    /// <see cref="ArrivalReach"/> Union-Find with <see cref="RoadTopology.Build"/>), orders candidate pairs within
    /// <see cref="StitchMaxGap"/> in deterministic Kruskal MST order, and runs budgeted multi-source multi-target A*
    /// (<see cref="RoadPathfinder.FindPathToNetwork(IReadOnlyList{ValueTuple{Vector2, float}}, float, Func{bool}, IReadOnlyList{Vector2}?, Func{Vector2, bool}?, Vector2?, int?)"/>)
    /// from well-spaced level frontier junctions on the smaller component toward the larger component, committing winners
    /// through <see cref="GenerateRoad"/> (<c>fromNetwork: true</c>). From where <paramref name="state"/> stands, where given (an
    /// island's routing, <see cref="IslandRoute"/>): the network as the stitch first read it, its next pair and its unions;
    /// <paramref name="stepped"/> after each pair.
    /// </summary>
    internal static int StitchComponents(RoadPathfinder finder, WorldGenerator? world, Vector3? start, float radius,
        IReadOnlyList<(string name, Vector3 position, float radius)> locations, List<Vector2> hints, int islandId, RoadRules rules,
        Stitching? state = null, Action? stepped = null)
    {
        if (world == null || !RoadSpatialGrid.IsInitialized) return 0;
        var st = state ?? new Stitching();
        if (st.Points == null)
        {
            st.Points = RoadSpatialGrid.SnapshotVisibleRoadPoints();
            if (st.Points.Count < 2) return 0;
            List<RoadCrossing> crossings = CrossingsSnapshot();
            IReadOnlyList<StairRun> runs = StairStructures.Runs;
            foreach (RoadCrossing c in crossings)
            {
                if (c.Invalid) continue;
                st.Links.Add((c.FromBank, c.ToBank));
                st.Spans.Add((c.FromBank, c.ToBank));
            }
            foreach (StairRun run in runs)
            {
                st.Links.Add(TopologyLink(run));
                st.Spans.Add((run.From, run.To));
            }
            if (start is Vector3 s && radius > 0f)
                st.Yards.Add((new Vector2(s.x, s.z), radius));
            for (int i = 0; i < locations.Count; i++)
            {
                if (locations[i].radius <= 0f) continue;
                st.Yards.Add((new Vector2(locations[i].position.x, locations[i].position.z), locations[i].radius));
            }
        }
        else if (st.Points.Count < 2) return 0;
        List<RoadTopology.SourcePoint> points = st.Points;
        var links = st.Links;
        var structureSpans = st.Spans;
        var sourceLocations = new List<RoadTopology.SourceLocation>(st.Yards.Count);
        foreach (var (centre, yardRadius) in st.Yards) sourceLocations.Add(Yard(centre, yardRadius));

        RoadTopology.ComponentMap map = RoadTopology.BuildComponents(RoadRide.Reach, points, links, sourceLocations);
        if (map.Components <= 1) return 0;

        // Collect canonically ordered thinned walked samples and total walked point counts per component.
        int compTotal = map.Components;
        var samples = new List<(Vector2 p, float h)>[compTotal];
        var compSize = new int[compTotal];
        var minBox = new Vector2[compTotal];
        var maxBox = new Vector2[compTotal];
        for (int c = 0; c < compTotal; c++) samples[c] = new List<(Vector2, float)>();
        var seenCells = new HashSet<(int c, int gx, int gz)>();
        for (int i = 0; i < map.PointCount; i++)
        {
            if (!map.Walked(i)) continue;
            int c = map.ComponentAt(i);
            Vector2 p = map.Position(i);
            if (compSize[c]++ == 0) { minBox[c] = p; maxBox[c] = p; }
            else
            {
                minBox[c] = new Vector2(Mathf.Min(minBox[c].x, p.x), Mathf.Min(minBox[c].y, p.y));
                maxBox[c] = new Vector2(Mathf.Max(maxBox[c].x, p.x), Mathf.Max(maxBox[c].y, p.y));
            }
            int gx = Mathf.FloorToInt(p.x / StitchSampleCell), gz = Mathf.FloorToInt(p.y / StitchSampleCell);
            if (seenCells.Add((c, gx, gz))) samples[c].Add((p, map.Height(i)));
        }

        // Compute pairwise component road-to-road gaps within StitchMaxGap and sort in deterministic Kruskal order.
        float maxGapSq = StitchMaxGap * StitchMaxGap;
        var pairs = new List<(int a, int b, float gapSq)>();
        for (int a = 0; a < compTotal; a++)
        {
            if (samples[a].Count == 0) continue;
            for (int b = a + 1; b < compTotal; b++)
            {
                if (samples[b].Count == 0) continue;
                float dxBox = Mathf.Max(0f, Mathf.Max(minBox[a].x - maxBox[b].x, minBox[b].x - maxBox[a].x));
                float dzBox = Mathf.Max(0f, Mathf.Max(minBox[a].y - maxBox[b].y, minBox[b].y - maxBox[a].y));
                if (dxBox * dxBox + dzBox * dzBox > maxGapSq) continue;
                float bestSq = float.PositiveInfinity;
                var sa = samples[a];
                var sb = samples[b];
                for (int i = 0; i < sa.Count; i++)
                {
                    Vector2 pa = sa[i].p;
                    for (int j = 0; j < sb.Count; j++)
                    {
                        float dSq = (pa - sb[j].p).sqrMagnitude;
                        if (dSq < bestSq) bestSq = dSq;
                    }
                }
                if (bestSq <= maxGapSq) pairs.Add((a, b, bestSq));
            }
        }
        if (pairs.Count == 0) return 0;

        pairs.Sort((x, y) =>
        {
            int c = x.gapSq.CompareTo(y.gapSq); if (c != 0) return c;
            c = x.a.CompareTo(y.a); if (c != 0) return c;
            return x.b.CompareTo(y.b);
        });

        // The unions so far (a resumed stitch's), else each component its own.
        if (st.Parent != null && st.Parent.Length != compTotal)
            throw new System.IO.InvalidDataException($"stitch unions over {st.Parent.Length} components, the network it read has {compTotal}");
        if (st.Parent == null)
        {
            st.Parent = new int[compTotal];
            for (int c = 0; c < compTotal; c++) st.Parent[c] = c;
            st.Size = compSize;
        }
        int[] compParent = st.Parent;
        compSize = st.Size!;
        int FindRoot(int c)
        {
            while (compParent[c] != c) { compParent[c] = compParent[compParent[c]]; c = compParent[c]; }
            return c;
        }
        void UnionRoot(int ra, int rb)
        {
            ra = FindRoot(ra); rb = FindRoot(rb);
            if (ra == rb) return;
            if (ra < rb) { compParent[rb] = ra; compSize[ra] += compSize[rb]; }
            else { compParent[ra] = rb; compSize[rb] += compSize[ra]; }
        }

        bool IsEligibleDeparture(Vector2 p, float h)
        {
            if (OnStructureSpan(p, structureSpans)) return false;
            if (RoadLocationProtection.Contains(p)) return false;
            if (!RoadWater.OnLand(world, p)) return false;
            if (RoadWater.IsRiver(world, p)) return false;
            if (finder.JunctionStep > 0f && FloatBits.Abs(h - RoadSpatialGrid.JunctionGround(p, world)) > finder.JunctionStep) return false;
            return RoadPathfinder.MeetsWithinCap(p, rules);
        }

        List<(Vector2 at, float cost)> SelectFrontier(int srcRoot, int dstRoot)
        {
            var dstPts = new List<Vector2>();
            for (int c = 0; c < compTotal; c++)
                if (FindRoot(c) == dstRoot)
                    for (int i = 0; i < samples[c].Count; i++) dstPts.Add(samples[c][i].p);
            var ranked = new List<(Vector2 p, float h, float distSq)>();
            for (int c = 0; c < compTotal; c++)
            {
                if (FindRoot(c) != srcRoot) continue;
                var sc = samples[c];
                for (int i = 0; i < sc.Count; i++)
                {
                    Vector2 p = sc[i].p;
                    float bestSq = float.PositiveInfinity;
                    for (int j = 0; j < dstPts.Count; j++)
                    {
                        float dSq = (p - dstPts[j]).sqrMagnitude;
                        if (dSq < bestSq) bestSq = dSq;
                    }
                    ranked.Add((p, sc[i].h, bestSq));
                }
            }
            ranked.Sort((x, y) =>
            {
                int c = x.distSq.CompareTo(y.distSq); if (c != 0) return c;
                c = x.p.x.CompareTo(y.p.x); if (c != 0) return c;
                return x.p.y.CompareTo(y.p.y);
            });
            var selected = new List<(Vector2 at, float cost)>(StitchFrontierCount);
            if (ranked.Count == 0) return selected;

            // Collect eligible candidates within the facing band (minDist + StitchFacingBand), then pick the closest
            // eligible point first followed by farthest-point sampling so seeds spread evenly across the entire facing flank.
            float bandDist = Mathf.Sqrt(ranked[0].distSq) + StitchFacingBand;
            float bandSq = bandDist * bandDist;
            var eligible = new List<(Vector2 p, float distSq)>();
            for (int i = 0; i < ranked.Count; i++)
            {
                if (eligible.Count > 0 && ranked[i].distSq > bandSq) break;
                if (!IsEligibleDeparture(ranked[i].p, ranked[i].h)) continue;
                eligible.Add((ranked[i].p, ranked[i].distSq));
                if (eligible.Count == 1 && ranked[i].distSq > bandSq)
                {
                    bandDist = Mathf.Sqrt(ranked[i].distSq) + StitchFacingBand;
                    bandSq = bandDist * bandDist;
                }
            }
            if (eligible.Count == 0) return selected;

            selected.Add((eligible[0].p, 0f));
            var minSeedSq = new float[eligible.Count];
            for (int i = 0; i < eligible.Count; i++) minSeedSq[i] = (eligible[i].p - eligible[0].p).sqrMagnitude;

            float spacingSq = StitchFrontierSpacing * StitchFrontierSpacing;
            while (selected.Count < StitchFrontierCount)
            {
                int bestIdx = -1;
                float bestMinSq = spacingSq;
                for (int i = 1; i < eligible.Count; i++)
                {
                    float dSq = minSeedSq[i];
                    if (dSq < spacingSq) continue;
                    if (bestIdx < 0 || dSq > bestMinSq
                        || (dSq == bestMinSq && (eligible[i].distSq < eligible[bestIdx].distSq
                            || (eligible[i].distSq == eligible[bestIdx].distSq && (eligible[i].p.x < eligible[bestIdx].p.x
                                || (eligible[i].p.x == eligible[bestIdx].p.x && eligible[i].p.y < eligible[bestIdx].p.y))))))
                    {
                        bestIdx = i;
                        bestMinSq = dSq;
                    }
                }
                if (bestIdx < 0) break;
                Vector2 chosen = eligible[bestIdx].p;
                selected.Add((chosen, 0f));
                for (int i = 0; i < eligible.Count; i++)
                {
                    float dSq = (eligible[i].p - chosen).sqrMagnitude;
                    if (dSq < minSeedSq[i]) minSeedSq[i] = dSq;
                }
            }
            return selected;
        }

        List<Vector2> SelectHints(int dstRoot)
        {
            var result = new List<Vector2>();
            var hintCells = new HashSet<(int gx, int gz)>();
            for (int c = 0; c < compTotal; c++)
            {
                if (FindRoot(c) != dstRoot) continue;
                var sc = samples[c];
                for (int i = 0; i < sc.Count; i++)
                {
                    Vector2 p = sc[i].p;
                    if (OnStructureSpan(p, structureSpans)) continue;
                    int gx = Mathf.FloorToInt(p.x / StitchHintSpacing), gz = Mathf.FloorToInt(p.y / StitchHintSpacing);
                    if (hintCells.Add((gx, gz))) result.Add(p);
                }
            }
            if (result.Count == 0)
            {
                for (int c = 0; c < compTotal; c++)
                    if (FindRoot(c) == dstRoot)
                        for (int i = 0; i < samples[c].Count; i++) result.Add(samples[c][i].p);
            }
            return result;
        }

        // Ring ends already trimmed back to a junction this stitch (TrimSecondWaysIn).
        var trimmedEnds = new HashSet<(int road, bool atStart)>();
        int iterBudget = Math.Min(StitchIterations, finder.MaxIterations);
        while (st.Pair < pairs.Count && st.PairsTried < StitchMaxPairsPerIsland)
        {
            TryPair(st.Pair++);
            stepped?.Invoke();
        }
        return st.Stitched;

        void TryPair(int pIdx)
        {
            RoadLifecycleManager.ThrowIfCancellationRequested();
            var (a, b, gapSq) = pairs[pIdx];
            int ra = FindRoot(a), rb = FindRoot(b);
            if (ra == rb) return;

            // Search from smaller component toward larger component (tie-break: lower root ID).
            int srcRoot = compSize[ra] < compSize[rb] || (compSize[ra] == compSize[rb] && ra < rb) ? ra : rb;
            int dstRoot = srcRoot == ra ? rb : ra;
            List<(Vector2 at, float cost)> starts = SelectFrontier(srcRoot, dstRoot);
            if (starts.Count == 0)
            {
                (srcRoot, dstRoot) = (dstRoot, srcRoot);
                starts = SelectFrontier(srcRoot, dstRoot);
                if (starts.Count == 0) return;
            }
            List<Vector2> hintsDst = SelectHints(dstRoot);
            if (hintsDst.Count == 0) return;

            st.PairsTried++;
            System.Threading.Interlocked.Increment(ref m_componentStitchAttempts);
            var triedEnds = new List<Vector2>();
            bool OnSrc(Vector2 q) => map.ComponentOf(q, RoadRide.Reach) is int c && c >= 0 && FindRoot(c) == srcRoot;
            bool TargetAllowed(Vector2 q)
            {
                int c = map.ComponentOf(q, RoadRide.Reach);
                if (c < 0 || FindRoot(c) != dstRoot) return false;
                for (int t = 0; t < triedEnds.Count; t++)
                    if ((q - triedEnds[t]).sqrMagnitude < JoinRetryApart * JoinRetryApart) return false;
                return true;
            }

            for (int attempt = 0; attempt < StitchMaxAttemptsPerPair && starts.Count > 0; attempt++)
            {
                List<Vector2>? path = finder.FindPathToNetwork(starts, RoadPathfinder.CellSize, () => false,
                    hintsDst, TargetAllowed, location: null, iterationLimit: iterBudget);
                if (path == null || path.Count < 2)
                {
                    Log.LogDebug(FormattableString.Invariant(
                        $"[STITCH] island {islandId}: C{srcRoot} -> C{dstRoot} try {attempt + 1} no route (gap {Mathf.Sqrt(gapSq):F0} m, {starts.Count} seed(s))"));
                    break;
                }

                Vector2 end = path[path.Count - 1];
                Vector2 through = path[path.Count - 2];
                // Advance departure to the last eligible road point on srcRoot before leaving it, avoiding redundant riding along srcRoot.
                Vector2 depart = path[0];
                for (int i = 1; i < path.Count - 2; i++)
                {
                    if (RoadSpatialGrid.TryGetRoadWithin(path[i], RoadRide.Reach, out Vector2 onSrc, OnSrc))
                    {
                        if (RoadSpatialGrid.TryGetRoadHeightWithin(onSrc, RoadBeside.OnRoad, out float hSrc)
                            && IsEligibleDeparture(onSrc, hSrc)
                            && Vector2.Distance(onSrc, end) >= RoadPathfinder.CellSize)
                            depart = onSrc;
                    }
                    else if (!RoadSpatialGrid.TryGetRoadWithin(path[i], RoadRide.Reach * 2f, out _, OnSrc))
                        break;
                }

                Vector2? prevJoiningAt = t_joiningAt;
                t_joiningAt = end;
                bool built;
                try
                {
                    // Once MSMT-A* proves a feasible corridor, let GenerateRoad use the normal build search budget
                    // so multi-hundred-metre Mistlands/Mountain stitches can plan viaducts, stairs, and re-routes cleanly.
                    built = GenerateRoad(depart, 0f, end, 0f, RoadConstants.RoadWidth,
                        $"stitch C{srcRoot} -> C{dstRoot}", hints, rules,
                        joinedThrough: through, fromNetwork: true, iterationLimit: null);
                }
                finally { t_joiningAt = prevJoiningAt; }

                if (built)
                {
                    UnionRoot(srcRoot, dstRoot);
                    st.Stitched++;
                    System.Threading.Interlocked.Increment(ref m_componentsStitched);
                    Log.LogInfo(FormattableString.Invariant(
                        $"[STITCH] island {islandId}: connected C{srcRoot} -> C{dstRoot} from ({depart.x:F1}, {depart.y:F1}) to ({end.x:F1}, {end.y:F1}) (gap {Mathf.Sqrt(gapSq):F0} m, try {attempt + 1})"));
                    TrimSecondWaysIn(map, sourceLocations, FindRoot, trimmedEnds, islandId, rules, hints);
                    break;
                }

                Log.LogDebug(FormattableString.Invariant(
                    $"[STITCH] island {islandId}: C{srcRoot} -> C{dstRoot} try {attempt + 1} refused ({RoadSpatialGrid.LastRefusal ?? "no route"}) from ({depart.x:F1}, {depart.y:F1}) to ({end.x:F1}, {end.y:F1})"));
                triedEnds.Add(end);
                // Always prune the failed departure seed (and nearby seeds within JoinRetryApart) when other seeds remain,
                // so retries explore genuinely distinct frontier corridors instead of hammering the same broken departure.
                if (starts.Count > 1)
                {
                    int removed = 0;
                    for (int sIdx = starts.Count - 1; sIdx >= 0; sIdx--)
                    {
                        if ((starts[sIdx].at - depart).sqrMagnitude < JoinRetryApart * JoinRetryApart
                            || (starts[sIdx].at - path[0]).sqrMagnitude < JoinRetryApart * JoinRetryApart)
                        {
                            starts.RemoveAt(sIdx);
                            removed++;
                        }
                    }
                    if (removed == 0)
                    {
                        int nearest = 0;
                        float bestD2 = (starts[0].at - depart).sqrMagnitude;
                        for (int sIdx = 1; sIdx < starts.Count; sIdx++)
                        {
                            float d2 = (starts[sIdx].at - depart).sqrMagnitude;
                            if (d2 < bestD2) { bestD2 = d2; nearest = sIdx; }
                        }
                        starts.RemoveAt(nearest);
                    }
                }
            }
        }
    }
}
