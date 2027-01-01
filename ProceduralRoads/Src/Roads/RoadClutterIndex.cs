using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Server-only per-revision spatial road index for RoadClutter (docs/OWNERS.md).
/// Reads <see cref="RoadSpatialGrid.ReadLaidRoads"/> once per revision (never once per zone), normalizes sections into
/// a canonical direction, clusters verified road forks with outgoing branch directions, and extracts bridge, staircase,
/// and open bridge-job threshold anchors (omitting uncompleted bridge jobs via optional
/// <see cref="RoadClutterBridgeJobs.BlocksTopologyLink"/>).
/// </summary>
public sealed class RoadClutterIndex
{
    /// <summary>Canonicalized, gap-free road polyline section with finite heights.</summary>
    public sealed class RoadSection
    {
        public readonly int Id;
        public readonly Vector3[] Points;
        public readonly float[] CumulativeDistance;
        public readonly float TotalLength;
        public readonly float MinX, MaxX, MinZ, MaxZ;
        public readonly ulong CanonicalGeometryHash;
        /// <summary>Whether it is a manual road's: clutter stands only beside the generated network, and keeps out of a manual
        /// road's corridor as out of any road's.</summary>
        public readonly bool Manual;

        public RoadSection(int id, Vector3[] points, float[] cumulativeDistance, ulong canonicalHash, bool manual = false)
        {
            Id = id;
            Manual = manual;
            Points = points;
            CumulativeDistance = cumulativeDistance;
            TotalLength = cumulativeDistance.Length > 0 ? cumulativeDistance[cumulativeDistance.Length - 1] : 0f;
            CanonicalGeometryHash = canonicalHash;
            float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
            float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
            for (int i = 0; i < points.Length; i++)
            {
                Vector3 p = points[i];
                if (p.x < minX) minX = p.x;
                if (p.x > maxX) maxX = p.x;
                if (p.z < minZ) minZ = p.z;
                if (p.z > maxZ) maxZ = p.z;
            }
            MinX = minX; MaxX = maxX; MinZ = minZ; MaxZ = maxZ;
        }

        public Vector3 SampleAt(float distanceAlong, out Vector2 tangent, out float grade)
        {
            if (Points.Length == 1 || TotalLength <= 0.001f)
            {
                tangent = new Vector2(1f, 0f);
                grade = 0f;
                return Points[0];
            }
            float d = Mathf.Clamp(distanceAlong, 0f, TotalLength);
            int idx = Array.BinarySearch(CumulativeDistance, d);
            int hi;
            if (idx >= 0)
            {
                hi = idx == 0 ? 1 : idx;
            }
            else
            {
                hi = ~idx;
                if (hi <= 0) hi = 1;
                else if (hi >= CumulativeDistance.Length) hi = CumulativeDistance.Length - 1;
            }
            int lo = hi - 1;
            float segLen = Mathf.Max(0.0001f, CumulativeDistance[hi] - CumulativeDistance[lo]);
            float t = Mathf.Clamp01((d - CumulativeDistance[lo]) / segLen);
            Vector3 a = Points[lo];
            Vector3 b = Points[hi];
            Vector2 delta = new(b.x - a.x, b.z - a.z);
            float flatLen = delta.magnitude;
            tangent = flatLen > 0.0001f ? delta * (1f / flatLen) : new Vector2(1f, 0f);
            grade = flatLen > 0.0001f ? Mathf.Abs(b.y - a.y) / flatLen : 0f;
            return Vector3.Lerp(a, b, t);
        }
    }

    /// <summary>Clustered verified road fork with 3+ distinct outgoing branch directions.</summary>
    public sealed class ForkCluster
    {
        public readonly Vector3 Center;
        public readonly IReadOnlyList<Vector2> BranchDirections;

        public ForkCluster(Vector3 center, IReadOnlyList<Vector2> branchDirections)
        {
            Center = center;
            BranchDirections = branchDirections;
        }
    }

    /// <summary>Threshold anchor beside a bridge, viaduct, long staircase, or open bridge job.</summary>
    public sealed class ThresholdAnchor
    {
        public readonly ClutterSlotType SlotType;
        public readonly Vector3 Position;
        public readonly Vector2 Tangent;
        public readonly string BridgeJobId;

        public ThresholdAnchor(ClutterSlotType slotType, Vector3 position, Vector2 tangent, string bridgeJobId = "")
        {
            SlotType = slotType;
            Position = position;
            Tangent = tangent;
            BridgeJobId = bridgeJobId ?? "";
        }
    }

    private const float GraphSampleSpacing = 4f;
    private const float ForkHeadingSampleMeters = 10f;
    private const float ForkMinBranchAngleDegrees = 35f;
    private const float LongStairMinRiseMeters = 12f;
    private const float BridgeEntryOffsetMeters = 2.5f;
    private const float BridgeJobWarningOffsetMeters = 3.5f;

    public int NetworkVersion { get; }
    public int BridgeJobsLinkRevision { get; }
    public IReadOnlyList<RoadSection> Sections { get; }
    public IReadOnlyList<ForkCluster> Forks { get; }
    public IReadOnlyList<ThresholdAnchor> Thresholds { get; }

    private readonly Dictionary<Vector2s, List<RoadSection>> _sectionsByZone;
    private readonly Dictionary<Vector2s, List<ForkCluster>> _forksByZone;
    private readonly Dictionary<Vector2s, List<ThresholdAnchor>> _thresholdsByZone;

    private RoadClutterIndex(
        int networkVersion,
        int bridgeJobsLinkRevision,
        List<RoadSection> sections,
        List<ForkCluster> forks,
        List<ThresholdAnchor> thresholds)
    {
        NetworkVersion = networkVersion;
        BridgeJobsLinkRevision = bridgeJobsLinkRevision;
        Sections = sections;
        Forks = forks;
        Thresholds = thresholds;

        _sectionsByZone = new Dictionary<Vector2s, List<RoadSection>>();
        var sectionZones = new HashSet<Vector2s>();
        foreach (RoadSection sec in sections)
        {
            sectionZones.Clear();
            Vector3[] pts = sec.Points;
            for (int i = 0; i < pts.Length; i++)
            {
                sectionZones.Add(ZoneSystem.GetZone(pts[i]));
                if (i + 1 < pts.Length)
                {
                    Vector3 a = pts[i], b = pts[i + 1];
                    float dx = b.x - a.x, dz = b.z - a.z;
                    float segLen = Mathf.Sqrt(dx * dx + dz * dz);
                    if (segLen > 32f)
                    {
                        int steps = Mathf.CeilToInt(segLen / 32f);
                        for (int s = 1; s < steps; s++)
                        {
                            float t = s / (float)steps;
                            sectionZones.Add(ZoneSystem.GetZone(new Vector3(a.x + dx * t, 0f, a.z + dz * t)));
                        }
                    }
                }
            }
            foreach (Vector2s key in sectionZones)
            {
                if (!_sectionsByZone.TryGetValue(key, out var list)) _sectionsByZone[key] = list = new List<RoadSection>();
                list.Add(sec);
            }
        }

        _forksByZone = new Dictionary<Vector2s, List<ForkCluster>>();
        foreach (ForkCluster fork in forks)
        {
            Vector2s key = ZoneSystem.GetZone(fork.Center);
            if (!_forksByZone.TryGetValue(key, out var list)) _forksByZone[key] = list = new List<ForkCluster>();
            list.Add(fork);
        }

        _thresholdsByZone = new Dictionary<Vector2s, List<ThresholdAnchor>>();
        foreach (ThresholdAnchor anchor in thresholds)
        {
            Vector2s key = ZoneSystem.GetZone(anchor.Position);
            if (!_thresholdsByZone.TryGetValue(key, out var list)) _thresholdsByZone[key] = list = new List<ThresholdAnchor>();
            list.Add(anchor);
        }
    }

    /// <summary>
    /// Builds the server-only road clutter index once per network revision (docs/OWNERS.md).
    /// Reads <see cref="RoadSpatialGrid.ReadLaidRoads"/>, crossings, staircases, and open bridge jobs.
    /// </summary>
    public static RoadClutterIndex Build(
        int networkVersion,
        int bridgeJobsLinkRevision,
        IReadOnlyList<RoadSpatialGrid.LaidRoadRead> laidRoads,
        IReadOnlyList<RoadCrossing>? crossings,
        IReadOnlyList<StairRun>? staircases,
        IReadOnlyList<ClutterBridgeJobInfo>? bridgeJobs,
        bool buildForks = true)
    {
        // 1. Extract canonical, gap-free finite-height road sections (never bridge non-finite gaps).
        var sections = new List<RoadSection>();
        foreach (RoadSpatialGrid.LaidRoadRead road in laidRoads)
        {
            foreach (Vector3[] piece in road.Pieces)
            {
                if (piece == null || piece.Length < 2) continue;
                int runStart = -1;
                for (int i = 0; i <= piece.Length; i++)
                {
                    bool finite = i < piece.Length && IsFinite(piece[i]);
                    if (finite && runStart < 0)
                    {
                        runStart = i;
                    }
                    else if (!finite && runStart >= 0)
                    {
                        if (i - runStart >= 2)
                            AddCanonicalSection(sections, piece, runStart, i - runStart, road.Manual);
                        runStart = -1;
                    }
                }
            }
        }

        // Canonical sort so section IDs and iteration order never depend on island completion order.
        sections.Sort((a, b) =>
        {
            int c = a.CanonicalGeometryHash.CompareTo(b.CanonicalGeometryHash);
            if (c != 0) return c;
            c = a.Points[0].x.CompareTo(b.Points[0].x); if (c != 0) return c;
            return a.Points[0].z.CompareTo(b.Points[0].z);
        });
        for (int i = 0; i < sections.Count; i++)
        {
            RoadSection s = sections[i];
            sections[i] = new RoadSection(i, s.Points, s.CumulativeDistance, s.CanonicalGeometryHash, s.Manual);
        }

        // 2. Extract bridge/viaduct/staircase threshold anchors and open BridgeJob warning anchors.
        List<RoadSection> generated = sections.FindAll(s => !s.Manual);
        var thresholds = ExtractThresholds(crossings, staircases, bridgeJobs, generated);

        // 3. Extract verified 3+ branch fork clusters when active rules include intersection signposts.
        var forks = new List<ForkCluster>();
        if (buildForks && generated.Count > 0)
        {
            var graphNodes = new List<Vector3>();
            var graphEdges = new Dictionary<int, List<int>>();
            var graphCells = new Dictionary<long, List<int>>();
            BuildForkAdjacency(generated, crossings, staircases, bridgeJobs, graphNodes, graphEdges, graphCells);
            forks = ExtractForks(graphNodes, graphEdges);
        }

        return new RoadClutterIndex(
            networkVersion,
            bridgeJobsLinkRevision,
            sections,
            forks,
            thresholds);
    }

    /// <summary>Returns all road sections intersecting <paramref name="centerZone"/> and its <paramref name="zoneRadius"/> halo.</summary>
    public List<RoadSection> GetSectionsNearZone(Vector2s centerZone, int zoneRadius)
    {
        var seen = new HashSet<int>();
        var result = new List<RoadSection>();
        for (int dz = -zoneRadius; dz <= zoneRadius; dz++)
            for (int dx = -zoneRadius; dx <= zoneRadius; dx++)
            {
                var z = new Vector2s(centerZone.x + dx, centerZone.y + dz);
                if (!_sectionsByZone.TryGetValue(z, out var list)) continue;
                for (int i = 0; i < list.Count; i++)
                    if (seen.Add(list[i].Id)) result.Add(list[i]);
            }
        result.Sort((a, b) => a.Id.CompareTo(b.Id));
        return result;
    }

    /// <summary>The road sections that cross <paramref name="zone"/>, in the index's order; empty where none does.</summary>
    public IReadOnlyList<RoadSection> SectionsInZone(Vector2s zone) =>
        _sectionsByZone.TryGetValue(zone, out List<RoadSection>? list) ? list : Array.Empty<RoadSection>();

    /// <summary>Returns all fork clusters inside <paramref name="centerZone"/> and its <paramref name="zoneRadius"/> halo.</summary>
    public List<ForkCluster> GetForksNearZone(Vector2s centerZone, int zoneRadius)
    {
        var result = new List<ForkCluster>();
        for (int dz = -zoneRadius; dz <= zoneRadius; dz++)
            for (int dx = -zoneRadius; dx <= zoneRadius; dx++)
                if (_forksByZone.TryGetValue(new Vector2s(centerZone.x + dx, centerZone.y + dz), out var list))
                    result.AddRange(list);
        return result;
    }

    /// <summary>Returns all threshold anchors inside <paramref name="centerZone"/> and its <paramref name="zoneRadius"/> halo.</summary>
    public List<ThresholdAnchor> GetThresholdsNearZone(Vector2s centerZone, int zoneRadius)
    {
        var result = new List<ThresholdAnchor>();
        for (int dz = -zoneRadius; dz <= zoneRadius; dz++)
            for (int dx = -zoneRadius; dx <= zoneRadius; dx++)
                if (_thresholdsByZone.TryGetValue(new Vector2s(centerZone.x + dx, centerZone.y + dz), out var list))
                    result.AddRange(list);
        return result;
    }

    private static void AddCanonicalSection(List<RoadSection> sections, Vector3[] src, int start, int count, bool manual)
    {
        var pts = new Vector3[count];
        for (int i = 0; i < count; i++) pts[i] = src[start + i];

        // Canonical orientation: lexicographically smaller quantized endpoint comes first.
        Vector3 first = pts[0];
        Vector3 last = pts[count - 1];
        bool reverse = ComparePointCanonical(last, first) < 0;
        if (reverse) Array.Reverse(pts);

        var cum = new float[count];
        cum[0] = 0f;
        for (int i = 1; i < count; i++)
        {
            float seg = Vector2.Distance(new Vector2(pts[i - 1].x, pts[i - 1].z), new Vector2(pts[i].x, pts[i].z));
            cum[i] = cum[i - 1] + seg;
        }
        if (cum[count - 1] < 2f) return;

        ulong hash = FnvOffsetBasis;
        hash = FnvMixInt(hash, QuantizeDm(pts[0].x));
        hash = FnvMixInt(hash, QuantizeDm(pts[0].z));
        hash = FnvMixInt(hash, QuantizeDm(pts[count - 1].x));
        hash = FnvMixInt(hash, QuantizeDm(pts[count - 1].z));
        hash = FnvMixInt(hash, QuantizeDm(cum[count - 1]));
        sections.Add(new RoadSection(sections.Count, pts, cum, hash, manual));
    }

    private static bool IsCrossingBlocked(RoadCrossing crossing, IReadOnlyList<ClutterBridgeJobInfo>? bridgeJobs) =>
        RoadClutterBridgeJobs.BlocksTopologyLink(crossing, bridgeJobs);

    /// <summary>The farthest a bridge's or staircase's threshold stands from the generated road it ends, for clutter to mark it:
    /// a manual road's bridges and staircases get none.</summary>
    private const float ThresholdRoadReachMeters = 2f * BridgeEntryOffsetMeters;

    private static void AddOnGeneratedRoad(List<ThresholdAnchor> anchors, List<RoadSection> generated, ThresholdAnchor anchor)
    {
        Vector2 p = new(anchor.Position.x, anchor.Position.z);
        foreach (RoadSection s in generated)
        {
            if (p.x < s.MinX - ThresholdRoadReachMeters || p.x > s.MaxX + ThresholdRoadReachMeters
                || p.y < s.MinZ - ThresholdRoadReachMeters || p.y > s.MaxZ + ThresholdRoadReachMeters)
                continue;
            for (int i = 0; i + 1 < s.Points.Length; i++)
            {
                Vector2 a = new(s.Points[i].x, s.Points[i].z), b = new(s.Points[i + 1].x, s.Points[i + 1].z);
                if (Geometry2D.DistanceToSegment(p, a, b) <= ThresholdRoadReachMeters)
                {
                    anchors.Add(anchor);
                    return;
                }
            }
        }
    }

    private static List<ThresholdAnchor> ExtractThresholds(
        IReadOnlyList<RoadCrossing>? crossings,
        IReadOnlyList<StairRun>? staircases,
        IReadOnlyList<ClutterBridgeJobInfo>? bridgeJobs,
        List<RoadSection> generated)
    {
        var anchors = new List<ThresholdAnchor>();

        if (crossings != null)
        {
            foreach (RoadCrossing c in crossings)
            {
                if (c.Kind == CrossingKind.Ford && c.Style != FordStyle.Span) continue;
                if (IsCrossingBlocked(c, bridgeJobs)) continue; // Open bridge jobs are omitted.
                Vector2 dir = c.ToBank - c.FromBank;
                float len = dir.magnitude;
                if (len < 4f) continue;
                dir = dir * (1f / len);

                float fromH = c.FromEnd is StructureEnds.End fe ? fe.Height : c.WaterLevel + 2f;
                float toH = c.ToEnd is StructureEnds.End te ? te.Height : c.WaterLevel + 2f;
                Vector2 fromOut = c.FromBank - dir * BridgeEntryOffsetMeters;
                Vector2 toOut = c.ToBank + dir * BridgeEntryOffsetMeters;
                AddOnGeneratedRoad(anchors, generated, new ThresholdAnchor(ClutterSlotType.BridgeEntry, new Vector3(fromOut.x, fromH, fromOut.y), dir));
                AddOnGeneratedRoad(anchors, generated, new ThresholdAnchor(ClutterSlotType.BridgeEntry, new Vector3(toOut.x, toH, toOut.y), -dir));
            }
        }

        if (staircases != null)
        {
            foreach (StairRun run in staircases)
            {
                if (run.Pieces == null || run.Pieces.Count < 4) continue;
                float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
                for (int i = 0; i < run.Pieces.Count; i++)
                {
                    float y = run.Pieces[i].Position.y;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
                if (maxY - minY < LongStairMinRiseMeters) continue;
                Vector3 a = run.Pieces[0].Position;
                Vector3 b = run.Pieces[run.Pieces.Count - 1].Position;
                Vector2 dir = new Vector2(b.x - a.x, b.z - a.z);
                if (dir.sqrMagnitude < 1f) continue;
                dir.Normalize();
                Vector2 aOut = new Vector2(a.x, a.z) - dir * BridgeEntryOffsetMeters;
                Vector2 bOut = new Vector2(b.x, b.z) + dir * BridgeEntryOffsetMeters;
                AddOnGeneratedRoad(anchors, generated, new ThresholdAnchor(ClutterSlotType.BridgeEntry, new Vector3(aOut.x, a.y, aOut.y), dir));
                AddOnGeneratedRoad(anchors, generated, new ThresholdAnchor(ClutterSlotType.BridgeEntry, new Vector3(bOut.x, b.y, bOut.y), -dir));
            }
        }

        if (bridgeJobs != null)
        {
            foreach (ClutterBridgeJobInfo job in bridgeJobs)
            {
                if (!job.IsUncompleted) continue;
                Vector2 dir = job.ToBank2D - job.FromBank2D;
                float len = dir.magnitude;
                if (len < 1f) continue;
                dir = dir * (1f / len);
                // Place outside the open bridge job's evaluation corridor (+/- 2m past banks).
                Vector2 fromWarn = job.FromBank2D - dir * BridgeJobWarningOffsetMeters;
                Vector2 toWarn = job.ToBank2D + dir * BridgeJobWarningOffsetMeters;
                anchors.Add(new ThresholdAnchor(ClutterSlotType.BridgeJob, new Vector3(fromWarn.x, job.FromBank.y, fromWarn.y), dir, job.JobId));
                anchors.Add(new ThresholdAnchor(ClutterSlotType.BridgeJob, new Vector3(toWarn.x, job.ToBank.y, toWarn.y), -dir, job.JobId));
            }
        }

        anchors.Sort((a, b) =>
        {
            int c = a.SlotType.CompareTo(b.SlotType); if (c != 0) return c;
            c = a.Position.x.CompareTo(b.Position.x); if (c != 0) return c;
            return a.Position.z.CompareTo(b.Position.z);
        });
        return anchors;
    }

    private static void BuildForkAdjacency(
        List<RoadSection> sections,
        IReadOnlyList<RoadCrossing>? crossings,
        IReadOnlyList<StairRun>? staircases,
        IReadOnlyList<ClutterBridgeJobInfo>? bridgeJobs,
        List<Vector3> nodes,
        Dictionary<int, List<int>> edges,
        Dictionary<long, List<int>> cells)
    {
        float mergeReach = RoadRide.Reach;
        float mergeSq = mergeReach * mergeReach;

        int GetOrAddNode(Vector3 p)
        {
            (int cx, int cz) = CellOf(p.x, p.z, mergeReach);
            int best = -1;
            float bestSq = mergeSq;
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (!cells.TryGetValue(Geometry2D.CellKey(cx + dx, cz + dz), out var bucket)) continue;
                    for (int i = 0; i < bucket.Count; i++)
                    {
                        int idx = bucket[i];
                        Vector3 q = nodes[idx];
                        float dx2 = q.x - p.x, dz2 = q.z - p.z;
                        float dSq = dx2 * dx2 + dz2 * dz2;
                        if (dSq <= bestSq && RoadBeside.AtItsHeight(q.y, p.y))
                        {
                            bestSq = dSq;
                            best = idx;
                        }
                    }
                }
            if (best >= 0) return best;

            int id = nodes.Count;
            nodes.Add(p);
            edges[id] = new List<int>();
            long key = Geometry2D.CellKey(cx, cz);
            if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<int>();
            list.Add(id);
            return id;
        }

        void AddUndirectedEdge(int a, int b)
        {
            if (a == b) return;
            AddOneWay(edges, a, b);
            AddOneWay(edges, b, a);
        }

        foreach (RoadSection sec in sections)
        {
            int steps = Mathf.Max(1, Mathf.CeilToInt(sec.TotalLength / GraphSampleSpacing));
            int prev = -1;
            for (int i = 0; i <= steps; i++)
            {
                float d = (i == steps) ? sec.TotalLength : sec.TotalLength * (i / (float)steps);
                Vector3 pt = sec.SampleAt(d, out _, out _);
                int cur = GetOrAddNode(pt);
                if (prev >= 0 && cur != prev)
                    AddUndirectedEdge(prev, cur);
                prev = cur;
            }
        }

        if (crossings != null)
        {
            foreach (RoadCrossing c in crossings)
            {
                if (IsCrossingBlocked(c, bridgeJobs)) continue;
                float fromH = c.FromEnd is StructureEnds.End fe ? fe.Height : c.WaterLevel + 1.5f;
                float toH = c.ToEnd is StructureEnds.End te ? te.Height : c.WaterLevel + 1.5f;
                int a = FindNearestNodeIn(nodes, cells, new Vector3(c.FromBank.x, fromH, c.FromBank.y), mergeReach * 2.5f);
                int b = FindNearestNodeIn(nodes, cells, new Vector3(c.ToBank.x, toH, c.ToBank.y), mergeReach * 2.5f);
                if (a >= 0 && b >= 0 && a != b)
                    AddUndirectedEdge(a, b);
            }
        }

        if (staircases != null)
        {
            foreach (StairRun run in staircases)
            {
                if (run.Pieces == null || run.Pieces.Count < 2) continue;
                Vector3 first = run.Pieces[0].Position;
                Vector3 last = run.Pieces[run.Pieces.Count - 1].Position;
                int a = FindNearestNodeIn(nodes, cells, first, mergeReach * 2.5f);
                int b = FindNearestNodeIn(nodes, cells, last, mergeReach * 2.5f);
                if (a >= 0 && b >= 0 && a != b)
                    AddUndirectedEdge(a, b);
            }
        }
    }

    private static List<ForkCluster> ExtractForks(List<Vector3> nodes, Dictionary<int, List<int>> edges)
    {
        var forks = new List<ForkCluster>();
        float minBranchCos = Mathf.Cos(ForkMinBranchAngleDegrees * Mathf.Deg2Rad);
        var usedCluster = new HashSet<int>();

        for (int u = 0; u < nodes.Count; u++)
        {
            if (usedCluster.Contains(u)) continue;
            if (!edges.TryGetValue(u, out var adj) || adj.Count < 3) continue;

            // Sample outgoing branch headings beyond the turn (~ForkHeadingSampleMeters) so a bend is never misclassified.
            var branchDirs = new List<Vector2>();
            for (int i = 0; i < adj.Count; i++)
            {
                Vector2 dir = SampleBranchHeading(u, adj[i], nodes, edges);
                if (dir.sqrMagnitude < 0.01f) continue;
                bool mergesExisting = false;
                for (int k = 0; k < branchDirs.Count; k++)
                {
                    if (Vector2.Dot(branchDirs[k], dir) > minBranchCos)
                    {
                        mergesExisting = true;
                        break;
                    }
                }
                if (!mergesExisting)
                    branchDirs.Add(dir);
            }

            if (branchDirs.Count < 3) continue;
            usedCluster.Add(u);

            branchDirs.Sort((a, b) => Mathf.Atan2(a.y, a.x).CompareTo(Mathf.Atan2(b.y, b.x)));
            forks.Add(new ForkCluster(nodes[u], branchDirs));
        }

        forks.Sort((a, b) =>
        {
            int c = a.Center.x.CompareTo(b.Center.x);
            return c != 0 ? c : a.Center.z.CompareTo(b.Center.z);
        });
        return forks;
    }

    private static Vector2 SampleBranchHeading(int origin, int first, List<Vector3> nodes, Dictionary<int, List<int>> edges)
    {
        int prev = origin;
        int cur = first;
        float walked = Vector2.Distance(new Vector2(nodes[origin].x, nodes[origin].z), new Vector2(nodes[first].x, nodes[first].z));
        for (int hops = 0; hops < 4 && walked < ForkHeadingSampleMeters; hops++)
        {
            if (!edges.TryGetValue(cur, out var adj) || adj.Count != 2) break;
            int next = adj[0] == prev ? adj[1] : adj[0];
            walked += Vector2.Distance(new Vector2(nodes[cur].x, nodes[cur].z), new Vector2(nodes[next].x, nodes[next].z));
            prev = cur;
            cur = next;
        }
        Vector2 delta = new(nodes[cur].x - nodes[origin].x, nodes[cur].z - nodes[origin].z);
        return delta.sqrMagnitude > 0.01f ? delta.normalized : new Vector2(0f, 0f);
    }

    private static int FindNearestNodeIn(List<Vector3> nodes, Dictionary<long, List<int>> cells, Vector3 p, float radius)
    {
        float cellSize = RoadRide.Reach;
        int span = Mathf.Max(1, Mathf.CeilToInt(radius / cellSize));
        (int cx, int cz) = CellOf(p.x, p.z, cellSize);
        float bestSq = radius * radius;
        int best = -1;
        for (int dz = -span; dz <= span; dz++)
            for (int dx = -span; dx <= span; dx++)
            {
                if (!cells.TryGetValue(Geometry2D.CellKey(cx + dx, cz + dz), out var bucket)) continue;
                for (int i = 0; i < bucket.Count; i++)
                {
                    int idx = bucket[i];
                    Vector3 q = nodes[idx];
                    float dx2 = q.x - p.x, dz2 = q.z - p.z;
                    float dSq = dx2 * dx2 + dz2 * dz2;
                    if (dSq <= bestSq)
                    {
                        bestSq = dSq;
                        best = idx;
                    }
                }
            }
        return best;
    }

    private static void AddOneWay(Dictionary<int, List<int>> edges, int from, int to)
    {
        List<int> list = edges[from];
        for (int i = 0; i < list.Count; i++)
            if (list[i] == to) return;
        list.Add(to);
    }

    private static (int cx, int cz) CellOf(float x, float z, float size) =>
        (Mathf.FloorToInt(x / size), Mathf.FloorToInt(z / size));

    private static bool IsFinite(Vector3 p) =>
        ManualRoadDraft.IsFinite(p.x) && ManualRoadDraft.IsFinite(p.y) && ManualRoadDraft.IsFinite(p.z);

    private static int ComparePointCanonical(Vector3 a, Vector3 b)
    {
        int ax = QuantizeDm(a.x), bx = QuantizeDm(b.x);
        if (ax != bx) return ax.CompareTo(bx);
        int az = QuantizeDm(a.z), bz = QuantizeDm(b.z);
        if (az != bz) return az.CompareTo(bz);
        return QuantizeDm(a.y).CompareTo(QuantizeDm(b.y));
    }

    internal static int QuantizeDm(float v) => (int)Math.Round(v * 10.0, MidpointRounding.AwayFromZero);

    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    internal static ulong FnvMixInt(ulong hash, int value)
    {
        unchecked
        {
            hash ^= (uint)value;
            hash *= FnvPrime;
            return hash;
        }
    }
}
