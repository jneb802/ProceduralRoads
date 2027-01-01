using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

public static partial class RoadSpatialGrid
{
    // A durable chain of content hashes BEFORE each append: parents[k] is the
    // version before append k+1, so a compiler stamped parents[k] carries
    // additions 1..k and is owed every point with addition > k. Original v1/v2
    // networks have no chain.
    private static List<int> s_appendParents = new();
    /// <summary>The zones each append of this session reaches beyond its road points (its committed scope: the zones its
    /// structures put pieces in, ManualRoads.ZonesReached; those it released and its walks on to Locations' entrances,
    /// <see cref="AppendReaches"/>), by its addition number. Not saved: a reload bakes every zone
    /// with roads or structures again (ServerTerrainBake), and the clearing each zone owes is saved with it
    /// (VegetationClearing.ClearedThrough).</summary>
    private static Dictionary<int, HashSet<Vector2s>> s_appendReach = new();
    /// <summary>The grid cells holding a point each append of this session brought or raised, by its addition number: where the points
    /// added since are looked for (<see cref="CellsSince"/>). Not saved.</summary>
    private static readonly Dictionary<int, HashSet<Vector2i>> s_appendCells = new();

    /// <summary>The cells any point an append after the first <paramref name="after"/> brought or raised stands in: those appends' own
    /// (<see cref="s_appendCells"/>) where every one of them is this session's, else every cell. Under the grid's lock.</summary>
    private static IEnumerable<KeyValuePair<Vector2i, RoadPoint[]>> CellsSince(int after)
    {
        if (after < 0 || after >= s_appendParents.Count) return m_roadPoints;
        var own = new HashSet<Vector2i>();
        for (int addition = after + 1; addition <= s_appendParents.Count; addition++)
        {
            if (!s_appendCells.TryGetValue(addition, out var cells)) return m_roadPoints;
            own.UnionWith(cells);
        }
        var since = new List<KeyValuePair<Vector2i, RoadPoint[]>>(own.Count);
        foreach (Vector2i cell in own)
            if (m_roadPoints.TryGetValue(cell, out var points)) since.Add(new KeyValuePair<Vector2i, RoadPoint[]>(cell, points));
        return since;
    }

    /// <summary>The points this thread sees that an append after the first <paramref name="after"/> brought or raised (-1: every
    /// point), as <see cref="SnapshotAllRoadPoints"/> lists them.</summary>
    internal static List<RoadPoint> PointsSince(int after)
    {
        if (after < 0) return SnapshotAllRoadPoints();
        CrossIslandReads.View view = CrossIslandReads.Capture();
        var since = new List<RoadPoint>();
        m_roadCacheLock.EnterReadLock();
        try
        {
            foreach (var cell in CellsSince(after))
            {
#if ROADS_TESTS
                System.Threading.Interlocked.Add(ref PointsCountedForTests, cell.Value.Length);
#endif
                foreach (RoadPoint rp in cell.Value) if (rp.addition > after && view.Sees(rp.island)) since.Add(rp);
            }
        }
        finally { m_roadCacheLock.ExitReadLock(); }
        return since;
    }

    /// <summary>Addition ordinals emitted by <see cref="CommitRevert"/> so <see cref="ZoneRevertedSince"/> marks
    /// affected zones stale for terrain restoration even when no new road points were added.</summary>
    private static readonly HashSet<int> s_revertAdditions = new();

    /// <summary>Whether any revert commit after <paramref name="older"/> touched <paramref name="zone"/>.</summary>
    internal static bool ZoneRevertedSince(Vector2s zone, int older)
    {
        if (older == RoadNetworkVersion) return false;
        m_roadCacheLock.EnterReadLock();
        try
        {
            if (s_revertAdditions.Count == 0) return false;
            int after = older == 0 ? -1 : s_appendParents.IndexOf(older);
            if (after < 0) return false;
            foreach (int rev in s_revertAdditions)
                if (rev > after && s_appendReach.TryGetValue(rev, out HashSet<Vector2s>? zones) && zones.Contains(zone))
                    return true;
            return false;
        }
        finally { m_roadCacheLock.ExitReadLock(); }
    }

    /// <summary>Raw grid delta captured by <see cref="PublishAppend"/> once committed without rollback.</summary>
    internal sealed class AppendDelta
    {
        public readonly int ParentVersion;
        public readonly int PostVersion;
        public readonly int AdditionIndex;
        public readonly float AddedLength;
        public readonly List<CellPointEntry> AddedCellPoints;
        public readonly List<RaisedPointEntry> RaisedPoints;
        public readonly HashSet<Vector2s> ReachedZones;
        public AppendDelta(int parentVersion, int postVersion, int additionIndex, float addedLength,
            List<CellPointEntry> addedCellPoints, List<RaisedPointEntry> raisedPoints, HashSet<Vector2s> reachedZones)
        {
            ParentVersion = parentVersion; PostVersion = postVersion; AdditionIndex = additionIndex;
            AddedLength = addedLength; AddedCellPoints = addedCellPoints; RaisedPoints = raisedPoints; ReachedZones = reachedZones;
        }
    }

    /// <summary>Outcome of <see cref="CommitRevert"/> for <see cref="RoadNetworkCommitLog.TryRevertCommit"/>.</summary>
    internal sealed class RevertGridResult
    {
        public readonly int ParentVersion;
        public readonly int PostVersion;
        public readonly int AdditionIndex;
        public readonly List<CellPointEntry> RemovedPoints;
        public readonly List<RaisedPointEntry> RestoredRaises;
        public RevertGridResult(int parentVersion, int postVersion, int additionIndex,
            List<CellPointEntry> removedPoints, List<RaisedPointEntry> restoredRaises)
        {
            ParentVersion = parentVersion; PostVersion = postVersion; AdditionIndex = additionIndex;
            RemovedPoints = removedPoints; RestoredRaises = restoredRaises;
        }
    }
#if ROADS_TESTS
    internal static Action? BeforeAppendTransaction;
    internal static Action? AfterAppendPublication;
    /// <summary>The network given <paramref name="count"/> appends, each a parent of the version as it is: a test at the limit.</summary>
    internal static void FillAppendsForTests(int count)
    {
        m_roadCacheLock.EnterWriteLock();
        try { s_appendParents = new List<int>(System.Linq.Enumerable.Repeat(RoadNetworkVersion, count)); }
        finally { m_roadCacheLock.ExitWriteLock(); }
    }
#endif
    public static int AppendCount
    {
        get
        {
            m_roadCacheLock.EnterReadLock();
            try { return s_appendParents.Count; }
            finally { m_roadCacheLock.ExitReadLock(); }
        }
    }

    /// <summary>How many appends the network had at <paramref name="version"/>: <see cref="AppendCount"/> for the network as it
    /// is, k for the version before append k+1, -1 for a version that is not this network's (another network, or none).</summary>
    public static int AppendsCarriedBy(int version)
    {
        if (version == 0) return -1;
        m_roadCacheLock.EnterReadLock();
        try
        {
            if (version == RoadNetworkVersion) return s_appendParents.Count;
            return s_appendParents.IndexOf(version);
        }
        finally { m_roadCacheLock.ExitReadLock(); }
    }

    /// <summary>The network's version before its addition <paramref name="addition"/> (from 1); 0 where it has none such.</summary>
    internal static int VersionBefore(int addition)
    {
        if (addition <= 0) return 0;
        m_roadCacheLock.EnterReadLock();
        try { return addition <= s_appendParents.Count ? s_appendParents[addition - 1] : 0; }
        finally { m_roadCacheLock.ExitReadLock(); }
    }

    public static List<RoadPoint> PendingPoints(List<RoadPoint> points, int appliedVersion)
    {
        if (appliedVersion != 0 && appliedVersion == RoadNetworkVersion) return new List<RoadPoint>();
        int parent;
        if (appliedVersion == 0) parent = -1;
        else
        {
            m_roadCacheLock.EnterReadLock();
            try { parent = s_appendParents.IndexOf(appliedVersion); }
            finally { m_roadCacheLock.ExitReadLock(); }
        }
        if (parent < 0) return points; // A fresh compiler, or an explicit full regeneration.
        return points.FindAll(p => p.addition > parent);
    }

    /// <summary>
    /// The zones the appends since <paramref name="older"/> owe work, when the network in memory is <paramref name="older"/>
    /// with appends (null when it is another network): the zones whose road points changed, the zones whose vegetation their
    /// roads reach (RoadClearAreaManager.ZonesReached: a tree or log of a zone next to the road, over it), and the zones the
    /// appends' committed scope reaches (their structures' pieces, <see cref="CommitAppend"/>'s reached). The one owner of an
    /// append's affected zones: the server bake queues them, the clearing record owes them (VegetationClearing.AppendPublished), the live
    /// rock pass looks at those near them again (RoadRockPolicy.StillFinished). Made once per pair of versions, from the appends' own cells
    /// where they are this session's, and given to every reader.
    /// </summary>
    public static ZoneSet? ZonesChangedSince(int older)
    {
        if (older == 0) return null;
        if (older == RoadNetworkVersion) return ZoneSet.None;
        int after;
        int now;
        m_roadCacheLock.EnterReadLock();
        try
        {
            now = RoadNetworkVersion;
            if (older == now) return ZoneSet.None;
            after = s_appendParents.IndexOf(older);
        }
        finally { m_roadCacheLock.ExitReadLock(); }
        if (after < 0) return null;
        lock (s_changedSince) if (s_changedAt == now && s_changedSince.TryGetValue(older, out var known)) return known;
#if ROADS_TESTS
        ScopesMadeForTests++;
#endif
        HashSet<Vector2s> zones = GetZonesWithRoadPoints(after);
        zones.UnionWith(RoadClearAreaManager.ZonesReached(after));
        m_roadCacheLock.EnterReadLock();
        try
        {
            foreach (var reach in s_appendReach)
                if (reach.Key > after) zones.UnionWith(reach.Value);
        }
        finally { m_roadCacheLock.ExitReadLock(); }
        lock (s_changedSince)
        {
            if (s_changedAt != now) { s_changedSince.Clear(); s_changedAt = now; }
            return s_changedSince[older] = new ZoneSet(zones);
        }
    }

    /// <summary>A set of zones many readers share: read, never changed.</summary>
    public sealed class ZoneSet : IReadOnlyCollection<Vector2s>
    {
        internal static readonly ZoneSet None = new(new HashSet<Vector2s>());
        private readonly HashSet<Vector2s> m_zones;
        internal ZoneSet(HashSet<Vector2s> zones) => m_zones = zones;
        public int Count => m_zones.Count;
        public bool Contains(Vector2s zone) => m_zones.Contains(zone);
        public IEnumerator<Vector2s> GetEnumerator() => m_zones.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>What <see cref="ZonesChangedSince"/> made for the network at <see cref="s_changedAt"/>, by the older version. Under its
    /// own lock; forgotten (<see cref="ForgetChanged"/>) where a scope or the points change under one version.</summary>
    private static readonly Dictionary<int, ZoneSet> s_changedSince = new();
    private static int s_changedAt;
#if ROADS_TESTS
    /// <summary>How many times <see cref="ZonesChangedSince"/> went over the network.</summary>
    internal static int ScopesMadeForTests;
#endif

    private static void ForgetChanged() { lock (s_changedSince) { s_changedSince.Clear(); s_changedAt = 0; } }

    /// <summary>The last append reaches <paramref name="zones"/> too: what it builds and records once its points are in (the structures it
    /// released, the walks on to Locations' entrances; RoadNetworkGenerator.AppendManualRoad), before its publication is announced.</summary>
    internal static void AppendReaches(IEnumerable<Vector2s> zones)
    {
        m_roadCacheLock.EnterWriteLock();
        try
        {
            if (!s_appendReach.TryGetValue(s_appendParents.Count, out var reach)) s_appendReach[s_appendParents.Count] = reach = new HashSet<Vector2s>();
            reach.UnionWith(zones);
        }
        finally { m_roadCacheLock.ExitWriteLock(); }
        ForgetChanged();
    }


    /// <summary>Whether the appends since <paramref name="older"/> owe the zone work (as <see cref="ZonesChangedSince"/> reads
    /// it): for a version that is not this network's, whether it holds any road point.</summary>
    public static bool ZoneChangedSince(Vector2s zone, int older)
    {
        if (older == RoadNetworkVersion) return false;
        lock (s_changedSince) if (s_changedAt == RoadNetworkVersion && s_changedSince.TryGetValue(older, out var known)) return known.Contains(zone);
        int after;
        m_roadCacheLock.EnterReadLock();
        try
        {
            after = older == 0 ? -1 : s_appendParents.IndexOf(older);
            if (after >= 0)
                foreach (var reach in s_appendReach)
                    if (reach.Key > after && reach.Value.Contains(zone)) return true;
        }
        finally { m_roadCacheLock.ExitReadLock(); }
        return PendingPoints(GetRoadPointsInZone(zone), older).Count > 0 || RoadClearAreaManager.Reaches(zone, after);
    }

    /// <summary>The stored network's walked points <paramref name="allowed"/> picks, each once, sorted by x then z: the map's
    /// enumeration order depends on how it grew (a network generated on several workers and the same network read from its save
    /// differ), so a reader that samples them by index (road_connect's hints) asks the same of the same network.</summary>
    public static List<Vector2> RoadTargets(Func<Vector2, bool> allowed)
    {
        var seen = new HashSet<Vector2>();
        var result = new List<Vector2>();
        CrossIslandReads.View view = CrossIslandReads.Capture();
        m_roadCacheLock.EnterReadLock();
        try
        {
            foreach (var cell in m_roadPoints.Values)
                foreach (var point in cell)
                    if (point.Walked && view.Sees(point.island) && seen.Add(point.p) && allowed(point.p)) result.Add(point.p);
        }
        finally { m_roadCacheLock.ExitReadLock(); }
        result.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
        return result;
    }

    /// <summary>Whether <paramref name="allowed"/> picks any point of <see cref="RoadTargets"/>: asked of them one by one, until the first.</summary>
    internal static bool AnyRoadTarget(Func<Vector2, bool> allowed)
    {
        CrossIslandReads.View view = CrossIslandReads.Capture();
        m_roadCacheLock.EnterReadLock();
        try
        {
            foreach (var cell in m_roadPoints.Values)
                foreach (var point in cell)
                    if (point.Walked && view.Sees(point.island) && allowed(point.p)) return true;
            return false;
        }
        finally { m_roadCacheLock.ExitReadLock(); }
    }

    /// <summary>Plan first; publish the union once. Old arrays are retained until
    /// the new dictionary is complete, so an allocation failure cannot publish half a route. A road's earthwork goes in the
    /// same append, published with it or not at all: its staircases' and structures' cuts (<paramref name="cuts"/>, each
    /// group cut-only points reaching its width/2) and the other roads it raises (<paramref name="raised"/>,
    /// <see cref="SetRoadHeights"/>). <paramref name="reached"/>: the append's committed scope, every zone it owes work
    /// (ManualRoads.ZonesReached), published with it (<see cref="ZonesChangedSince"/>). Returns the metres it added to the
    /// network's committed length, for the road's laid record (<see cref="RecordLaid"/>). <paramref name="built"/>: what the
    /// append builds and records on the network as it stands with it (a manual road's structures and records, given the metres added; RoadNetworkGenerator.AppendManualRoad), run
    /// once it is in and before its publication is announced (VegetationClearing.AppendPublished); a throw there takes the
    /// append back whole (<see cref="PublishAppend"/>) and is thrown on: the road is stored with its structures or not at all.</summary>
    public static float CommitAppend(IReadOnlyList<PlannedPath> plans, int expectedVersion, bool intoLocation = false,
        IReadOnlyList<(IReadOnlyList<Vector3> at, float width)>? cuts = null,
        IReadOnlyList<(RoadPoint at, float to)>? raised = null, IReadOnlyList<PlannedPath>? intoLocationPlans = null,
        IEnumerable<Vector2s>? reached = null, Action<float>? built = null) =>
        CommitAppendTracked(plans, expectedVersion, intoLocation, cuts, raised, intoLocationPlans, reached, built,
            onCommitted: null, recordCommit: true);

    internal static float CommitAppendTracked(IReadOnlyList<PlannedPath> plans, int expectedVersion, bool intoLocation = false,
        IReadOnlyList<(IReadOnlyList<Vector3> at, float width)>? cuts = null,
        IReadOnlyList<(RoadPoint at, float to)>? raised = null, IReadOnlyList<PlannedPath>? intoLocationPlans = null,
        IEnumerable<Vector2s>? reached = null, Action<float>? built = null,
        Action<AppendDelta>? onCommitted = null, bool recordCommit = true, VersionAhead? ahead = null)
    {
        float committed = 0f;
        PublishAppend(expectedVersion, plans.Count == 0 ? "No road plans to commit." : null, (addition, newPoints) =>
        {
            float? length = AppendedPoints(newPoints, addition, plans, intoLocation, cuts, intoLocationPlans);
            committed = length!.Value;
            return length;
        }, raised, reached, built == null ? null : () => built(committed), onCommitted, recordCommit, ahead);
        return committed;
    }

    /// <summary>The points an append files (<see cref="CommitAppend"/>), into <paramref name="newPoints"/>; the metres it adds.</summary>
    private static float? AppendedPoints(Dictionary<Vector2i, List<RoadPoint>> newPoints, int addition, IReadOnlyList<PlannedPath> plans, bool intoLocation,
        IReadOnlyList<(IReadOnlyList<Vector3> at, float width)>? cuts, IReadOnlyList<PlannedPath>? intoLocationPlans)
    {
        float? length = 0f;
        foreach (var plan in plans)
        {
            length=AddCommittedLength(length,plan.TotalLength);
            AddPlan(newPoints, plan, addition, intoLocation);
        }
        // Into a location's location, as generation stores a way onto its landing (RoadSpatialGrid.CommitRoad, intoLocation).
        if (intoLocationPlans != null)
            foreach (var plan in intoLocationPlans)
            {
                length=AddCommittedLength(length,plan.TotalLength);
                AddPlan(newPoints, plan, addition, true);
            }
        if (cuts != null)
            foreach (var (at, width) in cuts)
                foreach (Vector3 c in at)
                    AddRoadPoint(newPoints, new Vector2(c.x, c.z), width, c.y, paintOnly: false, addition, cutOnly: true);
        return length;
    }

    /// <summary>The cells of <paramref name="map"/> with <paramref name="newPoints"/> filed among them.</summary>
    private static ConcurrentDictionary<Vector2i, RoadPoint[]> With(ConcurrentDictionary<Vector2i, RoadPoint[]> map, Dictionary<Vector2i, List<RoadPoint>> newPoints)
    {
        var combined = NewCells(map);
        foreach (var cell in newPoints)
        {
            var points = combined.TryGetValue(cell.Key, out var old) ? new List<RoadPoint>(old) : new List<RoadPoint>();
            points.AddRange(cell.Value); combined[cell.Key] = points.ToArray();
        }
        return combined;
    }

    /// <summary>The version the network's points alone will give with one append on it (<see cref="WorkOutVersion"/>): good for that append alone, told by
    /// the network it is on and every point it files or raises (<see cref="Holds"/>).</summary>
    internal sealed class VersionAhead
    {
        internal readonly int OfPoints;
        private readonly int m_parent, m_addition;
        private readonly ulong m_points;
        internal VersionAhead(int ofPoints, int parent, int addition, ulong points) => (OfPoints, m_parent, m_addition, m_points) = (ofPoints, parent, addition, points);
        internal bool Holds(int parent, int addition, ulong points) => parent == m_parent && addition == m_addition && points == m_points;
    }

    /// <summary>A mark of the points an append files and raises, bit for bit, in canonical order.</summary>
    private static ulong MarkOf(Dictionary<Vector2i, List<RoadPoint>> newPoints, IReadOnlyList<(RoadPoint at, float to)>? raised)
    {
        ulong mark = 14695981039346656037UL;
        void Take(float value) { unchecked { mark = (mark ^ (uint)TerrainFingerprint.Bits(value)) * 1099511628211UL; } }
        void Point(RoadPoint rp) { Take(rp.p.x); Take(rp.p.y); Take(rp.w); Take(rp.h); Take(rp.Kind); Take(rp.savedLocation.x); Take(rp.savedLocation.y); }
        var keys = new List<Vector2i>(newPoints.Keys);
        keys.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
        foreach (Vector2i key in keys)
        {
            Take(key.x);
            Take(key.y);
            foreach (RoadPoint rp in newPoints[key]) Point(rp);
        }
        if (raised != null) foreach (var (at, to) in raised) { Point(at); Take(to); }
        return mark;
    }

    /// <summary>What the network's points alone give as its version after <see cref="CommitAppend"/> of the same road, worked out from the network as it stands,
    /// on any thread: the hash reads every stored point, whatever the road's length. Null where the network is no longer
    /// <paramref name="expectedVersion"/>.</summary>
    internal static VersionAhead? WorkOutVersion(IReadOnlyList<PlannedPath> plans, int expectedVersion, IReadOnlyList<(IReadOnlyList<Vector3> at, float width)>? cuts,
        IReadOnlyList<(RoadPoint at, float to)>? raised, IReadOnlyList<PlannedPath>? intoLocationPlans)
    {
        int worldSeed = WorldGenerator.instance?.GetSeed() ?? 0;
        ConcurrentDictionary<Vector2i, RoadPoint[]> map;
        List<int> parents;
        // The cells are copied under the lock and read after: a cell's array is replaced, never edited.
        m_roadCacheLock.EnterReadLock();
        try
        {
            if (RoadNetworkVersion != expectedVersion) return null;
            map = NewCells(m_roadPoints);
            parents = new List<int>(s_appendParents) { expectedVersion };
        }
        finally { m_roadCacheLock.ExitReadLock(); }
        var newPoints = new Dictionary<Vector2i, List<RoadPoint>>();
        AppendedPoints(newPoints, parents.Count, plans, false, cuts, intoLocationPlans);
        var combined = With(map, newPoints);
        if (raised != null && raised.Count > 0) RaiseBy(combined, new Raises(raised), parents.Count, new List<RaisedPointEntry>());
        return new VersionAhead(ComputeRoadNetworkVersion(combined, worldSeed), expectedVersion, parents.Count, MarkOf(newPoints, raised));
    }

    /// <summary>
    /// Add a staircase's earthwork as one append: a cut-only point per cut
    /// (x, z, the height to lower the ground to), reaching <paramref name="width"/>/2.
    /// The road terrain writer lowers the ground at them as their zones load,
    /// like any appended road, and on a dedicated server through the bake.
    /// An empty list commits nothing and leaves the version as it is.
    /// </summary>
    public static void CommitAppendCuts(IReadOnlyList<Vector3> cuts, float width, int expectedVersion)
    {
        if (cuts.Count == 0)
        {
            // Checked as any append is, but nothing is published.
            m_roadCacheLock.EnterReadLock();
            try { CheckAppend(expectedVersion); }
            finally { m_roadCacheLock.ExitReadLock(); }
            return;
        }
        PublishAppend(expectedVersion, null, (addition, newPoints) =>
        {
            foreach (Vector3 c in cuts)
                AddRoadPoint(newPoints, new Vector2(c.x, c.z), width, c.y, paintOnly: false, addition, cutOnly: true);
            return 0f;
        });
    }

    /// <summary>
    /// Island <paramref name="tag"/>'s publish as one append (staged generation): the island built while the game
    /// played, its work just shown (CrossIslandReads.Show), joins the network as a manual road does, never as a new network.
    /// Under the grid's write lock its points become the next append's (their addition, so a terrain compiler stamped before
    /// owes them and nothing else; they were hidden until now, so nothing stamped them), the version before is the chain's
    /// parent, <paramref name="reached"/> (the zones its structures reach) is the append's committed scope, and the version is
    /// computed once: <see cref="ZonesChangedSince"/> of the version before is the island's zones alone, the bake's append
    /// branch. The clearing record moves with it (VegetationClearing.AppendPublished). An island that laid no point appends
    /// nothing and leaves the version as it is. Main thread, after the show. Returns whether it appended.
    /// </summary>
    internal static bool AppendIsland(int tag, IEnumerable<Vector2s> reached,
        IReadOnlyList<(Vector2 Point, string Label)>? addedStartPoints = null, float addedLength = 0f)
    {
        if (tag <= 0 || CrossIslandReads.IsHidden(tag)) throw new InvalidOperationException($"island {tag} is not a shown island");
        int worldSeed = WorldGenerator.instance?.GetSeed() ?? 0;
        int parent, postVersion, addition;
        var addedEntries = new List<CellPointEntry>();
        var reachedZones = new HashSet<Vector2s>(reached);
        var changed = new HashSet<Vector2s>(reachedZones);
        RoadNetworkGenerator.IslandNetworkChanged();
        m_roadCacheLock.EnterWriteLock();
        try
        {
            parent = RoadNetworkVersion;
            addition = s_appendParents.Count + 1;
            var restamped = new List<KeyValuePair<Vector2i, RoadPoint[]>>();
            foreach (var cell in m_roadPoints)
            {
                RoadPoint[]? copy = null;
                for (int i = 0; i < cell.Value.Length; i++)
                    if (cell.Value[i].island == tag)
                    {
                        copy ??= (RoadPoint[])cell.Value.Clone();
                        copy[i].addition = addition;
                        addedEntries.Add(new CellPointEntry(cell.Key, copy[i]));
                    }
                if (copy != null) restamped.Add(new KeyValuePair<Vector2i, RoadPoint[]>(cell.Key, copy));
            }
            if (restamped.Count == 0) return false;
            // The load refuses a network past the limit (its append block), so an island past it cannot join the network: it
            // fails before anything changes (RoadNetworkGenerator.PublishStagedIsland forgets it), as a manual road is refused.
            if (s_appendParents.Count >= ManualRoadDraft.MaxAppends)
                throw new InvalidOperationException($"The network holds the most appends a saved network may ({ManualRoadDraft.MaxAppends}); island {tag} cannot join it.");
            // Cells are replaced, never edited: a reader holding a cell's array holds it as it was.
            foreach (var cell in restamped) { m_roadPoints[cell.Key] = cell.Value; changed.Add(ZoneOf(cell.Key)); }
            var nextParents = new List<int>(s_appendParents) { parent };
            s_appendParents = nextParents;
            s_appendReach[addition] = reachedZones;
            s_appendCells[addition] = new HashSet<Vector2i>(restamped.ConvertAll(cell => cell.Key));
            postVersion = ComputeRoadNetworkVersion(m_roadPoints, worldSeed, nextParents);
            RoadNetworkVersion = postVersion;
        }
        finally { m_roadCacheLock.ExitWriteLock(); }
        StructureGround.ChangedIn(changed);
        RoadNetworkCommitLog.Record(new NetworkDeltaCommit
        {
            ParentVersion = parent,
            PostVersion = postVersion,
            AdditionIndex = addition,
            Kind = CommitKind.StagedIsland,
            Label = $"Staged island {tag}",
            AddedLength = addedLength,
            AddedCellPoints = addedEntries,
            AddedStartPoints = addedStartPoints != null ? new List<(Vector2, string)>(addedStartPoints) : new List<(Vector2, string)>(),
            ReachedZones = new HashSet<Vector2s>(reachedZones),
        });
        RoadClearAreaManager.ClearCache();
        VegetationClearing.AppendPublished(parent);
        return true;
    }

    /// <summary>The committed length without <paramref name="gone"/> of it: none where no point is left, whatever a sum of lengths leaves of
    /// their difference.</summary>
    private static float? LengthLeft(float? length, float gone, int points) =>
        points == 0 ? 0f : length is float known ? Math.Max(0f, known - gone) : (float?)null;

    /// <summary>The zone a cell of the grid stands in.</summary>
    private static Vector2s ZoneOf(Vector2i cell) => ZoneSystem.GetZone(new Vector3(cell.x * GridSize, 0f, cell.y * GridSize));

    // Caller holds the grid lock.
    private static void CheckAppend(int expectedVersion)
    {
        if (RoadNetworkVersion != expectedVersion) throw new InvalidOperationException("The road network changed; plan the road again.");
        if (s_appendParents.Count >= ManualRoadDraft.MaxAppends) throw new InvalidOperationException("Manual road limit reached for this network.");
    }

    /// <summary>One append transaction: its points built and the union, statistics and version published
    /// together under the grid's write lock. Then what it builds on the network as it stands with it (<paramref name="built"/>);
    /// a throw there puts the grid back as it was before the append, under the same lock, before the clearing record or anything
    /// else is told of it (<see cref="TakeBack"/>), and is thrown on.</summary>
    private static void PublishAppend(int expectedVersion, string? empty,
        Func<int, Dictionary<Vector2i, List<RoadPoint>>, float?> build, IReadOnlyList<(RoadPoint at, float to)>? raised = null,
        IEnumerable<Vector2s>? reached = null, Action? built = null,
        Action<AppendDelta>? onCommitted = null, bool recordCommit = true, VersionAhead? ahead = null)
    {
        Before? before = null;
        // Where it changes what structures are laid on (StructureGround.ChangedIn): the cells its points are filed in, those it raises
        // and the zones its structures reach.
        var changed = reached != null ? new HashSet<Vector2s>(reached) : new HashSet<Vector2s>();
        AppendDelta? delta = null;
        int worldSeed=WorldGenerator.instance?.GetSeed() ?? 0;
        RoadNetworkGenerator.IslandNetworkChanged();
#if ROADS_TESTS
        BeforeAppendTransaction?.Invoke();
#endif
        m_roadCacheLock.EnterWriteLock();
        try
        {
            CheckAppend(expectedVersion);
            if (empty != null) throw new ArgumentException(empty);
            int addition = s_appendParents.Count + 1;
            var newPoints = new Dictionary<Vector2i, List<RoadPoint>>();
            float? length = build(addition, newPoints);
            float narrowest = s_narrowestFiled, widest = s_widestFit;
            NoteFiled(newPoints);
            foreach (Vector2i cell in newPoints.Keys) changed.Add(ZoneOf(cell));
            if (raised != null) foreach (var (at, _) in raised) changed.Add(ZoneOf(GetRoadGrid(at.p.x, at.p.y)));
            var combined = With(m_roadPoints, newPoints);
            var addedEntries = new List<CellPointEntry>();
            foreach (var cell in newPoints)
                foreach (RoadPoint rp in cell.Value) addedEntries.Add(new CellPointEntry(cell.Key, rp));
            var raisedEntries = new List<RaisedPointEntry>();
            var cells = new HashSet<Vector2i>(newPoints.Keys);
            if (raised != null && raised.Count > 0)
            {
                var raises = new Raises(raised);
                RaiseBy(combined, raises, addition, raisedEntries);
                cells.UnionWith(raises.Cells);
                ReconcileSelfRaises(addedEntries, raisedEntries, addition);
            }
            int added=0;
            foreach(var points in newPoints.Values) added=checked(added+points.Count);
            int total=checked(m_storedPointRecords+added);
            float? nextLength=AddCommittedLength(m_committedPathLength,length);
            var parents=new List<int>(s_appendParents) {expectedVersion};
            int nextVersion = ahead != null && ahead.Holds(expectedVersion, addition, MarkOf(newPoints, raised))
                ? ahead.OfPoints : ComputeRoadNetworkVersion(combined, worldSeed);
            // A road added again after its undo is the same but for the last bit of its first point's height, so that the network with it
            // is not the one before, neither here nor in a build that has a version from the points alone.
            while (parents.Contains(nextVersion) && LiftFirst(combined, addedEntries, addition)) nextVersion = ComputeRoadNetworkVersion(combined, worldSeed);
            nextVersion = Unrepeated(nextVersion, parents);
            // The arrays a cell held are never changed in place (Raise copies), so the map before is the network before.
            if (built != null)
                before = new Before(addition, m_roadPoints, s_appendParents, m_storedPointRecords, m_committedPathLength,
                    s_cellsWithRoads, m_initialized, RoadNetworkVersion, narrowest, widest);
            s_appendParents=parents;
            // One set with the commit's: what its structures add as they are built (AppendReaches) is undone with it.
            var reachedSet = reached != null ? new HashSet<Vector2s>(reached) : DeriveReachedZones(addedEntries, raisedEntries);
            if (reached != null) s_appendReach[addition] = reachedSet;
            s_appendCells[addition] = cells;
            m_roadPoints = combined;
            m_storedPointRecords=total; m_committedPathLength=nextLength;
            s_cellsWithRoads = combined.Count; m_initialized = true;
            RoadNetworkVersion=nextVersion;
            delta = new AppendDelta(expectedVersion, nextVersion, addition, length ?? 0f, addedEntries, raisedEntries, reachedSet);
        }
        finally { m_roadCacheLock.ExitWriteLock(); }
        StructureGround.ChangedIn(changed);
        if (before != null)
        {
            try { built!(); }
            catch
            {
                TakeBack(before);
                StructureGround.ChangedIn(changed);
                throw;
            }
            StructureGround.ChangedIn(changed); // its structures stand among those near them
        }
        if (delta != null)
        {
            onCommitted?.Invoke(delta);
            if (recordCommit)
            {
                RoadNetworkCommitLog.Record(new NetworkDeltaCommit
                {
                    ParentVersion = delta.ParentVersion,
                    PostVersion = delta.PostVersion,
                    AdditionIndex = delta.AdditionIndex,
                    Kind = CommitKind.ManualRoad,
                    Label = $"Manual road {delta.AdditionIndex}",
                    AddedLength = delta.AddedLength,
                    AddedCellPoints = delta.AddedCellPoints,
                    RaisedPoints = delta.RaisedPoints,
                    ReachedZones = delta.ReachedZones,
                });
            }
        }
        // The clearing record moves with the network at once, before any bake or save reads it.
        RoadClearAreaManager.ClearCache();
        VegetationClearing.AppendPublished(expectedVersion);
#if ROADS_TESTS
        AfterAppendPublication?.Invoke();
#endif
    }

    private static HashSet<Vector2s> DeriveReachedZones(List<CellPointEntry> added, List<RaisedPointEntry> raised)
    {
        var zones = new HashSet<Vector2s>();
        foreach (CellPointEntry e in added) ManualRoads.ReachedBy(e.Point.p, e.Point.w, zones);
        foreach (RaisedPointEntry r in raised) ManualRoads.ReachedBy(r.Position, RoadConstants.RoadWidth, zones);
        return zones;
    }

    /// <summary>
    /// Atomically reverts a prior manual road commit's points and height raises on the server grid, emitting a
    /// monotonic forward <see cref="RoadNetworkVersion"/> (never recycling an earlier version hash) so terrain compilers
    /// and live clients update cleanly. An append like any other, whose scope (<see cref="ZonesChangedSince"/>) is the reverted one's.
    /// </summary>
    internal static bool CommitRevert(IReadOnlyList<CellPointEntry> addedToRemove, IReadOnlyList<RaisedPointEntry> raisesToUndo,
        int targetAddition, float targetLength, IReadOnlyCollection<Vector2s> reachedZones,
        out RevertGridResult result, out string error)
    {
        result = null!;
        error = "";
        int worldSeed = WorldGenerator.instance?.GetSeed() ?? 0;
        RoadNetworkGenerator.IslandNetworkChanged();
        m_roadCacheLock.EnterWriteLock();
        try
        {
            if (s_appendParents.Count >= ManualRoadDraft.MaxAppends)
            {
                error = $"Append history limit reached ({ManualRoadDraft.MaxAppends}); cannot record revert.";
                return false;
            }
            int parentVersion = RoadNetworkVersion;
            int revertAddition = s_appendParents.Count + 1;
            var combined = NewCells(m_roadPoints);

            // 1. Remove the target commit's added cell points (and drop cells that become empty so ComputeRoadNetworkVersion agrees).
            var removedActual = new List<CellPointEntry>(addedToRemove.Count);
            var byCell = new Dictionary<Vector2i, List<RoadPoint>>();
            foreach (CellPointEntry e in addedToRemove)
            {
                if (!byCell.TryGetValue(e.Cell, out var list)) byCell[e.Cell] = list = new List<RoadPoint>();
                list.Add(e.Point);
            }
            foreach (var kv in byCell)
            {
                if (!combined.TryGetValue(kv.Key, out RoadPoint[]? existing)) continue;
                var kept = new List<RoadPoint>(existing);
                foreach (RoadPoint target in kv.Value)
                {
                    int idx = FindMatchingPoint(kept, target, matchAddition: targetAddition);
                    if (idx >= 0)
                    {
                        removedActual.Add(new CellPointEntry(kv.Key, kept[idx]));
                        kept.RemoveAt(idx);
                    }
                }
                if (kept.Count == 0) combined.TryRemove(kv.Key, out _);
                else if (kept.Count != existing.Length) combined[kv.Key] = kept.ToArray();
            }

            // 2. Restore any pre-existing points raised by the target commit back to exact (OldHeight, OldAddition).
            var restoredRaises = new List<RaisedPointEntry>(raisesToUndo.Count);
            for (int i = raisesToUndo.Count - 1; i >= 0; i--)
            {
                RaisedPointEntry r = raisesToUndo[i];
                if (r.OldAddition == targetAddition) continue;
                if (!combined.TryGetValue(r.Cell, out RoadPoint[]? existing)) continue;
                int idx = FindRaisedPoint(existing, r.Position, r.NewHeight, r.NewAddition);
                if (idx < 0) continue;
                RoadPoint[] copy = (RoadPoint[])existing.Clone();
                float currentH = copy[idx].h;
                int currentAdd = copy[idx].addition;
                copy[idx].h = r.OldHeight;
                copy[idx].addition = r.OldAddition;
                combined[r.Cell] = copy;
                restoredRaises.Add(new RaisedPointEntry(r.Cell, r.Position, currentH, currentAdd, r.OldHeight, r.OldAddition, copy[idx].w, copy[idx].IsRoad));
            }

            int total = Math.Max(0, m_storedPointRecords - removedActual.Count);
            float? nextLength = LengthLeft(m_committedPathLength, targetLength, total);
            var parents = new List<int>(s_appendParents) { parentVersion };
            int nextVersion = ComputeRoadNetworkVersion(combined, worldSeed, parents);

            s_appendParents = parents;
            // Its road's scope (ZonesChangedSince), read from the points that go: none of its own would tell it.
            var scope = RoadClearAreaManager.ZonesReached(removedActual.ConvertAll(e => e.Point));
            scope.UnionWith(reachedZones);
            s_appendReach[revertAddition] = scope;
            s_appendCells[revertAddition] = new HashSet<Vector2i>(); // it brings no point: those it raised back are an older append's
            s_revertAdditions.Add(revertAddition);
            m_roadPoints = combined;
            m_storedPointRecords = total;
            m_committedPathLength = nextLength;
            s_cellsWithRoads = combined.Count;
            RoadNetworkVersion = nextVersion;

            result = new RevertGridResult(parentVersion, nextVersion, revertAddition, removedActual, restoredRaises);
        }
        finally { m_roadCacheLock.ExitWriteLock(); }
        var changed = new HashSet<Vector2s>(reachedZones);
        AddZonesOf(changed, result.RemovedPoints, result.RestoredRaises);
        StructureGround.ChangedIn(changed);
        return true;
    }

    /// <summary>
    /// Client-side atomic application of a commit delta chain received over <see cref="RoadNetworkSync"/>.
    /// Applies every commit onto a copy-on-write cell map, verifies the resulting <see cref="RoadNetworkVersion"/>
    /// equals <paramref name="expectedVersion"/>, and either publishes atomically or leaves the grid untouched.
    /// </summary>
    internal static bool TryApplyDeltaChain(IReadOnlyList<NetworkDeltaCommit> chain, int expectedVersion, out string? error)
    {
        error = null;
        int worldSeed = WorldGenerator.instance?.GetSeed() ?? 0;
        var changed = new HashSet<Vector2s>();
        m_roadCacheLock.EnterWriteLock();
        try
        {
            if (chain[0].ParentVersion != RoadNetworkVersion)
            {
                error = $"delta expects parent version {chain[0].ParentVersion}, grid is at {RoadNetworkVersion}";
                return false;
            }
            var combined = NewCells(m_roadPoints);
            var parents = new List<int>(s_appendParents);
            int total = m_storedPointRecords;
            float? length = m_committedPathLength;
            float widest = s_widestFit;
            int expectedParent = RoadNetworkVersion;

            foreach (NetworkDeltaCommit commit in chain)
            {
                if (commit.ParentVersion != expectedParent)
                {
                    error = $"broken delta chain: expected parent {expectedParent}, got {commit.ParentVersion}";
                    return false;
                }
                if (parents.Count >= ManualRoadDraft.MaxAppends)
                {
                    error = $"append limit {ManualRoadDraft.MaxAppends} exceeded";
                    return false;
                }

                // 1. Add points
                if (commit.AddedCellPoints.Count > 0)
                {
                    var addByCell = new Dictionary<Vector2i, List<RoadPoint>>();
                    foreach (CellPointEntry e in commit.AddedCellPoints)
                    {
                        if (!addByCell.TryGetValue(e.Cell, out var list)) addByCell[e.Cell] = list = new List<RoadPoint>();
                        list.Add(e.Point);
                        if (e.Point.IsRoad && e.Point.w > widest) widest = e.Point.w;
                    }
                    foreach (var kv in addByCell)
                    {
                        var list = combined.TryGetValue(kv.Key, out var old) ? new List<RoadPoint>(old) : new List<RoadPoint>();
                        list.AddRange(kv.Value);
                        combined[kv.Key] = list.ToArray();
                        total = checked(total + kv.Value.Count);
                    }
                }

                // 2. Remove points (for Revert commits)
                if (commit.RemovedCellPoints.Count > 0)
                {
                    var remByCell = new Dictionary<Vector2i, List<RoadPoint>>();
                    foreach (CellPointEntry e in commit.RemovedCellPoints)
                    {
                        if (!remByCell.TryGetValue(e.Cell, out var list)) remByCell[e.Cell] = list = new List<RoadPoint>();
                        list.Add(e.Point);
                    }
                    foreach (var kv in remByCell)
                    {
                        if (!combined.TryGetValue(kv.Key, out var existing))
                        {
                            error = $"revert delta references missing cell ({kv.Key.x},{kv.Key.y})";
                            return false;
                        }
                        var kept = new List<RoadPoint>(existing);
                        foreach (RoadPoint target in kv.Value)
                        {
                            int idx = FindMatchingPoint(kept, target, matchAddition: target.addition);
                            if (idx < 0)
                            {
                                error = $"revert delta could not locate point ({target.p.x:F2},{target.p.y:F2}) in cell ({kv.Key.x},{kv.Key.y})";
                                return false;
                            }
                            kept.RemoveAt(idx);
                            total--;
                        }
                        if (kept.Count == 0) combined.TryRemove(kv.Key, out _);
                        else combined[kv.Key] = kept.ToArray();
                    }
                }

                // 3. Apply explicit RaisedPoints (forward raise OR revert restore) in place on copied cell arrays.
                foreach (RaisedPointEntry r in commit.RaisedPoints)
                {
                    if (!combined.TryGetValue(r.Cell, out var existing))
                    {
                        error = $"raised point delta references missing cell ({r.Cell.x},{r.Cell.y})";
                        return false;
                    }
                    int idx = FindRaisedPoint(existing, r.Position, r.OldHeight, r.OldAddition);
                    if (idx < 0)
                    {
                        error = $"raised point ({r.Position.x:F2},{r.Position.y:F2}) at h={r.OldHeight:F3} not found in cell ({r.Cell.x},{r.Cell.y})";
                        return false;
                    }
                    RoadPoint[] copy = (RoadPoint[])existing.Clone();
                    copy[idx].h = r.NewHeight;
                    copy[idx].addition = r.NewAddition;
                    combined[r.Cell] = copy;
                }

                changed.UnionWith(commit.ReachedZones);
                AddZonesOf(changed, commit.AddedCellPoints, commit.RaisedPoints);
                AddZonesOf(changed, commit.RemovedCellPoints, Array.Empty<RaisedPointEntry>());

                parents.Add(commit.ParentVersion);
                length = LengthLeft(length, -commit.AddedLength, total);
                int stepVersion = ComputeRoadNetworkVersion(combined, worldSeed, parents);
                if (stepVersion != commit.PostVersion)
                {
                    error = $"commit #{commit.CommitId} version mismatch: computed {stepVersion}, expected {commit.PostVersion}";
                    return false;
                }
                expectedParent = stepVersion;
            }

            if (expectedParent != expectedVersion)
            {
                error = $"final delta version {expectedParent} does not match expected {expectedVersion}";
                return false;
            }

            s_appendParents = parents;
            m_roadPoints = combined;
            m_storedPointRecords = total;
            m_committedPathLength = length;
            s_cellsWithRoads = combined.Count;
            s_widestFit = widest;
            m_initialized = true;
            RoadNetworkVersion = expectedParent;
        }
        finally { m_roadCacheLock.ExitWriteLock(); }
        StructureGround.ChangedIn(changed);
        return true;
    }

    /// <summary>The zones the cells of <paramref name="points"/> and <paramref name="raised"/> stand in, into <paramref name="zones"/>:
    /// where structures are laid on what they changed (StructureGround.ChangedIn).</summary>
    private static void AddZonesOf(HashSet<Vector2s> zones, IEnumerable<CellPointEntry> points, IEnumerable<RaisedPointEntry> raised)
    {
        foreach (CellPointEntry e in points) zones.Add(ZoneOf(e.Cell));
        foreach (RaisedPointEntry r in raised) zones.Add(ZoneOf(r.Cell));
    }

    /// <summary>Updates newly added entries raised within the same commit to their final height and removes those
    /// self-raises from <paramref name="raisedEntries"/> so <see cref="CommitRevert"/> matches exact post-raise heights.</summary>
    private static void ReconcileSelfRaises(List<CellPointEntry> addedEntries, List<RaisedPointEntry> raisedEntries, int addition)
    {
        for (int i = raisedEntries.Count - 1; i >= 0; i--)
        {
            RaisedPointEntry r = raisedEntries[i];
            if (r.OldAddition != addition) continue;
            for (int j = 0; j < addedEntries.Count; j++)
            {
                CellPointEntry e = addedEntries[j];
                if (e.Cell != r.Cell || !e.Point.IsRoad) continue;
                if (e.Point.p.x == r.Position.x && e.Point.p.y == r.Position.y && FloatBits.Abs(e.Point.h - r.OldHeight) < 1e-4f)
                {
                    RoadPoint updated = e.Point;
                    updated.h = r.NewHeight;
                    addedEntries[j] = new CellPointEntry(e.Cell, updated);
                    break;
                }
            }
            raisedEntries.RemoveAt(i);
        }
    }

    /// <summary>The first point of the append <paramref name="addition"/> put to the next height a float can hold, in every cell it is
    /// filed in. False where it has none.</summary>
    private static bool LiftFirst(ConcurrentDictionary<Vector2i, RoadPoint[]> cells, List<CellPointEntry> added, int addition)
    {
        if (added.Count == 0) return false;
        RoadPoint first = added[0].Point;
        for (int i = 0; i < added.Count; i++)
        {
            RoadPoint p = added[i].Point;
            if (p.p.x != first.p.x || p.p.y != first.p.y || p.h != first.h) continue;
            var points = new List<RoadPoint>(cells[added[i].Cell]);
            int at = FindMatchingPoint(points, p, addition);
            if (at < 0) return false;
            p.h = BitConverter.ToSingle(BitConverter.GetBytes(FloatBits.ToInt(p.h) + 1), 0);
            points[at] = p;
            cells[added[i].Cell] = points.ToArray();
            added[i] = new CellPointEntry(added[i].Cell, p);
        }
        return true;
    }

    private static int FindMatchingPoint(List<RoadPoint> list, in RoadPoint target, int matchAddition)
    {
        for (int i = 0; i < list.Count; i++)
        {
            RoadPoint rp = list[i];
            if (matchAddition >= 0 && rp.addition != matchAddition) continue;
            if (rp.p.x == target.p.x && rp.p.y == target.p.y && rp.w == target.w && rp.h == target.h && rp.Kind == target.Kind)
            {
                if (!rp.intoLocation || (rp.savedLocation.x.Equals(target.savedLocation.x) && rp.savedLocation.y.Equals(target.savedLocation.y)))
                    return i;
            }
        }
        return -1;
    }

    private static int FindRaisedPoint(RoadPoint[] points, Vector2 pos, float expectedHeight, int expectedAddition)
    {
        // Prefer exact height + addition match; fall back to height within 1e-4 for float tolerance.
        for (int i = 0; i < points.Length; i++)
            if (points[i].IsRoad && points[i].p.x == pos.x && points[i].p.y == pos.y
                && points[i].h == expectedHeight && points[i].addition == expectedAddition)
                return i;
        for (int i = 0; i < points.Length; i++)
            if (points[i].IsRoad && points[i].p.x == pos.x && points[i].p.y == pos.y
                && FloatBits.Abs(points[i].h - expectedHeight) < 1e-4f)
                return i;
        return -1;
    }

    /// <summary>The grid as it stood before an append (<see cref="PublishAppend"/>), to put back if what the append builds throws.</summary>
    private sealed record Before(int Addition, ConcurrentDictionary<Vector2i, RoadPoint[]> Points, List<int> Parents, int Stored,
        float? Length, int Cells, bool Initialized, int Version, float Narrowest, float Widest);

    /// <summary>The append numbered <see cref="Before.Addition"/> taken back whole: the grid, its chain, its reach, statistics and
    /// version as they stood before it, so the network is the one before, under its own version (a plan made on it still
    /// commits). Only for an append that fails as it is made (main thread: nothing appends between, and nothing was told of it); one
    /// that stands is undone by an append of its own (<see cref="CommitRevert"/>).</summary>
    private static void TakeBack(Before before)
    {
        m_roadCacheLock.EnterWriteLock();
        try
        {
            if (s_appendParents.Count != before.Addition)
                throw new InvalidOperationException("An append was taken back after another was published.");
            s_appendReach.Remove(before.Addition);
            s_appendCells.Remove(before.Addition);
            ForgetChanged();
            s_appendParents = before.Parents;
            m_roadPoints = before.Points;
            m_storedPointRecords = before.Stored; m_committedPathLength = before.Length;
            s_cellsWithRoads = before.Cells; m_initialized = before.Initialized;
            s_narrowestFiled = before.Narrowest; s_widestFit = before.Widest;
            RoadNetworkVersion = before.Version;
        }
        finally { m_roadCacheLock.ExitWriteLock(); }
        RoadNetworkGenerator.IslandNetworkChanged();
    }
}
