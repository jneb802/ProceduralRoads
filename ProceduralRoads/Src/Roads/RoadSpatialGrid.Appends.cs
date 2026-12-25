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
    public static int AppendCount => s_appendParents.Count;

    /// <summary>How many appends the network had at <paramref name="version"/>: <see cref="AppendCount"/> for the network as it
    /// is, k for the version before append k+1, -1 for a version that is not this network's (another network, or none).</summary>
    public static int AppendsCarriedBy(int version)
    {
        if (version == 0) return -1;
        if (version == RoadNetworkVersion) return s_appendParents.Count;
        return s_appendParents.IndexOf(version);
    }

    public static List<RoadPoint> PendingPoints(List<RoadPoint> points, int appliedVersion)
    {
        if (appliedVersion != 0 && appliedVersion == RoadNetworkVersion) return new List<RoadPoint>();
        int parent = appliedVersion == 0 ? -1 : s_appendParents.IndexOf(appliedVersion);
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
        int after = s_appendParents.IndexOf(older);
        if (after < 0) return null;
        int now = RoadNetworkVersion;
        lock (s_changedSince) if (s_changedAt == now && s_changedSince.TryGetValue(older, out var known)) return known;
#if ROADS_TESTS
        ScopesMadeForTests++;
#endif
        HashSet<Vector2s> zones = GetZonesWithRoadPoints(after);
        zones.UnionWith(RoadClearAreaManager.ZonesReached(after));
        foreach (var reach in s_appendReach)
            if (reach.Key > after) zones.UnionWith(reach.Value);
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
        int after = older == 0 ? -1 : s_appendParents.IndexOf(older);
        if (after >= 0)
            foreach (var reach in s_appendReach)
                if (reach.Key > after && reach.Value.Contains(zone)) return true;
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
        IEnumerable<Vector2s>? reached = null, Action<float>? built = null)
    {
        float committed = 0f;
        PublishAppend(expectedVersion, plans.Count == 0 ? "No road plans to commit." : null, (addition, newPoints) =>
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
            committed = length!.Value;
            return length;
        }, raised, reached, built == null ? null : () => built(committed));
        return committed;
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
    internal static bool AppendIsland(int tag, IEnumerable<Vector2s> reached)
    {
        if (tag <= 0 || CrossIslandReads.IsHidden(tag)) throw new InvalidOperationException($"island {tag} is not a shown island");
        int worldSeed = WorldGenerator.instance?.GetSeed() ?? 0;
        int parent;
        var changed = new HashSet<Vector2s>(reached);
        RoadNetworkGenerator.IslandNetworkChanged();
        m_roadCacheLock.EnterWriteLock();
        try
        {
            parent = RoadNetworkVersion;
            int addition = s_appendParents.Count + 1;
            var restamped = new List<KeyValuePair<Vector2i, RoadPoint[]>>();
            foreach (var cell in m_roadPoints)
            {
                RoadPoint[]? copy = null;
                for (int i = 0; i < cell.Value.Length; i++)
                    if (cell.Value[i].island == tag)
                    {
                        copy ??= (RoadPoint[])cell.Value.Clone();
                        copy[i].addition = addition;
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
            s_appendParents = new List<int>(s_appendParents) { parent };
            s_appendReach[addition] = new HashSet<Vector2s>(reached);
            s_appendCells[addition] = new HashSet<Vector2i>(restamped.ConvertAll(cell => cell.Key));
            RoadNetworkVersion = ComputeRoadNetworkVersion(m_roadPoints, worldSeed);
        }
        finally { m_roadCacheLock.ExitWriteLock(); }
        StructureGround.ChangedIn(changed);
        VegetationClearing.AppendPublished(parent);
        return true;
    }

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
        IEnumerable<Vector2s>? reached = null, Action? built = null)
    {
        Before? before = null;
        // Where it changes what structures are laid on (StructureGround.ChangedIn): the cells its points are filed in, those it raises
        // and the zones its structures reach.
        var changed = reached != null ? new HashSet<Vector2s>(reached) : new HashSet<Vector2s>();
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
            var combined = NewCells(m_roadPoints);
            foreach (var cell in newPoints)
            {
                var points = combined.TryGetValue(cell.Key, out var old) ? new List<RoadPoint>(old) : new List<RoadPoint>();
                points.AddRange(cell.Value); combined[cell.Key] = points.ToArray();
            }
            var cells = new HashSet<Vector2i>(newPoints.Keys);
            if (raised != null && raised.Count > 0)
            {
                var raises = new Raises(raised);
                RaiseBy(combined, raises, addition);
                cells.UnionWith(raises.Cells);
            }
            int added=0;
            foreach(var points in newPoints.Values) added=checked(added+points.Count);
            int total=checked(m_storedPointRecords+added);
            float? nextLength=AddCommittedLength(m_committedPathLength,length);
            var parents=new List<int>(s_appendParents) {expectedVersion};
            int nextVersion=ComputeRoadNetworkVersion(combined,worldSeed);
            // The arrays a cell held are never changed in place (Raise copies), so the map before is the network before.
            if (built != null)
                before = new Before(addition, m_roadPoints, s_appendParents, m_storedPointRecords, m_committedPathLength,
                    s_cellsWithRoads, m_initialized, RoadNetworkVersion, narrowest, widest);
            s_appendParents=parents;
            if (reached != null) s_appendReach[addition] = new HashSet<Vector2s>(reached);
            s_appendCells[addition] = cells;
            m_roadPoints = combined;
            m_storedPointRecords=total; m_committedPathLength=nextLength;
            s_cellsWithRoads = combined.Count; m_initialized = true;
            RoadNetworkVersion=nextVersion;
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
        // The clearing record moves with the network at once, before any bake or save reads it.
        VegetationClearing.AppendPublished(expectedVersion);
#if ROADS_TESTS
        AfterAppendPublication?.Invoke();
#endif
    }

    /// <summary>The grid as it stood before an append (<see cref="PublishAppend"/>), to put back if what the append builds throws.</summary>
    private sealed record Before(int Addition, ConcurrentDictionary<Vector2i, RoadPoint[]> Points, List<int> Parents, int Stored,
        float? Length, int Cells, bool Initialized, int Version, float Narrowest, float Widest);

    /// <summary>The append numbered <see cref="Before.Addition"/> taken back whole: the grid, its chain, its reach, statistics and
    /// version as they stood before it, so the network is the one before, under its own version (a plan made on it still
    /// commits). Only while it is the last append (main thread: nothing appends between). The one undoing of an append.</summary>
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
