using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// Server-only per-revision spatial index &amp; along-road distance graph for RoadClutter (docs/OWNERS.md; plan §1, §3, §5).
/// Reads <see cref="RoadSpatialGrid.ReadLaidRoads"/> once per revision (never once per zone), normalizes sections into a
/// canonical direction, clusters verified forks, and computes shortest along-road distances to verified reached destinations
/// (omitting uncompleted bridge jobs via optional <see cref="RoadClutterBridgeJobs.BlocksTopologyLink"/>).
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

        public RoadSection(int id, Vector3[] points, float[] cumulativeDistance, ulong canonicalHash)
        {
            Id = id;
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
            int hi = 1;
            while (hi < CumulativeDistance.Length - 1 && CumulativeDistance[hi] < d) hi++;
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

    /// <summary>One reached, verified destination associated with the road network.</summary>
    public sealed class DestinationTarget
    {
        public readonly string Name;
        public readonly string Group;
        public readonly Vector3 Center;
        public readonly float Radius;
        public readonly bool Required;
        public readonly bool IsPort;
        public readonly bool PermittedForSigns;
        public readonly int GraphNodeId;

        public DestinationTarget(string name, string group, Vector3 center, float radius, bool required, bool isPort, bool permittedForSigns, int graphNodeId)
        {
            Name = name ?? "";
            Group = group ?? "";
            Center = center;
            Radius = radius;
            Required = required;
            IsPort = isPort;
            PermittedForSigns = permittedForSigns;
            GraphNodeId = graphNodeId;
        }
    }

    /// <summary>One outgoing branch at a verified road intersection.</summary>
    public sealed class ForkBranch
    {
        public readonly Vector2 Direction;
        public readonly DestinationTarget? NearestTarget;
        public readonly float DistanceMeters;

        public ForkBranch(Vector2 direction, DestinationTarget? nearestTarget, float distanceMeters)
        {
            Direction = direction;
            NearestTarget = nearestTarget;
            DistanceMeters = distanceMeters;
        }
    }

    /// <summary>Clustered verified road fork with 3+ distinct outgoing branches.</summary>
    public sealed class ForkCluster
    {
        public readonly Vector3 Center;
        public readonly IReadOnlyList<ForkBranch> Branches;
        public readonly bool HasRequiredBranch;

        public ForkCluster(Vector3 center, IReadOnlyList<ForkBranch> branches, bool hasRequiredBranch)
        {
            Center = center;
            Branches = branches;
            HasRequiredBranch = hasRequiredBranch;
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

    /// <summary>Input description of a world Location passed into <see cref="Build"/>.</summary>
    public readonly struct LocationInput
    {
        public readonly string Name;
        public readonly string Group;
        public readonly Vector3 Center;
        public readonly float ExteriorRadius;
        public readonly bool Required;
        public readonly bool Reached;
        public readonly bool IsPort;

        public LocationInput(string name, string group, Vector3 center, float exteriorRadius, bool required, bool reached, bool isPort = false)
        {
            Name = name ?? "";
            Group = group ?? "";
            Center = center;
            ExteriorRadius = exteriorRadius;
            Required = required;
            Reached = reached;
            IsPort = isPort;
        }
    }

    /// <summary>Built-in fallback port location names when MWL PortApi is absent (plan §2: group MWL_Ports + these 3 names).</summary>
    private static readonly string[] s_fallbackPortNames =
    {
        "MWL_Port1", "MWL_Port2", "MWL_Port3", "MWL_Port4", "MWL_Port5", "MWL_Port6",
        "MWL_PortLocation", "MWL_DragonPort1", "MWL_PortStone1",
    };

    /// <summary>Traders excluded from shared roadside signs by default (Hildir quest sites are excluded via LocationRules.NeverADestination; plan §3.1, §5).</summary>
    private static readonly string[] s_unmarkedLocationPrefixes =
    {
        "Vendor_",
        "BogWitch",
    };

    private const float GraphSampleSpacing = 4f;
    private const float ForkHeadingSampleMeters = 10f;
    private const float ForkMinBranchAngleDegrees = 35f;
    private const float LongStairMinRiseMeters = 12f;
    private const float BridgeEntryOffsetMeters = 2.5f;
    private const float BridgeJobWarningOffsetMeters = 3.5f;

    public int NetworkVersion { get; }
    public int BridgeJobsLinkRevision { get; }
    public int TopologyRevision { get; }
    public IReadOnlyList<RoadSection> Sections { get; }
    public IReadOnlyList<ForkCluster> Forks { get; }
    public IReadOnlyList<DestinationTarget> Destinations { get; }
    public IReadOnlyList<ThresholdAnchor> Thresholds { get; }

    private readonly Dictionary<Vector2s, List<RoadSection>> _sectionsByZone;
    private readonly Dictionary<Vector2s, List<ForkCluster>> _forksByZone;
    private readonly Dictionary<Vector2s, List<ThresholdAnchor>> _thresholdsByZone;
    private readonly List<Vector3> _graphNodes;
    private readonly Dictionary<int, List<(int next, float dist)>> _graphEdges;
    private readonly Dictionary<long, List<int>> _graphNodeCells;
    private readonly float[] _distToAnyDestination;
    private readonly int[] _nearestDestAtNode;

    private RoadClutterIndex(
        int networkVersion,
        int bridgeJobsLinkRevision,
        int topologyRevision,
        List<RoadSection> sections,
        List<ForkCluster> forks,
        List<DestinationTarget> destinations,
        List<ThresholdAnchor> thresholds,
        List<Vector3> graphNodes,
        Dictionary<int, List<(int next, float dist)>> graphEdges,
        Dictionary<long, List<int>> graphNodeCells,
        float[] distToAnyDestination,
        int[] nearestDestAtNode)
    {
        NetworkVersion = networkVersion;
        BridgeJobsLinkRevision = bridgeJobsLinkRevision;
        TopologyRevision = topologyRevision;
        Sections = sections;
        Forks = forks;
        Destinations = destinations;
        Thresholds = thresholds;
        _graphNodes = graphNodes;
        _graphEdges = graphEdges;
        _graphNodeCells = graphNodeCells;
        _distToAnyDestination = distToAnyDestination;
        _nearestDestAtNode = nearestDestAtNode;

        _sectionsByZone = new Dictionary<Vector2s, List<RoadSection>>();
        foreach (RoadSection sec in sections)
        {
            int x0 = ZoneSystem.GetZone(new Vector3(sec.MinX, 0f, sec.MinZ)).x;
            int x1 = ZoneSystem.GetZone(new Vector3(sec.MaxX, 0f, sec.MaxZ)).x;
            int z0 = ZoneSystem.GetZone(new Vector3(sec.MinX, 0f, sec.MinZ)).y;
            int z1 = ZoneSystem.GetZone(new Vector3(sec.MaxX, 0f, sec.MaxZ)).y;
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    var key = new Vector2s(x, z);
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

    /// <summary>Returns whether a location name is a port under the fallback rule (MWL_Ports group or 3 named ports; plan §2).</summary>
    public static bool IsFallbackPortLocation(string? name, string? group)
    {
        if (string.Equals(group, "MWL_Ports", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.IsNullOrWhiteSpace(name)) return false;
        string trimmed = name!.Trim();
        for (int i = 0; i < s_fallbackPortNames.Length; i++)
            if (string.Equals(trimmed, s_fallbackPortNames[i], StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>Returns whether a location may be revealed on a shared roadside signpost or unmarked-target filter (plan §3.1, §5).</summary>
    public static bool IsPermittedSignDestination(string? name, bool isPort)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (isPort) return false; // Plan §2: never reveal port names/distances/directions on shared signs.
        string n = name!.Trim();
        if (LocationRules.For(n).NeverADestination) return false;
        for (int i = 0; i < s_unmarkedLocationPrefixes.Length; i++)
            if (n.StartsWith(s_unmarkedLocationPrefixes[i], StringComparison.OrdinalIgnoreCase))
                return false;
        return true;
    }

    /// <summary>
    /// Builds the server-only road clutter index once per network revision (docs/OWNERS.md; plan §1).
    /// Reads <see cref="RoadSpatialGrid.ReadLaidRoads"/>, crossings, staircases, bridge jobs, and reached destinations.
    /// </summary>
    public static RoadClutterIndex Build(
        int networkVersion,
        int bridgeJobsLinkRevision,
        IReadOnlyList<RoadSpatialGrid.LaidRoadRead> laidRoads,
        IReadOnlyList<RoadCrossing>? crossings,
        IReadOnlyList<StairRun>? staircases,
        IReadOnlyList<ClutterBridgeJobInfo>? bridgeJobs,
        IReadOnlyList<LocationInput>? locations,
        bool buildDistanceGraph,
        IReadOnlyList<RoadTopology.ToggleableLink>? topologyLinks = null,
        int topologyRevision = 0)
    {
        // 1. Extract canonical, gap-free finite-height road sections (never bridge non-finite gaps; plan §1).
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
                            AddCanonicalSection(sections, piece, runStart, i - runStart);
                        runStart = -1;
                    }
                }
            }
        }

        // Canonical sort so section IDs and iteration order never depend on island completion order!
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
            sections[i] = new RoadSection(i, s.Points, s.CumulativeDistance, s.CanonicalGeometryHash);
        }

        // 2. Extract bridge/viaduct/staircase threshold anchors and open BridgeJob warning anchors.
        var thresholds = ExtractThresholds(crossings, staircases, bridgeJobs, topologyLinks);

        // 3. Build distance graph & fork clusters only when enabled rules require signs or approaches (plan §1).
        var graphNodes = new List<Vector3>();
        var graphEdges = new Dictionary<int, List<(int next, float dist)>>();
        var graphCells = new Dictionary<long, List<int>>();
        var destinations = new List<DestinationTarget>();
        var forks = new List<ForkCluster>();
        float[] distToDest = Array.Empty<float>();
        int[] nearestDest = Array.Empty<int>();

        if (buildDistanceGraph && sections.Count > 0)
        {
            BuildGraph(sections, crossings, staircases, topologyLinks, graphNodes, graphEdges, graphCells);
            destinations = AssociateDestinations(locations, graphNodes, graphCells);
            ComputeDestinationDistances(graphNodes.Count, graphEdges, destinations, out distToDest, out nearestDest);
            forks = ExtractForks(graphNodes, graphEdges, destinations);
        }

        return new RoadClutterIndex(
            networkVersion,
            bridgeJobsLinkRevision,
            topologyRevision,
            sections,
            forks,
            destinations,
            thresholds,
            graphNodes,
            graphEdges,
            graphCells,
            distToDest,
            nearestDest);
    }

    /// <summary>Queries the nearest along-road walk distance and target from a road point (returns false if unreachable).</summary>
    public bool TryGetNearestDestination(Vector3 roadPoint, out DestinationTarget? target, out float distanceMeters)
    {
        target = null;
        distanceMeters = float.PositiveInfinity;
        if (_graphNodes.Count == 0 || Destinations.Count == 0) return false;
        int node = FindNearestGraphNode(roadPoint, GraphSampleSpacing * 1.5f);
        if (node < 0 || node >= _nearestDestAtNode.Length) return false;
        int destIdx = _nearestDestAtNode[node];
        if (destIdx < 0 || destIdx >= Destinations.Count) return false;
        float d = _distToAnyDestination[node];
        if (!ManualRoadDraft.IsFinite(d)) return false;
        target = Destinations[destIdx];
        distanceMeters = d + Vector2.Distance(new Vector2(roadPoint.x, roadPoint.z), new Vector2(_graphNodes[node].x, _graphNodes[node].z));
        return true;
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

    private static void AddCanonicalSection(List<RoadSection> sections, Vector3[] src, int start, int count)
    {
        var pts = new Vector3[count];
        for (int i = 0; i < count; i++) pts[i] = src[start + i];

        // Canonical orientation: lexicographically smaller quantized endpoint comes first (plan §1).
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
        sections.Add(new RoadSection(sections.Count, pts, cum, hash));
    }

    private static bool IsCrossingBlocked(RoadCrossing crossing, IReadOnlyList<RoadTopology.ToggleableLink>? topologyLinks)
    {
        if (RoadClutterBridgeJobs.BlocksTopologyLink(crossing)) return true;
        if (topologyLinks == null || topologyLinks.Count == 0) return false;
        float r2 = BridgeLayout.SameSiteRadius * BridgeLayout.SameSiteRadius;
        for (int i = 0; i < topologyLinks.Count; i++)
        {
            RoadTopology.ToggleableLink tl = topologyLinks[i];
            if (tl.Active) continue;
            if (((crossing.FromBank - tl.Link.A).sqrMagnitude <= r2 && (crossing.ToBank - tl.Link.B).sqrMagnitude <= r2)
                || ((crossing.FromBank - tl.Link.B).sqrMagnitude <= r2 && (crossing.ToBank - tl.Link.A).sqrMagnitude <= r2))
                return true;
        }
        return false;
    }

    private static List<ThresholdAnchor> ExtractThresholds(
        IReadOnlyList<RoadCrossing>? crossings,
        IReadOnlyList<StairRun>? staircases,
        IReadOnlyList<ClutterBridgeJobInfo>? bridgeJobs,
        IReadOnlyList<RoadTopology.ToggleableLink>? topologyLinks)
    {
        var anchors = new List<ThresholdAnchor>();

        if (crossings != null)
        {
            foreach (RoadCrossing c in crossings)
            {
                if (c.Kind == CrossingKind.Ford && c.Style != FordStyle.Span) continue;
                if (IsCrossingBlocked(c, topologyLinks)) continue; // Open bridge jobs or inactive overlay links are omitted.
                Vector2 dir = c.ToBank - c.FromBank;
                float len = dir.magnitude;
                if (len < 4f) continue;
                dir = dir * (1f / len);

                float fromH = c.FromEnd is StructureEnds.End fe ? fe.Height : c.WaterLevel + 2f;
                float toH = c.ToEnd is StructureEnds.End te ? te.Height : c.WaterLevel + 2f;
                Vector2 fromOut = c.FromBank - dir * BridgeEntryOffsetMeters;
                Vector2 toOut = c.ToBank + dir * BridgeEntryOffsetMeters;
                anchors.Add(new ThresholdAnchor(ClutterSlotType.BridgeEntry, new Vector3(fromOut.x, fromH, fromOut.y), dir));
                anchors.Add(new ThresholdAnchor(ClutterSlotType.BridgeEntry, new Vector3(toOut.x, toH, toOut.y), -dir));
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
                anchors.Add(new ThresholdAnchor(ClutterSlotType.BridgeEntry, new Vector3(aOut.x, a.y, aOut.y), dir));
                anchors.Add(new ThresholdAnchor(ClutterSlotType.BridgeEntry, new Vector3(bOut.x, b.y, bOut.y), -dir));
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
                // Place outside the open bridge job's evaluation corridor (+/- 2m past banks; plan §2, §7).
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

    private static void BuildGraph(
        List<RoadSection> sections,
        IReadOnlyList<RoadCrossing>? crossings,
        IReadOnlyList<StairRun>? staircases,
        IReadOnlyList<RoadTopology.ToggleableLink>? topologyLinks,
        List<Vector3> nodes,
        Dictionary<int, List<(int next, float dist)>> edges,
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
            edges[id] = new List<(int, float)>();
            long key = Geometry2D.CellKey(cx, cz);
            if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<int>();
            list.Add(id);
            return id;
        }

        void AddUndirectedEdge(int a, int b, float dist)
        {
            if (a == b || dist < 0.01f) return;
            AddOneWay(edges, a, b, dist);
            AddOneWay(edges, b, a, dist);
        }

        foreach (RoadSection sec in sections)
        {
            int steps = Mathf.Max(1, Mathf.CeilToInt(sec.TotalLength / GraphSampleSpacing));
            int prev = -1;
            float prevD = 0f;
            for (int i = 0; i <= steps; i++)
            {
                float d = (i == steps) ? sec.TotalLength : sec.TotalLength * (i / (float)steps);
                Vector3 pt = sec.SampleAt(d, out _, out _);
                int cur = GetOrAddNode(pt);
                if (prev >= 0 && cur != prev)
                    AddUndirectedEdge(prev, cur, Mathf.Max(0.1f, d - prevD));
                prev = cur;
                prevD = d;
            }
        }

        // Include actual walk lengths for validated crossings (omitting uncompleted bridge jobs and inactive overlay links; plan §1).
        if (crossings != null)
        {
            foreach (RoadCrossing c in crossings)
            {
                if (IsCrossingBlocked(c, topologyLinks)) continue;
                float fromH = c.FromEnd is StructureEnds.End fe ? fe.Height : c.WaterLevel + 1.5f;
                float toH = c.ToEnd is StructureEnds.End te ? te.Height : c.WaterLevel + 1.5f;
                int a = FindNearestNodeIn(nodes, cells, new Vector3(c.FromBank.x, fromH, c.FromBank.y), mergeReach * 2.5f);
                int b = FindNearestNodeIn(nodes, cells, new Vector3(c.ToBank.x, toH, c.ToBank.y), mergeReach * 2.5f);
                if (a >= 0 && b >= 0 && a != b)
                    AddUndirectedEdge(a, b, Mathf.Max(1f, Vector2.Distance(c.FromBank, c.ToBank)));
            }
        }

        // Include validated staircase walk lengths.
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
                    AddUndirectedEdge(a, b, Mathf.Max(1f, Vector3.Distance(first, last)));
            }
        }
    }

    private static List<DestinationTarget> AssociateDestinations(
        IReadOnlyList<LocationInput>? locations,
        List<Vector3> nodes,
        Dictionary<long, List<int>> cells)
    {
        var result = new List<DestinationTarget>();
        if (locations == null || locations.Count == 0 || nodes.Count == 0) return result;

        foreach (LocationInput loc in locations)
        {
            if (!loc.Reached) continue;
            if (LocationRules.For(loc.Name).NeverADestination) continue;

            float searchReach = Mathf.Max(loc.ExteriorRadius + 16f, 24f);
            int node = FindNearestNodeIn(nodes, cells, loc.Center, searchReach);
            if (node < 0) continue;

            bool isPort = loc.IsPort || IsFallbackPortLocation(loc.Name, loc.Group);
            bool permittedSign = IsPermittedSignDestination(loc.Name, isPort);
            result.Add(new DestinationTarget(loc.Name, loc.Group, loc.Center, loc.ExteriorRadius, loc.Required, isPort, permittedSign, node));
        }

        result.Sort((a, b) =>
        {
            int c = a.Center.x.CompareTo(b.Center.x); if (c != 0) return c;
            c = a.Center.z.CompareTo(b.Center.z); if (c != 0) return c;
            return string.CompareOrdinal(a.Name, b.Name);
        });
        return result;
    }

    private static void ComputeDestinationDistances(
        int nodeCount,
        Dictionary<int, List<(int next, float dist)>> edges,
        List<DestinationTarget> destinations,
        out float[] distOut,
        out int[] nearestOut)
    {
        distOut = new float[nodeCount];
        nearestOut = new int[nodeCount];
        for (int i = 0; i < nodeCount; i++) { distOut[i] = float.PositiveInfinity; nearestOut[i] = -1; }
        if (nodeCount == 0 || destinations.Count == 0) return;

        // Multi-source Dijkstra from all verified reached destinations.
        var pq = new MinHeap();
        for (int d = 0; d < destinations.Count; d++)
        {
            int node = destinations[d].GraphNodeId;
            if (node < 0 || node >= nodeCount) continue;
            if (0f < distOut[node] || (distOut[node] == 0f && d < nearestOut[node]))
            {
                distOut[node] = 0f;
                nearestOut[node] = d;
                pq.Push(node, 0f);
            }
        }

        while (pq.Count > 0)
        {
            (int u, float du) = pq.Pop();
            if (du > distOut[u] + 0.001f) continue;
            if (!edges.TryGetValue(u, out var adj)) continue;
            int srcDest = nearestOut[u];
            for (int i = 0; i < adj.Count; i++)
            {
                (int v, float w) = adj[i];
                float nd = du + w;
                if (nd < distOut[v] - 0.001f || (Mathf.Abs(nd - distOut[v]) <= 0.001f && srcDest < nearestOut[v]))
                {
                    distOut[v] = nd;
                    nearestOut[v] = srcDest;
                    pq.Push(v, nd);
                }
            }
        }
    }

    private static List<ForkCluster> ExtractForks(
        List<Vector3> nodes,
        Dictionary<int, List<(int next, float dist)>> edges,
        List<DestinationTarget> destinations)
    {
        var forks = new List<ForkCluster>();
        float minBranchCos = Mathf.Cos(ForkMinBranchAngleDegrees * Mathf.Deg2Rad);
        var usedCluster = new HashSet<int>();

        for (int u = 0; u < nodes.Count; u++)
        {
            if (usedCluster.Contains(u)) continue;
            if (!edges.TryGetValue(u, out var adj) || adj.Count < 3) continue;

            // Sample outgoing branch headings beyond the turn (~ForkHeadingSampleMeters) so a bend is never misclassified.
            var branchDirs = new List<(Vector2 dir, int firstStep, float firstDist)>();
            foreach (var (next, dist) in adj)
            {
                Vector2 dir = SampleBranchHeading(u, next, nodes, edges);
                if (dir.sqrMagnitude < 0.01f) continue;
                bool mergesExisting = false;
                for (int k = 0; k < branchDirs.Count; k++)
                {
                    if (Vector2.Dot(branchDirs[k].dir, dir) > minBranchCos)
                    {
                        mergesExisting = true;
                        break;
                    }
                }
                if (!mergesExisting)
                    branchDirs.Add((dir, next, dist));
            }

            if (branchDirs.Count < 3) continue;
            usedCluster.Add(u);

            // Compute nearest permitted sign destination down each distinct outgoing branch (without looping back through u).
            var branches = new List<ForkBranch>(branchDirs.Count);
            bool hasReq = false;
            foreach (var (dir, firstStep, firstDist) in branchDirs)
            {
                DestinationTarget? best = FindNearestSignTargetAlongBranch(u, firstStep, firstDist, nodes.Count, edges, destinations, out float bestDist);
                if (best != null && best.Required) hasReq = true;
                branches.Add(new ForkBranch(dir, best, bestDist));
            }
            forks.Add(new ForkCluster(nodes[u], branches, hasReq));
        }

        return forks;
    }

    private static Vector2 SampleBranchHeading(int origin, int first, List<Vector3> nodes, Dictionary<int, List<(int next, float dist)>> edges)
    {
        int prev = origin;
        int cur = first;
        float walked = Vector2.Distance(new Vector2(nodes[origin].x, nodes[origin].z), new Vector2(nodes[first].x, nodes[first].z));
        for (int hops = 0; hops < 4 && walked < ForkHeadingSampleMeters; hops++)
        {
            if (!edges.TryGetValue(cur, out var adj) || adj.Count != 2) break;
            int next = adj[0].next == prev ? adj[1].next : adj[0].next;
            walked += Vector2.Distance(new Vector2(nodes[cur].x, nodes[cur].z), new Vector2(nodes[next].x, nodes[next].z));
            prev = cur;
            cur = next;
        }
        Vector2 delta = new(nodes[cur].x - nodes[origin].x, nodes[cur].z - nodes[origin].z);
        return delta.sqrMagnitude > 0.01f ? delta.normalized : new Vector2(0f, 0f);
    }

    private static DestinationTarget? FindNearestSignTargetAlongBranch(
        int blockedOrigin,
        int firstStep,
        float firstDist,
        int nodeCount,
        Dictionary<int, List<(int next, float dist)>> edges,
        List<DestinationTarget> destinations,
        out float bestDist)
    {
        bestDist = float.PositiveInfinity;
        if (destinations.Count == 0) return null;

        var destAtNode = new Dictionary<int, DestinationTarget>();
        foreach (DestinationTarget d in destinations)
        {
            if (!d.PermittedForSigns) continue;
            if (!destAtNode.TryGetValue(d.GraphNodeId, out DestinationTarget? existing)
                || (d.Required && !existing.Required)
                || (d.Required == existing.Required && string.CompareOrdinal(d.Name, existing.Name) < 0))
            {
                destAtNode[d.GraphNodeId] = d;
            }
        }
        if (destAtNode.Count == 0) return null;

        var dist = new Dictionary<int, float> { [firstStep] = firstDist };
        var pq = new MinHeap();
        pq.Push(firstStep, firstDist);

        DestinationTarget? bestTarget = null;
        while (pq.Count > 0)
        {
            (int u, float du) = pq.Pop();
            if (du > bestDist + 0.001f) break;
            if (dist.TryGetValue(u, out float recorded) && du > recorded + 0.001f) continue;

            if (destAtNode.TryGetValue(u, out DestinationTarget? target))
            {
                if (du < bestDist - 0.001f || (Mathf.Abs(du - bestDist) <= 0.001f
                    && (bestTarget == null || (target.Required && !bestTarget.Required)
                    || string.CompareOrdinal(target.Name, bestTarget.Name) < 0)))
                {
                    bestDist = du;
                    bestTarget = target;
                }
            }

            if (!edges.TryGetValue(u, out var adj)) continue;
            for (int i = 0; i < adj.Count; i++)
            {
                (int v, float w) = adj[i];
                if (v == blockedOrigin) continue;
                float nd = du + w;
                if (nd > bestDist + 0.001f) continue;
                if (!dist.TryGetValue(v, out float old) || nd < old - 0.001f)
                {
                    dist[v] = nd;
                    pq.Push(v, nd);
                }
            }
        }
        return bestTarget;
    }

    private int FindNearestGraphNode(Vector3 p, float radius) =>
        FindNearestNodeIn(_graphNodes, _graphNodeCells, p, radius);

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

    private static void AddOneWay(Dictionary<int, List<(int next, float dist)>> edges, int from, int to, float dist)
    {
        List<(int next, float dist)> list = edges[from];
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].next == to)
            {
                if (dist < list[i].dist) list[i] = (to, dist);
                return;
            }
        }
        list.Add((to, dist));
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

    private sealed class MinHeap
    {
        private readonly List<(int node, float dist)> _items = new();
        public int Count => _items.Count;

        public void Push(int node, float dist)
        {
            int i = _items.Count;
            _items.Add((node, dist));
            while (i > 0)
            {
                int parent = (i - 1) >> 1;
                if (_items[parent].dist <= _items[i].dist) break;
                (_items[parent], _items[i]) = (_items[i], _items[parent]);
                i = parent;
            }
        }

        public (int node, float dist) Pop()
        {
            var top = _items[0];
            int last = _items.Count - 1;
            _items[0] = _items[last];
            _items.RemoveAt(last);
            int i = 0;
            while (true)
            {
                int l = (i << 1) + 1;
                int r = l + 1;
                int smallest = i;
                if (l < _items.Count && _items[l].dist < _items[smallest].dist) smallest = l;
                if (r < _items.Count && _items[r].dist < _items[smallest].dist) smallest = r;
                if (smallest == i) break;
                (_items[i], _items[smallest]) = (_items[smallest], _items[i]);
                i = smallest;
            }
            return top;
        }
    }
}
