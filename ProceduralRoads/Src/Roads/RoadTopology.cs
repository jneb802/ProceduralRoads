using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>
/// A read-only copy of the road network's shape for other mods: which roads connect, the nearest road to a point, and
/// where a road ends at a registered or configured location. The server builds it from the finished network
/// (<see cref="RoadTopologyService"/>); clients with the mod receive the same bytes and never hold a network or write terrain.
/// Server and client answer every question from the same decoded copy, so they agree to the centimetre.
/// </summary>
/// <remarks>
/// Built from the stored road points, not from the plans: the saved network keeps no road identity (RoadSpatialGrid keeps
/// a set of points per cell). Points about a metre apart along a road (the planner's dense spacing) join when they stand
/// within a road's reach of each other (<see cref="RoadRide.Reach"/>) and at each other's height
/// (<see cref="RoadBeside.AtItsHeight"/>): a road ending on another joins it; roads never cross or run beside each other.
/// Bridges and staircases leave a gap in the points; their two ends are given as links.
/// </remarks>
public sealed class RoadTopology
{
    /// <summary>The byte format of <see cref="Serialize"/>. A reader refuses any other.</summary>
    public const int FormatVersion = 1;
    private const int Magic = 0x31545250; // "PRT1"
    /// <summary>A sane ceiling for a decoded count: a corrupt or hostile package is refused before it allocates.</summary>
    private const int MostItems = 50_000_000;
    private const float Centimetre = 0.01f;

    /// <summary>One road point given to <see cref="Build"/>: its centre, height and width, and whether a player walks it
    /// (<see cref="RoadSpatialGrid.RoadPoint.IsRoad"/>; a waded ford's paint-only point connects but is never offered).</summary>
    public readonly struct SourcePoint
    {
        public readonly Vector2 Position;
        public readonly float Height;
        public readonly float Width;
        public readonly bool Walked;
        public SourcePoint(Vector2 position, float height, float width, bool walked)
        { Position = position; Height = height; Width = width; Walked = walked; }
    }

    /// <summary>A location (a <see cref="ZoneSystem.LocationInstance"/>): its centre, how far from it a road still arrives
    /// at it, and the level it is arrived at. Every location joins the roads that arrive at it at that level (a player walks
    /// through it from one to the other); one <see cref="Offered"/> also records its road end for other mods
    /// (<see cref="TryGetLocationAccess"/>).</summary>
    public readonly struct SourceLocation
    {
        public readonly Vector2 Centre;
        public readonly float Reach;
        public readonly bool Offered;
        /// <summary>The location's arrival level where network stands at a point in its reach (RoadNetworkGenerator.ArrivalHeight
        /// on that side, the reached test's own level); null where it is not known, and network there joins at any height.</summary>
        public readonly Func<Vector2, float>? Level;
        public SourceLocation(Vector2 centre, float reach, bool offered = true, Func<Vector2, float>? level = null)
        { Centre = centre; Reach = reach; Offered = offered; Level = level; }

        /// <summary>Whether network at <paramref name="at"/>, walked at <paramref name="height"/>, arrives at the location's
        /// level: within <see cref="RoadNetworkGenerator.ReachRise"/> of <see cref="Level"/> there, the one height for
        /// "reached" (RoadNetworkGenerator.Reached) and for refusing a road's end (RoadNetworkGenerator.EndNotLevel); any
        /// height where the level is not known.</summary>
        internal bool AtLevel(Vector2 at, float height) =>
            Level == null || FloatBits.Abs(height - Level(at)) <= RoadNetworkGenerator.ReachRise;
    }

    /// <summary>A bridge's or a staircase's two ends given to <see cref="Build"/>: each end joins the road within reach of
    /// it, and its walked height there (NaN where not known) lets it meet a location's yard at its level (a staircase's
    /// top on a location's landing, with no road laid on past it).</summary>
    public readonly struct SourceLink
    {
        public readonly Vector2 A, B;
        public readonly float AHeight, BHeight;
        public SourceLink(Vector2 a, Vector2 b, float aHeight = float.NaN, float bHeight = float.NaN)
        { A = a; B = b; AHeight = aHeight; BHeight = bHeight; }
        public static implicit operator SourceLink((Vector2 a, Vector2 b) ends) => new(ends.a, ends.b);
    }

    /// <summary>A structure link that is on or off without a rebuild (a bridge job's crossing: on once its bridge stands), named
    /// by <see cref="Key"/>. While <see cref="Active"/> its ends join by the rules of a <see cref="SourceLink"/>'s
    /// (<see cref="BuildComponents"/>); while not, the topology is the one built without it.</summary>
    internal readonly struct ToggleableLink
    {
        internal readonly string Key;
        internal readonly SourceLink Link;
        internal readonly bool Active;
        internal ToggleableLink(string key, SourceLink link, bool active)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
            Link = link;
            Active = active;
        }
    }

    /// <summary>A topology's two layers: the components of its points and permanent links (<see cref="BuildComponents"/>, a
    /// <see cref="Cluster"/> per point), and the joins its toggleable links make (<see cref="Edges"/>, from the same
    /// <see cref="BuildComponents"/>: each end a static node, 0 to <see cref="StaticNodeCount"/> - 1, or toggleable end e written
    /// as -1 - e), applied while their links are active (<see cref="EvaluateOverlay"/>). A client's copy carries the same layers
    /// (<see cref="OverlayBytes"/>) without <see cref="Ends"/>.</summary>
    private sealed class SupernodeOverlay
    {
        internal const int OverlayFormatVersion = 2;
        internal readonly int[] Cluster;
        internal readonly int PointClusterCount;
        internal readonly int StaticNodeCount;
        internal readonly string[] Keys;
        internal readonly bool[] Active;
        internal readonly (int a, int b)[] Edges;
        /// <summary>The server's: what each structure end touches, for the link diagnostics; null on a client's copy.</summary>
        internal readonly LinkEnds? Ends;

        internal SupernodeOverlay(int[] cluster, int pointClusterCount, int staticNodeCount, string[] keys, bool[] active,
            (int a, int b)[] edges, LinkEnds? ends)
        {
            Cluster = cluster; PointClusterCount = pointClusterCount; StaticNodeCount = staticNodeCount;
            Keys = keys; Active = active; Edges = edges; Ends = ends;
        }

        internal SupernodeOverlay WithActive(bool[] active) => new(Cluster, PointClusterCount, StaticNodeCount, Keys, active, Edges, Ends);
    }

    /// <summary>What each structure end touches (<see cref="BuildComponents"/>), the permanent links' ends first, then each
    /// toggleable link's: an end is joined where it is on road, touches a permanent link's end, or touches an active
    /// toggleable link's end.</summary>
    internal sealed class LinkEnds
    {
        private readonly SourceLink[] m_links;
        private readonly int m_permanent;
        private readonly bool[] m_onRoad;
        private readonly bool[] m_touchesPermanent;
        private readonly int[][] m_touchesToggled;

        internal LinkEnds(SourceLink[] links, int permanent, bool[] onRoad, bool[] touchesPermanent, int[][] touchesToggled)
        {
            m_links = links; m_permanent = permanent; m_onRoad = onRoad; m_touchesPermanent = touchesPermanent; m_touchesToggled = touchesToggled;
        }

        private bool Joined(int end, bool[] active)
        {
            if (m_onRoad[end] || m_touchesPermanent[end]) return true;
            foreach (int t in m_touchesToggled[end]) if (active[t]) return true;
            return false;
        }

        /// <summary>The link diagnostics of a full <see cref="BuildComponents"/> whose links are the permanent ones followed by the
        /// active toggleable ones (<paramref name="active"/> per toggleable link): how many given, how many joined at both ends, and
        /// the others with which ends found road.</summary>
        internal (int given, int joined, List<(Vector2 a, Vector2 b, bool aFound, bool bFound)> unjoined) Count(bool[] active)
        {
            int given = 0, joined = 0;
            List<(Vector2, Vector2, bool, bool)> unjoined = new();
            for (int l = 0; l < m_links.Length; l++)
            {
                if (l >= m_permanent && !active[l - m_permanent]) continue;
                given++;
                if (Joined(2 * l, active) && Joined(2 * l + 1, active)) joined++;
                else unjoined.Add((m_links[l].A, m_links[l].B, m_onRoad[2 * l], m_onRoad[2 * l + 1]));
            }
            return (given, joined, unjoined);
        }
    }

    internal readonly struct Point : IComparable<Point>, IEquatable<Point>
    {
        internal readonly int X, Z, H, W;
        internal readonly bool Walked;
        internal Point(int x, int z, int h, int w, bool walked) { X = x; Z = z; H = h; W = w; Walked = walked; }
        public int CompareTo(Point other)
        {
            int c = X.CompareTo(other.X); if (c != 0) return c;
            c = Z.CompareTo(other.Z); if (c != 0) return c;
            c = H.CompareTo(other.H); if (c != 0) return c;
            c = W.CompareTo(other.W); if (c != 0) return c;
            return Walked.CompareTo(other.Walked);
        }
        public bool Equals(Point other) => X == other.X && Z == other.Z && H == other.H && W == other.W && Walked == other.Walked;
        public override bool Equals(object? obj) => obj is Point other && Equals(other);
        public override int GetHashCode()
        {
            unchecked
            {
                int h = X;
                h = (h * 397) ^ Z;
                h = (h * 397) ^ H;
                h = (h * 397) ^ W;
                return (h * 397) ^ (Walked ? 1 : 0);
            }
        }
        internal bool SameAs(Point other) => Equals(other);
        internal Vector2 Flat => new(X * Centimetre, Z * Centimetre);
        internal float Height => H * Centimetre;
        internal float Width => W * Centimetre;
    }

    private readonly struct Access
    {
        internal readonly int ZoneX, ZoneZ, Point;
        internal Access(int zoneX, int zoneZ, int point) { ZoneX = zoneX; ZoneZ = zoneZ; Point = point; }
    }

    private readonly Point[] m_points;
    private readonly int[] m_component;
    private readonly Access[] m_access;
    private readonly Dictionary<long, List<int>> m_cells;
    private readonly Dictionary<long, int> m_accessByZone;
    private readonly SupernodeOverlay? m_overlay;
    private readonly object m_bytesGate = new();
    private byte[]? m_bytes;
    private byte[]? m_overlayBytes;

    /// <summary>The road network version (<see cref="RoadSpatialGrid.RoadNetworkVersion"/>) this was built from.</summary>
    public int NetworkVersion { get; }
    /// <summary>The join reach it was built with; also the neighbourhood a road's heading is read over.</summary>
    public float Reach { get; }
    /// <summary>A hash of its bytes: two copies with the same hash answer every question alike.</summary>
    public long Hash { get; }
    public int PointCount => m_points.Length;
    public int Components { get; }
    public int AccessCount => m_access.Length;
    /// <summary>Whether this copy carries the two layers (<see cref="SupernodeOverlay"/>) that <see cref="WithLinkStates"/> needs.</summary>
    internal bool HasOverlay => m_overlay != null;
    /// <summary>Each toggleable link's key and whether it is active (empty where there are none, or no overlay).</summary>
    internal IReadOnlyList<(string key, bool active)> LinkStates
    {
        get
        {
            if (m_overlay == null || m_overlay.Keys.Length == 0) return Array.Empty<(string, bool)>();
            var states = new (string, bool)[m_overlay.Keys.Length];
            for (int i = 0; i < states.Length; i++) states[i] = (m_overlay.Keys[i], m_overlay.Active[i]);
            return states;
        }
    }
    /// <summary>Links (bridge and staircase ends, and the active toggleable links) given to <see cref="Build"/> and how many
    /// found road at both ends, as a full build with the active links among its links counts them. Not carried by
    /// <see cref="Serialize"/>: zero on a decoded copy.</summary>
    public int LinksGiven { get; private set; }
    public int LinksJoined { get; private set; }
    /// <summary>The links with an end that found no road in reach, and which ends (for the diagnostics). Empty on a decoded copy.</summary>
    public IReadOnlyList<(Vector2 a, Vector2 b, bool aFound, bool bFound)> UnjoinedLinks { get; private set; } =
        Array.Empty<(Vector2, Vector2, bool, bool)>();
    /// <summary>The compressed bytes clients receive; <see cref="Deserialize"/> of them gives an equal copy. The server's copies
    /// have them made with the copy, off the main thread (<see cref="Build"/>, <see cref="WithLinkStates"/>).</summary>
    public byte[] Bytes
    {
        get
        {
            byte[]? cached = m_bytes;
            if (cached != null) return cached;
            lock (m_bytesGate)
                return m_bytes ??= Compress(Encode(NetworkVersion, Reach, m_points, m_component, m_access));
        }
    }

    /// <summary>The compressed overlay a client attaches to its copy (<see cref="WithOverlay"/>) to follow link deltas itself; null
    /// where there is no toggleable link. Made once per copy, with it on the server.</summary>
    internal byte[]? OverlayBytes
    {
        get
        {
            if (m_overlay == null || m_overlay.Keys.Length == 0) return null;
            byte[]? cached = m_overlayBytes;
            if (cached != null) return cached;
            lock (m_bytesGate)
                return m_overlayBytes ??= EncodeOverlay(m_overlay, Hash);
        }
    }

    private RoadTopology(int networkVersion, float reach, Point[] points, int[] component, Access[] access, byte[]? bytes, long hash,
        Dictionary<long, List<int>>? cells = null, Dictionary<long, int>? accessByZone = null, SupernodeOverlay? overlay = null)
    {
        NetworkVersion = networkVersion; Reach = reach; m_points = points; m_component = component; m_access = access;
        m_bytes = bytes; Hash = hash; m_overlay = overlay;
        int components = 0;
        foreach (int c in component) components = Math.Max(components, c + 1);
        Components = components;
        if (cells != null) m_cells = cells;
        else
        {
            m_cells = new Dictionary<long, List<int>>();
            for (int i = 0; i < points.Length; i++)
            {
                long key = CellKey(points[i].Flat);
                if (!m_cells.TryGetValue(key, out List<int>? list)) m_cells[key] = list = new List<int>();
                list.Add(i);
            }
        }
        if (accessByZone != null) m_accessByZone = accessByZone;
        else
        {
            m_accessByZone = new Dictionary<long, int>(access.Length);
            for (int i = 0; i < access.Length; i++) m_accessByZone[ZoneKey(access[i].ZoneX, access[i].ZoneZ)] = i;
        }
    }

    /// <summary>
    /// The connected components of a road network (<see cref="BuildComponents"/>): the one shared Union-Find over canonical
    /// road points, structure links and location arrival yards, used by <see cref="Build"/>, island component stitching
    /// (<see cref="RoadNetworkGenerator.StitchComponents"/>) and bridge job selection (BridgeJobSelector.AnalyzeLinkImportance).
    /// With toggleable links given, its components are those without them, and <see cref="ToggleEdges"/> are the joins their
    /// ends make, for the overlay (<see cref="EvaluateOverlay"/>).
    /// </summary>
    internal sealed class ComponentMap
    {
        internal readonly float Reach;
        internal readonly int Components;
        /// <summary>The permanent links given, how many joined at both ends (by road or another permanent link's end), and the others.</summary>
        internal readonly int LinksGiven;
        internal readonly int LinksJoined;
        internal readonly IReadOnlyList<(Vector2 a, Vector2 b, bool aFound, bool bFound)> UnjoinedLinks;
        private readonly Point[] m_points;
        private readonly int[] m_component;
        private readonly Dictionary<long, List<int>> m_cells;
        private readonly (Vector2 at, float height)[] m_endAt;
        private readonly int[] m_endComponent;
        private readonly Dictionary<long, List<int>> m_endCells;
        /// <summary>The static nodes: the components (0 to <see cref="Components"/> - 1), then any other node a toggleable link's
        /// end joins (a structure end on no road, a yard with no road at its level).</summary>
        internal readonly int StaticNodeCount;
        internal readonly (int a, int b)[] ToggleEdges;
        internal readonly LinkEnds Ends;

        internal ComponentMap(float reach, Point[] points, int[] component, int components, Dictionary<long, List<int>> cells,
            int linksGiven, int linksJoined, IReadOnlyList<(Vector2 a, Vector2 b, bool aFound, bool bFound)> unjoinedLinks,
            (Vector2 at, float height)[] endAt, int[] endComponent, Dictionary<long, List<int>> endCells,
            int staticNodeCount, (int a, int b)[] toggleEdges, LinkEnds ends)
        {
            Reach = reach; m_points = points; m_component = component; Components = components; m_cells = cells;
            LinksGiven = linksGiven; LinksJoined = linksJoined; UnjoinedLinks = unjoinedLinks;
            m_endAt = endAt; m_endComponent = endComponent; m_endCells = endCells;
            StaticNodeCount = staticNodeCount; ToggleEdges = toggleEdges; Ends = ends;
        }

        /// <summary>The components that meet in <paramref name="yard"/> at its level (<see cref="InYard"/>, the yard rule the
        /// components were built by): the network a player walks onto the location from.</summary>
        internal HashSet<int> ComponentsAtLevel(SourceLocation yard)
        {
            var at = new HashSet<int>();
            foreach (int node in InYard(yard, m_points, m_cells, m_endAt, m_endCells, Reach))
            {
                int c = node < m_points.Length ? m_component[node] : m_endComponent[node - m_points.Length];
                if (c >= 0) at.Add(c);
            }
            return at;
        }

        /// <summary>The nearest walked road point within <paramref name="radius"/> of <paramref name="at"/>, or -1 if none.</summary>
        internal int IndexNear(Vector2 at, float radius) => Nearest(m_points, m_cells, Reach, at, radius, walkedOnly: true);

        internal Point[] RawPoints => m_points;
        internal int[] RawComponent => m_component;
        internal Dictionary<long, List<int>> RawCells => m_cells;

        internal int PointCount => m_points.Length;
        internal Vector2 Position(int index) => m_points[index].Flat;
        internal float Height(int index) => m_points[index].Height;
        internal float Width(int index) => m_points[index].Width;
        internal bool Walked(int index) => m_points[index].Walked;
        internal int ComponentAt(int index) => m_component[index];

        /// <summary>The component of the nearest road point within <paramref name="radius"/> of <paramref name="at"/>, or -1 if none.</summary>
        internal int ComponentOf(Vector2 at, float radius, bool walkedOnly = true)
        {
            int index = Nearest(m_points, m_cells, Reach, at, radius, walkedOnly);
            return index >= 0 ? m_component[index] : -1;
        }
    }

    /// <summary>
    /// Computes canonical road points and connected components using the one connectivity rule: road points within
    /// <paramref name="reach"/> at <see cref="RoadBeside.AtItsHeight"/>, structure end links, and walked points and structure
    /// ends within each location's arrival reach (<see cref="SourceLocation.Reach"/>) at its arrival level
    /// (<see cref="SourceLocation.AtLevel"/>). Component IDs are assigned in canonical point order. A toggleable link's ends are
    /// judged by the same rules as a permanent link's; each join that takes one of them is kept as an edge
    /// (<see cref="ComponentMap.ToggleEdges"/>) instead of joined, so the components are those of the network without them.
    /// </summary>
    internal static ComponentMap BuildComponents(float reach, IEnumerable<SourcePoint> points,
        IEnumerable<SourceLink> links, IEnumerable<SourceLocation> locations, IReadOnlyList<ToggleableLink>? toggleable = null)
    {
        if (!(reach > 0f)) throw new ArgumentOutOfRangeException(nameof(reach), "The join reach must be positive.");
        List<Point> sorted = new();
        foreach (SourcePoint p in points)
            sorted.Add(new Point(Cm(p.Position.x), Cm(p.Position.y), Cm(p.Height), Cm(p.Width), p.Walked));
        sorted.Sort();
        List<Point> unique = new(sorted.Count);
        foreach (Point p in sorted)
            if (unique.Count == 0 || !unique[unique.Count - 1].SameAs(p)) unique.Add(p);
        Point[] all = unique.ToArray();

        Dictionary<long, List<int>> cells = new();
        for (int i = 0; i < all.Length; i++)
        {
            long key = CellKey(all[i].Flat, reach);
            if (!cells.TryGetValue(key, out List<int>? list)) cells[key] = list = new List<int>();
            list.Add(i);
        }

        int[] parent = new int[all.Length];
        for (int i = 0; i < parent.Length; i++) parent[i] = i;
        float reachSquared = reach * reach;
        for (int i = 0; i < all.Length; i++)
        {
            Vector2 p = all[i].Flat;
            (int cx, int cz) = Cell(p, reach);
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (!cells.TryGetValue(Geometry2D.CellKey(cx + dx, cz + dz), out List<int>? near)) continue;
                    foreach (int j in near)
                        if (j > i && (all[j].Flat - p).sqrMagnitude <= reachSquared && RoadBeside.AtItsHeight(all[j].Height, all[i].Height))
                            Union(parent, i, j);
                }
        }

        // A structure's two ends are one node each, past the points (the permanent links' ends, then the toggleable links'): an end
        // joins the road within reach of it, its own other end, and every other structure end within reach (a staircase that runs
        // straight onto a bridge has no road between). Past the ends, a node per location for the toggleable ends in its yard.
        List<SourceLink> linkList = new(links);
        int given = linkList.Count, toggles = toggleable?.Count ?? 0;
        int permanentEnds = given * 2, ends = permanentEnds + toggles * 2;
        List<SourceLocation> locationList = locations as List<SourceLocation> ?? new List<SourceLocation>(locations);
        int firstEnd = all.Length, firstToggled = firstEnd + permanentEnds, firstHub = firstEnd + ends;
        Array.Resize(ref parent, firstHub + locationList.Count);
        for (int k = all.Length; k < parent.Length; k++) parent[k] = k;
        SourceLink LinkOf(int k) => k < permanentEnds ? linkList[k / 2] : toggleable![(k - permanentEnds) / 2].Link;
        Vector2 End(int k) => k % 2 == 0 ? LinkOf(k).A : LinkOf(k).B;
        float EndHeight(int k) => k % 2 == 0 ? LinkOf(k).AHeight : LinkOf(k).BHeight;
        bool Toggled(int node) => node >= firstToggled && node < firstHub;
        List<(int a, int b)> edges = new();
        // One join: a union where neither node is a toggleable link's end, else an edge the overlay joins while its links are active.
        void Join(int a, int b)
        {
            if (Toggled(a) || Toggled(b)) edges.Add((a, b));
            else Union(parent, a, b);
        }

        bool[] onRoad = new bool[ends];
        for (int k = 0; k < ends; k++)
        {
            if (k % 2 == 0) Join(firstEnd + k, firstEnd + k + 1);
            int road = Nearest(all, cells, reach, End(k), reach, walkedOnly: false);
            if (road >= 0) { Join(firstEnd + k, road); onRoad[k] = true; }
        }
        Dictionary<long, List<int>> endCells = new();
        for (int k = 0; k < ends; k++)
        {
            long key = CellKey(End(k), reach);
            if (!endCells.TryGetValue(key, out List<int>? list)) endCells[key] = list = new List<int>();
            list.Add(k);
        }
        bool[] touchesPermanent = new bool[ends];
        int[][] touchesToggled = new int[ends][];
        List<int> touched = new();
        for (int k = 0; k < ends; k++)
        {
            touched.Clear();
            (int cx, int cz) = Cell(End(k), reach);
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (!endCells.TryGetValue(Geometry2D.CellKey(cx + dx, cz + dz), out List<int>? near)) continue;
                    foreach (int other in near)
                        if (other / 2 != k / 2 && (End(other) - End(k)).sqrMagnitude <= reachSquared)
                        {
                            if (other > k) Join(firstEnd + k, firstEnd + other);
                            if (other < permanentEnds) touchesPermanent[k] = true;
                            else if (!touched.Contains((other - permanentEnds) / 2)) touched.Add((other - permanentEnds) / 2);
                        }
                }
            touchesToggled[k] = touched.Count == 0 ? Array.Empty<int>() : touched.ToArray();
        }
        int joined = 0;
        List<(Vector2, Vector2, bool, bool)> unjoined = new();
        for (int l = 0; l < given; l++)
        {
            bool a = onRoad[2 * l] || touchesPermanent[2 * l], b = onRoad[2 * l + 1] || touchesPermanent[2 * l + 1];
            if (a && b) joined++;
            else unjoined.Add((linkList[l].A, linkList[l].B, onRoad[2 * l], onRoad[2 * l + 1]));
        }

        var endAt = new (Vector2 at, float height)[ends];
        for (int k = 0; k < ends; k++) endAt[k] = (End(k), EndHeight(k));
        for (int li = 0; li < locationList.Count; li++)
        {
            // The roads arriving at a location meet there, where a player walks through it from one to the other (InYard): a road
            // that stops at the location's ring well over or under its level is no way through it. It stays its own network, and
            // the island's stitch (RoadNetworkGenerator.StitchComponents) searches the way up or down to the other road.
            int first = -1;
            List<int>? toggledHere = null;
            foreach (int node in InYard(locationList[li], all, cells, endAt, endCells, reach))
                if (Toggled(node)) (toggledHere ??= new List<int>()).Add(node);
                else if (first < 0) first = node;
                else Union(parent, first, node);
            if (toggledHere != null)
                foreach (int node in toggledHere) Join(node, first >= 0 ? first : firstHub + li);
        }

        // Component numbers in the canonical point order: the same network numbers its roads alike every time.
        int[] component = new int[all.Length];
        Dictionary<int, int> label = new();
        for (int i = 0; i < all.Length; i++)
        {
            int root = Find(parent, i);
            if (!label.TryGetValue(root, out int id)) label[root] = id = label.Count;
            component[i] = id;
        }
        int pointComponents = label.Count;
        // A structure end's component, -1 for one joined to no road point.
        int[] endComponent = new int[ends];
        for (int k = 0; k < ends; k++) endComponent[k] = label.TryGetValue(Find(parent, firstEnd + k), out int id) ? id : -1;

        // The toggleable links' edges between static nodes (the components, then any other root they reach) and their own ends.
        Dictionary<int, int> staticLabel = new(label);
        int Static(int node)
        {
            if (Toggled(node)) return -1 - (node - firstToggled);
            int root = Find(parent, node);
            if (!staticLabel.TryGetValue(root, out int sid)) staticLabel[root] = sid = staticLabel.Count;
            return sid;
        }
        var toggleEdges = new (int a, int b)[edges.Count];
        for (int e = 0; e < edges.Count; e++) toggleEdges[e] = (Static(edges[e].a), Static(edges[e].b));

        var allLinks = new SourceLink[given + toggles];
        for (int l = 0; l < allLinks.Length; l++) allLinks[l] = LinkOf(2 * l);
        return new ComponentMap(reach, all, component, pointComponents, cells, given, joined, unjoined,
            endAt, endComponent, endCells, staticLabel.Count, toggleEdges,
            new LinkEnds(allLinks, given, onRoad, touchesPermanent, touchesToggled));
    }

    /// <summary>
    /// The nodes of <see cref="BuildComponents"/>'s union (a point's index, or a structure end's past the points) that meet in a
    /// location's yard: each walked point within its reach (<see cref="SourceLocation.Reach"/>) at its arrival level
    /// (<see cref="SourceLocation.AtLevel"/>), and each structure end of known height standing there at that level (a staircase's
    /// top on its landing, no road laid on past it). The one yard rule: the components (<see cref="BuildComponents"/>) and the
    /// network at a location's level (<see cref="ComponentMap.ComponentsAtLevel"/>) both read it.
    /// </summary>
    private static IEnumerable<int> InYard(SourceLocation location, Point[] all, Dictionary<long, List<int>> cells,
        (Vector2 at, float height)[] endAt, Dictionary<long, List<int>> endCells, float reach)
    {
        (int cx, int cz) = Cell(location.Centre, reach);
        int span = Mathf.CeilToInt(location.Reach / reach);
        float locationSquared = location.Reach * location.Reach;
        for (int dx = -span; dx <= span; dx++)
            for (int dz = -span; dz <= span; dz++)
            {
                long key = Geometry2D.CellKey(cx + dx, cz + dz);
                if (cells.TryGetValue(key, out List<int>? near))
                    foreach (int i in near)
                        if (all[i].Walked && (all[i].Flat - location.Centre).sqrMagnitude <= locationSquared
                            && location.AtLevel(all[i].Flat, all[i].Height))
                            yield return i;
                if (endCells.TryGetValue(key, out List<int>? nearEnds))
                    foreach (int k in nearEnds)
                        if (!float.IsNaN(endAt[k].height) && (endAt[k].at - location.Centre).sqrMagnitude <= locationSquared
                            && location.AtLevel(endAt[k].at, endAt[k].height))
                            yield return all.Length + k;
            }
    }

    /// <summary>
    /// Build from the stored points, the links across structures, and the locations to find the road ends of. The same input in
    /// any order gives the same bytes: points are rounded to centimetres, sorted and de-duplicated (the grid stores a point
    /// in every cell its width reaches) before anything is joined.
    /// </summary>
    public static RoadTopology Build(int networkVersion, float reach, IEnumerable<SourcePoint> points,
        IEnumerable<SourceLink> links, IEnumerable<SourceLocation> locations) =>
        Build(networkVersion, reach, points, links, locations, toggleableLinks: null);

    /// <summary>
    /// <see cref="Build"/> with <paramref name="toggleableLinks"/> on top of the permanent links: their joins are the overlay's
    /// edges (<see cref="BuildComponents"/>), applied while each is active (<see cref="EvaluateOverlay"/>), so
    /// <see cref="WithLinkStates"/> turns any of them on or off without a rebuild. Its components, <see cref="Hash"/> and link
    /// diagnostics are those of a full build with the active ones among its permanent links.
    /// </summary>
    internal static RoadTopology Build(int networkVersion, float reach, IEnumerable<SourcePoint> points,
        IEnumerable<SourceLink> permanentLinks, IEnumerable<SourceLocation> locations, IEnumerable<ToggleableLink>? toggleableLinks)
    {
        if (!(reach > 0f)) throw new ArgumentOutOfRangeException(nameof(reach), "The join reach must be positive.");
        List<SourceLocation> locationList = new(locations);
        ToggleableLink[] toggles = toggleableLinks != null ? new List<ToggleableLink>(toggleableLinks).ToArray() : Array.Empty<ToggleableLink>();
        ComponentMap map = BuildComponents(reach, points, permanentLinks, locationList, toggles);
        Access[] accesses = ComputeAccesses(map.RawPoints, map.RawCells, reach, locationList);
        var keys = new string[toggles.Length];
        var active = new bool[toggles.Length];
        for (int t = 0; t < toggles.Length; t++) { keys[t] = toggles[t].Key; active[t] = toggles[t].Active; }
        var overlay = new SupernodeOverlay(map.RawComponent, map.Components, map.StaticNodeCount, keys, active, map.ToggleEdges, map.Ends);
        return EvaluateOverlay(networkVersion, reach, map.RawPoints, accesses, map.RawCells, accessByZone: null, overlay, encode: true);
    }

    private static Access[] ComputeAccesses(Point[] all, Dictionary<long, List<int>> cells, float reach, List<SourceLocation> locations)
    {
        List<(int zx, int zz, Vector2 centre, int point)> found = new();
        foreach (SourceLocation location in locations)
        {
            if (!location.Offered) continue;
            int point = Nearest(all, cells, reach, location.Centre, location.Reach, walkedOnly: true);
            if (point < 0) continue;
            found.Add((RoadConstants.ZoneIndex(location.Centre.x), RoadConstants.ZoneIndex(location.Centre.y), location.Centre, point));
        }
        // One location per zone (the game's own rule); where two inputs share a zone, the one nearer its road keeps it.
        found.Sort((x, y) =>
        {
            int c = x.zx.CompareTo(y.zx); if (c != 0) return c;
            c = x.zz.CompareTo(y.zz); if (c != 0) return c;
            return (all[x.point].Flat - x.centre).sqrMagnitude.CompareTo((all[y.point].Flat - y.centre).sqrMagnitude);
        });
        List<Access> access = new();
        foreach ((int zx, int zz, Vector2 _, int point) in found)
            if (access.Count == 0 || access[access.Count - 1].ZoneX != zx || access[access.Count - 1].ZoneZ != zz)
                access.Add(new Access(zx, zz, point));
        return access.ToArray();
    }

    /// <summary>
    /// The overlay's second layer: the static nodes and the toggleable links' ends joined by <see cref="SupernodeOverlay.Edges"/>
    /// whose links are all active (<see cref="Union"/>, <see cref="Find"/>), each point's component read from its cluster's, numbered
    /// in the canonical point order as a full <see cref="BuildComponents"/> numbers them (clusters are numbered in that order).
    /// O(points): run where the copy is made off the main thread. With <paramref name="encode"/>, the bytes and the overlay's bytes
    /// are made with it (the server's copies, which it sends); else only the <see cref="Hash"/>.
    /// </summary>
    private static RoadTopology EvaluateOverlay(int networkVersion, float reach, Point[] points, Access[] access,
        Dictionary<long, List<int>> cells, Dictionary<long, int>? accessByZone, SupernodeOverlay overlay, bool encode)
    {
        int staticCount = overlay.StaticNodeCount;
        bool[] active = overlay.Active;
        int[] uf = new int[staticCount + active.Length * 2];
        for (int i = 0; i < uf.Length; i++) uf[i] = i;
        bool Live(int node) => node >= 0 || active[(-1 - node) / 2];
        int Node(int node) => node >= 0 ? node : staticCount - 1 - node;
        foreach ((int a, int b) in overlay.Edges)
            if (Live(a) && Live(b)) Union(uf, Node(a), Node(b));

        int pointClusters = overlay.PointClusterCount;
        int[] clusterToComponent = new int[pointClusters];
        int[] rootToComponent = new int[uf.Length];
        for (int i = 0; i < rootToComponent.Length; i++) rootToComponent[i] = -1;
        int next = 0;
        for (int c = 0; c < pointClusters; c++)
        {
            int root = Find(uf, c);
            if (rootToComponent[root] < 0) rootToComponent[root] = next++;
            clusterToComponent[c] = rootToComponent[root];
        }
        int[] component = new int[points.Length];
        int[] clusters = overlay.Cluster;
        for (int i = 0; i < points.Length; i++) component[i] = clusterToComponent[clusters[i]];

        byte[]? bytes = null;
        long hash;
        if (encode)
        {
            byte[] raw = Encode(networkVersion, reach, points, component, access);
            hash = HashOf(raw);
            bytes = Compress(raw);
        }
        else hash = ComputeHash(networkVersion, reach, points, component, access);

        var topology = new RoadTopology(networkVersion, reach, points, component, access, bytes, hash, cells, accessByZone, overlay);
        if (overlay.Ends != null)
        {
            (int given, int joined, List<(Vector2, Vector2, bool, bool)> unjoined) = overlay.Ends.Count(active);
            topology.LinksGiven = given;
            topology.LinksJoined = joined;
            topology.UnjoinedLinks = unjoined;
        }
        if (encode && active.Length > 0) topology.m_overlayBytes = EncodeOverlay(overlay, hash);
        return topology;
    }

    /// <summary>
    /// This copy with the toggleable links named in <paramref name="activeByKey"/> on or off (the others as they are), at
    /// <paramref name="networkVersion"/> (null: this copy's): its components, <see cref="Hash"/> and link diagnostics as a full
    /// <see cref="Build"/> would give them. This copy where nothing changes. O(points) (<see cref="EvaluateOverlay"/>): called off
    /// the main thread (RoadTopologyService); <paramref name="encode"/> as there.
    /// </summary>
    internal RoadTopology WithLinkStates(IReadOnlyDictionary<string, bool> activeByKey, int? networkVersion = null, bool encode = false)
    {
        if (activeByKey == null) throw new ArgumentNullException(nameof(activeByKey));
        if (m_overlay == null) throw new InvalidOperationException("This RoadTopology does not carry a supernode overlay.");
        int nextVersion = networkVersion ?? NetworkVersion;
        bool[] active = (bool[])m_overlay.Active.Clone();
        bool changed = nextVersion != NetworkVersion;
        for (int i = 0; i < active.Length; i++)
            if (activeByKey.TryGetValue(m_overlay.Keys[i], out bool on) && on != active[i]) { active[i] = on; changed = true; }
        if (!changed) return this;
        return EvaluateOverlay(nextVersion, Reach, m_points, m_access, m_cells, m_accessByZone, m_overlay.WithActive(active), encode);
    }

    /// <summary>The overlay's bytes (<see cref="OverlayBytes"/>): its format, the copy's hash, each point's cluster, the toggleable
    /// links' keys and states, and the edges, compressed.</summary>
    private static byte[] EncodeOverlay(SupernodeOverlay overlay, long hash)
    {
        using MemoryStream raw = new();
        using (BinaryWriter w = new(raw))
        {
            w.Write(SupernodeOverlay.OverlayFormatVersion);
            w.Write(hash);
            WriteCount(w, overlay.PointClusterCount);
            WriteCount(w, overlay.StaticNodeCount);
            WriteCount(w, overlay.Cluster.Length);
            foreach (int c in overlay.Cluster) WriteCount(w, c);
            WriteCount(w, overlay.Keys.Length);
            for (int t = 0; t < overlay.Keys.Length; t++) { w.Write(overlay.Keys[t]); w.Write(overlay.Active[t]); }
            WriteCount(w, overlay.Edges.Length);
            foreach ((int a, int b) in overlay.Edges) { WriteSigned(w, a); WriteSigned(w, b); }
        }
        return Compress(raw.ToArray());
    }

    /// <summary>This copy with the overlay of <paramref name="compressed"/> (<see cref="OverlayBytes"/>) attached, so it follows link
    /// deltas (<see cref="WithLinkStates"/>); null where the bytes are damaged or of another copy. O(points): off the main thread.</summary>
    internal RoadTopology? WithOverlay(byte[] compressed)
    {
        try
        {
            byte[] raw = Decompress(compressed);
            using MemoryStream stream = new(raw);
            using BinaryReader r = new(stream);
            if (r.ReadInt32() != SupernodeOverlay.OverlayFormatVersion) return null;
            if (r.ReadInt64() != Hash) return null;
            int pointClusters = Count(r);
            int staticNodes = Count(r);
            int count = Count(r);
            if (count != m_points.Length || pointClusters > staticNodes) return null;
            int[] cluster = new int[count];
            for (int i = 0; i < count; i++)
            {
                int c = Count(r);
                if (c >= pointClusters) return null;
                cluster[i] = c;
            }
            int toggleCount = Count(r);
            var keys = new string[toggleCount];
            var active = new bool[toggleCount];
            for (int t = 0; t < toggleCount; t++) { keys[t] = r.ReadString(); active[t] = r.ReadBoolean(); }
            int edgeCount = Count(r);
            var edges = new (int a, int b)[edgeCount];
            bool Valid(int node) => node >= 0 ? node < staticNodes : -1 - node < toggleCount * 2;
            for (int e = 0; e < edgeCount; e++)
            {
                int a = ReadSigned(r), b = ReadSigned(r);
                if (!Valid(a) || !Valid(b)) return null;
                edges[e] = (a, b);
            }
            if (stream.Position != stream.Length) return null;
            var overlay = new SupernodeOverlay(cluster, pointClusters, staticNodes, keys, active, edges, ends: null);
            // The overlay must give this copy's own components, or the deltas it follows would drift from the server's.
            RoadTopology attached = EvaluateOverlay(NetworkVersion, Reach, m_points, m_access, m_cells, m_accessByZone, overlay, encode: false);
            if (attached.Hash != Hash) return null;
            attached.m_bytes = m_bytes;
            return attached;
        }
        catch (Exception e) when (e is IOException || e is InvalidDataException || e is ArgumentException || e is OverflowException)
        {
            return null;
        }
    }

    /// <summary>A copy from <see cref="Bytes"/>, or null where they are not a whole copy in this format.</summary>
    public static RoadTopology? Deserialize(byte[] compressed)
    {
        try
        {
            byte[] raw = Decompress(compressed);
            using MemoryStream stream = new(raw);
            using BinaryReader reader = new(stream);
            if (reader.ReadInt32() != Magic || reader.ReadInt32() != FormatVersion) return null;
            int networkVersion = reader.ReadInt32();
            float reach = reader.ReadSingle();
            if (!(reach > 0f)) return null;
            int count = Count(reader);
            Point[] points = new Point[count];
            int[] component = new int[count];
            int x = 0, z = 0, h = 0, w = 0, labels = 0;
            for (int i = 0; i < count; i++)
            {
                x += ReadSigned(reader); z += ReadSigned(reader); h += ReadSigned(reader); w += ReadSigned(reader);
                bool walked = reader.ReadByte() != 0;
                points[i] = new Point(x, z, h, w, walked);
                // Components are numbered in point order (Build): each is one already seen or the next new one.
                component[i] = Count(reader);
                if (component[i] > labels) return null;
                if (component[i] == labels) labels++;
            }
            for (int i = 1; i < count; i++) if (points[i].CompareTo(points[i - 1]) <= 0) return null;
            int accessCount = Count(reader);
            Access[] access = new Access[accessCount];
            for (int i = 0; i < accessCount; i++)
            {
                int zx = ReadSigned(reader), zz = ReadSigned(reader), point = Count(reader);
                if (point >= count || !points[point].Walked) return null;
                access[i] = new Access(zx, zz, point);
            }
            if (stream.Position != stream.Length) return null;
            return new RoadTopology(networkVersion, reach, points, component, access, compressed, HashOf(raw));
        }
        catch (Exception e) when (e is IOException || e is InvalidDataException || e is ArgumentException || e is OverflowException)
        {
            return null;
        }
    }

    /// <summary>The road nearest <paramref name="position"/> within <paramref name="radius"/> (across only; a waded ford is
    /// never offered): its route, the point on its centreline across from <paramref name="position"/>, its heading there,
    /// and its width.</summary>
    public bool TryFindRoad(Vector3 position, float radius, out string route, out Vector3 point, out Vector3 direction, out float width)
    {
        int nearest = Nearest(m_points, m_cells, Reach, new Vector2(position.x, position.z), radius, walkedOnly: true);
        return Describe(nearest, new Vector2(position.x, position.z), out route, out point, out direction, out width);
    }

    /// <summary>Where a road ends at the location whose centre is <paramref name="centre"/> (one location per zone): its
    /// route, the road's centre there, its heading and width. False where no road reached the location when built.</summary>
    public bool TryGetLocationAccess(Vector3 centre, out string route, out Vector3 point, out Vector3 direction, out float width)
    {
        int zx = RoadConstants.ZoneIndex(centre.x), zz = RoadConstants.ZoneIndex(centre.z);
        if (!m_accessByZone.TryGetValue(ZoneKey(zx, zz), out int index))
        {
            route = ""; point = direction = default; width = 0f;
            return false;
        }
        Point at = m_points[m_access[index].Point];
        return Describe(m_access[index].Point, at.Flat, out route, out point, out direction, out width);
    }

    /// <summary>Whether two routes from this copy are one connected road network. A route from another copy is not.</summary>
    public bool Connected(string first, string second) =>
        TryParseRoute(first, out int a) && TryParseRoute(second, out int b) && a == b;

    /// <summary>Parses a route name from this copy into its component index (for <see cref="RoadBridgeJobsApi.TryGetBlockingJobs"/>).</summary>
    internal bool TryGetComponent(string route, out int component) => TryParseRoute(route, out component);

    /// <summary>The component of the nearest road point (walked or paint-only, matching link joins) within <paramref name="radius"/> of <paramref name="at"/>, or -1 if none.</summary>
    internal int ComponentNear(Vector2 at, float radius)
    {
        int index = Nearest(m_points, m_cells, Reach, at, radius, walkedOnly: false);
        return index >= 0 ? m_component[index] : -1;
    }

    /// <summary>The route name of a component: the copy's hash and the component, so a name never matches across copies.</summary>
    public string RouteName(int component) => Hash.ToString("x16") + ":" + component;

    /// <summary>How many points each component holds, largest first (for the diagnostics).</summary>
    public List<int> ComponentSizes()
    {
        int[] sizes = new int[Components];
        foreach (int c in m_component) sizes[c]++;
        List<int> list = new(sizes);
        list.Sort((a, b) => b.CompareTo(a));
        return list;
    }

    /// <summary>Each location's road end: its zone, the road point and its component (for the diagnostics).</summary>
    public List<(int zoneX, int zoneZ, Vector3 road, int component)> LocationAccesses()
    {
        List<(int, int, Vector3, int)> list = new();
        foreach (Access a in m_access)
        {
            Point p = m_points[a.Point];
            list.Add((a.ZoneX, a.ZoneZ, new Vector3(p.Flat.x, p.Height, p.Flat.y), m_component[a.Point]));
        }
        return list;
    }

    /// <summary>Each component's point count and the box its points span, largest first (for the diagnostics).</summary>
    public List<(int component, int points, Vector2 min, Vector2 max)> ComponentExtents()
    {
        int[] counts = new int[Components];
        Vector2[] min = new Vector2[Components], max = new Vector2[Components];
        for (int i = 0; i < m_points.Length; i++)
        {
            int c = m_component[i];
            Vector2 p = m_points[i].Flat;
            if (counts[c]++ == 0) { min[c] = p; max[c] = p; continue; }
            min[c] = new Vector2(Mathf.Min(min[c].x, p.x), Mathf.Min(min[c].y, p.y));
            max[c] = new Vector2(Mathf.Max(max[c].x, p.x), Mathf.Max(max[c].y, p.y));
        }
        List<(int, int, Vector2, Vector2)> list = new();
        for (int c = 0; c < Components; c++) list.Add((c, counts[c], min[c], max[c]));
        list.Sort((a, b) => b.Item2.CompareTo(a.Item2));
        return list;
    }

    /// <summary>For each component, the nearest point of any other component within <paramref name="radius"/> across: how far,
    /// where, and the height between (for the diagnostics: a near miss between two networks shows a join this build missed).</summary>
    public List<(int component, int other, float distance, Vector2 at, float rise)> NearestOtherComponents(float radius)
    {
        Dictionary<int, (int other, float distance, Vector2 at, float rise)> best = new();
        int span = Mathf.CeilToInt(radius / Reach);
        for (int i = 0; i < m_points.Length; i++)
        {
            Vector2 p = m_points[i].Flat;
            (int cx, int cz) = Cell(p, Reach);
            for (int dx = -span; dx <= span; dx++)
                for (int dz = -span; dz <= span; dz++)
                {
                    if (!m_cells.TryGetValue(Geometry2D.CellKey(cx + dx, cz + dz), out List<int>? cell)) continue;
                    foreach (int j in cell)
                    {
                        if (m_component[j] == m_component[i]) continue;
                        float d = (m_points[j].Flat - p).magnitude;
                        if (d > radius || best.TryGetValue(m_component[i], out var b) && b.distance <= d) continue;
                        best[m_component[i]] = (m_component[j], d, p, m_points[j].Height - m_points[i].Height);
                    }
                }
        }
        List<(int, int, float, Vector2, float)> list = new();
        foreach (KeyValuePair<int, (int other, float distance, Vector2 at, float rise)> kv in best)
            list.Add((kv.Key, kv.Value.other, kv.Value.distance, kv.Value.at, kv.Value.rise));
        list.Sort((a, b) => a.Item3.CompareTo(b.Item3));
        return list;
    }

    private bool TryParseRoute(string route, out int component)
    {
        component = -1;
        string prefix = Hash.ToString("x16") + ":";
        return route != null && route.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(route.Substring(prefix.Length), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out component)
            && component >= 0 && component < Components;
    }

    /// <summary>A point's route, and the road's heading across its neighbourhood (the main axis of its own component's walked
    /// points within <see cref="Reach"/>), with <paramref name="from"/> projected onto that line.</summary>
    private bool Describe(int index, Vector2 from, out string route, out Vector3 point, out Vector3 direction, out float width)
    {
        route = ""; point = direction = default; width = 0f;
        if (index < 0) return false;
        Point at = m_points[index];
        Vector2 centre = at.Flat;
        int component = m_component[index];
        List<Vector2> near = new();
        (int cx, int cz) = Cell(centre, Reach);
        float reachSquared = Reach * Reach;
        for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++)
            {
                if (!m_cells.TryGetValue(Geometry2D.CellKey(cx + dx, cz + dz), out List<int>? cell)) continue;
                foreach (int j in cell)
                    if (m_points[j].Walked && m_component[j] == component && (m_points[j].Flat - centre).sqrMagnitude <= reachSquared)
                        near.Add(m_points[j].Flat);
            }
        if (near.Count < 2) return false;
        float sumX = 0f, sumZ = 0f;
        foreach (Vector2 p in near) { sumX += p.x; sumZ += p.y; }
        Vector2 mean = new(sumX / near.Count, sumZ / near.Count);
        float xx = 0f, xz = 0f, zz = 0f;
        foreach (Vector2 p in near)
        {
            Vector2 d = p - mean;
            xx += d.x * d.x; xz += d.x * d.y; zz += d.y * d.y;
        }
        float angle = 0.5f * Mathf.Atan2(2f * xz, xx - zz);
        Vector2 axis = new(Mathf.Cos(angle), Mathf.Sin(angle));
        // Along the road no further than its own points reach: at a road's end the line runs on past it (into a river).
        float least = float.PositiveInfinity, most = float.NegativeInfinity;
        foreach (Vector2 p in near)
        {
            float along = Vector2.Dot(p - mean, axis);
            least = Mathf.Min(least, along); most = Mathf.Max(most, along);
        }
        Vector2 on = mean + axis * Mathf.Clamp(Vector2.Dot(from - mean, axis), least, most);
        route = RouteName(component);
        point = new Vector3(on.x, at.Height, on.y);
        direction = new Vector3(axis.x, 0f, axis.y);
        width = at.Width;
        return true;
    }

    private static int Nearest(Point[] points, Dictionary<long, List<int>> cells, float cellSize, Vector2 at, float radius, bool walkedOnly)
    {
        if (!(radius > 0f)) return -1;
        (int cx, int cz) = Cell(at, cellSize);
        int span = Mathf.CeilToInt(radius / cellSize);
        float best = radius * radius;
        int found = -1;
        for (int dx = -span; dx <= span; dx++)
            for (int dz = -span; dz <= span; dz++)
            {
                if (!cells.TryGetValue(Geometry2D.CellKey(cx + dx, cz + dz), out List<int>? cell)) continue;
                foreach (int i in cell)
                {
                    if (walkedOnly && !points[i].Walked) continue;
                    float d = (points[i].Flat - at).sqrMagnitude;
                    // Ties go to the lower index: the canonical order, the same on every peer.
                    if (d < best || (d == best && (found < 0 || i < found))) { best = d; found = i; }
                }
            }
        return found;
    }

    private long CellKey(Vector2 p) => CellKey(p, Reach);
    private static long CellKey(Vector2 p, float size) { (int x, int z) = Cell(p, size); return Geometry2D.CellKey(x, z); }
    private static (int, int) Cell(Vector2 p, float size) => (Mathf.FloorToInt(p.x / size), Mathf.FloorToInt(p.y / size));
    private static long ZoneKey(int x, int z) => Geometry2D.CellKey(x, z);
    private static int Cm(float metres) => Mathf.RoundToInt(metres / Centimetre);

    private static int Find(int[] parent, int i)
    {
        while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; }
        return i;
    }

    private static void Union(int[] parent, int a, int b)
    {
        int ra = Find(parent, a), rb = Find(parent, b);
        if (ra == rb) return;
        // The lower index is the root, so the labelling never depends on the order of the unions.
        if (ra < rb) parent[rb] = ra; else parent[ra] = rb;
    }

    private static byte[] Encode(int networkVersion, float reach, Point[] points, int[] component, IReadOnlyList<Access> access)
    {
        using MemoryStream stream = new();
        using (BinaryWriter writer = new(stream))
            WriteEncoded(writer, networkVersion, reach, points, component, access);
        return stream.ToArray();
    }

    private static long ComputeHash(int networkVersion, float reach, Point[] points, int[] component, IReadOnlyList<Access> access)
    {
        var h = new FnvHashWriter();
        h.WriteInt32(Magic);
        h.WriteInt32(FormatVersion);
        h.WriteInt32(networkVersion);
        h.WriteSingle(reach);
        h.WriteCount(points.Length);
        int x = 0, z = 0, ht = 0, w = 0;
        for (int i = 0; i < points.Length; i++)
        {
            Point p = points[i];
            h.WriteSigned(p.X - x); h.WriteSigned(p.Z - z); h.WriteSigned(p.H - ht); h.WriteSigned(p.W - w);
            x = p.X; z = p.Z; ht = p.H; w = p.W;
            h.WriteByte((byte)(p.Walked ? 1 : 0));
            h.WriteCount(component[i]);
        }
        h.WriteCount(access.Count);
        for (int i = 0; i < access.Count; i++)
        {
            Access a = access[i];
            h.WriteSigned(a.ZoneX); h.WriteSigned(a.ZoneZ); h.WriteCount(a.Point);
        }
        return h.Hash;
    }

    private static void WriteEncoded(BinaryWriter writer, int networkVersion, float reach, Point[] points, int[] component, IReadOnlyList<Access> access)
    {
        writer.Write(Magic);
        writer.Write(FormatVersion);
        writer.Write(networkVersion);
        writer.Write(reach);
        WriteCount(writer, points.Length);
        int x = 0, z = 0, h = 0, w = 0;
        for (int i = 0; i < points.Length; i++)
        {
            Point p = points[i];
            WriteSigned(writer, p.X - x); WriteSigned(writer, p.Z - z); WriteSigned(writer, p.H - h); WriteSigned(writer, p.W - w);
            x = p.X; z = p.Z; h = p.H; w = p.W;
            writer.Write((byte)(p.Walked ? 1 : 0));
            WriteCount(writer, component[i]);
        }
        WriteCount(writer, access.Count);
        foreach (Access a in access)
        {
            WriteSigned(writer, a.ZoneX); WriteSigned(writer, a.ZoneZ); WriteCount(writer, a.Point);
        }
    }

    /// <summary>Zero-allocation direct FNV-1a hasher matching <see cref="HashOf"/> over <see cref="WriteEncoded"/> byte-for-byte.</summary>
    private struct FnvHashWriter
    {
        private ulong m_hash;
        public FnvHashWriter() { m_hash = 14695981039346656037UL; }
        public long Hash => unchecked((long)m_hash);
        public void WriteByte(byte value) { unchecked { m_hash ^= value; m_hash *= 1099511628211UL; } }
        public void WriteInt32(int value)
        {
            uint u = (uint)value;
            WriteByte((byte)u); WriteByte((byte)(u >> 8)); WriteByte((byte)(u >> 16)); WriteByte((byte)(u >> 24));
        }
        public unsafe void WriteSingle(float value) => WriteInt32(*(int*)&value);
        public void WriteCount(int value) => WriteUnsigned((uint)value);
        public void WriteSigned(int value) => WriteUnsigned((uint)((value << 1) ^ (value >> 31)));
        private void WriteUnsigned(uint v)
        {
            while (v >= 0x80) { WriteByte((byte)(v | 0x80)); v >>= 7; }
            WriteByte((byte)v);
        }
    }

    private static void WriteCount(BinaryWriter writer, int value)
    {
        uint v = (uint)value;
        while (v >= 0x80) { writer.Write((byte)(v | 0x80)); v >>= 7; }
        writer.Write((byte)v);
    }

    private static int Count(BinaryReader reader)
    {
        uint value = 0;
        for (int shift = 0; shift < 35; shift += 7)
        {
            byte b = reader.ReadByte();
            value |= (uint)(b & 0x7f) << shift;
            if (b < 0x80)
            {
                if (value > MostItems) throw new InvalidDataException("A count is out of range.");
                return (int)value;
            }
        }
        throw new InvalidDataException("A count is too long.");
    }

    private static void WriteSigned(BinaryWriter writer, int value) => WriteUnsigned(writer, (uint)((value << 1) ^ (value >> 31)));

    private static void WriteUnsigned(BinaryWriter writer, uint v)
    {
        while (v >= 0x80) { writer.Write((byte)(v | 0x80)); v >>= 7; }
        writer.Write((byte)v);
    }

    private static int ReadSigned(BinaryReader reader)
    {
        uint value = 0;
        for (int shift = 0; shift < 35; shift += 7)
        {
            byte b = reader.ReadByte();
            value |= (uint)(b & 0x7f) << shift;
            if (b < 0x80) return (int)(value >> 1) ^ -(int)(value & 1);
        }
        throw new InvalidDataException("A number is too long.");
    }

    private static byte[] Compress(byte[] raw)
    {
        using MemoryStream stream = new();
        using (GZipStream zip = new(stream, CompressionMode.Compress, true)) zip.Write(raw, 0, raw.Length);
        return stream.ToArray();
    }

    private static byte[] Decompress(byte[] compressed)
    {
        using GZipStream zip = new(new MemoryStream(compressed), CompressionMode.Decompress);
        using MemoryStream raw = new();
        zip.CopyTo(raw);
        return raw.ToArray();
    }

    /// <summary>FNV-1a over the uncompressed bytes: compression output may differ between runtimes, the content does not.</summary>
    private static long HashOf(byte[] raw)
    {
        unchecked
        {
            ulong hash = 14695981039346656037UL;
            foreach (byte b in raw) { hash ^= b; hash *= 1099511628211UL; }
            return (long)hash;
        }
    }
}
